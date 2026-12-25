using System.Globalization;

namespace IdTech4.Formats;

/// <summary>
/// Where one size of monster can be on a map, and from where to where it can walk: the areas that were compiled with the map
/// (<c>.aas48</c>, <c>.aas96</c> and so on). A place is that of a monster's origin, so there's room for its whole box
/// anywhere in an area.
/// </summary>
/// <remarks>
/// The text says itself what's what: planes, a tree of them that ends in areas (a negative number), and for each area its
/// flags and the ways out of it, with where each starts and ends.
/// </remarks>
sealed class MonsterAreas
{
	/// <summary>An area's flags for a floor to stand on, and for being by a ledge, where a box hangs over it.</summary>
	const int HasFloor = 1, IsByLedge = 4;

	/// <summary>Kinds of ways out: walking, walking off a ledge, and flying. The others swim or jump.</summary>
	const int Walks = 2, WalksOffLedge = 8, Flies = 2048;

	readonly record struct Exit( int To, Vector3 Start, Vector3 End );

	readonly List<(Vector3 Normal, float Distance)> planes = [];
	readonly List<(int Plane, int Front, int Back)> nodes = [];

	/// <summary>Each area's flags and ways out: those that anybody can take, and those that only who flies can.</summary>
	readonly List<(int Flags, List<Exit> Exits, List<Exit> Flights)> areas = [];

	/// <summary>
	/// An area as it's come to. One with a block in it is another for each place it's come in at, as not all of it can be
	/// walked to from there; of the others the shortest way there is enough.
	/// </summary>
	readonly record struct Entry( int Area, Vector3 At );

	/// <summary>How far each area is by the way looked for last, and by which exit of which area it's come to.</summary>
	readonly Dictionary<Entry, (float Length, Entry From, Exit By)> reached = [];
	readonly PriorityQueue<Entry, float> open = new();
	readonly List<(int Area, Vector3 At)> steps = [];

	/// <summary>What there's no way through this time, and the areas that it's in.</summary>
	readonly List<BBox> walls = [];
	readonly HashSet<int> walled = [];
	readonly Stack<int> walk = new();

	public MonsterAreas( string text )
	{
		string section = null;
		Span<Range> words = stackalloc Range[16];
		foreach ( var line in text.AsSpan().EnumerateLines() )
		{
			if ( line.Length == 0 || line[0] != '\t' )
			{
				int space = line.IndexOf( ' ' );
				section = space > 0 && line.EndsWith( "{" ) ? line[..space].ToString() : null;
				continue;
			}
			if ( section is not ("planes" or "nodes" or "areas") || line.IndexOf( '(' ) < 0 )
				continue;
			// An area's exits are one deeper than itself.
			bool isExit = line[1] == '\t';
			int count = line.SplitAny( words, " \t(){}", StringSplitOptions.RemoveEmptyEntries );
			switch ( section )
			{
				case "planes" when count >= 5:
					planes.Add( (new Vector3( Number( line, words, 1 ), Number( line, words, 2 ), Number( line, words, 3 ) ), Number( line, words, 4 )) );
					break;
				case "nodes" when count >= 4:
					nodes.Add( ((int)Number( line, words, 1 ), (int)Number( line, words, 2 ), (int)Number( line, words, 3 )) );
					break;
				case "areas" when isExit && count >= 8 && (int)Number( line, words, 0 ) is Walks or WalksOffLedge or Flies:
					var ways = (int)Number( line, words, 0 ) == Flies ? areas[^1].Flights : areas[^1].Exits;
					ways.Add( new Exit( (int)Number( line, words, 1 ), Point( line, words, 2 ), Point( line, words, 5 ) ) );
					break;
				case "areas" when !isExit && count >= 7:
					areas.Add( ((int)Number( line, words, 1 ), [], []) );
					break;
			}
		}
		if ( nodes.Count < 2 || areas.Count < 2 )
			throw new InvalidDataException( "it has no areas" );

		static float Number( ReadOnlySpan<char> line, Span<Range> words, int word ) => float.Parse( line[words[word]], NumberStyles.Float, CultureInfo.InvariantCulture );
		static Vector3 Point( ReadOnlySpan<char> line, Span<Range> words, int word ) => new( Number( line, words, word ), Number( line, words, word + 1 ), Number( line, words, word + 2 ) );
	}

	/// <summary>The area that a place is in, or 0 for none.</summary>
	int AreaAt( Vector3 place )
	{
		// The first node is none, as the first area is.
		int node = 1;
		while ( node > 0 )
		{
			var (plane, front, back) = nodes[node];
			node = Vector3.Dot( planes[plane].Normal, place ) > planes[plane].Distance ? front : back;
		}
		return -node;
	}

	/// <summary>From how far above a place, or below, an area is looked for: the floors of those that are wide are up to a slope's height off.</summary>
	static readonly float[] heights = [1, 8, 20, -8, -24, -Below];

	public const float Below = 48;

