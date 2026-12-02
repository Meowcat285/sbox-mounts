using System.Globalization;

namespace IdTech4.Formats;

/// <summary>
/// One of the entities of a map, which is a set of keys and values.
/// </summary>
public sealed class MapEntity( Dictionary<string, string> values )
{
	public IReadOnlyDictionary<string, string> Values => values;

	public string ClassName => Get( "classname" ) ?? "";
	public string Name => Get( "name" );

	public string Get( string key ) => values.GetValueOrDefault( key );

	public bool Has( string key ) => values.ContainsKey( key );

	public float Float( string key, float fallback = 0 ) => Get( key ) is { } text && Lexer.TryParse( text.Trim(), out float value ) ? value : fallback;

	public bool Bool( string key, bool fallback = false ) => Get( key ) is { } text ? Lexer.TryParse( text.Trim(), out float value ) && value != 0 : fallback;

	/// <summary>Numbers that are split by spaces, or null if there aren't as many as that.</summary>
	public float[] Floats( string key, int count )
	{
		if ( Get( key ) is not { } text )
			return null;
		var words = text.Split( ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		if ( words.Length < count )
			return null;
		var values = new float[count];
		for ( int i = 0; i < count; i++ )
			if ( !float.TryParse( words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i] ) || !float.IsFinite( values[i] ) )
				return null;
		return values;
	}

	public Vector3? Vector( string key ) => Floats( key, 3 ) is { } values ? new Vector3( values[0], values[1], values[2] ) : null;

	public Vector3 Origin => Vector( "origin" ) ?? Vector3.Zero;

	/// <summary>
	/// Which way it faces: a matrix whose rows are where its forward, left and up go, or else an angle around the
	/// vertical.
	/// </summary>
	public Rotation Rotation
	{
		get
		{
			if ( Floats( "rotation", 9 ) is { } m )
				return FromAxes( new Vector3( m[0], m[1], m[2] ), new Vector3( m[3], m[4], m[5] ), new Vector3( m[6], m[7], m[8] ) );
			if ( Vector( "angles" ) is { } angles )
				return Rotation.From( angles.x, angles.y, angles.z );
			return Rotation.FromYaw( Float( "angle" ) );
		}
	}

	/// <summary>A rotation that turns forward, left and up into the axes that are given.</summary>
	public static Rotation FromAxes( Vector3 forward, Vector3 left, Vector3 up )
	{
		// Mirrored or squashed matrices don't make a rotation; their forward and up are the closest there is.
		forward = forward.Normal;
		if ( forward.IsNearlyZero() )
			return Rotation.Identity;
		if ( up.IsNearlyZero() )
			up = Vector3.Cross( forward, left );
		return Rotation.LookAt( forward, up.Normal );
	}

	public override string ToString() => Name is null ? ClassName : $"{ClassName} {Name}";
}

/// <summary>
/// What a map is made from, of which only the entities are needed: what's made of its brushes and patches is in the
/// files that it's compiled to.
/// </summary>
public sealed class MapFile
{
	public readonly List<MapEntity> Entities = [];

	public MapEntity World => Entities.FirstOrDefault( x => x.ClassName == "worldspawn" );

	public MapFile( byte[] data )
	{
		var scanner = new Scanner( data );
		// A version, which none of what's read depends on.
		if ( !scanner.AtEnd && scanner.Peek() != '{' )
		{
			scanner.Next();
			scanner.Next();
		}

		while ( !scanner.AtEnd )
		{
			scanner.Expect( '{' );
			var values = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
			while ( !scanner.TryTake( '}' ) )
			{
				if ( scanner.TryTake( '{' ) )
				{
					scanner.SkipBlock();
					continue;
				}
				var key = scanner.Next();
				values.TryAdd( key, scanner.Next() );
			}
			Entities.Add( new MapEntity( values ) );
		}
	}
}
