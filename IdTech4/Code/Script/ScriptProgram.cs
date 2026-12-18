namespace IdTech4.Scripting;

/// <summary>
/// The instructions of the stack machine that runs compiled scripts. Values are pushed and popped on the running
/// thread's stack; a function's parameters and locals sit at the bottom of its part of the stack.
/// </summary>
public enum ScriptOp : byte
{
	/// <summary>Push constant A.</summary>
	Constant,
	/// <summary>Push the entity named by string constant A, looked up when it runs.</summary>
	EntityByName,
	/// <summary>Push the entity that the running method is on.</summary>
	Self,

	/// <summary>Push local A, or its component B when B isn't -1.</summary>
	Local,
	/// <summary>Store the top of the stack in local A (component B when B isn't -1), leaving it there.</summary>
	StoreLocal,
	Global,
	StoreGlobal,
	/// <summary>Pop an entity and push its object's field A (component B when B isn't -1), or nothing's value.</summary>
	Field,
	/// <summary>Pop a value and an entity below it, store the value in field A (component B) and push it back.</summary>
	StoreField,

	Pop,
	/// <summary>Remove what's below the top of the stack.</summary>
	PopBelow,
	Dup,

	FloatToString,
	VectorToString,
	BoolToString,
	FloatToBool,
	/// <summary>Replace an entity with nothing unless its object is of object type A.</summary>
	EntityToObject,

	AddF,
	AddV,
	AddS,
	SubF,
	SubV,
	MulF,
	/// <summary>Dot product.</summary>
	MulV,
	MulFV,
	MulVF,
	DivF,
	DivVF,
	ModF,
	BitAnd,
	BitOr,
	EqF,
	EqV,
	EqS,
	EqE,
	NeF,
	NeV,
	NeS,
	NeE,
	Lt,
	Le,
	Gt,
	Ge,
	And,
	Or,
	NotF,
	NotV,
	NotS,
	NotE,
	NegF,
	NegV,
	Complement,
	Int,

	/// <summary>Go to A.</summary>
	Jump,
	/// <summary>Pop a value of kind B and go to A if it's false.</summary>
	JumpIfFalse,

	/// <summary>Call function A with B arguments.</summary>
	Call,
	/// <summary>Call method A (an index in <see cref="ScriptProgram.MethodNames"/>) of the entity below B arguments.</summary>
	CallMethod,
	/// <summary>Call function A, a method, on the running method's entity without looking it up again.</summary>
	CallSelf,
	/// <summary>Call event A of the entity below B arguments.</summary>
	Event,
	/// <summary>Call event A of the system (<c>sys.</c>) with B arguments.</summary>
	SysEvent,
	/// <summary>Start a thread on function A with B arguments, and push its number.</summary>
	Thread,
	/// <summary>Start a thread on method A of the entity below B arguments, and push its number.</summary>
	ThreadMethod,

	Return,
	/// <summary>Return the top of the stack.</summary>
	ReturnValue,
}

public readonly record struct ScriptInstruction( ScriptOp Op, int A = 0, int B = 0 );

/// <summary>A function or method in a script.</summary>
public sealed class ScriptFunction
{
	/// <summary>The full name, such as <c>map_marscity1::main</c> or <c>monster_base::init</c>.</summary>
	public string Name { get; internal set; }

	/// <summary>The name without its namespaces or object.</summary>
	public string ShortName { get; internal set; }

	public ScriptType ReturnType { get; internal set; }
	public ScriptType[] Parameters { get; internal set; }

	/// <summary>The object it's a method of, if it is one.</summary>
	public ScriptObjectType Object { get; internal set; }

	/// <summary>The types of every local, the parameters first.</summary>
	public List<ScriptType> Locals { get; } = [];

	/// <summary>The names of the locals in <see cref="Locals"/>, for <see cref="ScriptDumper"/>.</summary>
	public List<string> LocalNames { get; } = [];

	public ScriptInstruction[] Code { get; internal set; } = [];

	/// <summary>The source line of each instruction.</summary>
	public int[] Lines { get; internal set; } = [];

	public string File { get; internal set; }
	public bool IsDefined { get; internal set; }
	public int Index { get; internal set; }

	internal string DeclaredFile;
	internal int DeclaredLine;

	public override string ToString() => Name;
}

/// <summary>A native event that scripts call on entities or on the system, declared with <c>scriptEvent</c>.</summary>
public sealed class ScriptEvent
{
	public string Name { get; internal set; }
	public ScriptType ReturnType { get; internal set; }
	public ScriptType[] Parameters { get; internal set; }
	public int Index { get; internal set; }

	public override string ToString() => Name;
}

/// <summary>A field of an object type.</summary>
public sealed class ScriptField
{
	public string Name { get; internal set; }
	public ScriptType Type { get; internal set; }

	/// <summary>Where it is among all of an object's fields, those of the types it's based on first.</summary>
	public int Index { get; internal set; }
}

/// <summary>
/// An <c>object</c> that scripts declare, which entities with a <c>scriptobject</c> key are an instance of. Methods
/// replace those of the type they're based on, wherever they're called from (checked in the game: a base method
/// calling <c>f()</c> runs the derived <c>f</c>).
/// </summary>
public sealed class ScriptObjectType
{
	public string Name { get; internal set; }
	public ScriptObjectType Base { get; internal set; }
	public ScriptType Type { get; }

	/// <summary>Its own fields, without those of its base.</summary>
	public List<ScriptField> Fields { get; } = [];

	/// <summary>Its own methods by name, without those of its base.</summary>
	public Dictionary<string, ScriptFunction> Methods { get; } = new( StringComparer.Ordinal );

