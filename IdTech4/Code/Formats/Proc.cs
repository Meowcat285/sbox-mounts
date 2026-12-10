namespace IdTech4.Formats;

/// <summary>
/// What a map is drawn with once it's compiled: the surfaces of each of its areas, which are named <c>_areaN</c>, and
/// of each entity made out of brushes, which are named after the entity and are relative to it.
/// </summary>
public sealed class Proc
{
	public const string AreaPrefix = "_area";

	/// <summary>Surfaces by the name of their model, which is in lower case.</summary>
	public readonly Dictionary<string, List<Surface3D>> Models = [];

	/// <summary>
	/// The names of its <c>shadowModel</c>s (lower case), which the map's compiler made for lights that don't move, each
	/// named <c>_prelight_</c> and the light's name. idLight::Spawn looks one up for every named light (gamex86.dll
	/// 0x1004f80b–0x1004f830, renderLight.prelightModel), and the renderer floods only a light that has one through the portals
	/// for the areas it lights (Doom3.exe 0x4cb759; see <see cref="Doom3LightCull"/>).
	/// </summary>
	public readonly HashSet<string> ShadowModels = [];

	/// <summary>How many areas there are, which are what portals join up.</summary>
	public int AreaCount { get; private set; }

	public Proc( byte[] data )
	{
		var scanner = new Scanner( data );
		var header = scanner.Next();
		if ( !header.StartsWith( "mapProcFile", StringComparison.OrdinalIgnoreCase ) )
			throw new InvalidDataException( $"Not a compiled map: {header}" );

		while ( !scanner.AtEnd )
		{
			var block = scanner.Next().ToLowerInvariant();
			scanner.Expect( '{' );
			switch ( block )
			{
				case "model":
					ReadModel( scanner );
					break;
				case "interareaportals":
					ReadPortals( scanner );
					break;
				case "nodes":
					ReadNodes( scanner );
					break;
				case "shadowmodel":
					// Shadows cast by lights that don't move, named _prelight_<light>: only the name is kept (see ShadowModels).
					ShadowModels.Add( scanner.Next().ToLowerInvariant() );
					scanner.SkipBlock();
					break;
				default:
					// Shadows cast by lights that don't move.
					scanner.SkipBlock();
					break;
			}
		}

		if ( AreaCount == 0 )
			AreaCount = Models.Keys.Count( x => x.StartsWith( AreaPrefix ) );
	}

	void ReadModel( Scanner scanner )
	{
		var name = scanner.Next().ToLowerInvariant();
		int count = scanner.ReadInt();
		var surfaces = new List<Surface3D>( count );
		for ( int i = 0; i < count; i++ )
		{
			scanner.Expect( '{' );
			var material = DeclName.Normalize( scanner.Next() );
			int vertexCount = scanner.ReadInt();
			int indexCount = scanner.ReadInt();

			var positions = new Vector3[vertexCount];
			var texCoords = new Vector2[vertexCount];
			var normals = new Vector3[vertexCount];
			for ( int v = 0; v < vertexCount; v++ )
			{
				scanner.Expect( '(' );
				positions[v] = new Vector3( scanner.ReadFloat(), scanner.ReadFloat(), scanner.ReadFloat() );
				texCoords[v] = new Vector2( scanner.ReadFloat(), scanner.ReadFloat() );
				normals[v] = new Vector3( scanner.ReadFloat(), scanner.ReadFloat(), scanner.ReadFloat() );
				scanner.Expect( ')' );
			}

			// They're clockwise from the front.
			var indices = new int[indexCount - indexCount % 3];
			for ( int x = 0; x < indexCount; x++ )
			{
				int index = scanner.ReadInt();
				if ( x < indices.Length )
					indices[x - x % 3 + (3 - x % 3) % 3] = (uint)index < (uint)vertexCount ? index : 0;
			}
			scanner.Expect( '}' );

			if ( indices.Length > 0 )
				surfaces.Add( new Surface3D { Material = material, Positions = positions, TexCoords = texCoords, Normals = normals, Indices = indices } );
		}
		scanner.Expect( '}' );
		Models[name] = surfaces;
	}

