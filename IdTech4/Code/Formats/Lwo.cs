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
		public Vector3 Normal;
		/// <summary>The normal, as long as the polygon is large.</summary>
		public Vector3 Weighted;
	}

	public static List<Surface3D> Read( byte[] data )
	{
		if ( data.Length < 12 || Id( data, 0 ) != "FORM" || Id( data, 8 ) != "LWO2" )
			throw new InvalidDataException( "Not a LightWave object" );

		var tags = new List<string>();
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
				case "PTAG" when reader.ReadId() == "SURF":
					while ( !reader.AtEnd )
					{
						var polygon = polygons[firstPolygon + reader.ReadIndex()];
						polygon.Surface = reader.ReadUInt16();
					}
					break;
				case "VMAP" or "VMAD":
					ReadMap( reader, id == "VMAD" );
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

		List<Surface3D> Build()
		{
			foreach ( var polygon in polygons )
			{
				for ( int i = 2; i < polygon.Points.Length; i++ )
				{
					var origin = points[polygon.Points[0]];
					polygon.Weighted += Vector3.Cross( points[polygon.Points[i - 1]] - origin, points[polygon.Points[i]] - origin );
				}
				polygon.Normal = polygon.Weighted.Normal;
			}

			// The game doesn't go by how LightWave smooths them. Corners are smoothed along with all of the others of their
			// surface that are in the same place and have the same texture coordinates, so edges are where those are split.
			// Larger polygons count for more.
			var smoothed = new Dictionary<(int Surface, Vector3 Position, Vector2 TexCoord), Vector3>();
			for ( int i = 0; i < polygons.Count; i++ )
			{
				if ( polygons[i].Points.Length < 3 )
					continue;
				foreach ( int point in polygons[i].Points )
				{
					var key = (polygons[i].Surface, points[point], TexCoordOf( point, i ));
					smoothed[key] = smoothed.GetValueOrDefault( key ) + polygons[i].Weighted;
				}
			}

			var builder = new SurfaceBuilder();
			for ( int i = 0; i < polygons.Count; i++ )
			{
				var polygon = polygons[i];
				if ( polygon.Points.Length < 3 || (uint)polygon.Surface >= (uint)tags.Count )
					continue;

				var material = DeclName.Normalize( tags[polygon.Surface] );
				var corners = polygon.Points.Select( x => Corner( polygon, i, x ) ).ToArray();
				for ( int corner = 2; corner < corners.Length; corner++ )
					builder.Add( material, corners[0], corners[corner - 1], corners[corner], pointColors.Count + cornerColors.Count > 0 );
			}
			return builder.Build();

			Vector2 TexCoordOf( int point, int polygon ) => cornerTexCoords.TryGetValue( (point, polygon), out var uv ) ? uv : pointTexCoords.GetValueOrDefault( point );

			SurfaceBuilder.Corner Corner( Polygon polygon, int index, int point )
			{
				var uv = TexCoordOf( point, index );
				var normal = smoothed[(polygon.Surface, points[point], uv)].Normal;
				if ( normal.IsNearlyZero() )
					normal = polygon.Normal;
				if ( !cornerColors.TryGetValue( (point, index), out var color ) )
					color = pointColors.TryGetValue( point, out var shared ) ? shared : Color32.White;
				return new SurfaceBuilder.Corner( points[point], normal, uv, color );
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
