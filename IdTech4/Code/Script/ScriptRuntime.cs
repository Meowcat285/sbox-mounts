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

	/// <summary>Run an event that was posted for an entity (see <see cref="ScriptRuntime.RunLater"/>).</summary>
	void RunPosted( ScriptEntity entity, string name ) => throw new InvalidOperationException( $"nothing runs {name}" );
}

/// <summary>Told what scripts do, to write traces that can be compared with the game's.</summary>
public interface IScriptTracer
{
	void ThreadStarted( ScriptThread thread, ScriptFunction function, ScriptThread by ) { }
	void ThreadEnded( ScriptThread thread, bool killed ) { }
	void EventCalled( ScriptThread thread, ScriptEntity target, ScriptEvent e, ReadOnlySpan<ScriptValue> arguments, ScriptValue result, bool handled ) { }
	void Printed( ScriptThread thread, string text, bool newline ) { }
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

	/// <summary>
	/// How deep calls may go in one thread, its first function included: 64, the game's (base gamex86.dll 0x10137D63,
	/// <c>cmp [esi+300h], 40h</c> before "call stack overflow"; dhewm3 `review2\probes\m4depth`: main and 63 calls ran, the
	/// 64th was the error).
	/// </summary>
	public const int CallDepthLimit = 64;

	/// <summary>
	/// How many runs of threads may be inside one another (see <see cref="Execute"/>): well past what the game's scripts do,
	/// well short of the native stack.
	/// </summary>
	public const int NestingLimit = 128;

	/// <summary>How many runs of threads are inside one another now.</summary>
	int executeNesting;

	/// <summary>The threads whose runs are under way, innermost last (see <see cref="Execute"/>).</summary>
	readonly List<ScriptThread> executingThreads = [];

	/// <summary>Profiler scope for asking the entity and thread waiters, before each pick of a frame.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopePoll = new( "ScriptRuntime.PollWaiters" );

	/// <summary>Profiler scope for one thread's run in a frame, until it waits or ends.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeThread = new( "ScriptRuntime.RunThread" );

	public ScriptProgram Program { get; }
	public IScriptHost Host { get; }
	public IScriptTracer Tracer { get; set; }
	public ScriptValue[] Globals { get; }

	/// <summary>Game time, in seconds, of the frame being run.</summary>
	public double Time { get; private set; }

	/// <summary>The host's clock was set to another time, between frames.</summary>
	internal void SetTime( double time ) => Time = time;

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

	/// <summary>
	/// Events (natives) that threw something other than a script error, each reported with its exception once: a broken
	/// native kills every thread that calls it, and at 60 frames a second a warning per call would bury the log.
	/// </summary>
	readonly HashSet<string> reportedFailures = new( StringComparer.Ordinal );

