namespace IdTech4.Scripting;

/// <summary>
/// What scripts see of an entity: its name, the script object it may be an instance of, with that object's fields,
/// and what handles the events called on it. The host (a component in a scene) makes one for each entity that
/// scripts can reach.
/// </summary>
public class ScriptEntity
{
	public string Name { get; set; }

	/// <summary>The object type it's an instance of, from its <c>scriptobject</c> key, or null.</summary>
	public ScriptObjectType ObjectType { get; private set; }

	/// <summary>The values of its object's fields.</summary>
	public ScriptValue[] Fields { get; private set; } = [];

	/// <summary>What handles the events called on it, before those that every entity has.</summary>
	public IScriptEventHandler Handler { get; set; }

	/// <summary>Set once it's gone, after which scripts find nothing by its name.</summary>
	public bool IsRemoved { get; set; }

	public ScriptEntity( string name, IScriptEventHandler handler = null )
	{
		Name = name;
		Handler = handler;
	}

	/// <summary>Make it an instance of an object type, with every field at nothing.</summary>
	public void SetObject( ScriptObjectType type )
	{
		ObjectType = type;
		Fields = type is null ? [] : new ScriptValue[type.FieldCount];
		if ( type is null )
			return;
		for ( int i = 0; i < Fields.Length; i++ )
			Fields[i] = ScriptValue.Default( type.FieldTypes[i] );
	}

	/// <summary>The game's signals (<c>SIG_TOUCH</c> to <c>SIG_MOVER_2TO1</c> in doom_defs.script).</summary>
	public const int SignalCount = 10;

	/// <summary>How many threads one signal of an entity can have (base gamex86.dll 0x100247c5).</summary>
	public const int MaxSignalHandlers = 16;

	/// <summary>
	/// For each signal, the threads that asked to hear of it with <c>sys.onSignal</c>, by number, and the function each is
	/// to run then (idEntity's signal lists at +0x274, base gamex86.dll).
	/// </summary>
	List<(int Thread, ScriptFunction Function)>[] signals;

	/// <summary>
	/// <c>sys.onSignal</c>: a thread asks to run a function when the signal is raised on this entity (idEntity::SetSignal,
	/// base gamex86.dll 0x10024720). A thread that asked before has its function replaced; false when the signal already
	/// has <see cref="MaxSignalHandlers"/> threads, which is a script error in the game.
	/// </summary>
	public bool SetSignal( int signal, int thread, ScriptFunction function )
	{
		signals ??= new List<(int, ScriptFunction)>[SignalCount];
		var list = signals[signal] ??= [];
		for ( int i = 0; i < list.Count; i++ )
		{
			if ( list[i].Thread != thread )
				continue;
			list[i] = (thread, function);
			return true;
		}
		if ( list.Count >= MaxSignalHandlers )
			return false;
		list.Add( (thread, function) );
		return true;
	}

	/// <summary><c>sys.clearSignalThread</c>: a thread no longer hears of a signal (idEntity::ClearSignalThread, 0x1001eea0).</summary>
	public void ClearSignalThread( int signal, int thread ) => signals?[signal]?.RemoveAll( x => x.Thread == thread );

	/// <summary>Whether a thread is waiting for a signal on this entity.</summary>
	public bool HasSignal( int signal ) => signals?[signal] is { Count: > 0 };

	/// <summary>
	/// Who was waiting for a signal, emptying its list: a signal is heard once (idEntity::Signal, 0x1001ef40, copies the
	/// list and clears it before it runs any of them).
	/// </summary>
	internal (int Thread, ScriptFunction Function)[] TakeSignal( int signal )
	{
		if ( signals?[signal] is not { Count: > 0 } list )
			return null;
		var taken = list.ToArray();
		list.Clear();
		return taken;
	}

	/// <summary>Who waits for each of its signals, for a save (see <see cref="ScriptRuntime.Write"/>).</summary>
	internal IEnumerable<(int Signal, int Thread, ScriptFunction Function)> Signals =>
		(signals ?? []).SelectMany( ( list, signal ) => (list ?? []).Select( x => (signal, x.Thread, x.Function) ) );

