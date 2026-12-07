namespace IdTech4.Formats;

/// <summary>
/// Prepares the geometry of surfaces that the game moves or changes each frame.
/// </summary>
public static class Deform
{
	/// <summary>
	/// For each vertex, which way the middle of its sprite is, which corner of the sprite it becomes (1 to 4, or 0 for one
	/// that stays as it is), and which way the middle is from the first corner, which tells how big the sprite is.
	/// </summary>
	/// <remarks>
	/// As <c>Doom3.exe</c> does it (0x4C2460): every four vertices in order are a sprite around their middle, half as wide
	/// as the first one is from the middle times 0.707, with the first at the viewer's top left and the rest going around
	/// it, whatever their triangles were. A surface whose vertices or indices don't come in fours isn't changed.
	/// </remarks>
	public static (Vector3 Offset, int Corner, Vector3 First)[] Sprites( Surface3D surface )
	{
		var positions = surface.Positions;
		var sprites = new (Vector3, int, Vector3)[positions.Length];
		if ( positions.Length % 4 != 0 || surface.Indices.Length != positions.Length / 4 * 6 )
			return sprites;

		for ( int i = 0; i < positions.Length; i += 4 )
		{
			var middle = (positions[i] + positions[i + 1] + positions[i + 2] + positions[i + 3]) / 4;
			for ( int corner = 0; corner < 4; corner++ )
				sprites[i + corner] = (middle - positions[i + corner], corner + 1, middle - positions[i]);
		}
		return sprites;
	}

	/// <summary>
	/// The triangles of a sprite surface: the game draws its own, not the model's. Every four vertices are two triangles,
	/// (0, 1, 2) and (0, 2, 3), corners going around from the top left (<c>Doom3.exe</c> 0x4C27B8..0x4C27F1, writing the new
	/// indices after the four corners of each quad). The model's own triangles split a quad along whichever diagonal it was
	/// authored with (the plasma bolt's are (0, 1, 2), (0, 3, 1)), which on the turned corners leaves a quarter of the sprite
	/// out and draws another quarter twice. A surface that <see cref="Sprites"/> doesn't change keeps its own.
	/// </summary>
	public static int[] SpriteIndices( Surface3D surface )
	{
		int count = surface.Positions.Length;
		if ( count % 4 != 0 || surface.Indices.Length != count / 4 * 6 )
			return surface.Indices;
		var indices = new int[count / 4 * 6];
		for ( int quad = 0, i = 0; quad < count; quad += 4 )
		{
			indices[i++] = quad;
			indices[i++] = quad + 1;
			indices[i++] = quad + 2;
			indices[i++] = quad;
			indices[i++] = quad + 2;
			indices[i++] = quad + 3;
		}
		return indices;
	}

	/// <summary>The edges of a quad's two triangles, as places in its six indices (<c>Doom3.exe</c> 0x7DA1CC).</summary>
	static readonly (int A, int B)[] edges = [(0, 1), (1, 2), (2, 0), (3, 4), (4, 5), (5, 3)];

	/// <summary>
	/// For each vertex, which way the middle of its end of the tube is, which side of that it goes to (1 or -1, or 0 for
	/// one that's left at the origin), and the way from the first end to the second.
	/// </summary>
	/// <remarks>
	/// As <c>Doom3.exe</c> does it (0x4C2FB0): the ends are the two shortest of the six edges (each shorter than the
	/// last that was kept), the tube goes from the middle of the shortest to the middle of the other, and each end turns
	/// to face the viewer at its own width. The shortest edge's first vertex goes to the side of the axis crossed with the
	/// way from the viewer, and the other end's first vertex the other way. It steps four indices from one quad to the
	/// next rather than six, and every vertex starts at the origin, so this does the same.
	/// </remarks>
	public static (Vector3 Offset, float Side, Vector3 Axis)[] Tubes( Surface3D surface )
	{
		const float Longest = 999999;
		var positions = surface.Positions;
		var indices = surface.Indices;
		var ends = new (Vector3 Offset, float Side, Vector3 Axis)[positions.Length];
		for ( int i = 0; i < positions.Length; i++ )
			ends[i] = (-positions[i], 0, Vector3.Forward);

		for ( int quad = 0; quad < positions.Length; quad += 4 )
		{
			if ( quad + 5 >= indices.Length )
				break;

			Vector3 At( int edge, bool second ) => positions[indices[quad + (second ? edges[edge].B : edges[edge].A)]];
			int shortest = 0, next = 0;
			float shortestLength = Longest, nextLength = Longest;
			for ( int edge = 0; edge < edges.Length; edge++ )
			{
				float length = (At( edge, false ) - At( edge, true )).Length;
				if ( length < shortestLength )
				{
					(next, nextLength) = (shortest, shortestLength);
					(shortest, shortestLength) = (edge, length);
				}
				else if ( length < nextLength )
				{
					(next, nextLength) = (edge, length);
				}
			}

			var first = (At( shortest, false ) + At( shortest, true )) / 2;
			var axis = (At( next, false ) + At( next, true )) / 2 - first;
			foreach ( var (edge, side) in new[] { (shortest, 1f), (next, -1f) } )
			{
				var middle = (At( edge, false ) + At( edge, true )) / 2;
				int a = indices[quad + edges[edge].A], b = indices[quad + edges[edge].B];
				ends[a] = (middle - positions[a], side, axis);
				ends[b] = (middle - positions[b], -side, axis);
			}
		}
		return ends;
	}

