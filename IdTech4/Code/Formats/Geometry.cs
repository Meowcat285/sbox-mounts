namespace IdTech4.Formats;

/// <summary>
/// A part of a model with a material of its own. Its triangles are counterclockwise from the front.
/// </summary>
public sealed class Surface3D
{
	public required string Material { get; init; }
	public required Vector3[] Positions { get; init; }
	public required Vector2[] TexCoords { get; init; }
	public required int[] Indices { get; init; }

	/// <summary>Null for those without any.</summary>
	public Color32[] Colors { get; init; }

	/// <summary>Null (or zero at a vertex) for those that are worked out from the triangles: smoothed with every triangle
	/// of the surface in the same place, each counting the same.</summary>
	public Vector3[] Normals { get; init; }

	/// <summary>Up to four joints for each vertex and how much they move it, or null if there's no skeleton.</summary>
	public (int Joint, float Weight)[][] Weights { get; init; }

	/// <summary>
	/// The normals and tangents, with the sign of the bitangent.
	/// </summary>
	/// <param name="isUnsmoothed">Whether each vertex only goes by the largest triangle that it's part of.</param>
	public (Vector3[] Normals, Vector4[] Tangents) BuildFrames( bool isUnsmoothed )
	{
		int count = Positions.Length;
		var normals = new Vector3[count];
		var us = new Vector3[count];
		var vs = new Vector3[count];
		var largest = new float[count];
		// Seams in texture coordinates aren't seen in normals.
		var welded = new Dictionary<Vector3, Vector3>();

		for ( int i = 0; i < Indices.Length; i += 3 )
		{
			int a = Indices[i], b = Indices[i + 1], c = Indices[i + 2];
			var (edge1, edge2) = (Positions[b] - Positions[a], Positions[c] - Positions[a]);
			var (uv1, uv2) = (TexCoords[b] - TexCoords[a], TexCoords[c] - TexCoords[a]);
			var normal = Vector3.Cross( edge1, edge2 );
			float area = normal.Length;
			float sign = uv1.x * uv2.y - uv1.y * uv2.x < 0 ? -1 : 1;
			var u = (edge1 * uv2.y - edge2 * uv1.y) * sign;
			var v = (edge2 * uv1.x - edge1 * uv2.x) * sign;

			for ( int corner = 0; corner < 3; corner++ )
			{
				int index = Indices[i + corner];
				if ( isUnsmoothed )
				{
					if ( area <= largest[index] )
						continue;
					largest[index] = area;
					(normals[index], us[index], vs[index]) = (normal, u, v);
				}
				else
				{
					var position = Positions[index];
					welded[position] = welded.GetValueOrDefault( position ) + normal.Normal;
					us[index] += u.Normal;
					vs[index] += v.Normal;
				}
			}
		}

		var tangents = new Vector4[count];
		for ( int i = 0; i < count; i++ )
		{
			var normal = isUnsmoothed ? normals[i] : Normals is not null && !Normals[i].IsNearlyZero() ? Normals[i] : welded.GetValueOrDefault( Positions[i] );
			normal = normal.Normal;
			if ( normal.IsNearlyZero() )
				normal = Vector3.Up;
			normals[i] = normal;

			var tangent = (us[i] - normal * Vector3.Dot( normal, us[i] )).Normal;
			if ( tangent.IsNearlyZero() )
				tangent = Vector3.Cross( normal, MathF.Abs( normal.z ) < 0.9f ? Vector3.Up : Vector3.Forward ).Normal;
			tangents[i] = new Vector4( tangent, Vector3.Dot( Vector3.Cross( normal, tangent ), vs[i] ) < 0 ? -1 : 1 );
		}
		return (normals, tangents);
	}
}

/// <summary>
/// Puts surfaces together out of the corners of their triangles, sharing those that are the same.
/// </summary>
public sealed class SurfaceBuilder
{
	public readonly record struct Corner( Vector3 Position, Vector3 Normal, Vector2 TexCoord, Color32 Color );

	sealed class Part
	{
		public readonly Dictionary<Corner, int> Indices = [];
		public readonly List<Corner> Corners = [];
		public readonly List<int> Triangles = [];
		public bool HasColors;
	}

	readonly Dictionary<string, Part> parts = [];

	public void Add( string material, Corner a, Corner b, Corner c, bool hasColors )
	{
		// Those without any area aren't seen.
		if ( a.Position == b.Position || b.Position == c.Position || a.Position == c.Position )
			return;

		if ( !parts.TryGetValue( material, out var part ) )
			parts[material] = part = new Part();
		part.HasColors |= hasColors;
		part.Triangles.Add( IndexOf( a ) );
		part.Triangles.Add( IndexOf( b ) );
		part.Triangles.Add( IndexOf( c ) );

		int IndexOf( Corner corner )
		{
			if ( !part.Indices.TryGetValue( corner, out int index ) )
			{
				part.Indices[corner] = index = part.Corners.Count;
				part.Corners.Add( corner );
			}
			return index;
		}
	}

	public List<Surface3D> Build() => parts.Select( x => new Surface3D
	{
		Material = x.Key,
		Positions = x.Value.Corners.Select( y => y.Position ).ToArray(),
		Normals = x.Value.Corners.Select( y => y.Normal ).ToArray(),
		TexCoords = x.Value.Corners.Select( y => y.TexCoord ).ToArray(),
		Colors = x.Value.HasColors ? x.Value.Corners.Select( y => y.Color ).ToArray() : null,
		Indices = x.Value.Triangles.ToArray()
	} ).ToList();
}
