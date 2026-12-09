using System.Buffers.Binary;
using System.Text;

namespace IdTech4.Formats;

/// <summary>
/// Reads the geometry of LightWave objects.
/// </summary>
public static class Lwo
{
	sealed class Polygon
	{
		public int[] Points;
		public int Surface = -1;
		/// <summary>From an <c>SMGP</c> tag; 0 without one.</summary>
		public int SmoothingGroup;
		public Vector3 Normal;
	}

	/// <summary>Doom3.exe's <c>r_slopVertex</c>, <c>r_slopTexCoord</c> and <c>r_slopNormal</c> defaults.</summary>
	const float PositionSlop = 0.01f, TexCoordSlop = 0.001f, NormalSlop = 0.02f;

	/// <param name="data">The file.</param>
	/// <param name="generatesNormals">Whether a surface's material, by name, has its normals worked out from its triangles
	/// (a <c>renderbump</c> material) rather than taken from LightWave's smoothing. Null for none.</param>
	public static List<Surface3D> Read( byte[] data, Func<string, bool> generatesNormals = null )
	{
		if ( data.Length < 12 || Id( data, 0 ) != "FORM" || Id( data, 8 ) != "LWO2" )
			throw new InvalidDataException( "Not a LightWave object" );

		var tags = new List<string>();
		// Each surface's smoothing angle (radians), by name.
		var smoothing = new Dictionary<string, float>();
		var points = new List<Vector3>();
		var polygons = new List<Polygon>();
		var pointTexCoords = new Dictionary<int, Vector2>();
		var pointColors = new Dictionary<int, Color32>();
		var cornerTexCoords = new Dictionary<(int Point, int Polygon), Vector2>();
		var cornerColors = new Dictionary<(int Point, int Polygon), Color32>();
		// Each layer's points and polygons are counted from its own first.
		int firstPoint = 0, firstPolygon = 0;

		int end = Math.Min( data.Length, 8 + (int)BinaryPrimitives.ReadUInt32BigEndian( data.AsSpan( 4 ) ) );
		for ( int offset = 12; offset + 8 <= end; )
		{
			var id = Id( data, offset );
			int length = (int)BinaryPrimitives.ReadUInt32BigEndian( data.AsSpan( offset + 4 ) );
			if ( offset + 8 + length > data.Length )
				throw new InvalidDataException( $"Chunk {id} is truncated" );
			var reader = new Reader( data, offset + 8, length );
			offset += 8 + length + (length & 1);

			switch ( id )
			{
				case "TAGS":
					while ( !reader.AtEnd ) tags.Add( reader.ReadString() );
					break;
				case "LAYR":
					(firstPoint, firstPolygon) = (points.Count, polygons.Count);
					break;
				case "PNTS":
					firstPoint = points.Count;
					while ( !reader.AtEnd )
					{
						// Y is up.
						float x = reader.ReadFloat(), y = reader.ReadFloat(), z = reader.ReadFloat();
						points.Add( new Vector3( x, z, y ) );
					}
					break;
				case "POLS" when reader.ReadId() == "FACE":
					firstPolygon = polygons.Count;
					while ( !reader.AtEnd )
					{
						int count = reader.ReadUInt16() & 0x3ff;
						var polygon = new Polygon { Points = new int[count] };
						// They're clockwise.
						for ( int i = count - 1; i >= 0; i-- )
							polygon.Points[i] = firstPoint + reader.ReadIndex();
						polygons.Add( polygon );
					}
					break;
				case "PTAG":
					var kind = reader.ReadId();
					while ( !reader.AtEnd && kind is "SURF" or "SMGP" )
					{
						var polygon = polygons[firstPolygon + reader.ReadIndex()];
						int tag = reader.ReadUInt16();
						if ( kind == "SURF" ) polygon.Surface = tag;
						else polygon.SmoothingGroup = tag;
					}
					break;
				case "VMAP" or "VMAD":
					ReadMap( reader, id == "VMAD" );
					break;
				case "SURF":
					var name = reader.ReadString();
					reader.ReadString();
					while ( !reader.AtEnd )
					{
						var sub = reader.ReadId();
						int size = reader.ReadUInt16();
						var at = reader.Position;
						if ( sub == "SMAN" && size >= 4 )
							smoothing[name] = reader.ReadFloat();
						reader.Position = at + size + (size & 1);
					}
					break;
			}
		}

		return Build();

		void ReadMap( Reader reader, bool isPerPolygon )
		{
			var type = reader.ReadId();
			int dimension = reader.ReadUInt16();
			reader.ReadString();
			bool isTexCoord = type == "TXUV" && dimension == 2, isColor = type is "RGBA" or "RGB " && dimension >= 3;
			if ( !isTexCoord && !isColor )
				return;

			Span<float> values = stackalloc float[4];
			while ( !reader.AtEnd )
			{
				int point = firstPoint + reader.ReadIndex();
				int polygon = isPerPolygon ? firstPolygon + reader.ReadIndex() : -1;
				values[3] = 1;
				for ( int i = 0; i < dimension; i++ )
				{
					float value = reader.ReadFloat();
					if ( i < 4 ) values[i] = value;
				}

				if ( isTexCoord )
				{
					var uv = new Vector2( values[0], 1 - values[1] );
					if ( isPerPolygon ) cornerTexCoords[(point, polygon)] = uv;
					else pointTexCoords[point] = uv;
				}
				else
				{
					var color = new Color( values[0], values[1], values[2], values[3] ).ToColor32();
					if ( isPerPolygon ) cornerColors[(point, polygon)] = color;
					else pointColors[point] = color;
				}
			}
		}

		// Normals as Doom3.exe gives them (ConvertLWOToModelSurfaces 0x490020, then FinishSurfaces 0x48ec70):
		// - LightWave's own: each corner has its polygon's normal (0x49f2e0: from its first, second and last points), plus
		//   those of the other polygons on the same point (by index, not place) and in the same smoothing group (SMGP tags,
		//   0x49bdec; of any surface) that are within the corner's surface's smoothing angle (SMAN), each counting the same
		//   (0x49f400). Flat if the angle is 0.
		// - Points within r_slopVertex of each other become one, as do texture coordinates within r_slopTexCoord.
		// - A surface's vertices are its corners with the same point, texture coordinates and colour, and, unless its
		//   material has a renderbump, a normal within r_slopNormal of the first such corner's, whose normal they all keep
		//   (0x490ea6).
		// - With a renderbump the file's normals aren't used (0x4909e4): each vertex gets the normals of its triangles,
		//   each counting the same (DeriveTangents, 0x6c4ad0), then vertices in the same place share them (0x4e2040 with
		//   the pairs from 0x4e1550): each adds the first's, and the first takes the last's.
		List<Surface3D> Build()
		{
			foreach ( var polygon in polygons )
			{
				// Counterclockwise here, as the first, second and last of the file.
				var p = polygon.Points;
				if ( p.Length >= 3 )
					polygon.Normal = Vector3.Cross( points[p[^2]] - points[p[0]], points[p[^1]] - points[p[0]] ).Normal;
			}

			var pointPolygons = new List<int>[points.Count];
			for ( int i = 0; i < polygons.Count; i++ )
				foreach ( int point in polygons[i].Points )
					(pointPolygons[point] ??= []).Add( i );

			var welded = Weld( points.Count, i => points[i], PositionSlop );
			var texCoordWelds = new Dictionary<Vector2, Vector2>();
			var texCoordList = pointTexCoords.Values.Concat( cornerTexCoords.Values ).Distinct().ToList();
			var texCoordReps = Weld( texCoordList.Count, i => new Vector3( texCoordList[i], 0 ), TexCoordSlop );
			for ( int i = 0; i < texCoordList.Count; i++ )
				texCoordWelds[texCoordList[i]] = texCoordList[texCoordReps[i]];

			bool hasColors = pointColors.Count + cornerColors.Count > 0;
			var builder = new SurfaceBuilder();
			foreach ( var group in Enumerable.Range( 0, polygons.Count ).Where( x => polygons[x].Points.Length >= 3 && (uint)polygons[x].Surface < (uint)tags.Count ).GroupBy( x => polygons[x].Surface ) )
			{
				var material = DeclName.Normalize( tags[group.Key] );
				bool generates = generatesNormals?.Invoke( material ) == true;
				float angle = smoothing.GetValueOrDefault( tags[group.Key] );

				// The game's vertices, in the order it makes them.
				var vertices = new List<(int Point, Vector2 TexCoord, Color32 Color, Vector3 Normal)>();
				var byPoint = new Dictionary<int, List<int>>();
				var cornerVertices = new Dictionary<int, int[]>();
				foreach ( int i in group )
				{
					var polygon = polygons[i];
					var indices = new int[polygon.Points.Length];
					// The file's order.
					for ( int c = polygon.Points.Length - 1; c >= 0; c-- )
					{
						int point = polygon.Points[c];
						var key = (welded[point], TexCoordOf( point, i ), ColorOf( point, i ));
						var normal = generates ? default : FileNormal( i, point, angle );
						if ( !byPoint.TryGetValue( key.Item1, out var list ) )
							byPoint[key.Item1] = list = [];
						int index = list.FindIndex( x => vertices[x].TexCoord == key.Item2 && vertices[x].Color == key.Item3 && (generates || Vector3.Dot( normal, vertices[x].Normal ) > 1 - NormalSlop) );
						if ( index < 0 )
						{
							list.Add( vertices.Count );
							vertices.Add( (key.Item1, key.Item2, key.Item3, normal) );
							index = list.Count - 1;
						}
						indices[c] = list[index];
					}
					cornerVertices[i] = indices;
				}

				// Triangles, counterclockwise here, by the game's vertices.
				var triangles = new List<(int Polygon, int A, int B, int C)>();
				foreach ( int i in group )
				{
					var indices = cornerVertices[i];
					for ( int c = 2; c < indices.Length; c++ )
					{
						// Those with two corners in one place aren't kept.
						int a = vertices[indices[0]].Point, b = vertices[indices[c - 1]].Point, d = vertices[indices[c]].Point;
						if ( a != b && b != d && a != d )
							triangles.Add( (i, indices[0], indices[c - 1], indices[c]) );
					}
				}

				var normals = vertices.Select( x => x.Normal ).ToList();
				if ( generates )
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

				foreach ( var (i, a, b, c) in triangles )
					builder.Add( material, Corner( i, a ), Corner( i, b ), Corner( i, c ), hasColors );

				SurfaceBuilder.Corner Corner( int polygon, int index )
				{
					var vertex = vertices[index];
					var normal = normals[index].Normal;
					return new SurfaceBuilder.Corner( points[vertex.Point], normal.IsNearlyZero() ? polygons[polygon].Normal : normal, vertex.TexCoord, vertex.Color );
				}
			}
			return builder.Build();

			Vector2 TexCoordOf( int point, int polygon )
			{
				var uv = cornerTexCoords.TryGetValue( (point, polygon), out var corner ) ? corner : pointTexCoords.GetValueOrDefault( point );
				return texCoordWelds.GetValueOrDefault( uv, uv );
			}

			Color32 ColorOf( int point, int polygon ) =>
				cornerColors.TryGetValue( (point, polygon), out var color ) ? color : pointColors.TryGetValue( point, out var shared ) ? shared : Color32.White;

			Vector3 FileNormal( int polygon, int point, float angle )
			{
				var own = polygons[polygon];
				var normal = own.Normal;
				if ( angle > 0 )
				{
					foreach ( int other in pointPolygons[point] )
					{
						if ( other == polygon || polygons[other].SmoothingGroup != own.SmoothingGroup )
							continue;
						float dot = Vector3.Dot( own.Normal, polygons[other].Normal );
						float between = dot <= -1 ? MathF.PI : dot >= 1 ? 0 : MathF.Acos( dot );
						if ( between <= angle )
							normal += polygons[other].Normal;
					}
				}
				return normal.Normal;
			}
		}
	}

