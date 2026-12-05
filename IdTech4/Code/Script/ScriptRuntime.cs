namespace IdTech4.Scripting;

/// <summary>What a <see cref="ScriptRuntime"/> needs from the world it runs in.</summary>
public interface IScriptHost
{
	/// <summary>The entity that <c>$name</c> stands for, or null.</summary>
	ScriptEntity FindEntity( string name, ScriptThread thread );

	void Print( ScriptThread thread, string text, bool newline );

	/// <summary>A script warning or error, with where it happened.</summary>
	void Warning( ScriptThread thread, string message );

	/// <summary>Handle a <c>sys.</c> event that the runtime doesn't know itself, or return false.</summary>
	bool TryCallSystem( ref ScriptCall call ) => false;

	/// <summary>Told once about each event that nothing handles.</summary>
	void UnknownEvent( ScriptEvent e, bool isSystem ) { }
}

/// <summary>Told what scripts do, to write traces that can be compared with the game's.</summary>
public interface IScriptTracer
{
	void ThreadStarted( ScriptThread thread, ScriptFunction function, ScriptThread by ) { }
	void ThreadEnded( ScriptThread thread, bool killed ) { }
	void EventCalled( ScriptThread thread, ScriptEntity target, ScriptEvent e, ReadOnlySpan<ScriptValue> arguments, ScriptValue result, bool handled ) { }
}

/// <summary>
/// Runs a <see cref="ScriptProgram"/>: its globals and threads, for one scene. Threads run once per game frame, in
/// the order they last started waiting; a thread started with the <c>thread</c> statement runs straight away, before
/// the thread that started it carries on (checked in the game). Threads that the host starts (constructors, a
/// trigger's <c>call</c>) run later in the same frame.
/// </summary>
public sealed partial class ScriptRuntime
{
	/// <summary>How many instructions a thread may run without waiting: gamex86.dll 0x1013875d, 5,000,000.</summary>
	public const int InstructionLimit = 5_000_000;

	/// <summary>How deep calls may go.</summary>
	public const int CallDepthLimit = 512;

	public ScriptProgram Program { get; }
	public IScriptHost Host { get; }
	public IScriptTracer Tracer { get; set; }
	public ScriptValue[] Globals { get; }

	/// <summary>Game time, in seconds, of the frame being run.</summary>
	public double Time { get; private set; }

	/// <summary>How many frames have run.</summary>
	public long Frame { get; private set; }

	/// <summary>
	/// Seconds per game frame, which <c>sys.getFrameTime</c> gives. doom_defs.script says 16 ms (GAME_FRAMETIME);
	/// dhewm3 gives 0.017. Not checked in gamex86.dll.
	/// </summary>
	public double FrameTime { get; set; } = 0.016;

	/// <summary>The thread that's running now, if any.</summary>
	public ScriptThread Current { get; private set; }

	readonly List<ScriptThread> threads = [];
	readonly Dictionary<int, ScriptThread> threadsByNumber = [];
	readonly ScriptNative[] systemNatives;
	readonly ScriptNative[] entityNatives;
	readonly HashSet<string> reportedUnknown = new( StringComparer.Ordinal );
	int nextThread = 1;

	/// <summary>How many times each event was called, and whether something answered it.</summary>
	public Dictionary<string, (int Calls, bool Handled)> EventUse { get; } = new( StringComparer.Ordinal );

	/// <summary>
	/// How many calls of each event went unanswered, by the kind of entity they were called on ("sys" for system events), so
	/// that one class's answer (a light's <c>On</c>) doesn't hide another's missing one (a speaker's).
	/// </summary>
	public Dictionary<(string Event, string Kind), int> Unanswered { get; } = [];

	public ScriptRuntime( ScriptProgram program, IScriptHost host )
	{
		Program = program;
		Host = host;
		Globals = program.InitialGlobals.ToArray();
		systemNatives = new ScriptNative[program.Events.Count];
		entityNatives = new ScriptNative[program.Events.Count];
		AddBuiltinNatives();
	}

	/// <summary>Answer a <c>sys.</c> event with a function.</summary>
	public void SetSystemNative( string name, ScriptNative native )
	{
		if ( Program.FindEvent( name ) is { } e )
			systemNatives[e.Index] = native;
	}

	/// <summary>Answer an event on any entity whose own handler doesn't.</summary>
	public void SetEntityNative( string name, ScriptNative native )
	{
		if ( Program.FindEvent( name ) is { } e )
			entityNatives[e.Index] = native;
	}

	public bool HasSystemNative( ScriptEvent e ) => systemNatives[e.Index] is not null;
	public bool HasEntityNative( ScriptEvent e ) => entityNatives[e.Index] is not null;

	public IReadOnlyList<ScriptThread> Threads => threads;

	public ScriptThread FindThread( int number ) => threadsByNumber.GetValueOrDefault( number );

