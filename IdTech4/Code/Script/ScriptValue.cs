using System.Globalization;

namespace IdTech4.Scripting;

public enum ScriptTypeKind : byte
{
	Void,
	Float,
	Vector,
	String,
	Entity,
	Boolean,
	Object,
}

/// <summary>
/// The type of a value in a script: one of the built-in types, or an object type that the scripts declare.
/// </summary>
public sealed class ScriptType
{
	public static readonly ScriptType Void = new( ScriptTypeKind.Void );
	public static readonly ScriptType Float = new( ScriptTypeKind.Float );
	public static readonly ScriptType Vector = new( ScriptTypeKind.Vector );
	public static readonly ScriptType String = new( ScriptTypeKind.String );
	public static readonly ScriptType Entity = new( ScriptTypeKind.Entity );
	public static readonly ScriptType Boolean = new( ScriptTypeKind.Boolean );

	public ScriptTypeKind Kind { get; }

	/// <summary>The object type, for <see cref="ScriptTypeKind.Object"/>.</summary>
	public ScriptObjectType Object { get; }

	ScriptType( ScriptTypeKind kind ) => Kind = kind;

	internal ScriptType( ScriptObjectType type )
	{
		Kind = ScriptTypeKind.Object;
		Object = type;
	}

	public bool IsObject => Kind == ScriptTypeKind.Object;

	/// <summary>Entities and objects both hold an entity.</summary>
	public bool HoldsEntity => Kind is ScriptTypeKind.Entity or ScriptTypeKind.Object;

	public static ScriptType Builtin( string name ) => name switch
	{
		"void" => Void,
		"float" => Float,
		"vector" => Vector,
		"string" => String,
		"entity" => Entity,
		"boolean" => Boolean,
		_ => null,
	};

	public override string ToString() => Object?.Name ?? Kind.ToString().ToLowerInvariant();
}

/// <summary>
/// A value in a script. Floats and booleans are in <see cref="X"/>, vectors in <see cref="X"/>, <see cref="Y"/> and
/// <see cref="Z"/>, and strings and entities (which objects are too) in <see cref="Ref"/>.
/// </summary>
public struct ScriptValue
{
	public float X, Y, Z;
	public object Ref;

	public readonly float Float => X;
	public readonly Vector3 Vector => new( X, Y, Z );
	public readonly string String => Ref as string ?? "";
	/// <summary>
	/// The entity it holds, or null once that's been removed: the game's entity variables hold an entity's number and spawn
	/// id, so a removed one reads as null (the spawn probe's <c>!d</c> was 1 the frame after removing it). Comparing two
	/// entities with <c>==</c> compares what they hold instead (see ScriptMath).
	/// </summary>
	public readonly ScriptEntity Entity => Ref is ScriptEntity { IsRemoved: false } entity ? entity : null;
	public readonly bool Bool => X != 0;

	public static ScriptValue FromFloat( float value ) => new() { X = value };
	public static ScriptValue FromBool( bool value ) => new() { X = value ? 1 : 0 };
	public static ScriptValue FromVector( Vector3 value ) => new() { X = value.x, Y = value.y, Z = value.z };
	public static ScriptValue FromVector( float x, float y, float z ) => new() { X = x, Y = y, Z = z };
	public static ScriptValue FromString( string value ) => new() { Ref = value ?? "" };
	public static ScriptValue FromEntity( ScriptEntity value ) => new() { Ref = value };

	/// <summary>What a variable of a type starts out as: zero, an empty string or no entity.</summary>
	public static ScriptValue Default( ScriptType type ) => type.Kind == ScriptTypeKind.String ? FromString( "" ) : default;

	public readonly float this[int component] => component switch { 0 => X, 1 => Y, _ => Z };

	public void Set( int component, float value )
	{
		if ( component == 0 ) X = value;
		else if ( component == 1 ) Y = value;
		else Z = value;
	}

	public readonly string ToString( ScriptType type ) => type.Kind switch
	{
		ScriptTypeKind.Float => FormatFloat( X ),
		ScriptTypeKind.Boolean => FormatFloat( X ),
		ScriptTypeKind.Vector => FormatVector( X, Y, Z ),
		ScriptTypeKind.String => String,
		ScriptTypeKind.Entity or ScriptTypeKind.Object => Entity?.Name ?? "",
		_ => "",
	};

	/// <summary>
	/// A float turned into text when it's added to a string. Whole numbers that fit in an int are written without
	/// decimals and others with six, as the game does (checked by experiment: <c>"" + 2.5</c> is <c>2.500000</c>,
	/// <c>"" + 2147483648</c> is <c>2147483648.000000</c>, <c>"" + -2147483648</c> is <c>-2147483648</c>).
	/// </summary>
	public static string FormatFloat( float value )
	{
		// dhewm3 printed sys.strToFloat( "inf" ) as "inf" (`review2\probes\strtof`); "-inf" is inferred from it.
		if ( float.IsInfinity( value ) )
			return value > 0 ? "inf" : "-inf";
		int whole = ToInt( value );
		return whole == value ? whole.ToString( CultureInfo.InvariantCulture ) : ((double)value).ToString( "F6", CultureInfo.InvariantCulture );
	}

	/// <summary>
	/// A vector turned into text: each component with at most two decimals, trailing zeros left out (by experiment:
	/// <c>'0.123456 0.333333 -0.0001'</c> is <c>0.12 0.33 -0</c>).
	/// </summary>
	public static string FormatVector( float x, float y, float z ) => $"{Component( x )} {Component( y )} {Component( z )}";

	static string Component( float value )
	{
		var text = ((double)value).ToString( "F2", CultureInfo.InvariantCulture );
		return text.TrimEnd( '0' ).TrimEnd( '.' );
	}

	/// <summary>
	/// A float truncated to an int as x87 code does it, which gives int.MinValue for anything out of range (by
	/// experiment, <c>1e30 &amp; 1</c> is 0 and <c>-2.5 &amp; -1</c> is -2).
	/// </summary>
	public static int ToInt( float value ) => float.IsNaN( value ) || value >= 2147483648f || value < -2147483648f ? int.MinValue : (int)value;
}