	/// <summary>
	/// An area with a floor (or any, for one that flies) at a place, or beside it up to so far away but not behind a block, or
	/// 0 for none; and where in it.
	/// </summary>
	int AreaNear( Vector3 place, float reach, IReadOnlyList<BBox> blocks, bool flies, out Vector3 at )
	{
		for ( float across = 0; across <= reach; across += MathF.Max( reach / 4, 1 ) )
			for ( int i = 0; i < (across == 0 ? 1 : 8); i++ )
			{
				var side = across == 0 ? Vector3.Zero : new Vector3( i is 0 or 4 or 5 ? 1 : i is 1 or 6 or 7 ? -1 : 0, i is 2 or 4 or 6 ? 1 : i is 3 or 5 or 7 ? -1 : 0, 0 ) * across;
				foreach ( float up in heights )
				{
					at = place + side + Vector3.Up * up;
					int area = AreaAt( at );
					if ( area != 0 && (flies || (areas[area].Flags & HasFloor) != 0) && (across == 0 || !IsBlocked( place, at, blocks )) )
						return area;
				}
			}
		at = place;
		return 0;
	}

	/// <summary>Whether there's an area with a floor at a place, or up to so far beside it.</summary>
	public bool IsNear( Vector3 place, float reach ) => AreaNear( place, reach, [], false, out _ ) != 0;

	/// <summary>
	/// Whether a straight move stays in the areas and off ledges (PredictPath's trace through them, 0x100c7460). It may start
	/// beside them, as next to a wall, but not by a ledge.
	/// </summary>
	public bool Allows( Vector3 from, Vector3 by )
	{
		const float Stride = 8;
		int strides = (int)(by.Length / Stride) + 1;
		bool isIn = false;
		for ( int i = 0; i < strides; i++ )
		{
			var place = from + by * ((float)i / strides);
			int area = 0;
			for ( int j = 0; j < heights.Length && area == 0; j++ )
				area = AreaAt( place + Vector3.Up * heights[j] );
			if ( area == 0 ? isIn : (areas[area].Flags & IsByLedge) != 0 )
				return false;
			isIn |= area != 0;
		}
		return isIn;
	}

	/// <summary>
	/// How much of a straight line, from 0 to 1, there is before it leaves the areas, and which way what ends it faces. One that
	/// starts outside of them has first to come in, as from beside a wall.
	/// </summary>
	public float Trace( Vector3 from, Vector3 to, out Vector3 face )
	{
		bool isIn = false;
		float end = 1;
		var ends = Vector3.Zero;
		Follow( 1, 0, 1, Vector3.Zero );
		face = ends;
		return end;

		// The part of the line between two fractions in what's under a node; gives whether it has ended.
		bool Follow( int node, float start, float stop, Vector3 crossed )
		{
			while ( node > 0 )
			{
				var (plane, front, back) = nodes[node];
				var (normal, distance) = planes[plane];
				float before = Vector3.Dot( normal, from + (to - from) * start ) - distance, after = Vector3.Dot( normal, from + (to - from) * stop ) - distance;
				bool isFront = before > 0;
				if ( isFront == after > 0 )
				{
					node = isFront ? front : back;
					continue;
				}
				float middle = start + (stop - start) * before / (before - after);
				if ( Follow( isFront ? front : back, start, middle, crossed ) )
					return true;
				(node, start, crossed) = (isFront ? back : front, middle, isFront ? normal : -normal);
			}
			if ( node < 0 )
				isIn = true;
			if ( node < 0 || !isIn )
				return false;
			(end, ends) = (start, crossed);
			return true;
		}
	}

