namespace IdTech4.Formats;

/// <summary>
/// A face of what a map collides with.
/// </summary>
/// <param name="Points">Its corners, which go around it counterclockwise from the front.</param>
public sealed record CollisionPolygon( string Material, Vector3[] Points, Vector3 Normal );

/// <summary>
/// A convex piece of what a map collides with: its faces, each by its normal and how far along that it is. What's inside is
/// behind all of them.
/// </summary>
public sealed record CollisionBrush( (Vector3 Normal, float Distance)[] Planes, BBox Bounds )
{
	/// <summary>Where three of its faces meet and no other cuts that off.</summary>
	public List<Vector3> Corners()
	{
		var corners = new List<Vector3>();
		for ( int i = 0; i < Planes.Length; i++ )
			for ( int j = i + 1; j < Planes.Length; j++ )
				for ( int k = j + 1; k < Planes.Length; k++ )
				{
					var (a, b, c) = (Planes[i], Planes[j], Planes[k]);
					float volume = a.Normal.Dot( b.Normal.Cross( c.Normal ) );
					if ( MathF.Abs( volume ) < 0.001f )
						continue;
					var corner = (b.Normal.Cross( c.Normal ) * a.Distance + c.Normal.Cross( a.Normal ) * b.Distance + a.Normal.Cross( b.Normal ) * c.Distance) / volume;
					if ( Planes.All( x => x.Normal.Dot( corner ) - x.Distance < 0.1f ) )
						corners.Add( corner );
				}
		return corners;
	}
}

/// <summary>
/// What a map collides with once it's compiled. The world is <c>worldMap</c>, and entities made out of brushes have
/// models named after them, which are relative to them.
/// </summary>
public sealed class CollisionMap
{
	public const string World = "worldmap";

	/// <summary>What entities' models are made of, by their names as in <see cref="Models"/>: a trigger is touched in these.</summary>
	public readonly Dictionary<string, List<CollisionBrush>> Pieces = [];

	/// <summary>Polygons by the name of their model, which is in lower case.</summary>
	public readonly Dictionary<string, List<CollisionPolygon>> Models = [];

	/// <summary>The world's brushes that stop monsters and aren't solid (<c>monsterclip</c>), which only monsters collide with.</summary>
	public readonly List<CollisionBrush> MonsterClips = [];

	/// <summary>
	/// The world's brushes that are only solid to what works out where monsters can go (<c>aas_solid</c>): they keep them out,
	/// or are a floor where what they walk on isn't the world's.
	/// </summary>
	public readonly List<CollisionBrush> WaySolids = [];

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
			Models[name] = ReadModel( scanner, name );
		}
	}

	List<CollisionPolygon> ReadModel( Scanner scanner, string name )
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
				case "brushes":
					while ( !scanner.TryTake( '}' ) )
					{
						var (brush, contents) = ReadBrush( scanner );
						if ( name != World )
						{
							if ( !Pieces.TryGetValue( name, out var pieces ) )
								Pieces[name] = pieces = [];
							pieces.Add( brush );
						}
						else if ( contents.Contains( "monsterclip" ) && !contents.Contains( "solid" ) )
							MonsterClips.Add( brush );
						else if ( contents.Contains( "aas_solid" ) )
							WaySolids.Add( brush );
					}
					break;
				default:
					// The tree that polygons are sorted into.
					scanner.SkipBlock();
					break;
			}
		}
		return polygons;
	}

	static (CollisionBrush Brush, string[] Contents) ReadBrush( Scanner scanner )
	{
		var planes = new (Vector3 Normal, float Distance)[scanner.ReadInt()];
		scanner.Expect( '{' );
		for ( int i = 0; i < planes.Length; i++ )
			planes[i] = (scanner.ReadVector3(), scanner.ReadFloat());
		scanner.Expect( '}' );
		var bounds = new BBox( scanner.ReadVector3(), scanner.ReadVector3() );
		// What it is to what collides with it, separated by commas.
		return (new CollisionBrush( planes, bounds ), scanner.Next().Split( ',' ));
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
