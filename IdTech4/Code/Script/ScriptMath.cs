namespace IdTech4.Scripting;

/// <summary>
/// What the operators do, shared by the runtime and by the compiler when it folds constants. Checked in the game by
/// experiment: <c>%</c>, <c>&amp;</c>, <c>|</c> and <c>~</c> work on the values truncated to ints (<c>7.5 % 2</c> is
/// 1, <c>-7 % 3</c> is -1, <c>5.7 &amp; 3</c> is 1, <c>~2.5</c> is -3); <c>&amp;&amp;</c> and <c>||</c> give 0 or 1
/// and don't skip their right side; dividing by zero warns and gives 1e30 whatever is divided.
/// </summary>
public static class ScriptMath
{
	public const float DivideByZero = 1e30f;

	public static bool CanFold( ScriptOp op ) => op is ScriptOp.AddF or ScriptOp.AddV or ScriptOp.AddS or ScriptOp.SubF or ScriptOp.SubV
		or ScriptOp.MulF or ScriptOp.MulV or ScriptOp.MulFV or ScriptOp.MulVF or ScriptOp.DivF or ScriptOp.ModF or ScriptOp.BitAnd or ScriptOp.BitOr
		or ScriptOp.EqF or ScriptOp.EqV or ScriptOp.EqS or ScriptOp.NeF or ScriptOp.NeV or ScriptOp.NeS or ScriptOp.Lt or ScriptOp.Le or ScriptOp.Gt
		or ScriptOp.Ge or ScriptOp.And or ScriptOp.Or or ScriptOp.NegF or ScriptOp.NegV or ScriptOp.NotF or ScriptOp.NotV or ScriptOp.NotS
		or ScriptOp.Complement or ScriptOp.Int;

	/// <param name="leftKind">For <see cref="ScriptOp.AddS"/>, the <see cref="ScriptTypeKind"/> of each side.</param>
	public static ScriptValue Binary( ScriptOp op, in ScriptValue a, in ScriptValue b, int leftKind, int rightKind, Action<string> warn = null )
	{
		switch ( op )
		{
			case ScriptOp.AddF: return ScriptValue.FromFloat( a.X + b.X );
			case ScriptOp.SubF: return ScriptValue.FromFloat( a.X - b.X );
			case ScriptOp.MulF: return ScriptValue.FromFloat( a.X * b.X );
			case ScriptOp.DivF:
				if ( b.X == 0 )
				{
					warn?.Invoke( "Divide by zero" );
					return ScriptValue.FromFloat( DivideByZero );
				}
				return ScriptValue.FromFloat( a.X / b.X );
			case ScriptOp.ModF:
			{
				int divisor = ScriptValue.ToInt( b.X );
				if ( divisor == 0 )
				{
					// Assumed to behave as division does; not checked.
					warn?.Invoke( "Divide by zero" );
					return ScriptValue.FromFloat( DivideByZero );
				}
				return ScriptValue.FromFloat( divisor == -1 ? 0 : ScriptValue.ToInt( a.X ) % divisor );
			}
			case ScriptOp.BitAnd: return ScriptValue.FromFloat( ScriptValue.ToInt( a.X ) & ScriptValue.ToInt( b.X ) );
			case ScriptOp.BitOr: return ScriptValue.FromFloat( ScriptValue.ToInt( a.X ) | ScriptValue.ToInt( b.X ) );
			case ScriptOp.AddV: return ScriptValue.FromVector( a.X + b.X, a.Y + b.Y, a.Z + b.Z );
			case ScriptOp.SubV: return ScriptValue.FromVector( a.X - b.X, a.Y - b.Y, a.Z - b.Z );
			case ScriptOp.MulV: return ScriptValue.FromFloat( a.X * b.X + a.Y * b.Y + a.Z * b.Z );
			case ScriptOp.MulFV: return ScriptValue.FromVector( a.X * b.X, a.X * b.Y, a.X * b.Z );
			case ScriptOp.MulVF: return ScriptValue.FromVector( a.X * b.X, a.Y * b.X, a.Z * b.X );
			case ScriptOp.DivVF:
				if ( b.X == 0 )
				{
					warn?.Invoke( "Divide by zero" );
					return ScriptValue.FromVector( DivideByZero, DivideByZero, DivideByZero );
				}
				return ScriptValue.FromVector( a.X / b.X, a.Y / b.X, a.Z / b.X );
			case ScriptOp.AddS:
				return ScriptValue.FromString( a.ToString( Kind( leftKind ) ) + b.ToString( Kind( rightKind ) ) );
			case ScriptOp.EqF: return ScriptValue.FromBool( a.X == b.X );
			case ScriptOp.NeF: return ScriptValue.FromBool( a.X != b.X );
			case ScriptOp.EqV: return ScriptValue.FromBool( a.X == b.X && a.Y == b.Y && a.Z == b.Z );
			case ScriptOp.NeV: return ScriptValue.FromBool( a.X != b.X || a.Y != b.Y || a.Z != b.Z );
			case ScriptOp.EqS: return ScriptValue.FromBool( string.Equals( a.String, b.String, StringComparison.Ordinal ) );
			case ScriptOp.NeS: return ScriptValue.FromBool( !string.Equals( a.String, b.String, StringComparison.Ordinal ) );
			// What the variables hold, removed or not: the game compares the entity numbers it stores, so a removed entity
			// isn't == $null_entity (the first object probe), though ! of it is true (the spawn probe).
			case ScriptOp.EqE: return ScriptValue.FromBool( ReferenceEquals( a.Ref as ScriptEntity, b.Ref as ScriptEntity ) );
			case ScriptOp.NeE: return ScriptValue.FromBool( !ReferenceEquals( a.Ref as ScriptEntity, b.Ref as ScriptEntity ) );
			case ScriptOp.Lt: return ScriptValue.FromBool( a.X < b.X );
			case ScriptOp.Le: return ScriptValue.FromBool( a.X <= b.X );
			case ScriptOp.Gt: return ScriptValue.FromBool( a.X > b.X );
			case ScriptOp.Ge: return ScriptValue.FromBool( a.X >= b.X );
			case ScriptOp.And: return ScriptValue.FromBool( a.X != 0 && b.X != 0 );
			case ScriptOp.Or: return ScriptValue.FromBool( a.X != 0 || b.X != 0 );
		}
		throw new InvalidOperationException( $"{op} isn't a binary operator" );
	}

