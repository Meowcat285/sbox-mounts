namespace IdTech4.Formats;

/// <summary>
/// Which of a map's shadow casters have to cast from the faces turned away from a light as well as those turned toward it.
/// </summary>
/// <remarks>
/// <para>The game's shadows come from both (Mars City 1's lounge: light_4833's point is out past the window wall, where the walls
/// have no faces toward it, and the game has them dark). The engine's shadow maps draw only the faces toward the light unless
/// a renderer casts two-sided, which costs (the engine keeps such casters off its resident path, S2), so only what needs it
/// does: a caster needs it when, for some light, its faces turned away are all there is between the light and a point the
/// light visibly lights. Found with rays from each light to points spread over what it lights, weighted by how bright the
/// light's image and falloff are there, as the mount's shader samples them (clamped).</para>
/// <para>Seen in the game (dhewm3, one light, shadows on and off): such points are dark there, lit without shadows. They
/// aren't only lights out of the map: lights in open areas sit inside models (Mars City 1's snack machine), behind soffits
/// whose one face looks away (tim_light_3791), under platforms.</para>
/// <para>Deterministic: every machine builds the map, and the same samples are drawn for the same map.</para>
/// </remarks>
public sealed class ShadowFaces
{
	/// <summary>
	/// Points per light that it lights. 500 with one hit flagged what 4,000 with four did on Mars City 1 and Admin (31 and 4
	/// parts, give or take two), in 0.3 and 0.75 s.
	/// </summary>
	public int SamplesPerLight { get; init; } = 500;

	/// <summary>Bright points that a caster's away faces alone hide from a light before it has to cast from both faces.</summary>
	public int HitsToFlag { get; init; } = 1;

	/// <summary>How bright (image × falloff × cos × colour) a point has to be to count.</summary>
	public float VisibleBrightness { get; init; } = 0.05f;

	readonly List<Vector3> a = [], b = [], c = [], normal = [];
	readonly List<float> area = [];
	readonly List<int> owner = [];
	readonly List<bool> casts = [];
	int owners;

	/// <summary>A new caster, which triangles are added to and which <see cref="Find"/> says needs both faces or not.</summary>
	public int AddOwner() => owners++;

	/// <summary>
	/// Triangles where they are in the world, front as drawn (counter-clockwise seen from the front, as the mount's meshes
	/// are). All are lit by lights; those that <paramref name="castsShadows"/> hide what's behind them.
	/// </summary>
	public void Add( int caster, bool castsShadows, IReadOnlyList<Vector3> positions, IReadOnlyList<int> indices )
	{
		for ( int i = 0; i + 2 < indices.Count; i += 3 )
		{
			var p0 = positions[indices[i]];
			var p1 = positions[indices[i + 1]];
			var p2 = positions[indices[i + 2]];
			var g = Vector3.Cross( p1 - p0, p2 - p0 );
			float length = g.Length;
			if ( !(length > 1e-6f) )
				continue;
			a.Add( p0 ); b.Add( p1 ); c.Add( p2 );
			normal.Add( g / length );
			area.Add( length * 0.5f );
			owner.Add( caster );
			casts.Add( castsShadows );
		}
	}

	/// <summary>A light that casts shadows: the point its shadows come from, the planes it lights within, its reach.</summary>
	public sealed record Light( Vector3 Point, LightPlanes Planes, float Radius, Image Image, Image Falloff, float Brightness );

	readonly List<Light> lights = [];

	public void AddLight( Light light ) => lights.Add( light );

	public int LightCount => lights.Count;

