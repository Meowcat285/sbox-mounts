namespace IdTech4.Scripting;

/// <summary>
/// The binary operators and which types each takes, from the compiler's table of opcodes in gamex86.dll
/// (0x101e7c98: operator, name, priority, right-associative, left, right and result type). Priorities are 3 for
/// <c>* / % &amp; |</c>, 4 for <c>+ -</c>, 5 for comparisons, 6 for assignments (right-associative) and 7 for
/// <c>&amp;&amp; ||</c>, so <c>&amp;</c> binds tighter than <c>+</c> and assignment tighter than <c>&amp;&amp;</c>.
/// Unary <c>! - ~</c> take everything up to priority 5 after them (0x10134650), which is why <c>!0 + 1</c> is 0.
/// </summary>
static class ScriptOperators
{
	public const int TopPriority = 7;
	public const int AssignPriority = 6;

	/// <summary>A form of an operator: what it takes on each side and gives, and its instruction.</summary>
	public readonly record struct Form( ScriptTypeKind Left, ScriptTypeKind Right, ScriptTypeKind Result, ScriptOp Op );

	const ScriptTypeKind F = ScriptTypeKind.Float, V = ScriptTypeKind.Vector, S = ScriptTypeKind.String,
		E = ScriptTypeKind.Entity, B = ScriptTypeKind.Boolean, O = ScriptTypeKind.Object;

	static readonly Dictionary<string, (int Priority, Form[] Forms)> binary = new()
	{
		["*"] = (3, [new( F, F, F, ScriptOp.MulF ), new( V, V, F, ScriptOp.MulV ), new( F, V, V, ScriptOp.MulFV ), new( V, F, V, ScriptOp.MulVF )]),
		["/"] = (3, [new( F, F, F, ScriptOp.DivF )]),
		["%"] = (3, [new( F, F, F, ScriptOp.ModF )]),
		["&"] = (3, [new( F, F, F, ScriptOp.BitAnd )]),
		["|"] = (3, [new( F, F, F, ScriptOp.BitOr )]),
		["+"] = (4, [new( F, F, F, ScriptOp.AddF ), new( V, V, V, ScriptOp.AddV ), new( S, S, S, ScriptOp.AddS ), new( F, S, S, ScriptOp.AddS ),
			new( S, F, S, ScriptOp.AddS ), new( V, S, S, ScriptOp.AddS ), new( S, V, S, ScriptOp.AddS )]),
		["-"] = (4, [new( F, F, F, ScriptOp.SubF ), new( V, V, V, ScriptOp.SubV )]),
		["=="] = (5, [new( F, F, F, ScriptOp.EqF ), new( V, V, F, ScriptOp.EqV ), new( S, S, F, ScriptOp.EqS ), new( E, E, F, ScriptOp.EqE ),
			new( E, O, F, ScriptOp.EqE ), new( O, E, F, ScriptOp.EqE ), new( O, O, F, ScriptOp.EqE )]),
		["!="] = (5, [new( F, F, F, ScriptOp.NeF ), new( V, V, F, ScriptOp.NeV ), new( S, S, F, ScriptOp.NeS ), new( E, E, F, ScriptOp.NeE ),
			new( E, O, F, ScriptOp.NeE ), new( O, E, F, ScriptOp.NeE ), new( O, O, F, ScriptOp.NeE )]),
		["<="] = (5, [new( F, F, F, ScriptOp.Le )]),
		[">="] = (5, [new( F, F, F, ScriptOp.Ge )]),
		["<"] = (5, [new( F, F, F, ScriptOp.Lt )]),
		[">"] = (5, [new( F, F, F, ScriptOp.Gt )]),
		["&&"] = (7, [new( F, F, F, ScriptOp.And ), new( B, F, F, ScriptOp.And ), new( F, B, F, ScriptOp.And ), new( B, B, F, ScriptOp.And )]),
		["||"] = (7, [new( F, F, F, ScriptOp.Or ), new( B, F, F, ScriptOp.Or ), new( F, B, F, ScriptOp.Or ), new( B, B, F, ScriptOp.Or )]),
	};