	/// <summary>How many fields it has with those of its base.</summary>
	public int FieldCount { get; internal set; }

	/// <summary>The methods it runs, by the index of their name in <see cref="ScriptProgram.MethodNames"/>.</summary>
	internal ScriptFunction[] VirtualTable = [];

	/// <summary>The types of all fields, those of its base first.</summary>
	internal ScriptType[] FieldTypes = [];

	internal ScriptObjectType( string name, ScriptObjectType baseType )
	{
		Name = name;
		Base = baseType;
		Type = new ScriptType( this );
		FieldCount = baseType?.FieldCount ?? 0;
	}

	public bool IsA( ScriptObjectType other )
	{
		for ( var type = this; type is not null; type = type.Base )
			if ( type == other )
				return true;
		return false;
	}

	/// <summary>A method that it or its base has.</summary>
	public ScriptFunction FindMethod( string name )
	{
		for ( var type = this; type is not null; type = type.Base )
			if ( type.Methods.TryGetValue( name, out var method ) )
				return method;
		return null;
	}

	public ScriptField FindField( string name )
	{
		for ( var type = this; type is not null; type = type.Base )
			foreach ( var field in type.Fields )
				if ( field.Name == name )
					return field;
		return null;
	}

	public override string ToString() => Name;
}

/// <summary>A variable outside of any function.</summary>
public sealed class ScriptGlobal
{
	public string Name { get; internal set; }
	public ScriptType Type { get; internal set; }
	public int Index { get; internal set; }
}

/// <summary>
/// Compiled scripts: the functions, objects, events and globals of every script that a game compiles, ready to run.
/// It's shared and isn't changed once it's compiled; each scene runs it with its own <see cref="ScriptRuntime"/>.
/// </summary>
public sealed class ScriptProgram
{
	public List<ScriptFunction> Functions { get; } = [];
	public List<ScriptEvent> Events { get; } = [];
	public List<ScriptGlobal> Globals { get; } = [];
	public List<ScriptValue> Constants { get; } = [];

	/// <summary>The type each of <see cref="Constants"/> was made for, for <see cref="ScriptDumper"/>.</summary>
	public List<ScriptType> ConstantTypes { get; } = [];

	/// <summary>Every method name, which <see cref="ScriptOp.CallMethod"/> looks methods up by.</summary>
	public List<string> MethodNames { get; } = [];

	public Dictionary<string, ScriptObjectType> Objects { get; } = new( StringComparer.Ordinal );

	/// <summary>
	/// The path in the game of each script file, by the name without its folder that <see cref="ScriptFunction.File"/>
	/// gives, for <see cref="ScriptDumper"/> to show source lines. Filled in by whatever compiled it, from
	/// <see cref="ScriptPreprocessor.Paths"/>.
	/// </summary>
	public Dictionary<string, string> SourcePaths { get; } = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>What globals start out as.</summary>
	public List<ScriptValue> InitialGlobals { get; } = [];

	internal readonly Dictionary<string, ScriptFunction> functionsByName = new( StringComparer.Ordinal );
	internal readonly Dictionary<string, ScriptEvent> eventsByName = new( StringComparer.Ordinal );
	internal readonly Dictionary<string, int> methodIds = new( StringComparer.Ordinal );

	/// <summary>A function by its full name, such as <c>map_marscity1::main</c>.</summary>
	public ScriptFunction FindFunction( string name ) => name is not null && functionsByName.TryGetValue( name, out var function ) ? function : null;

	public ScriptEvent FindEvent( string name ) => name is not null && eventsByName.TryGetValue( name, out var e ) ? e : null;

	public ScriptObjectType FindObject( string name ) => name is not null && Objects.TryGetValue( name, out var type ) ? type : null;

	internal int MethodId( string name )
	{
		if ( !methodIds.TryGetValue( name, out int id ) )
		{
			id = MethodNames.Count;
			MethodNames.Add( name );
			methodIds[name] = id;
		}
		return id;
	}

	/// <summary>
	/// What a method's slot in the virtual tables is known by: its name with its parameter and return types. A method of a
	/// derived type overrides its base's only with the same signature; with another it's a method of its own, and calls
	/// compiled against the base's go to the base's. The game's compiler accepts such a script (dhewm3 compile probes
	/// `review2\probes\m6`, `m6ret`, `m6ptype`: ok, no warning), and at run time the base's <c>act( 1 )</c> and
	/// <c>val( 5 )</c> on a derived object ran the base's methods, the caller's locals untouched (`m6run6`). Keyed by name
	/// alone, the derived method would take the slot and run with the base's arguments, which corrupts the stack.
	/// </summary>
	internal static string MethodKey( ScriptFunction method ) =>
		$"{method.ShortName}({string.Join( ",", method.Parameters.Select( x => x.ToString() ) )}){method.ReturnType}";

	/// <summary>Fill in each object type's table of methods, once everything is compiled.</summary>
	internal void Link()
	{
		foreach ( var type in Objects.Values )
		{
			var table = new ScriptFunction[MethodNames.Count];
			var chain = new List<ScriptObjectType>();
			for ( var t = type; t is not null; t = t.Base )
				chain.Insert( 0, t );
			var fields = new ScriptType[type.FieldCount];
			foreach ( var t in chain )
			{
				foreach ( var method in t.Methods.Values )
					table[MethodId( MethodKey( method ) )] = method;
				foreach ( var field in t.Fields )
					fields[field.Index] = field.Type;
			}
			type.VirtualTable = table;
			type.FieldTypes = fields;
		}
	}
}
