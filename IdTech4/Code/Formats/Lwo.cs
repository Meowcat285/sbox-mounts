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
		// - With a renderbump the file's normals aren't used (0x4909e4) but generated.
		// What becomes of the corners after that is the same for all kinds of model: see ModelVertices.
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

			var welded = ModelVertices.Weld( points.Count, i => points[i], ModelVertices.PositionSlop );
			var texCoordWelds = new Dictionary<Vector2, Vector2>();
			var texCoordList = pointTexCoords.Values.Concat( cornerTexCoords.Values ).Distinct().ToList();
			var texCoordReps = ModelVertices.Weld( texCoordList.Count, i => new Vector3( texCoordList[i], 0 ), ModelVertices.TexCoordSlop );
			for ( int i = 0; i < texCoordList.Count; i++ )
				texCoordWelds[texCoordList[i]] = texCoordList[texCoordReps[i]];

			bool hasColors = pointColors.Count + cornerColors.Count > 0;
			var builder = new SurfaceBuilder();
			foreach ( var group in Enumerable.Range( 0, polygons.Count ).Where( x => polygons[x].Points.Length >= 3 && (uint)polygons[x].Surface < (uint)tags.Count ).GroupBy( x => polygons[x].Surface ) )
			{
				var material = DeclName.Normalize( tags[group.Key] );
				bool generates = generatesNormals?.Invoke( material ) == true;
				float angle = smoothing.GetValueOrDefault( tags[group.Key] );

				var faces = group.Select( i => new ModelVertices.Polygon( polygons[i].Points.Select( point =>
					new ModelVertices.Corner( welded[point], TexCoordOf( point, i ), ColorOf( point, i ), generates ? default : FileNormal( i, point, angle ) ) ).ToArray(), polygons[i].Normal ) ).ToList();
				ModelVertices.Add( builder, material, points, faces, generates, hasColors );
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
