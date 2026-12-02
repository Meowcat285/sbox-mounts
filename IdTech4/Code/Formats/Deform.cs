namespace IdTech4.Formats;

/// <summary>
/// Prepares the geometry of surfaces that the game moves or changes each frame.
/// </summary>
public static class Deform
{
	/// <summary>
	/// The corners of each of a surface's quads, which are made of two triangles that follow each other.
	/// </summary>
	static IEnumerable<int[]> Quads( Surface3D surface )
	{
		for ( int i = 0; i + 6 <= surface.Indices.Length; i += 6 )
		{
			var corners = surface.Indices[i..(i + 6)].Distinct().ToArray();
			if ( corners.Length == 4 )
				yield return corners;
		}
	}

	/// <summary>
	/// For each vertex, which way the middle of its sprite is.
	/// </summary>
	public static Vector3[] Sprites( Surface3D surface )
	{
		var offsets = new Vector3[surface.Positions.Length];
		foreach ( var quad in Quads( surface ) )
		{
			var middle = quad.Aggregate( Vector3.Zero, ( sum, x ) => sum + surface.Positions[x] ) / quad.Length;
			foreach ( int corner in quad )
				offsets[corner] = middle - surface.Positions[corner];
		}
		return offsets;
	}

	/// <summary>
	/// For each vertex, which way the middle of its end of the tube is, which side of that it's on, and where the tube
	/// goes.
	/// </summary>
	public static (Vector3 Offset, float Side, Vector3 Axis)[] Tubes( Surface3D surface )
	{
		var positions = surface.Positions;
		var ends = new (Vector3, float, Vector3)[positions.Length];
		foreach ( var quad in Quads( surface ) )
		{
			// The ends are the shortest of the edges. They don't share corners.
			var pairs = new[] { (0, 1, 2, 3), (0, 2, 1, 3), (0, 3, 1, 2) };
			var (a, b, c, d) = pairs.MinBy( x => Distance( x.Item1, x.Item2 ) + Distance( x.Item3, x.Item4 ) );
			float Distance( int x, int y ) => (positions[quad[x]] - positions[quad[y]]).Length;

			var (first, second) = (Middle( a, b ), Middle( c, d ));
			Vector3 Middle( int x, int y ) => (positions[quad[x]] + positions[quad[y]]) / 2;
			var axis = (second - first).Normal;
			var across = (positions[quad[b]] - positions[quad[a]]).Normal;
			foreach ( var (corner, middle) in new[] { (a, first), (b, first), (c, second), (d, second) } )
			{
				var offset = middle - positions[quad[corner]];
				ends[quad[corner]] = (offset, Vector3.Dot( offset, across ) > 0 ? -1 : 1, axis);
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