	/// <summary>Which owners cast from both faces, and for each, a light that needs it (for logs).</summary>
	public Dictionary<int, int> Find()
	{
		var flagged = new Dictionary<int, int>();
		if ( a.Count == 0 || lights.Count == 0 )
			return flagged;
		var bvh = new Tree( this );
		var hits = new Dictionary<int, int>();
		var candidates = new List<int>();
		var cumulative = new List<double>();

		// Triangles by the cells of a grid that their bounds touch, to find those near a light.
		var mins = new Vector3[a.Count];
		var maxs = new Vector3[a.Count];
		var cells = new Dictionary<(int, int, int), List<int>>();
		for ( int t = 0; t < a.Count; t++ )
		{
			mins[t] = Vector3.Min( a[t], Vector3.Min( b[t], c[t] ) );
			maxs[t] = Vector3.Max( a[t], Vector3.Max( b[t], c[t] ) );
			var (x0, y0, z0) = Cell( mins[t] );
			var (x1, y1, z1) = Cell( maxs[t] );
			for ( int x = x0; x <= x1; x++ )
				for ( int y = y0; y <= y1; y++ )
					for ( int z = z0; z <= z1; z++ )
					{
						if ( !cells.TryGetValue( (x, y, z), out var list ) )
							cells[(x, y, z)] = list = [];
						list.Add( t );
					}
		}
		var stamp = new int[a.Count];

		for ( int l = 0; l < lights.Count; l++ )
		{
			var light = lights[l];
			candidates.Clear();
			cumulative.Clear();
			double total = 0;
			float r2 = light.Radius * light.Radius;
			var (cx0, cy0, cz0) = Cell( light.Point - light.Radius );
			var (cx1, cy1, cz1) = Cell( light.Point + light.Radius );
			// Huge lights (a whole map's sky light) look at every cell there is instead.
			long span = (long)(cx1 - cx0 + 1) * (cy1 - cy0 + 1) * (cz1 - cz0 + 1);
			IEnumerable<List<int>> near = span > cells.Count
				? cells.Values
				: CellsIn( cells, cx0, cy0, cz0, cx1, cy1, cz1 );
			foreach ( var list in near )
				foreach ( int t in list )
				{
					if ( stamp[t] == l + 1 )
						continue;
					stamp[t] = l + 1;
					var nearest = Vector3.Max( mins[t], Vector3.Min( light.Point, maxs[t] ) );
					if ( (nearest - light.Point).LengthSquared > r2 )
						continue;
					candidates.Add( t );
				}
			// In the order the triangles were added, whatever order the cells came in.
			candidates.Sort();
			foreach ( int t in candidates )
			{
				total += area[t];
				cumulative.Add( total );
			}
			if ( total <= 0 )
				continue;

			hits.Clear();
			var random = new Random( 0x5EED + l );
			int lit = 0;
			for ( int tries = 0; tries < SamplesPerLight * 12 && lit < SamplesPerLight; tries++ )
			{
				int k = cumulative.BinarySearch( random.NextDouble() * total );
				if ( k < 0 )
					k = ~k;
				int tri = candidates[Math.Min( k, candidates.Count - 1 )];
				float u = (float)random.NextDouble(), v = (float)random.NextDouble();
				if ( u + v > 1 )
				{
					u = 1 - u;
					v = 1 - v;
				}
				var p = a[tri] + (b[tri] - a[tri]) * u + (c[tri] - a[tri]) * v;
				var n = normal[tri];
				var toLight = light.Point - p;
				float distance = toLight.Length;
				if ( Vector3.Dot( n, toLight ) <= 0 || distance > light.Radius || !light.Planes.TryProject( p, out var st, out var falloff ) )
					continue;
				lit++;
				float brightness = Sample( light.Image, st.x, st.y ) * Sample( light.Falloff, falloff, 0.5f ) * Vector3.Dot( n, toLight / distance ) * light.Brightness;
				if ( brightness < VisibleBrightness )
					continue;
				// From just off the surface to 1 unit out of the light: what touches the light (a light on a face's plane) can't
				// hide anything in a shadow map either.
				var to = p + n * 0.25f;
				if ( (to - light.Point).Length <= 1.5f )
					continue;
				var from = light.Point + (to - light.Point).Normal;
				if ( bvh.Cast( from, to ) is { } back )
					hits[owner[back]] = hits.GetValueOrDefault( owner[back] ) + 1;
			}
			foreach ( var (caster, count) in hits )
				if ( count >= HitsToFlag )
					flagged.TryAdd( caster, l );
		}
		return flagged;
	}

	const float CellSize = 256;

	static (int, int, int) Cell( Vector3 p ) => ((int)MathF.Floor( p.x / CellSize ), (int)MathF.Floor( p.y / CellSize ), (int)MathF.Floor( p.z / CellSize ));

	static IEnumerable<List<int>> CellsIn( Dictionary<(int, int, int), List<int>> cells, int x0, int y0, int z0, int x1, int y1, int z1 )
	{
		for ( int x = x0; x <= x1; x++ )
			for ( int y = y0; y <= y1; y++ )
				for ( int z = z0; z <= z1; z++ )
					if ( cells.TryGetValue( (x, y, z), out var list ) )
						yield return list;
	}

	/// <summary>The light at an index given to <see cref="Find"/>'s result.</summary>
	public Light LightAt( int index ) => lights[index];

	/// <summary>Brightness (the largest of red, green and blue, 0 to 1) at a point of an image, clamped at its edges.</summary>
	static float Sample( Image image, float s, float t )
	{
		if ( image is null )
			return 1;
		int x = Math.Clamp( (int)(s * image.Width), 0, image.Width - 1 );
		int y = Math.Clamp( (int)(t * image.Height), 0, image.Height - 1 );
		int i = (y * image.Width + x) * 4;
		return Math.Max( image.Pixels[i], Math.Max( image.Pixels[i + 1], image.Pixels[i + 2] ) ) / 255f;
	}

	/// <summary>A bounding volume tree over the triangles that cast shadows.</summary>
	sealed class Tree
	{
		readonly ShadowFaces faces;
		readonly int[] order;
		// Per node: bounds, then the right child (the left is the next node) or -1 for a leaf, and the leaf's range.
		readonly List<(Vector3 Min, Vector3 Max, int Right, int Start, int Count)> nodes = [];
		readonly int[] stack = new int[128];

