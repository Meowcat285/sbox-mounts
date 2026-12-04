using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// Runs Doom 3 scripts in a scene: one <see cref="ScriptRuntime"/> per mount, made when something first needs it (a
/// map starting its script, later a weapon or a monster), so that scripted things work in any scene, not only in a
/// Doom 3 map. Scripts run on the host only, at the game's 60 frames a second.
/// </summary>
public sealed class Doom3ScriptSystem : GameObjectSystem<Doom3ScriptSystem>, IScriptHost
{
	/// <summary>Seconds per script frame.</summary>
	public const double FrameTime = 1.0 / 60.0;

	/// <summary>The most frames run in one engine frame, so that a slow frame doesn't snowball.</summary>
	const int MaxFramesPerUpdate = 5;

	readonly Dictionary<string, ScriptRuntime> runtimes = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, List<Doom3Entity>> entities = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> reported = new( StringComparer.Ordinal );
	readonly List<Doom3Mover> physics = [];
	double time, accumulated;
	long frame;

	/// <summary>
	/// Game time in milliseconds, which movers run on: frames at 60 a second, rounded up to whole milliseconds as dhewm3
	/// does (16, 17, 17, ...). The original game adds 16 ms a frame (gamex86.dll 0x1003c0aa), so it runs 4% slower than
	/// real time; the mount keeps to real time, as the scripts' clock does.
	/// </summary>
	public int GameTime => (int)Math.Ceiling( frame * 1000.0 / 60 );

