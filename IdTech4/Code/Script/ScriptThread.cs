namespace IdTech4.Scripting;

public enum ScriptWait : byte
{
	/// <summary>Runs once the game time reaches <see cref="ScriptThread.DueMs"/>.</summary>
	None,
	/// <summary>Until <see cref="ScriptThread.DueMs"/>.</summary>
	Time,
	/// <summary>Until <see cref="ScriptThread.DueMs"/>, 16 ms on.</summary>
	Frame,
	/// <summary>Until <see cref="ScriptThread.WaitEntity"/> isn't busy.</summary>
	Entity,
	/// <summary>Until thread <see cref="ScriptThread.WaitThread"/> has ended.</summary>
	Thread,
	/// <summary>Never again, as with <c>sys.wait( 0 )</c> in the game.</summary>
	Forever,
}

/// <summary>
/// A script thread: a stack of calls that runs until it waits, and carries on from there on a later frame. All of
/// its state is plain values, so that it could be saved.
/// </summary>
public sealed class ScriptThread
{
	internal struct Frame
	{
		public ScriptFunction Function;
		public int Pc;
		/// <summary>Where its parameters and locals start on the stack.</summary>
		public int Base;
		/// <summary>How much below <see cref="Base"/> to take off the stack on return: the entity of a method call.</summary>
		public int Below;
		public ScriptEntity Self;
		/// <summary>
		/// What it returns is dropped, not pushed for its caller: a function an event runs in the calling thread
		/// (<c>callFunction</c>), whose caller expects nothing (the event is void). The game gives returns in a variable of
		/// its own, not on the stack, so 2000 calls of a method that returns a float leave the caller as it was (dhewm3,
		/// `review1\probe1`, "CF after 2000 retval").
		/// </summary>
		public bool DiscardResult;
	}

	public int Number { get; internal set; }
	public string Name { get; set; }

	/// <summary>
	/// What the thread belongs to, for the host to end it with (a map). Threads it starts with <c>thread</c> belong to the
	/// same. Null for one that belongs to nothing.
	/// </summary>
	public object Owner { get; set; }
	public ScriptRuntime Runtime { get; internal set; }

	public ScriptWait Wait { get; internal set; }

	/// <summary>The game time in milliseconds it's due to run at (see <see cref="ScriptRuntime.Schedule"/>).</summary>
	public int DueMs => dueMs;
	internal int dueMs;

	/// <summary>When it was scheduled, which those due at the same time run in.</summary>
	internal long order;

	public ScriptEntity WaitEntity { get; internal set; }
	public int WaitThread { get; internal set; }

	public bool IsDone { get; internal set; }

	/// <summary>Whether the host runs it itself (see <see cref="ScriptRuntime.CreateHostThread"/>) rather than the frame loop.</summary>
	public bool HostDriven { get; internal set; }

	/// <summary>What started it, for traces.</summary>
	public string Cause { get; set; }

	/// <summary>
	/// The keys that <c>sys.setSpawnArg</c> and <c>sys.copySpawnArgs</c> gathered for the next <c>sys.spawn</c> this thread
	/// makes. Each thread has its own (idThread's spawnArgs at +0x1B40 in base gamex86.dll; the spawn probe showed one
	/// thread's keys aren't seen by another's spawn), they ignore case as the game's dictionaries do, and the spawn clears
	/// them (0x101411db).
	/// </summary>
	public Dictionary<string, string> SpawnArgs => spawnArgs ??= new( StringComparer.OrdinalIgnoreCase );
	internal Dictionary<string, string> spawnArgs;

	/// <summary>Whether it's an event that's run later in the frame (<see cref="ScriptRuntime.RunLater"/>) rather than a thread.</summary>
	public bool IsPosted => posted is not null;

	internal ScriptValue[] stack = new ScriptValue[64];
	internal int sp;
	internal Frame[] frames = new Frame[8];
	internal int depth;
	internal long lastRunFrame = -1;

	/// <summary>Whether it's running now, in this call or one that it made (a thread it started, an event).</summary>
	internal bool executing;

	/// <summary>
	/// How many times its calls and waits were emptied for a new function (<see cref="ScriptRuntime.SetFunction"/>, a signal).
	/// A run of the thread that sees it change under an event it called stops there: the thread was given a new function, and
	/// run, by something that event did (see <see cref="ScriptRuntime.SetFunction"/>).
	/// </summary>
	internal int restarts;

	/// <summary>A signal's function that it has to run instead of what it's running, once the event in progress returns.</summary>
	internal ScriptFunction redirectFunction;
	internal ScriptEntity redirectSelf;

	/// <summary>An event's name and the entity it's for, if this is one (see <see cref="IsPosted"/>).</summary>
	internal string posted;
	internal ScriptEntity postedFor;

	/// <summary>The function it's in now.</summary>
	public ScriptFunction Function => depth > 0 ? frames[depth - 1].Function : null;

	/// <summary>The entity that the method it's in now is on.</summary>
	public ScriptEntity Self => depth > 0 ? frames[depth - 1].Self : null;

	/// <summary>The source line it's at, for errors.</summary>
	public int Line
	{
		get
		{
			if ( depth == 0 ) return 0;
			var frame = frames[depth - 1];
			int pc = Math.Clamp( frame.Pc - 1, 0, Math.Max( frame.Function.Lines.Length - 1, 0 ) );
			return frame.Function.Lines.Length > 0 ? frame.Function.Lines[pc] : 0;
		}
	}

	/// <summary>
	/// Wait for some time: until the game time now plus the seconds in whole milliseconds, rounded to the nearest
	/// (idThread::Wait, base gamex86.dll 0x10140fe0, fistp). A time of zero or less never ends, as in the game.
	/// </summary>
	public void WaitFor( double seconds )
	{
		if ( seconds <= 0 )
		{
			Wait = ScriptWait.Forever;
			return;
		}
		Wait = ScriptWait.Time;
		Runtime.Schedule( this, Runtime.TimeMs + (int)Math.Round( (float)seconds * 1000f, MidpointRounding.ToEven ) );
	}

	/// <summary>One frame: a wait of 16 ms (idThread::WaitFrame, 0x10141040, adds 16 to the game time).</summary>
	public void WaitFrame()
	{
		Wait = ScriptWait.Frame;
		Runtime.Schedule( this, Runtime.TimeMs + 16 );
	}

	public void WaitUntilIdle( ScriptEntity entity )
	{
		Wait = ScriptWait.Entity;
		WaitEntity = entity;
	}

	public void WaitForThread( int number )
	{
		Wait = ScriptWait.Thread;
		WaitThread = number;
	}

	internal void Push( in ScriptValue value )
	{
		if ( sp == stack.Length )
			Array.Resize( ref stack, stack.Length * 2 );
		stack[sp++] = value;
	}

	internal void Reserve( int count )
	{
		while ( sp + count > stack.Length )
			Array.Resize( ref stack, stack.Length * 2 );
	}

	public override string ToString() => $"{Number} {Name}";
}
