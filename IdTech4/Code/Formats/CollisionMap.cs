namespace IdTech4.Formats;

/// <summary>
/// A face of what a map collides with.
/// </summary>
/// <param name="Points">Its corners, which go around it counterclockwise from the front.</param>
public sealed record CollisionPolygon( string Material, Vector3[] Points, Vector3 Normal );

/// <summary>
/// What a map collides with once it's compiled. The world is <c>worldMap</c>, and entities made out of brushes have
/// models named after them, which are relative to them.
/// </summary>
public sealed class CollisionMap
{
	public const string World = "worldmap";

	/// <summary>Polygons by the name of their model, which is in lower case.</summary>
	public readonly Dictionary<string, List<CollisionPolygon>> Models = [];

	public CollisionMap( byte[] data )
	{
		var scanner = new Scanner( data );
		scanner.Expect( "CM" );
		scanner.Next();
		// What it was compiled from has this checksum.
		if ( scanner.Peek() != 'c' && scanner.Peek() != 'C' )
			scanner.Next();

		while ( !scanner.AtEnd )
		{
			scanner.Expect( "collisionModel" );
			var name = scanner.Next().ToLowerInvariant();
			scanner.Expect( '{' );
			Models[name] = ReadModel( scanner );
		}
	}

	static List<CollisionPolygon> ReadModel( Scanner scanner )
	{
		var vertices = Array.Empty<Vector3>();
		var edges = Array.Empty<(int From, int To)>();
		var polygons = new List<CollisionPolygon>();

		while ( !scanner.TryTake( '}' ) )
		{
			var block = scanner.Next().ToLowerInvariant();
			// Some blocks say how much memory they take.
			if ( scanner.Peek() != '{' )
				scanner.ReadInt();
			scanner.Expect( '{' );
			switch ( block )
			{
				case "vertices":
					vertices = new Vector3[scanner.ReadInt()];
					for ( int i = 0; i < vertices.Length; i++ )
						vertices[i] = scanner.ReadVector3();
					scanner.Expect( '}' );
					break;
				case "edges":
					edges = new (int, int)[scanner.ReadInt()];
					for ( int i = 0; i < edges.Length; i++ )
					{
						scanner.Expect( '(' );
						edges[i] = (scanner.ReadInt(), scanner.ReadInt());
						scanner.Expect( ')' );
						// Whether it's inside of a face, and how many faces it's part of.
						scanner.ReadInt();
						scanner.ReadInt();
					}
					scanner.Expect( '}' );
					break;
				case "polygons":
					while ( !scanner.TryTake( '}' ) )
						polygons.Add( ReadPolygon( scanner, vertices, edges ) );
					break;
				default:
					// The tree that polygons are sorted into and the brushes, which don't have anything that the
					// polygons don't.
					scanner.SkipBlock();
					break;
			}
		}
		return polygons;
	}

	static CollisionPolygon ReadPolygon( Scanner scanner, Vector3[] vertices, (int From, int To)[] edges )
	{
		int count = scanner.ReadInt();
		var points = new Vector3[count];
		scanner.Expect( '(' );
		for ( int i = 0; i < count; i++ )
		{
			int edge = scanner.ReadInt();
			// Those that are negative go the other way.
			var (from, to) = edges[Math.Abs( edge )];
			points[i] = vertices[edge < 0 ? to : from];
		}
		scanner.Expect( ')' );
		var normal = scanner.ReadVector3();
		// Its distance from the origin, and its bounds.
		scanner.ReadFloat();
		scanner.ReadVector3();
		scanner.ReadVector3();
		var material = DeclName.Normalize( scanner.Next() );
		return new CollisionPolygon( material, points, normal );
	}
}
