using IdTech4.Formats;

namespace IdTech4.Actors;

/// <summary>
/// Moves a box through brushes to find what stops it: a map's monster clip, which stops monsters and nothing else. It isn't
/// among the engine's colliders for that, so that nothing else has to be told to leave it out.
/// </summary>
sealed class BrushSweep
{
	/// <summary>How wide the columns are that brushes are sorted into.</summary>
	const float Cell = 256;

	readonly CollisionBrush[] brushes;
	readonly Dictionary<(int X, int Y), List<int>> columns = [];

	public BrushSweep( IReadOnlyList<CollisionBrush> brushes )
	{
		this.brushes = brushes.ToArray();
		for ( int i = 0; i < this.brushes.Length; i++ )
		{
			var bounds = this.brushes[i].Bounds;
			for ( int x = At( bounds.Mins.x ); x <= At( bounds.Maxs.x ); x++ )
				for ( int y = At( bounds.Mins.y ); y <= At( bounds.Maxs.y ); y++ )
				{
					if ( !columns.TryGetValue( (x, y), out var column ) )
						columns[(x, y)] = column = [];
					column.Add( i );
				}
		}
	}

	static int At( float value ) => (int)MathF.Floor( value / Cell );

	/// <summary>
	/// How far a box around a point that moves gets, as a share of the way, and the face that stops it. A brush that it's in
	/// already doesn't stop it, so that it can leave.
	/// </summary>
	public float Sweep( BBox box, Vector3 from, Vector3 to, out Vector3 normal )
	{
		normal = default;
		float share = 1;
		var swept = new BBox( Vector3.Min( from, to ) + box.Mins, Vector3.Max( from, to ) + box.Maxs );
		for ( int x = At( swept.Mins.x ); x <= At( swept.Maxs.x ); x++ )
			for ( int y = At( swept.Mins.y ); y <= At( swept.Maxs.y ); y++ )
			{
				if ( !columns.TryGetValue( (x, y), out var column ) )
					continue;
				foreach ( int i in column )
					if ( Overlaps( swept, brushes[i].Bounds ) && Against( brushes[i], box, from, to, out float at, out var face ) && at < share )
						(share, normal) = (at, face);
			}
		return share;
	}

	static bool Overlaps( in BBox a, in BBox b ) => a.Mins.x < b.Maxs.x && a.Maxs.x > b.Mins.x && a.Mins.y < b.Maxs.y && a.Maxs.y > b.Mins.y && a.Mins.z < b.Maxs.z && a.Maxs.z > b.Mins.z;

	/// <summary>Where a point comes into a brush whose faces are moved out by the box around the point.</summary>
	static bool Against( CollisionBrush brush, in BBox box, Vector3 from, Vector3 to, out float share, out Vector3 normal )
	{
		float enters = -1, leaves = 1;
		normal = default;
		share = 1;
		foreach ( var (face, distance) in brush.Planes )
			if ( !Cross( face, distance, box, from, to, ref enters, ref leaves, ref normal ) )
				return false;
		// The sides of its bounds too: a box can be out by one of those before it's out by any slanted face.
		for ( int axis = 0; axis < 3; axis++ )
		{
			var side = Vector3.Zero;
			side[axis] = 1;
			if ( !Cross( side, brush.Bounds.Maxs[axis], box, from, to, ref enters, ref leaves, ref normal )
				|| !Cross( -side, -brush.Bounds.Mins[axis], box, from, to, ref enters, ref leaves, ref normal ) )
				return false;
		}
		if ( enters < 0 || enters > leaves )
			return false;
		share = enters;
		return true;
	}

	static bool Cross( Vector3 face, float distance, in BBox box, Vector3 from, Vector3 to, ref float enters, ref float leaves, ref Vector3 normal )
	{
		var nearest = new Vector3( face.x > 0 ? box.Mins.x : box.Maxs.x, face.y > 0 ? box.Mins.y : box.Maxs.y, face.z > 0 ? box.Mins.z : box.Maxs.z );
		float reach = distance - Vector3.Dot( face, nearest );
		float start = Vector3.Dot( face, from ) - reach, end = Vector3.Dot( face, to ) - reach;
		if ( start >= 0 && end >= start || start > 0 && end > 0 )
			return false;
		// One that only touches it and goes on in is stopped where it is.
		if ( start < 0 && end <= 0 )
			return true;
		float at = start / (start - end);
		if ( start > end )
		{
			if ( at > enters )
				(enters, normal) = (at, face);
		}
		else
			leaves = MathF.Min( leaves, at );
		return true;
	}
}