	public Doom3ScriptSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 10, Update, "Doom3Scripts" );
	}

	/// <summary>The runtime for a mount's scripts in this scene, made if it isn't there yet, or null if they don't compile.</summary>
	internal ScriptRuntime RuntimeFor( IdTech4Mount mount )
	{
		if ( mount is null )
			return null;
		if ( runtimes.TryGetValue( mount.Ident, out var runtime ) )
			return runtime;
		if ( mount.Scripts is not { } program )
			return null;
		runtime = new ScriptRuntime( program, this ) { FrameTime = FrameTime };
		Doom3EntityEvents.AddSystemNatives( runtime, this );
		runtimes[mount.Ident] = runtime;
		return runtime;
	}

	internal ScriptRuntime RuntimeFor( Doom3Entity entity ) => RuntimeFor( entity.Game );

	static bool Runs => !Networking.IsActive || Networking.IsHost;

	void Update()
	{
		if ( runtimes.Count == 0 && physics.Count == 0 || Scene.IsEditor || !Runs )
			return;
		accumulated = Math.Min( accumulated + Time.Delta, FrameTime * MaxFramesPerUpdate );
		while ( accumulated >= FrameTime )
		{
			accumulated -= FrameTime;
			time += FrameTime;
			frame++;
			// The game runs entities' physics before script threads in a frame, so a mover a script moves starts on the
			// next frame and a script waiting for one carries on in the frame it stops.
			int now = GameTime;
			foreach ( var mover in physics.ToArray() )
				if ( mover.IsValid() )
					mover.RunPhysics( now );
			foreach ( var runtime in runtimes.Values )
				runtime.RunFrame( time );
		}
	}

	/// <summary>Run a mover's physics in this scene's frames.</summary>
	internal void AddPhysics( Doom3Mover mover )
	{
		if ( !physics.Contains( mover ) )
			physics.Add( mover );
	}

	internal void RemovePhysics( Doom3Mover mover ) => physics.Remove( mover );

	internal void Register( Doom3Entity entity )
	{
		if ( string.IsNullOrEmpty( entity.EntityName ) )
			return;
		if ( !entities.TryGetValue( entity.EntityName, out var list ) )
			entities[entity.EntityName] = list = [];
		if ( !list.Contains( entity ) )
			list.Add( entity );
	}

	internal void Unregister( Doom3Entity entity )
	{
		if ( !string.IsNullOrEmpty( entity.EntityName ) && entities.TryGetValue( entity.EntityName, out var list ) )
			list.Remove( entity );
	}

	/// <summary>
	/// An entity by name. With several maps in a scene, the one in the same map as the asking entity comes first;
	/// otherwise the first that was registered.
	/// </summary>
	public Doom3Entity Find( string name, GameObject near = null )
	{
		if ( string.IsNullOrEmpty( name ) || !entities.TryGetValue( name, out var list ) || list.Count == 0 )
			return null;
		if ( near is not null && list.Count > 1 )
		{
			var root = near.Root;
			foreach ( var entity in list )
				if ( entity.IsValid() && entity.GameObject.Root == root )
					return entity;
		}
		return list.FirstOrDefault( x => x.IsValid() );
	}

	/// <summary>Start the map's script: the functions that its worldspawn's <c>call</c> keys name (gamex86.dll 0x100a781c).</summary>
	internal void StartMap( Doom3Entity world )
	{
		if ( !Runs || RuntimeFor( world ) is null )
			return;
		foreach ( var (key, value) in world.Keys.OrderBy( x => x.Key, StringComparer.Ordinal ) )
			if ( key.StartsWith( "call", StringComparison.OrdinalIgnoreCase ) && key[4..].All( char.IsAsciiDigit ) && !string.IsNullOrWhiteSpace( value ) )
				Call( world, value, key );
	}

	/// <summary>Start a thread on a script function named by an entity's key.</summary>
	internal ScriptThread Call( Doom3Entity entity, string function, string cause )
	{
		if ( !Runs || RuntimeFor( entity ) is not { } runtime )
			return null;
		var target = runtime.Program.FindFunction( function.Trim() );
		if ( target is null )
		{
			Log.Warning( $"Doom 3 script: {entity.EntityName} {cause} names \"{function}\", which isn't a script function" );
			return null;
		}
		var thread = runtime.Start( target );
		thread.Cause = $"{entity.EntityName} {cause}";
		return thread;
	}

	/// <summary>
	/// Start a thread on a script function with no self, as a GUI's runScript does (gamex86.dll 0x10024cc6). The runtime is
	/// that of the mount the object's map entity, or failing that the first, belongs to.
	/// </summary>
	internal ScriptThread RunScript( string function, string cause, GameObject from )
	{
		if ( !Runs )
			return null;
		var entity = from?.Components.GetInAncestorsOrSelf<Doom3Entity>();
		var runtime = entity is not null ? RuntimeFor( entity ) : runtimes.Values.FirstOrDefault();
		runtime ??= RuntimeFor( from?.Components.GetInAncestorsOrSelf<Doom3Gui>()?.GameMount );
		if ( runtime is null )
			return null;
		var target = runtime.Program.FindFunction( function.Trim() );
		if ( target is null )
		{
			Log.Warning( $"Doom 3 script: can't find function '{function}' for gui in {cause}" );
			return null;
		}
		var thread = runtime.Start( target );
		thread.Cause = cause;
		return thread;
	}

	public ScriptEntity FindEntity( string name, ScriptThread thread )
	{
		var near = (thread?.Self?.Handler as Doom3Entity)?.GameObject;
		return Find( name, near )?.Script;
	}

	public void Print( ScriptThread thread, string text, bool newline ) => Log.Info( $"[Doom 3 script] {text.TrimEnd( '\n' )}" );

	public void Warning( ScriptThread thread, string message ) =>
		Log.Warning( $"Doom 3 script: {thread?.Function?.File}({thread?.Line}): Thread '{thread?.Name}': {message}" );

	public void UnknownEvent( ScriptEvent e, bool isSystem )
	{
		if ( reported.Add( e.Name ) )
			Log.Info( $"Doom 3 script: no native for {(isSystem ? "sys." : "")}{e.Name} yet" );
	}

	/// <summary>Which events scripts have called in this scene, how often, and whether anything answered them.</summary>
	public IEnumerable<(string Event, int Calls, bool Handled)> Coverage =>
		runtimes.Values.SelectMany( x => x.EventUse ).Select( x => (x.Key, x.Value.Calls, x.Value.Handled) ).OrderByDescending( x => x.Calls );

	[ConCmd( "doom3_script_coverage", Help = "List the script events called in this scene and whether they're implemented" )]
	static void PrintCoverage()
	{
		if ( Current is not { } system )
			return;
		var all = system.Coverage.ToArray();
		foreach ( var (name, calls, handled) in all )
			Log.Info( $"{(handled ? "   " : "!! ")}{calls,7} {name}" );
		Log.Info( $"{all.Count( x => x.Handled )}/{all.Length} events called are implemented" );
	}

	[ConCmd( "doom3_script_threads", Help = "List the running Doom 3 script threads" )]
	static void PrintThreads()
	{
		if ( Current is not { } system )
			return;
		foreach ( var runtime in system.runtimes.Values )
			foreach ( var thread in runtime.Threads )
				Log.Info( $"{thread.Number,5} {thread.Name} ({thread.Function?.Name}:{thread.Line}) {thread.Wait}" );
	}
}