	/// <summary>Its object, with its fields' values, and who waits for its signals, from a save.</summary>
	internal void SetState( ScriptObjectType type, ScriptValue[] fields, List<(int Signal, int Thread, ScriptFunction Function)> waiting )
	{
		ObjectType = type;
		Fields = fields;
		signals = null;
		foreach ( var (signal, thread, function) in waiting )
			((signals ??= new List<(int, ScriptFunction)>[SignalCount])[signal] ??= []).Add( (thread, function) );
	}

	public ScriptField FindField( string name ) => ObjectType?.FindField( name );

	public ScriptValue GetField( string name ) => FindField( name ) is { } field ? Fields[field.Index] : default;

	public void SetField( string name, ScriptValue value )
	{
		if ( FindField( name ) is { } field )
			Fields[field.Index] = value;
	}

	public override string ToString() => Name;
}

/// <summary>Handles the events that scripts call on an entity.</summary>
public interface IScriptEventHandler
{
	/// <summary>Handle a call, or return false if this entity doesn't know the event.</summary>
	bool TryCall( ref ScriptCall call );

	/// <summary>Whether a thread that <c>sys.waitFor</c>s this entity has to keep waiting (a mover still moving).</summary>
	bool IsBusy => false;

	/// <summary>
	/// A thread called <c>sys.waitFor</c> on this entity: whether it has to wait (then until <see cref="IsBusy"/> is
	/// false). Movers answer this as the game does, which isn't simply whether they're moving.
	/// </summary>
	bool StartWaiting() => IsBusy;

	/// <summary>What kind of entity it is (the game's spawn class), which coverage counts unanswered events by.</summary>
	string Kind => null;
}

/// <summary>A native event that a script calls, with its arguments, for a handler to answer.</summary>
public ref struct ScriptCall
{
	public ScriptRuntime Runtime { get; init; }
	public ScriptThread Thread { get; init; }
	public ScriptEvent Event { get; init; }

	/// <summary>The entity it's called on, or null for <c>sys.</c> events.</summary>
	public ScriptEntity Target { get; init; }

	public ReadOnlySpan<ScriptValue> Arguments { get; init; }

	internal ScriptValue result;
	internal bool returned;
	internal ScriptFunction pendingFunction;
	internal ScriptEntity pendingSelf;

	/// <summary>Run a function in the calling thread once the event has returned, as <c>callFunction</c> does.</summary>
	public void CallInThread( ScriptFunction function, ScriptEntity self )
	{
		pendingFunction = function;
		pendingSelf = self;
	}

	public readonly string Name => Event.Name;
	public readonly float Float( int i ) => Arguments[i].X;
	public readonly bool Bool( int i ) => Arguments[i].X != 0;
	public readonly Vector3 Vector( int i ) => Arguments[i].Vector;
	public readonly string String( int i ) => Arguments[i].String;
	public readonly ScriptEntity Entity( int i ) => Arguments[i].Entity;

	public void Return( float value ) => Return( ScriptValue.FromFloat( value ) );
	public void Return( bool value ) => Return( ScriptValue.FromBool( value ) );
	public void Return( Vector3 value ) => Return( ScriptValue.FromVector( value ) );
	public void Return( string value ) => Return( ScriptValue.FromString( value ) );
	public void Return( ScriptEntity value ) => Return( ScriptValue.FromEntity( value ) );

	public void Return( ScriptValue value )
	{
		result = value;
		returned = true;
	}

	/// <summary>
	/// What the handler returned, if anything. Read only, changes nothing: for test tools that call events themselves and
	/// compare the result with the game's.
	/// </summary>
	public readonly ScriptValue? Returned => returned ? result : null;
}

/// <summary>A handler made of functions, for entities whose events are filled in piece by piece.</summary>
public delegate void ScriptNative( ref ScriptCall call );
