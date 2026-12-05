namespace IdTech4.Scripting;

public enum ScriptWait : byte
{
	/// <summary>Runs on the next frame it's reached.</summary>
	None,
	/// <summary>Until <see cref="ScriptThread.WakeTime"/>.</summary>
	Time,
	/// <summary>Until the next frame.</summary>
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
	public double WakeTime { get; internal set; }
	public long WakeFrame { get; internal set; }
	public ScriptEntity WaitEntity { get; internal set; }
	public int WaitThread { get; internal set; }

	public bool IsDone { get; internal set; }

	/// <summary>What started it, for traces.</summary>
	public string Cause { get; set; }

	internal ScriptValue[] stack = new ScriptValue[64];
	internal int sp;
	internal Frame[] frames = new Frame[8];
	internal int depth;
	internal long lastRunFrame = -1;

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

	/// <summary>Wait for some time. A time of zero or less never ends, as in the game.</summary>
	public void WaitFor( double seconds )
	{
		if ( seconds <= 0 )
		{
			Wait = ScriptWait.Forever;
			return;
		}
		Wait = ScriptWait.Time;
		WakeTime = Runtime.Time + seconds;
	}

	public void WaitFrame()
	{
		Wait = ScriptWait.Frame;
		WakeFrame = Runtime.Frame;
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