	static string Id( byte[] data, int offset ) => Encoding.ASCII.GetString( data, offset, 4 );

	/// <summary>
	/// For each value, one of those before it that's within <paramref name="slop"/> on every axis and isn't itself welded to
	/// another, or itself. The game looks in a grid the same way (0x490575), though which of several near ones it picks can
	/// differ.
	/// </summary>
	static int[] Weld( int count, Func<int, Vector3> valueOf, float slop )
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

	sealed class Reader( byte[] data, int offset, int length )
	{
		readonly int start = offset;
		readonly int end = offset + length;
		int position = offset;

		public bool AtEnd => position >= end;

		public int Position
		{
			get => position;
			set => position = Math.Min( value, end );
		}

		ReadOnlySpan<byte> Take( int count )
		{
			if ( position + count > end )
				throw new InvalidDataException( "Chunk is truncated" );
			position += count;
			return data.AsSpan( position - count, count );
		}

		public string ReadId() => Encoding.ASCII.GetString( Take( 4 ) );
		public int ReadUInt16() => BinaryPrimitives.ReadUInt16BigEndian( Take( 2 ) );
		public float ReadFloat() => BinaryPrimitives.ReadSingleBigEndian( Take( 4 ) );

		/// <summary>Large ones take up more space.</summary>
		public int ReadIndex()
		{
			int value = ReadUInt16();
			return value < 0xff00 ? value : (value & 0xff) << 16 | ReadUInt16();
		}

		public string ReadString()
		{
			int from = position;
			while ( position < end && data[position] != 0 ) position++;
			var text = Encoding.Latin1.GetString( data, from, position - from );
			position++;
			if ( (position - start) % 2 != 0 ) position++;
			return text;
		}
	}
}
