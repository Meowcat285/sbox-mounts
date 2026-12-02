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
					AreaCount = scanner.ReadInt();
					scanner.SkipBlock();
					break;
				default:
					// Portals, the tree of areas and shadows cast by lights that don't move.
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
