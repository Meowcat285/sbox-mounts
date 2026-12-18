using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Debugging only: plays a <c>doom3-fx-trace</c> trace file's fx lines in the scene and writes the mount's fx timeline in
/// the skill's schema (<see cref="FxTimeline"/>), so that it can be diffed with dhewm3's. Started from <c>run_csharp</c>
/// by reflection; only one at a time.
/// </summary>
/// <remarks>
/// Tic 0 is the first game frame after <see cref="Begin"/>; each tic's actions run at the start of its frame, before the
/// fx think, as dhewm3 runs a trace's input before entities think. Understood: <c>set duration</c>,
/// <c>at T spawn func_fx x y z yaw key=value ...</c> (through <see cref="Doom3Spawner.SpawnKeys"/>, so it's a networked
/// spawn like StartFx's), <c>at T trigger name</c> (activate), <c>at T event name startFx fx</c> (the script event).
/// </remarks>
internal static class Doom3FxTrace
{
	sealed class Session
	{
		public Scene Scene;
		public IdTech4Mount Mount;
		public TextWriter Output;
		public long BaseFrame = -1;
		public int Duration = 600;
		public List<(int Tic, string[] Words)> Actions = [];
		public Action Finished;
		public string Filter;
	}

	static Session session;

	/// <summary>Whether a trace runs now.</summary>
	public static bool Running => session is not null;

	/// <summary>The trace lines it doesn't run itself (such as <c>shot</c>), at the start of their frame, for the test script.</summary>
	public static Action<string[]> Other { get; set; }

	public static void Begin( Scene scene, string mountIdent, string traceText, TextWriter output, Action finished = null, string entityFilter = null )
	{
		End();
		var s = new Session { Scene = scene, Mount = Sandbox.Mounting.Directory.Get( mountIdent ) as IdTech4Mount, Output = output, Finished = finished, Filter = entityFilter };
		foreach ( var raw in traceText.Split( '\n' ) )
		{
			var line = raw.Split( '#' )[0].Trim();
			if ( line.Length == 0 )
				continue;
			var w = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			if ( w[0] == "set" && w.Length > 2 && w[1] == "duration" )
				s.Duration = (int)Math.Round( float.Parse( w[2], System.Globalization.CultureInfo.InvariantCulture ) * 60 );
			else if ( w[0] == "at" && w.Length > 2 )
			{
				int tic = w[1].EndsWith( 't' ) ? int.Parse( w[1][..^1] ) : (int)Math.Round( float.Parse( w[1], System.Globalization.CultureInfo.InvariantCulture ) * 60 );
				s.Actions.Add( (tic, w[2..]) );
			}
		}
		session = s;
		Doom3ScriptSystem.FrameTrace = Frame;
	}

	public static void End()
	{
		if ( session is null )
			return;
		var s = session;
		session = null;
		Doom3ScriptSystem.FrameTrace = null;
		foreach ( var fx in s.Scene.GetAllComponents<Doom3Fx>() )
			fx.Timeline = null;
		s.Output?.Flush();
		s.Finished?.Invoke();
	}

	static int TraceMs( long tic ) => (int)Math.Ceiling( tic * 1000.0 / 60 );

	static void Frame( long frame, int gameTime )
	{
		var s = session;
		if ( s is null || !s.Scene.IsValid() )
		{
			End();
			return;
		}
		// Tic 0 on a frame that's a multiple of 3, so that the game times' 16/17 ms steps fall as dhewm3's do from its tic 0
		// (its game time is ceil( tic × 1000 / 60 ) + 16; three frames are exactly 50 ms).
		if ( s.BaseFrame < 0 )
		{
			if ( frame % 3 != 0 )
				return;
			s.BaseFrame = frame;
		}
		long tic = frame - s.BaseFrame;
		if ( tic >= s.Duration )
		{
			End();
			return;
		}
		// Every fx entity gets a timeline the first frame it's there (before its own think of this frame).
		Attach( s, tic, gameTime );
		foreach ( var (t, w) in s.Actions )
			if ( t == tic )
				Act( s, w );
		Attach( s, tic, gameTime );
	}

	static void Attach( Session s, long tic, int gameTime )
	{
		foreach ( var fx in s.Scene.GetAllComponents<Doom3Fx>() )
		{
			var entity = fx.Components.Get<Doom3Entity>();
			string name = entity?.EntityName ?? fx.GameObject.Name;
			if ( s.Filter is { Length: > 0 } filter && !name.Contains( filter, StringComparison.OrdinalIgnoreCase ) )
				continue;
			if ( fx.Timeline is null && fx.Decl is { } decl )
			{
				var go = fx.GameObject;
				fx.Timeline = new FxTimeline
				{
					Inner = fx,
					Writer = s.Output,
					EntityName = name,
					Decl = decl,
					Run = fx.Logic.Run,
					Place = () => (go.WorldPosition, go.WorldRotation.Forward, go.WorldRotation.Left, go.WorldRotation.Up),
					BoundTo = () => go.Parent?.Components.Get<Doom3Entity>()?.EntityName,
				};
				// One that runs already (a client that joined late, or one built and started from a message in the same
				// frame): its start, so that what follows is known to be of that run. What it made before isn't in the timeline.
				if ( fx.Logic.Run is { Started: >= 0 } running )
				{
					fx.Timeline.Tic = (int)tic;
					fx.Timeline.Ms = TraceMs( tic );
					fx.Timeline.WriteStart( running.Started );
				}
			}
			if ( fx.Timeline is { } timeline )
			{
				timeline.Tic = (int)tic;
				timeline.Ms = TraceMs( tic );
				timeline.GameMs = gameTime;
			}
		}
	}

	static void Act( Session s, string[] w )
	{
		try
		{
			switch ( w[0] )
			{
				case "spawn" when w.Length >= 6:
				{
					var keys = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase ) { ["classname"] = w[1] };
					keys["origin"] = $"{w[2]} {w[3]} {w[4]}";
					keys["angle"] = w[5];
					foreach ( var kv in w.Skip( 6 ) )
					{
						int eq = kv.IndexOf( '=' );
						if ( eq > 0 )
							keys[kv[..eq]] = kv[(eq + 1)..];
					}
					var near = s.Scene.GetAllComponents<Doom3Entity>().FirstOrDefault( x => x.IsWorld );
					Doom3Spawner.Get( s.Scene )?.SpawnKeys( near, keys, s.Mount );
					break;
				}
				case "trigger" when w.Length >= 2:
					Doom3Entity.Activate( s.Scene, w[1], Doom3ScriptSystem.Get( s.Scene )?.LocalPlayer, triggerGuis: true, signal: true );
					break;
				case "event" when w.Length >= 4 && w[2] == "startFx":
					if ( s.Scene.GetAllComponents<Doom3Entity>().FirstOrDefault( x => string.Equals( x.EntityName, w[1], StringComparison.OrdinalIgnoreCase ) ) is { } on )
						Doom3Fx.StartFx( on, w[3] );
					break;
				default:
					// Anything else (shots) is left to the test script that started the trace.
					Other?.Invoke( w );
					break;
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3 fx trace: {string.Join( ' ', w )}: {ex.Message}" );
		}
	}
}