	public static ScriptValue Unary( ScriptOp op, in ScriptValue a ) => op switch
	{
		ScriptOp.NegF => ScriptValue.FromFloat( -a.X ),
		ScriptOp.NegV => ScriptValue.FromVector( -a.X, -a.Y, -a.Z ),
		ScriptOp.NotF => ScriptValue.FromBool( a.X == 0 ),
		ScriptOp.NotV => ScriptValue.FromBool( a.X == 0 && a.Y == 0 && a.Z == 0 ),
		ScriptOp.NotS => ScriptValue.FromBool( a.String.Length == 0 ),
		ScriptOp.NotE => ScriptValue.FromBool( a.Entity is null ),
		ScriptOp.Complement => ScriptValue.FromFloat( ~ScriptValue.ToInt( a.X ) ),
		ScriptOp.Int => ScriptValue.FromFloat( ScriptValue.ToInt( a.X ) ),
		_ => throw new InvalidOperationException( $"{op} isn't a unary operator" ),
	};

	/// <summary>
	/// Whether a condition of a kind holds: see <see cref="ScriptCompiler"/>'s conditions. An entity variable holds while it
	/// was ever given an entity, one that has been removed since too, where <c>!</c> on it is true (dhewm3 probe 2026-12-20:
	/// <c>if</c>, <c>while</c>, <c>for</c> and <c>do</c>, on globals, locals, fields and returned values).
	/// </summary>
	public static bool IsTrue( in ScriptValue value, int kind ) => (ScriptTypeKind)kind switch
	{
		ScriptTypeKind.String => value.String.Length > 0,
		ScriptTypeKind.Entity or ScriptTypeKind.Object => value.Ref is ScriptEntity,
		_ => value.X != 0,
	};

	static ScriptType Kind( int kind ) => (ScriptTypeKind)kind switch
	{
		ScriptTypeKind.Float => ScriptType.Float,
		ScriptTypeKind.Vector => ScriptType.Vector,
		ScriptTypeKind.String => ScriptType.String,
		ScriptTypeKind.Boolean => ScriptType.Boolean,
		_ => ScriptType.Entity,
	};
}