	/// <summary>
	/// Eyes come with a triangle behind them and another in front, which tell where they look. Their texture is put there,
	/// and the triangles are left out.
	/// </summary>
	public static Surface3D Eyes( Surface3D surface )
	{
		var islands = Islands( surface );
		var uvs = surface.TexCoords.ToArray();
		var kept = new List<int>();

		var middles = islands.Select( x => MiddleOf( x ) ).ToArray();
		for ( int i = 0; i < islands.Count; i++ )
		{
			if ( islands[i].Count == 1 )
				continue;

			// The nearest of the others is what's behind it, and the next one is where it looks.
			var others = Enumerable.Range( 0, islands.Count ).Where( x => islands[x].Count == 1 ).OrderBy( x => (middles[x] - middles[i]).Length ).ToArray();
			if ( others.Length < 2 )
				continue;

			var origin = middles[others[0]];
			var direction = (middles[others[1]] - origin).Normal;
			// Triangles were the other way around.
			int first = islands[others[0]][0] * 3;
			var (p1, p2, p3) = (surface.Positions[surface.Indices[first]], surface.Positions[surface.Indices[first + 2]], surface.Positions[surface.Indices[first + 1]]);
			var normal = Vector3.Cross( (p2 - p1).Normal, (p3 - p1).Normal );
			var across = Vector3.Cross( normal, direction );
			var u = (normal - direction * Vector3.Dot( normal, direction )).Normal;
			var v = (across - direction * Vector3.Dot( across, direction )).Normal;

			foreach ( int triangle in islands[i] )
			{
				for ( int corner = 0; corner < 3; corner++ )
				{
					int index = surface.Indices[triangle * 3 + corner];
					var local = surface.Positions[index] - origin;
					uvs[index] = new Vector2( Vector3.Dot( local, u ) + 0.5f, Vector3.Dot( local, v ) + 0.5f );
					kept.Add( index );
				}
			}
		}

		return new Surface3D
		{
			Material = surface.Material,
			Positions = surface.Positions,
			TexCoords = uvs,
			Indices = kept.ToArray(),
			Colors = surface.Colors,
			Normals = surface.Normals,
			Weights = surface.Weights
		};

		Vector3 MiddleOf( List<int> triangles )
		{
			var points = triangles.SelectMany( x => surface.Indices[(x * 3)..(x * 3 + 3)] ).Select( x => surface.Positions[x] );
			return BBox.FromPoints( points ).Center;
		}
	}

	/// <summary>Groups of triangles that share vertices.</summary>
	static List<List<int>> Islands( Surface3D surface )
	{
		var islandOf = new Dictionary<Vector3, int>();
		var parents = new List<int>();
		int Root( int x ) => parents[x] == x ? x : parents[x] = Root( parents[x] );

		int count = surface.Indices.Length / 3;
		var triangleIsland = new int[count];
		for ( int i = 0; i < count; i++ )
		{
			int island = parents.Count;
			parents.Add( island );
			for ( int corner = 0; corner < 3; corner++ )
			{
				var position = surface.Positions[surface.Indices[i * 3 + corner]];
				if ( islandOf.TryGetValue( position, out int other ) ) parents[Root( other )] = Root( island );
				else islandOf[position] = island;
			}
			triangleIsland[i] = island;
		}
		return Enumerable.Range( 0, count ).GroupBy( x => Root( triangleIsland[x] ) ).Select( x => x.ToList() ).ToList();
	}
}