	/// <summary>
	/// The corners of the shortest way from one place to another, without where it starts. Gives false for none, and null
	/// where there are no areas at the start. Either place may be so far beside the areas (<paramref name="reach"/>), as next
	/// to a wall nobody that wide can stand. There's no way through the boxes in <paramref name="blocks"/>, which one that's
	/// so wide to either side of its middle keeps clear of. One that <paramref name="flies"/> takes any area and way out.
	/// </summary>
	public bool? Find( Vector3 from, Vector3 to, float reach, IReadOnlyList<BBox> blocks, float halfWidth, List<Vector3> corners, bool flies = false )
	{
		corners.Clear();
		int first = AreaNear( from, reach, blocks, flies, out var start ), last = AreaNear( to, reach, blocks, flies, out var end );
		if ( first == 0 )
			return null;
		if ( last == 0 )
			return false;
		SetWalls( blocks, halfWidth, start, end );
		reached.Clear();
		open.Clear();
		var beginning = EntryOf( first, start );
		reached[beginning] = (0, beginning, new Exit( first, start, start ));
		open.Enqueue( beginning, 0 );
		Entry? found = null;
		while ( open.TryDequeue( out var entry, out _ ) )
		{
			var (length, _, by) = reached[entry];
			bool isWalled = walled.Contains( entry.Area );
			if ( entry.Area == last && !(isWalled && IsBlocked( by.End, end )) )
			{
				found = entry;
				break;
			}
			Leave( areas[entry.Area].Exits );
			if ( flies )
				Leave( areas[entry.Area].Flights );

			void Leave( List<Exit> exits )
			{
				foreach ( var exit in exits )
				{
					float farther = length + by.End.Distance( exit.Start ) + exit.Start.Distance( exit.End );
					var next = EntryOf( exit.To, exit.End );
					if ( reached.TryGetValue( next, out var known ) && known.Length <= farther )
						continue;
					if ( isWalled && IsBlocked( by.End, exit.Start ) || (isWalled || walled.Contains( exit.To )) && IsBlocked( exit.Start, exit.End ) )
						continue;
					reached[next] = (farther, entry, exit);
					open.Enqueue( next, farther + exit.End.Distance( to ) );
				}
			}
		}
		if ( found is not { } at )
			return false;
		steps.Clear();
		steps.Add( (last, end) );
		while ( at != beginning )
		{
			var (_, before, by) = reached[at];
			steps.Add( (at.Area, by.End) );
			steps.Add( (before.Area, by.Start) );
			at = before;
		}
		steps.Add( (first, start) );
		steps.Reverse();
		// Straight on past those that it can go by without leaving the areas that the way is through
		for ( int step = 0; step < steps.Count - 1; )
		{
			int next = step + 1;
			for ( int farther = next + 1, misses = 0; farther < steps.Count && misses < 4; farther++ )
				if ( IsStraight( step, farther ) )
					(next, misses) = (farther, 0);
				else
					misses++;
			corners.Add( steps[next].At );
			step = next;
		}
		corners[^1] = to;
		return true;
	}

	Entry EntryOf( int area, Vector3 at ) => new( area, walled.Contains( area ) ? at : default );

	/// <summary>
	/// Each block is as much wider as whoever goes round it, but as it is when the way begins or ends right beside it, such as
	/// for one that stands at a locked door; it doesn't count for one that stands in it.
	/// </summary>
	void SetWalls( IReadOnlyList<BBox> blocks, float halfWidth, Vector3 start, Vector3 end )
	{
		walls.Clear();
		walled.Clear();
		// Along a wall it stands as far from a door in it as it's wide.
		var aside = new Vector3( MathF.Max( halfWidth - 1, 0 ), MathF.Max( halfWidth - 1, 0 ), 0 );
		foreach ( var block in blocks )
		{
			if ( block.Contains( start ) )
				continue;
			var wide = new BBox( block.Mins - aside, block.Maxs + aside );
			var wall = wide.Contains( start ) || wide.Contains( end ) ? block : wide;
			walls.Add( wall );
			// Which areas it's in, down the tree on both sides of whatever plane goes through it
			walk.Push( 1 );
			while ( walk.TryPop( out int node ) )
			{
				if ( node <= 0 )
				{
					if ( node < 0 )
						walled.Add( -node );
					continue;
				}
				var (plane, front, back) = nodes[node];
				var (normal, distance) = planes[plane];
				float middle = Vector3.Dot( normal, wall.Center ) - distance, half = Vector3.Dot( normal.Abs(), wall.Extents ) + 1;
				if ( middle > -half )
					walk.Push( front );
				if ( middle < half )
					walk.Push( back );
			}
		}
	}

	/// <summary>Whether a straight stretch goes through any of the walls.</summary>
	bool IsBlocked( Vector3 from, Vector3 to ) => IsBlocked( from, to, walls );

	static bool IsBlocked( Vector3 from, Vector3 to, IReadOnlyList<BBox> walls )
	{
		var by = to - from;
		for ( int j = 0; j < walls.Count; j++ )
		{
			var wall = walls[j];
			float enter = 0, leave = 1;
			for ( int i = 0; i < 3 && enter <= leave; i++ )
			{
				float near = wall.Mins[i] - from[i], far = wall.Maxs[i] - from[i];
				if ( MathF.Abs( by[i] ) < 0.001f )
				{
					if ( near > 0 || far < 0 )
						leave = -1;
					continue;
				}
				(near, far) = (near / by[i], far / by[i]);
				enter = MathF.Max( enter, MathF.Min( near, far ) );
				leave = MathF.Min( leave, MathF.Max( near, far ) );
			}
			if ( enter <= leave )
				return true;
		}
		return false;
	}

	bool IsStraight( int first, int last )
	{
		const float Stride = 12;
		var (from, to) = (steps[first].At, steps[last].At);
		if ( IsBlocked( from, to ) )
			return false;
		int strides = (int)(from.Distance( to ) / Stride) + 1;
		for ( int i = 1; i < strides; i++ )
		{
			// The ends of ways out are on the floor, and so in no area or another.
			int area = AreaAt( from + (to - from) * ((float)i / strides) + Vector3.Up );
			bool isOnWay = false;
			for ( int j = first; j <= last && !isOnWay; j++ )
				isOnWay = steps[j].Area == area;
			if ( !isOnWay )
				return false;
		}
		return true;
	}
}