	/// <summary>
	/// Start a thread on a function, which runs when the frame being run gets to it, or on the next frame.
	/// </summary>
	/// <param name="self">The entity that a method runs on.</param>
	/// <param name="owner">What it belongs to (see <see cref="ScriptThread.Owner"/>).</param>
	public ScriptThread Start( ScriptFunction function, ScriptEntity self = null, ReadOnlySpan<ScriptValue> arguments = default, string name = null, object owner = null )
	{
		var thread = Create( function, self, arguments, name, null );
		thread.Owner = owner;
		threads.Add( thread );
		return thread;
	}

	/// <summary>End every thread that belongs to an owner (see <see cref="ScriptThread.Owner"/>), as when its map goes.</summary>
	public int KillOwnedBy( object owner )
	{
		int killed = 0;
		if ( owner is null )
			return 0;
		foreach ( var thread in threads.ToArray() )
		{
			if ( thread is null || thread.IsDone || thread.Owner != owner )
				continue;
			Kill( thread );
			killed++;
		}
		if ( Current is { IsDone: false } current && current.Owner == owner )
		{
			Kill( current );
			killed++;
		}
		return killed;
	}

	/// <summary>Start a thread on an entity's method, such as its constructor <c>init</c>, if its object has one.</summary>
	public ScriptThread StartMethod( ScriptEntity entity, string method, string name = null )
	{
		var function = entity?.ObjectType?.FindMethod( method );
		return function is null ? null : Start( function, entity, default, name ?? entity.Name );
	}

	/// <summary>
	/// Run a function to its end straight away and return what it returns, for the game's calls into scripts that
	/// have to answer at once (a weapon's <c>GetFireAnim</c>). If it waits, it's left to carry on as a thread.
	/// </summary>
	public ScriptValue Call( ScriptFunction function, ScriptEntity self = null, ReadOnlySpan<ScriptValue> arguments = default, object owner = null )
	{
		var thread = Create( function, self, arguments, function.Name, null );
		thread.Owner = owner;
		var value = Execute( thread, keepResult: true );
		if ( !thread.IsDone )
			threads.Add( thread );
		return value;
	}

	ScriptThread Create( ScriptFunction function, ScriptEntity self, ReadOnlySpan<ScriptValue> arguments, string name, ScriptThread by )
	{
		var thread = new ScriptThread { Number = nextThread++, Name = name ?? function.Name, Runtime = this, Owner = by?.Owner };
		threadsByNumber[thread.Number] = thread;
		thread.Reserve( function.Locals.Count + 8 );
		for ( int i = 0; i < function.Parameters.Length; i++ )
			thread.stack[i] = i < arguments.Length ? arguments[i] : ScriptValue.Default( function.Parameters[i] );
		thread.sp = function.Parameters.Length;
		Enter( thread, function, self, 0 );
		Tracer?.ThreadStarted( thread, function, by );
		return thread;
	}

	/// <summary>End every thread with a name.</summary>
	public void Kill( string name )
	{
		foreach ( var thread in threads.ToArray() )
			if ( thread is not null && thread.Name == name )
				Kill( thread );
		if ( Current is not null && Current.Name == name )
			Kill( Current );
	}

	public void Kill( ScriptThread thread )
	{
		if ( thread is null || thread.IsDone )
			return;
		End( thread, killed: true );
	}

	void End( ScriptThread thread, bool killed )
	{
		thread.IsDone = true;
		thread.depth = 0;
		threadsByNumber.Remove( thread.Number );
		Tracer?.ThreadEnded( thread, killed );
	}

	/// <summary>End every thread whose method is on an entity, as when it's removed.</summary>
	public void KillThreadsOf( ScriptEntity entity )
	{
		foreach ( var thread in threads.ToArray() )
		{
			if ( thread is null || thread.IsDone )
				continue;
			for ( int i = 0; i < thread.depth; i++ )
			{
				if ( thread.frames[i].Self == entity )
				{
					Kill( thread );
					break;
				}
			}
		}
	}

	/// <summary>Run one game frame: every thread that's done waiting, once.</summary>
	public void RunFrame( double time )
	{
		Time = time;
		Frame++;
		for ( int i = 0; i < threads.Count; i++ )
		{
			var thread = threads[i];
			if ( thread is null )
				continue;
			if ( thread.IsDone )
			{
				threads[i] = null;
				continue;
			}
			if ( thread.lastRunFrame == Frame || !IsReady( thread ) )
				continue;

			threads[i] = null;
			Execute( thread );
			if ( !thread.IsDone )
				threads.Add( thread );
		}
		threads.RemoveAll( x => x is null || x.IsDone );
	}

	bool IsReady( ScriptThread thread ) => thread.Wait switch
	{
		ScriptWait.None => true,
		ScriptWait.Time => Time >= thread.WakeTime - 1e-6,
		ScriptWait.Frame => Frame > thread.WakeFrame,
		ScriptWait.Entity => thread.WaitEntity is null || thread.WaitEntity.IsRemoved || thread.WaitEntity.Handler?.IsBusy != true,
		ScriptWait.Thread => !threadsByNumber.ContainsKey( thread.WaitThread ),
		_ => false,
	};

	internal void Warn( ScriptThread thread, string message ) => Host.Warning( thread, message );
}