	/// <summary>
	/// The tree that splits space into areas and solid. Each node is a plane <c>(a b c d)</c>, then the child on its
	/// positive side and the one on its negative side; 0 is solid, a negative child is area <c>-1 - child</c>. A point is
	/// on the positive side when <c>a x + b y + c z + d &gt; 0</c>: checked on every map, against points just off area
	/// surfaces along their normals (100% of matches one way, 0% the other).
	/// </summary>
	public readonly List<(Vector4 Plane, int Positive, int Negative)> Nodes = [];

	void ReadNodes( Scanner scanner )
	{
		int count = scanner.ReadInt();
		for ( int i = 0; i < count; i++ )
		{
			scanner.Expect( '(' );
			var plane = new Vector4( scanner.ReadFloat(), scanner.ReadFloat(), scanner.ReadFloat(), scanner.ReadFloat() );
			scanner.Expect( ')' );
			Nodes.Add( (plane, scanner.ReadInt(), scanner.ReadInt()) );
		}
		scanner.Expect( '}' );
	}

	/// <summary>
	/// A portal between two areas: <c>numPoints positiveSideArea negativeSideArea ( x y z ) ...</c> in the file. The normal of
	/// its points by the right-hand rule (counter-clockwise seen from where it points) points into <see cref="Negative"/>:
	/// checked on every map of Doom 3 and Resurrection of Evil against the tree (<see cref="AreaAt"/>) just off each portal's
	/// middle, 3,921 portals that way and none the other (the other 207 had a third area or solid on one side). The game
	/// numbers a portal by its place in the file, from 1 (Doom3.exe FindPortal 0x4b8060, SetPortalState 0x4b7750).
	/// </summary>
	public readonly record struct Portal( int Positive, int Negative, Vector3[] Points );

	/// <summary>The portals between areas, in the file's order.</summary>
	public readonly List<Portal> Portals = [];

	void ReadPortals( Scanner scanner )
	{
		AreaCount = scanner.ReadInt();
		int count = scanner.ReadInt();
		for ( int i = 0; i < count; i++ )
		{
			int points = scanner.ReadInt();
			int positive = scanner.ReadInt(), negative = scanner.ReadInt();
			var winding = new Vector3[Math.Max( points, 0 )];
			for ( int p = 0; p < winding.Length; p++ )
			{
				scanner.Expect( '(' );
				winding[p] = new Vector3( scanner.ReadFloat(), scanner.ReadFloat(), scanner.ReadFloat() );
				scanner.Expect( ')' );
			}
			Portals.Add( new Portal( positive, negative, winding ) );
		}
		scanner.Expect( '}' );
	}

	/// <summary>The area a point is in, -1 if it's in something solid, or null if the map has no tree.</summary>
	public int? AreaAt( Vector3 point )
	{
		if ( Nodes.Count == 0 )
			return null;
		int node = 0;
		// A tree with a loop in it would never end.
		for ( int steps = 0; steps <= Nodes.Count; steps++ )
		{
			var (plane, positive, negative) = Nodes[node];
			node = plane.x * point.x + plane.y * point.y + plane.z * point.z + plane.w > 0 ? positive : negative;
			if ( node < 0 )
				return -1 - node;
			if ( node == 0 || node >= Nodes.Count )
				return -1;
		}
		return -1;
	}

	public IEnumerable<(int Area, List<Surface3D> Surfaces)> Areas
	{
		get
		{
			for ( int i = 0; i < AreaCount; i++ )
				if ( Models.TryGetValue( $"{AreaPrefix}{i}", out var surfaces ) )
					yield return (i, surfaces);
		}
	}
}
