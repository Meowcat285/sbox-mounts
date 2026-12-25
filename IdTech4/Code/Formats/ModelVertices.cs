namespace IdTech4.Formats;

/// <summary>
/// Makes a surface's vertices out of its polygons' corners, and their normals, as Doom3.exe does (FinishSurfaces 0x48ec70).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Points within r_slopVertex of each other become one, as do texture coordinates within r_slopTexCoord
/// (<see cref="Weld"/>).</item>
/// <item>A surface's vertices are its corners with the same point, texture coordinates and colour, and, unless its normals
/// are generated, a normal within r_slopNormal of the first such corner's, whose normal they all keep (0x490ea6).</item>
/// <item>Generated normals: each vertex gets the normals of its triangles, each counting the same (DeriveTangents,
/// 0x6c4ad0), then vertices in the same place share them (0x4e2040 with the pairs from 0x4e1550): each adds the first's,
/// and the first takes the last's.</item>
/// </list>
/// </remarks>
static class ModelVertices
{
	/// <summary>Doom3.exe's <c>r_slopVertex</c>, <c>r_slopTexCoord</c> and <c>r_slopNormal</c> defaults.</summary>
	public const float PositionSlop = 0.01f, TexCoordSlop = 0.001f, NormalSlop = 0.02f;

	/// <param name="Point">The number of its point, after welding.</param>
	/// <param name="TexCoord">Its texture coordinates, after welding.</param>
	/// <param name="Color">Its colour, or white.</param>
	/// <param name="Normal">The file's normal; unused where normals are generated.</param>
	public readonly record struct Corner( int Point, Vector2 TexCoord, Color32 Color, Vector3 Normal );

	/// <param name="Corners">Counterclockwise. The game goes through them from the last to the first.</param>
	/// <param name="Normal">For corners that end up without a normal.</param>
	public readonly record struct Polygon( Corner[] Corners, Vector3 Normal );

	/// <summary>Adds the triangles of the polygons that one material has.</summary>
	public static void Add( SurfaceBuilder builder, string material, IReadOnlyList<Vector3> points, IReadOnlyList<Polygon> polygons, bool generates, bool hasColors )
	{
		// The game's vertices, in the order it makes them.
		var vertices = new List<Corner>();
		var byPoint = new Dictionary<int, List<int>>();
		// Triangles, counterclockwise here, by the game's vertices.
		var triangles = new List<(int Polygon, int A, int B, int C)>();
		for ( int i = 0; i < polygons.Count; i++ )
		{
			var corners = polygons[i].Corners;
			var indices = new int[corners.Length];
			for ( int c = corners.Length - 1; c >= 0; c-- )
			{
				var corner = corners[c];
				if ( !byPoint.TryGetValue( corner.Point, out var list ) )
					byPoint[corner.Point] = list = [];
				int index = list.FindIndex( x => vertices[x].TexCoord == corner.TexCoord && vertices[x].Color == corner.Color && (generates || Vector3.Dot( corner.Normal, vertices[x].Normal ) > 1 - NormalSlop) );
				if ( index < 0 )
				{
					list.Add( vertices.Count );
					vertices.Add( corner );
					index = list.Count - 1;
				}
				indices[c] = list[index];
			}
			for ( int c = 2; c < indices.Length; c++ )
			{
				// Those with two corners in one place aren't kept.
				int a = corners[0].Point, b = corners[c - 1].Point, d = corners[c].Point;
				if ( a != b && b != d && a != d )
					triangles.Add( (i, indices[0], indices[c - 1], indices[c]) );
			}
		}

		var normals = vertices.Select( x => x.Normal ).ToList();
		if ( generates )
			GenerateNormals( points, vertices, byPoint, triangles, normals );

		foreach ( var (i, a, b, c) in triangles )
			builder.Add( material, Built( i, a ), Built( i, b ), Built( i, c ), hasColors );

		SurfaceBuilder.Corner Built( int polygon, int index )
		{
			var vertex = vertices[index];
			var normal = normals[index].Normal;
			return new SurfaceBuilder.Corner( points[vertex.Point], normal.IsNearlyZero() ? polygons[polygon].Normal : normal, vertex.TexCoord, vertex.Color );
		}
	}