		public Tree( ShadowFaces faces )
		{
			this.faces = faces;
			order = Enumerable.Range( 0, faces.a.Count ).Where( x => faces.casts[x] ).ToArray();
			if ( order.Length > 0 )
				Build( 0, order.Length, new float[order.Length] );
		}

		void Build( int start, int count, float[] keys )
		{
			var min = new Vector3( float.MaxValue );
			var max = new Vector3( float.MinValue );
			var centreMin = new Vector3( float.MaxValue );
			var centreMax = new Vector3( float.MinValue );
			for ( int i = start; i < start + count; i++ )
			{
				int t = order[i];
				min = Vector3.Min( min, Vector3.Min( faces.a[t], Vector3.Min( faces.b[t], faces.c[t] ) ) );
				max = Vector3.Max( max, Vector3.Max( faces.a[t], Vector3.Max( faces.b[t], faces.c[t] ) ) );
				var centre = faces.a[t] + faces.b[t] + faces.c[t];
				centreMin = Vector3.Min( centreMin, centre );
				centreMax = Vector3.Max( centreMax, centre );
			}
			int index = nodes.Count;
			nodes.Add( (min, max, -1, start, count) );
			if ( count <= 4 )
				return;
			var extent = centreMax - centreMin;
			int axis = extent.x >= extent.y && extent.x >= extent.z ? 0 : extent.y >= extent.z ? 1 : 2;
			for ( int i = start; i < start + count; i++ )
			{
				int t = order[i];
				var centre = faces.a[t] + faces.b[t] + faces.c[t];
				keys[i] = axis == 0 ? centre.x : axis == 1 ? centre.y : centre.z;
			}
			Array.Sort( keys, order, start, count );
			int half = count / 2;
			Build( start, half, keys );
			int right = nodes.Count;
			Build( start + half, count - half, keys );
			nodes[index] = (min, max, right, start, count);
		}

		/// <summary>
		/// The first triangle found that the segment crosses from its back (turned away from <paramref name="from"/>), if the
		/// segment crosses no triangle from its front; else null.
		/// </summary>
		public int? Cast( Vector3 from, Vector3 to )
		{
			var direction = to - from;
			var inverse = new Vector3( 1 / direction.x, 1 / direction.y, 1 / direction.z );
			int back = -1;
			int top = 0;
			stack[top++] = 0;
			while ( top > 0 )
			{
				int node = stack[--top];
				var (min, max, right, start, count) = nodes[node];
				if ( !Crosses( from, inverse, min, max ) )
					continue;
				if ( right >= 0 )
				{
					// Deeper than any tree of a map's triangles gets; checked so a broken tree can't overrun.
					if ( top + 2 > stack.Length )
						return null;
					stack[top++] = right;
					stack[top++] = node + 1;
					continue;
				}
				for ( int i = start; i < start + count; i++ )
				{
					int t = order[i];
					if ( !Hits( from, direction, faces.a[t], faces.b[t], faces.c[t] ) )
						continue;
					if ( Vector3.Dot( faces.normal[t], direction ) < 0 )
						return null;
					if ( back < 0 )
						back = t;
				}
			}
			return back >= 0 ? back : null;
		}

		static bool Crosses( Vector3 o, Vector3 inverse, Vector3 min, Vector3 max )
		{
			float t1 = (min.x - o.x) * inverse.x, t2 = (max.x - o.x) * inverse.x;
			float near = MathF.Min( t1, t2 ), far = MathF.Max( t1, t2 );
			t1 = (min.y - o.y) * inverse.y; t2 = (max.y - o.y) * inverse.y;
			near = MathF.Max( near, MathF.Min( t1, t2 ) ); far = MathF.Min( far, MathF.Max( t1, t2 ) );
			t1 = (min.z - o.z) * inverse.z; t2 = (max.z - o.z) * inverse.z;
			near = MathF.Max( near, MathF.Min( t1, t2 ) ); far = MathF.Min( far, MathF.Max( t1, t2 ) );
			return far >= MathF.Max( near, 0 ) && near <= 1;
		}

		static bool Hits( Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c )
		{
			var e1 = b - a;
			var e2 = c - a;
			var p = Vector3.Cross( d, e2 );
			float det = Vector3.Dot( e1, p );
			if ( MathF.Abs( det ) < 1e-9f )
				return false;
			float f = 1 / det;
			var s = o - a;
			float u = f * Vector3.Dot( s, p );
			if ( u < 0 || u > 1 )
				return false;
			var q = Vector3.Cross( s, e1 );
			float v = f * Vector3.Dot( d, q );
			if ( v < 0 || u + v > 1 )
				return false;
			float t = f * Vector3.Dot( e2, q );
			return t > 1e-4f && t < 1 - 1e-4f;
		}
	}
}