	/// <summary>How many threads were ended because a native or the VM threw (see <see cref="Execute"/>), for tests.</summary>
	public int FailedThreads { get; private set; }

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
		Schedule( thread, TimeMs );
		threads.Add( thread );
		return thread;
	}

	/// <summary>
	/// Game time in whole milliseconds of the frame being run, rounded down, as dhewm3's (its <c>sys.getTime</c> gave 0.016,
	/// 0.033, 0.050, 0.066 in the first probes; the original game adds 16 a frame).
	/// </summary>
	public int TimeMs => (int)Math.Floor( Time * 1000 + 1e-4 );

	long scheduled;

	/// <summary>
	/// Have a thread run when the game time reaches a millisecond, after those that were already due by then: the game runs a
	/// thread by posting its execute event (idThread::Execute posts EV_Thread_Execute for when its wait ends, base gamex86.dll
	/// 0x101417cb; DelayedStart 0x10140e90 posts one for now), and runs the events due in a frame earliest first, those due
	/// together in the order they were posted (checked with the thread order probe in dhewm3).
	/// </summary>
	internal void Schedule( ScriptThread thread, int dueMs )
	{
		thread.dueMs = dueMs;
		thread.order = scheduled++;
		if ( inFrame && dueMs <= frameNow )
			due.Enqueue( thread, (dueMs, thread.order) );
	}

	/// <summary>
	/// While a frame runs (<see cref="RunFrame"/>): the threads whose time has come, earliest due first and then by when
	/// they were scheduled. An entry whose thread was scheduled again since (its order no longer matches), has run this frame,
	/// ended or waits for something else is stale and skipped when it comes up.
	/// </summary>
	readonly PriorityQueue<ScriptThread, (int Due, long Order)> due = new();

	/// <summary>
	/// While a frame runs: the threads waiting for an entity or a thread, in the order of <see cref="threads"/>, which are
	/// asked before each pick whether their wait is over, as a scan over every thread would ask them (see <see cref="RunFrame"/>).
	/// </summary>
	readonly List<ScriptThread> pollers = [];

	bool inFrame;
	int frameNow;

	/// <summary>
	/// Put every global variable back to its value from the compiler, as the game does when a map shuts down (base
	/// gamex86.dll 0x101406f0, which copies each variable's default back at 0x101409c1).
	/// </summary>
	public void ResetGlobals() => Program.InitialGlobals.CopyTo( Globals, 0 );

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

	/// <summary>
	/// A thread that the host runs itself rather than the frame loop, as a weapon's (idWeapon's thread is made with manual
	/// control: it's only run by the weapon, base gamex86.dll 0x100a2470). It starts with nothing to run; give it a function
	/// with <see cref="SetFunction"/> and run it with <see cref="RunHostThread"/>.
	/// </summary>
	public ScriptThread CreateHostThread( string name, object owner = null ) =>
		new() { Number = nextThread++, Name = name, Runtime = this, Owner = owner, IsDone = true, HostDriven = true };

	/// <summary>
	/// Have a host thread run a function from its start next time it's run, whatever it was doing (idThread::CallFunction
	/// with its stack cleared, base gamex86.dll 0x10141800): its calls and waits are dropped.
	/// </summary>
	/// <remarks>
	/// It can be called while the thread runs, from an event the thread called: the host's own player's grenade going off in
	/// its hand (<c>sys.radiusDamage</c>) kills the player at once, whose death runs the weapon's <c>OwnerDied</c> on the
	/// weapon's thread (SetState and Execute, as the game's idWeapon::OwnerDied 0x100a4ce0), then its <c>destroy</c>. The new
	/// function then runs nested in that event, and the run that called the event stops as soon as it returns, touching
	/// nothing (<see cref="ScriptThread.restarts"/>); otherwise it would go on with its stack pointer from before the restart.
	/// </remarks>
	public void SetFunction( ScriptThread thread, ScriptFunction function, ScriptEntity self )
	{
		if ( thread is null || function is null )
			return;
		thread.IsDone = false;
		thread.redirectFunction = null;
		thread.redirectSelf = null;
		threadsByNumber[thread.Number] = thread;
		Restart( thread, function, self );
	}

	/// <summary>
	/// Run a host thread until it waits or ends, as idThread::Execute (base gamex86.dll 0x10141730) runs a thread with manual
	/// control: one waiting on a time that hasn't come is left alone; a frame wait (which sets no time for such a thread,
	/// 0x10141040) and <c>sys.wait( 0 )</c> just end the run. True if it has ended (or had nothing to run), as Execute's result.
	/// </summary>
	public bool RunHostThread( ScriptThread thread )
	{
		if ( thread is null || thread.IsDone )
			return true;
		if ( thread.Wait == ScriptWait.Time && thread.dueMs > TimeMs )
			return false;
		if ( thread.Wait is ScriptWait.Entity or ScriptWait.Thread && !IsReady( thread, TimeMs ) )
			return false;
		Execute( thread );
		return thread.IsDone;
	}

	/// <summary>
	/// Stop a running thread once the event it's in returns, to carry on from the next instruction the next time it's run
	/// (idThread::DoneProcessing, the flag at +0x1B3C that idWeapon's weaponState sets, base gamex86.dll 0x100a2ab4).
	/// </summary>
	public static void Halt( ScriptThread thread )
	{
		if ( thread is not null && thread.Wait == ScriptWait.None )
			thread.Wait = ScriptWait.Frame;
	}

	/// <summary>Start a thread on an entity's method, such as its constructor <c>init</c>, if its object has one.</summary>
	public ScriptThread StartMethod( ScriptEntity entity, string method, string name = null, object owner = null )
	{
		var function = entity?.ObjectType?.FindMethod( method );
		return function is null ? null : Start( function, entity, default, name ?? entity.Name, owner );
	}

	/// <summary>
	/// Make an entity an instance of a script object and start its constructor, as idEntity::ConstructScriptObject (base
	/// gamex86.dll 0x1001ed40) does at the end of the entity's spawn: every field at nothing, then a new thread named after
	/// the entity on the object's <c>init</c>, started for later in the frame (DelayedStart, 0x10140e90). The spawn probe
	/// showed it running in the frame the entity was spawned, once the spawning thread had waited.
	/// </summary>
	public ScriptThread Construct( ScriptEntity entity, ScriptObjectType type, object owner = null )
	{
		if ( entity is null || type is null )
			return null;
		entity.SetObject( type );
		return StartMethod( entity, "init", entity.Name, owner );
	}

	/// <summary>
	/// Run an entity's destructor as it's removed (idEntity::DeconstructScriptObject, base gamex86.dll 0x1001edf0): a new
	/// thread named after the entity runs the object's <c>destroy</c> straight away and is deleted after that one run, so a
	/// destructor that waits never carries on (the probe's never did). Then the object is freed (0x1013cd10), so its fields
	/// read 0 to threads still running its methods, which aren't ended (the probe's loop went on with 0).
	/// </summary>
	public void Destruct( ScriptEntity entity, object owner = null )
	{
		if ( entity?.ObjectType?.FindMethod( "destroy" ) is { } destroy )
		{
			var thread = Create( destroy, entity, default, entity.Name, null );
			thread.Owner = owner;
			Execute( thread );
			if ( !thread.IsDone )
				Kill( thread );
		}
		entity?.SetObject( null );
	}

	/// <summary>
	/// Raise a signal on an entity (idEntity::Signal, base gamex86.dll 0x1001ef40). Each thread that asked for it with
	/// <c>sys.onSignal</c> and still exists stops what it was doing, waits included, and runs the function it named, with the
	/// entity as <c>self</c>, at once (idThread::CallFunction 0x10141800 with its stack cleared, then Execute); its name stays
	/// its own. The list is emptied first, so each asking is answered once. A thread that has ended is skipped. Checked with
	/// the spawn probe in dhewm3: the handler printed before the trigger returned, in the waiting thread, and the thread
	/// never woke from its wait.
	/// </summary>
	public void Signal( ScriptEntity entity, int signal )
	{
		if ( entity is null || signal is < 0 or >= ScriptEntity.SignalCount || entity.TakeSignal( signal ) is not { } waiting )
			return;
		foreach ( var (number, function) in waiting )
			if ( FindThread( number ) is { IsDone: false } thread )
				Redirect( thread, function, entity );
	}

	/// <summary>
	/// Have a thread run a function instead of what it's running, now. A thread that's running (it raised the signal itself,
	/// or started the one that did) switches when the event it's in returns: the probe's main, triggering what it had asked
	/// to hear of, ran the handler and never got back to its own code.
	/// </summary>
	void Redirect( ScriptThread thread, ScriptFunction function, ScriptEntity self )
	{
		if ( thread.executing )
		{
			thread.redirectFunction = function;
			thread.redirectSelf = self;
			return;
		}
		Restart( thread, function, self );
		Execute( thread );
	}

	/// <summary>Empty a thread's calls and waits and enter a function with its parameters at their defaults.</summary>
	void Restart( ScriptThread thread, ScriptFunction function, ScriptEntity self )
	{
		thread.restarts++;
		thread.depth = 0;
		thread.sp = 0;
		thread.Wait = ScriptWait.None;
		thread.WaitEntity = null;
		thread.Reserve( function.Locals.Count + 8 );
		for ( int i = 0; i < function.Parameters.Length; i++ )
			thread.stack[i] = ScriptValue.Default( function.Parameters[i] );
		thread.sp = function.Parameters.Length;
		Enter( thread, function, self, 0 );
	}

	/// <summary>
	/// Have the host run an event on an entity later in this frame, after the threads that are already due, as the game's
	/// events posted for now (an entity's <c>remove</c>, idClass::Event_Remove 0x100dd400, posts its deletion for 0 ms).
	/// Outside a frame it's done in the next. The probe's removed entity was still there for the rest of the removing
	/// thread's run and gone once the threads already due had run.
	/// </summary>
	public void RunLater( ScriptEntity entity, string eventName, object owner = null )
	{
		var entry = new ScriptThread { Name = "(posted)", Runtime = this, Owner = owner, posted = eventName, postedFor = entity };
		Schedule( entry, TimeMs );
		threads.Add( entry );
	}

	/// <summary>A script error in a native: the game's idThread::Error (0x10140f50) stops the thread, which the mount kills.</summary>
	public void Fail( ScriptThread thread, string message )
	{
		Warn( thread, message );
		Kill( thread );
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

	/// <summary>
	/// End every thread with a name, those running included: a thread that's in the middle of a <c>thread</c> statement (or
	/// an event that runs a script) isn't in the list yet, nor the current one. dhewm3 (`review2\probes\killparent`): a
	/// child that killed its parent by name, from inside the parent's thread statement, ended it, and the parent's next line
	/// never ran.
	/// </summary>
	public void Kill( string name )
	{
		foreach ( var thread in threads.ToArray() )
			if ( thread is not null && thread.Name == name )
				Kill( thread );
		foreach ( var running in executingThreads.ToArray() )
			if ( running.Name == name )
				Kill( running );
	}

	public void Kill( ScriptThread thread )
	{
		if ( thread is null || thread.IsDone )
			return;
		if ( thread.IsPosted )
		{
			thread.IsDone = true;
			return;
		}
		End( thread, killed: true );
	}

	void End( ScriptThread thread, bool killed )
	{
		thread.IsDone = true;
		thread.depth = 0;
		threadsByNumber.Remove( thread.Number );
		Tracer?.ThreadEnded( thread, killed );
		// Those waiting for it are posted to run now (in the probe they ran in the same frame, after what was already due).
		foreach ( var waiting in threads )
		{
			if ( waiting is { IsDone: false, Wait: ScriptWait.Thread } && waiting.WaitThread == thread.Number )
			{
				waiting.Wait = ScriptWait.None;
				Schedule( waiting, TimeMs );
			}
		}
	}

	/// <summary>
	/// Run one game frame: every thread whose time has come, once, earliest due first and those due together in the order
	/// they were scheduled (see <see cref="Schedule"/>), including those that what runs starts or wakes for now.
	/// </summary>
	/// <remarks>
	/// The threads due are in a queue by (due, order), and only the entity and thread waiters are asked before each pick.
	/// Scanning every thread for each pick (and asking every entity waiter's handler whether it's busy) would make a frame
	/// cost the threads that run times all threads. The waiters are asked in list order, as such a scan would ask them: a
	/// waiter whose wait is over is scheduled when it's asked (<see cref="IsReady"/>), which takes the next order, so they
	/// must be asked at the same picks and in the same order for every thread to run where the scan would run it. Checked
	/// with the 162 probe scripts of the VM harness (the same output with the queue as with the scan).
	/// </remarks>
	public void RunFrame( double time )
	{
		Time = time;
		Frame++;
		int now = TimeMs;
		due.Clear();
		pollers.Clear();
		foreach ( var thread in threads )
		{
			if ( thread is null || thread.IsDone )
				continue;
			if ( thread.Wait is ScriptWait.Entity or ScriptWait.Thread )
				pollers.Add( thread );
			else if ( thread.Wait is ScriptWait.None or ScriptWait.Time or ScriptWait.Frame && thread.dueMs <= now )
				due.Enqueue( thread, (thread.dueMs, thread.order) );
		}
		inFrame = true;
		frameNow = now;
		try
		{
			while ( true )
			{
				if ( pollers.Count > 0 )
				{
					using ( ScopePoll.Start() )
						PollWaiters( now );
				}
				ScriptThread next = null;
				while ( due.TryDequeue( out var candidate, out var key ) )
				{
					if ( candidate.order == key.Order && !candidate.IsDone && !candidate.HostDriven
						&& !(candidate.lastRunFrame == Frame && candidate.posted is null)
						&& candidate.Wait is ScriptWait.None or ScriptWait.Time or ScriptWait.Frame && candidate.dueMs <= now )
					{
						next = candidate;
						break;
					}
				}
				if ( next is null )
					break;
				if ( next.posted is { } posted )
				{
					next.IsDone = true;
					try
					{
						Host.RunPosted( next.postedFor, posted );
					}
					catch ( Exception ex )
					{
						Warn( null, $"a posted event {posted} failed: {ex.Message}" );
					}
					continue;
				}
				using ( ScopeThread.Start() )
					Execute( next );
			}
		}
		finally
		{
			inFrame = false;
			due.Clear();
			pollers.Clear();
		}
		threads.RemoveAll( x => x is null || x.IsDone );
	}

	/// <summary>
	/// Asks each entity or thread waiter whether its wait is over (which schedules it, see <see cref="IsReady"/>); those
	/// that are over, have ended, have run this frame or wait for something else leave the list, which keeps its order.
	/// </summary>
	void PollWaiters( int now )
	{
		int kept = 0;
		for ( int i = 0; i < pollers.Count; i++ )
		{
			var thread = pollers[i];
			if ( thread.IsDone || thread.lastRunFrame == Frame || thread.Wait is not (ScriptWait.Entity or ScriptWait.Thread) || IsReady( thread, now ) )
				continue;
			pollers[kept++] = thread;
		}
		pollers.RemoveRange( kept, pollers.Count - kept );
	}

	/// <summary>
	/// Whether a thread's time has come. One waiting for an entity (a mover) or a thread is scheduled for now once that's
	/// over, as the game posts its execute event then.
	/// </summary>
	bool IsReady( ScriptThread thread, int now )
	{
		switch ( thread.Wait )
		{
			case ScriptWait.None:
			case ScriptWait.Time:
			case ScriptWait.Frame:
				return thread.dueMs <= now;
			case ScriptWait.Entity:
				// A mover that's removed as it's waited for never says that it's done, so the thread waits for good (dhewm3, removed
				// itself or along with its master: `3c4\dh\bound\probe2`).
				if ( thread.WaitEntity is { } entity && (entity.IsRemoved || entity.Handler?.IsBusy == true) )
					return false;
				thread.Wait = ScriptWait.None;
				Schedule( thread, now );
				return true;
			case ScriptWait.Thread:
				if ( threadsByNumber.ContainsKey( thread.WaitThread ) )
					return false;
				thread.Wait = ScriptWait.None;
				Schedule( thread, now );
				return true;
			default:
				return false;
		}
	}

	internal void Warn( ScriptThread thread, string message ) => Host.Warning( thread, message );
}