	static void GenerateNormals( IReadOnlyList<Vector3> points, List<Corner> vertices, Dictionary<int, List<int>> byPoint, List<(int Polygon, int A, int B, int C)> triangles, List<Vector3> normals )
	{
		// A vertex on triangles whose texture is mirrored and on others gets a copy at the end for the mirrored
		// ones (0x4e1880): those whose texture coordinates go clockwise in the file's order.
		var mirrored = triangles.Select( x =>
		{
			Vector2 a = vertices[x.A].TexCoord, b = vertices[x.B].TexCoord, c = vertices[x.C].TexCoord;
			return (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y) > 0;
		} ).ToArray();
		var sides = new int[vertices.Count];
		for ( int t = 0; t < triangles.Count; t++ )
		{
			int side = mirrored[t] ? 2 : 1;
			sides[triangles[t].A] |= side;
			sides[triangles[t].B] |= side;
			sides[triangles[t].C] |= side;
		}
		var copies = new int[vertices.Count];
		for ( int v = 0, count = vertices.Count; v < count; v++ )
		{
			copies[v] = -1;
			if ( sides[v] == 3 )
			{
				copies[v] = vertices.Count;
				vertices.Add( vertices[v] );
				normals.Add( default );
			}
		}
		for ( int t = 0; t < triangles.Count; t++ )
		{
			if ( !mirrored[t] )
				continue;
			var (polygon, a, b, c) = triangles[t];
			triangles[t] = (polygon, copies[a] >= 0 ? copies[a] : a, copies[b] >= 0 ? copies[b] : b, copies[c] >= 0 ? copies[c] : c);
		}

		var sums = new Vector3[vertices.Count];
		foreach ( var (_, a, b, c) in triangles )
		{
			var face = Vector3.Cross( points[vertices[b].Point] - points[vertices[a].Point], points[vertices[c].Point] - points[vertices[a].Point] ).Normal;
			sums[a] += face;
			sums[b] += face;
			sums[c] += face;
		}
		for ( int v = 0; v < sums.Length; v++ )
			normals[v] = sums[v];
		foreach ( var list in byPoint.Values )
		{
			var same = list.Concat( list.Where( x => copies[x] >= 0 ).Select( x => copies[x] ) ).ToList();
			for ( int k = 1; k < same.Count; k++ )
				normals[same[k]] = sums[same[k]] + sums[same[0]];
			if ( same.Count > 1 )
				normals[same[0]] = normals[same[^1]];
		}
	}

	/// <summary>
	/// For each value, one of those before it that's within <paramref name="slop"/> on every axis and isn't itself welded to
	/// another, or itself. The game looks in a grid the same way (0x490575), though which of several near ones it picks can
	/// differ.
	/// </summary>
	public static int[] Weld( int count, Func<int, Vector3> valueOf, float slop )
	{
		var result = new int[count];
		var cells = new Dictionary<(int, int, int), List<int>>();
		for ( int i = 0; i < count; i++ )
		{
			var value = valueOf( i );
			var cell = ((int)MathF.Floor( value.x / slop ), (int)MathF.Floor( value.y / slop ), (int)MathF.Floor( value.z / slop ));
			result[i] = i;
			for ( int n = 0; n < 27 && result[i] == i; n++ )
			{
				if ( !cells.TryGetValue( (cell.Item1 + n % 3 - 1, cell.Item2 + n / 3 % 3 - 1, cell.Item3 + n / 9 - 1), out var near ) )
					continue;
				foreach ( int other in near )
				{
					var d = valueOf( other ) - value;
					if ( MathF.Abs( d.x ) <= slop && MathF.Abs( d.y ) <= slop && MathF.Abs( d.z ) <= slop )
					{
						result[i] = other;
						break;
					}
				}
			}
			if ( result[i] == i )
			{
				if ( !cells.TryGetValue( cell, out var list ) )
					cells[cell] = list = [];
				list.Add( i );
			}
		}
		return result;
	}
}