	/// <summary>Compound assignments: what the variable and the value are, and the instruction combining them.</summary>
	static readonly Dictionary<string, Form[]> compound = new()
	{
		["*="] = [new( F, F, F, ScriptOp.MulF ), new( V, F, V, ScriptOp.MulVF )],
		["/="] = [new( F, F, F, ScriptOp.DivF ), new( V, F, V, ScriptOp.DivVF )],
		["%="] = [new( F, F, F, ScriptOp.ModF )],
		["+="] = [new( F, F, F, ScriptOp.AddF ), new( V, V, V, ScriptOp.AddV )],
		["-="] = [new( F, F, F, ScriptOp.SubF ), new( V, V, V, ScriptOp.SubV )],
		["&="] = [new( F, F, F, ScriptOp.BitAnd )],
		["|="] = [new( F, F, F, ScriptOp.BitOr )],
	};

	public static bool IsBinary( string text, int priority ) => binary.TryGetValue( text, out var op ) && op.Priority == priority;

	public static bool IsAssignment( string text ) => text == "=" || compound.ContainsKey( text );

	public static Form? FindBinary( string text, ScriptType left, ScriptType right ) => Find( binary[text].Forms, left, right );

	public static Form? FindCompound( string text, ScriptType left, ScriptType right ) => Find( compound[text], left, right );

	static Form? Find( Form[] forms, ScriptType left, ScriptType right )
	{
		foreach ( var form in forms )
			if ( form.Left == left.Kind && form.Right == right.Kind )
				return form;
		return null;
	}

	/// <summary>
	/// How a value of one type is stored in a variable of another (the STORE_* forms), or null if it can't be. Objects
	/// take entities and objects, checked when it runs; entities take objects.
	/// </summary>
	public static ScriptOp? StoreConversion( ScriptType to, ScriptType from, out bool allowed )
	{
		allowed = true;
		if ( to.Kind == from.Kind && !to.IsObject )
			return null;
		switch ( to.Kind )
		{
			case ScriptTypeKind.Object when from.HoldsEntity:
				return from.IsObject && from.Object.IsA( to.Object ) ? null : ScriptOp.EntityToObject;
			case ScriptTypeKind.Entity when from.IsObject:
				return null;
			case ScriptTypeKind.String when from.Kind == ScriptTypeKind.Float:
				return ScriptOp.FloatToString;
			case ScriptTypeKind.String when from.Kind == ScriptTypeKind.Boolean:
				return ScriptOp.BoolToString;
			case ScriptTypeKind.String when from.Kind == ScriptTypeKind.Vector:
				return ScriptOp.VectorToString;
			case ScriptTypeKind.Boolean when from.Kind == ScriptTypeKind.Float:
				return ScriptOp.FloatToBool;
			case ScriptTypeKind.Float when from.Kind == ScriptTypeKind.Boolean:
				return null;
		}
		allowed = false;
		return null;
	}

	/// <summary>
	/// How an argument is passed for a parameter (the PUSH_* forms). Unlike storing, an entity can't be passed for an
	/// object parameter.
	/// </summary>
	public static ScriptOp? PushConversion( ScriptType parameter, ScriptType argument, out bool allowed )
	{
		allowed = true;
		if ( parameter.Kind == argument.Kind && !parameter.IsObject )
			return null;
		switch ( parameter.Kind )
		{
			case ScriptTypeKind.Object when argument.IsObject:
				return argument.Object.IsA( parameter.Object ) ? null : ScriptOp.EntityToObject;
			case ScriptTypeKind.Entity when argument.IsObject:
				return null;
			case ScriptTypeKind.String when argument.Kind == ScriptTypeKind.Float:
				return ScriptOp.FloatToString;
			case ScriptTypeKind.String when argument.Kind == ScriptTypeKind.Boolean:
				return ScriptOp.BoolToString;
			case ScriptTypeKind.String when argument.Kind == ScriptTypeKind.Vector:
				return ScriptOp.VectorToString;
			case ScriptTypeKind.Boolean when argument.Kind == ScriptTypeKind.Float:
				return ScriptOp.FloatToBool;
			case ScriptTypeKind.Float when argument.Kind == ScriptTypeKind.Boolean:
				return null;
		}
		allowed = false;
		return null;
	}
}
