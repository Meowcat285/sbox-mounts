using System.Globalization;

namespace IdTech4.Physics;

/// <summary>
/// A curve that a mover follows (<c>startSpline</c>): a <c>func_splinemover</c>'s <c>curve_Nurbs</c> key, the only
/// curve type the base and RoE maps use. Taken from base gamex86.dll:
/// <list type="bullet">
/// <item>The key (idEntity::GetSpline, 0x1002f8e0) is a count then that many points in brackets, in the world (the
/// path entity's origin isn't added). Points get times 0, 100, 200, ... and the curve is clamped at its ends.</item>
/// <item>idCurve_NURBS::GetCurrentValue (0x1002c200), order 4: the time is clamped to the knots; i is the index of
/// the first knot at or after it (IndexForTime); the basis comes from the knot times by the recursion below; the value
/// is Σ bⱼ·wₖ·Pₖ / Σ bⱼ·wₖ with k = i - 2 + j. Knots and points before the first or after the last are extended in a
/// straight line from the two nearest. Every point's weight is the same, so they cancel and are left out.</item>
/// <item>startSpline (0x100612c0) spreads the knots evenly over the move time from now.</item>
/// <item>The parametric physics (0x1011a120, 0x1011ca30) moves a distance along the curve with an accelerate,
/// steady, decelerate profile over the whole time (idInterpolateAccelDecelLinear, ramps shrunk in proportion if they
/// don't fit), finds the time on the curve for that distance, and takes the curve's value there; with spline angles
/// on (the default, idMover's constructor 0x10060b19) the angles face along its derivative there.</item>
/// <item>Distances along the curve are Romberg integrals of the derivative's length (order 5) per pair of knots. The
/// time for a distance is found in its pair of knots by Newton steps, at most 32, until within 0.01.</item>
/// </list>
/// The game's derivative isn't taken from the dll: here it's the exact derivative of the value, computed numerically.
/// </summary>
public sealed class SplineMotion
{
	const int Order = 4;
	const int RombergOrder = 5;
	const float LengthEpsilon = 0.01f;
	const int MaxNewtonSteps = 32;

	readonly Vector3[] points;
	readonly double[] times;

	/// <summary>
	/// The curve's length between each pair of knots, as <see cref="Start"/> works it out, so that <see cref="TimeForLength"/>
	/// doesn't take a Romberg integral of every pair each time it's asked (several hundred times a second for a mover).
	/// </summary>
	readonly double[] segmentLengths;

	double startTime, accel, linear, decel, speed, length;

	/// <summary>Where it ends and how it's turned there, worked out once it's asked at or after <see cref="EndTime"/>.</summary>
	Vector3? endPosition, endAngles;

	SplineMotion( Vector3[] points )
	{
		this.points = points;
		times = new double[points.Length];
		for ( int i = 0; i < times.Length; i++ )
			times[i] = i * 100;
		segmentLengths = new double[Math.Max( points.Length - 1, 0 )];
	}

	/// <summary>The curve's points, and what it was last started with (see <see cref="Start"/>), which a save keeps.</summary>
	public IReadOnlyList<Vector3> Points => points;
	public (int Time, int MoveTime, int AccelTime, int DecelTime) Started { get; private set; }

	public static SplineMotion FromPoints( IEnumerable<Vector3> points ) => new( points.ToArray() );

	/// <summary>Whether it has reached its end by a game time (ms): it stays there, as dhewm3 shows (`review1\probe1`, "SP f12" on).</summary>
	public bool IsDoneAt( double time ) => time >= EndTime;

	/// <summary>The curve that an entity's keys describe, or null if it has none the mount knows.</summary>
	public static SplineMotion FromKeys( IReadOnlyDictionary<string, string> keys )
	{
		foreach ( var (key, value) in keys )
		{
			if ( !key.StartsWith( "curve_", StringComparison.OrdinalIgnoreCase ) )
				continue;
			if ( !key[6..].Equals( "Nurbs", StringComparison.OrdinalIgnoreCase ) )
				return null;
			var words = value.Replace( "(", " ( " ).Replace( ")", " ) " ).Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			if ( words.Length < 2 || !int.TryParse( words[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count ) || count < 1 || words[1] != "(" || words.Length < 2 + count * 3 )
				return null;
			var points = new Vector3[count];
			for ( int i = 0; i < count; i++ )
			{
				float Number( int w ) => float.TryParse( words[2 + i * 3 + w], NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0;
				points[i] = new Vector3( Number( 0 ), Number( 1 ), Number( 2 ) );
			}
			return new SplineMotion( points );
		}
		return null;
	}

	public int PointCount => points.Length;

	/// <summary>When it reaches its end (the last knot's time), as the physics' end time (0x1011b8f0, truncated).</summary>
	public float EndTime => (int)times[^1];

	/// <summary>The angles it faces at its first knot (removeInitialSplineAngles).</summary>
	public Vector3 InitialAngles => Scripting.ScriptRuntime.VectorToAngles( Derivative( times[0] ) );

	/// <summary>Spread the knots over the move time from now and set up the distance along it over time.</summary>
	public void Start( int time, int moveTime, int accelTime, int decelTime )
	{
		Started = (time, moveTime, accelTime, decelTime);
		int last = points.Length - 1;
		for ( int i = 0; i <= last; i++ )
			times[i] = last == 0 ? time : (double)i * moveTime / last + time;

		length = 0;
		for ( int i = 0; i < last; i++ )
		{
			segmentLengths[i] = Romberg( times[i], times[i + 1] );
			length += segmentLengths[i];
		}
		endPosition = null;
		endAngles = null;

		// idInterpolateAccelDecelLinear::Init, inlined at 0x10118050.
		startTime = times[0];
		double duration = times[last] - times[0];
		accel = accelTime;
		decel = decelTime;
		if ( duration > 0 && accel + decel > duration )
		{
			accel = duration * accel / (accel + decel);
			decel = duration - accel;
		}
		linear = duration - accel - decel;
		double denominator = linear + (accel + decel) * 0.5;
		speed = denominator > 0 ? length * 1000 / denominator : 0;
	}

	/// <summary>How far along the curve it is at a game time (idInterpolateAccelDecelLinear::GetCurrentValue, inlined at 0x1011cb27).</summary>
	public double DistanceAt( double time )
	{
		double dt = time - startTime;
		if ( dt < accel )
			return Ramp( Extrapolation.AccelLinear, startTime, accel, 0, time );
		if ( dt < accel + linear )
			return Ramp( Extrapolation.Linear, startTime + accel, linear, accel * 0.0005 * speed, time );
		return Ramp( Extrapolation.DecelLinear, startTime + accel + linear, decel, length - decel * 0.0005 * speed, time );
	}

	double Ramp( Extrapolation type, double start, double duration, double from, double time )
	{
		if ( time < start )
			return from;
		if ( time > start + duration )
			time = start + duration;
		double f = duration != 0 ? (time - start) / duration : 0;
		double seconds = duration * 0.001;
		return type switch
		{
			Extrapolation.Linear => from + speed * (time - start) * 0.001,
			Extrapolation.AccelLinear => duration == 0 ? from : from + speed * f * f * 0.5 * seconds,
			Extrapolation.DecelLinear => duration == 0 ? from : from + speed * (f - f * f * 0.5) * seconds,
			_ => from,
		};
	}

	/// <summary>Where it is at a game time; past its end, where it ended (kept, not worked out again).</summary>
	public Vector3 PositionAt( int time )
	{
		if ( !IsDoneAt( time ) )
			return Value( TimeForLength( DistanceAt( time ) ) );
		return endPosition ??= Value( TimeForLength( DistanceAt( time ) ) );
	}

	/// <summary>How it faces at a game time; past its end, as it ended.</summary>
	public Vector3 AnglesAt( int time )
	{
		if ( !IsDoneAt( time ) )
			return Scripting.ScriptRuntime.VectorToAngles( Derivative( TimeForLength( DistanceAt( time ) ) ) );
		return endAngles ??= Scripting.ScriptRuntime.VectorToAngles( Derivative( TimeForLength( DistanceAt( time ) ) ) );
	}

	/// <summary>The curve's time at a distance along it (idCurve::GetTimeForLength, inlined at 0x1011ceb1).</summary>
	public double TimeForLength( double distance )
	{
		if ( distance <= 0 )
			return times[0];
		int last = points.Length - 1;
		double before = 0, total = 0;
		int segment = 0;
		for ( ; segment < last; segment++ )
		{
			before = total;
			total += segmentLengths[segment];
			if ( distance < total )
				break;
		}
		if ( segment >= last )
			return times[^1];

		double remaining = distance - before;
		double offset = (times[segment + 1] - times[segment]) / (total - before) * remaining;
		for ( int step = 0; step < MaxNewtonSteps; step++ )
		{
			double difference = Romberg( times[segment], times[segment] + offset ) - remaining;
			if ( Math.Abs( difference ) <= LengthEpsilon )
				break;
			double rate = Derivative( times[segment] + offset ).Length;
			if ( rate <= 0 )
				break;
			offset -= difference / rate;
		}
		return times[segment] + offset;
	}

	/// <summary>The length of the curve between two times: Romberg integration of the derivative's length.</summary>
	double Romberg( double t0, double t1 )
	{
		Span<double> previous = stackalloc double[RombergOrder];
		Span<double> current = stackalloc double[RombergOrder];
		double h = t1 - t0;
		previous[0] = 0.5 * h * (Derivative( t0 ).Length + Derivative( t1 ).Length);
		for ( int i = 1; i < RombergOrder; i++ )
		{
			double sum = 0;
			int count = 1 << (i - 1);
			for ( int k = 1; k <= count; k++ )
				sum += Derivative( t0 + (k - 0.5) * h ).Length;
			current[0] = 0.5 * (previous[0] + h * sum);
			double factor = 1;
			for ( int j = 1; j <= i; j++ )
			{
				factor *= 4;
				current[j] = (factor * current[j - 1] - previous[j - 1]) / (factor - 1);
			}
			h *= 0.5;
			current[..(i + 1)].CopyTo( previous );
		}
		return previous[RombergOrder - 1];
	}

	/// <summary>The curve at a time (idCurve_NURBS::GetCurrentValue, 0x1002c200).</summary>
	public Vector3 Value( double time )
	{
		if ( points.Length == 1 )
			return points[0];
		var (x, y, z) = ValueDouble( Math.Clamp( time, times[0], times[^1] ) );
		return new Vector3( (float)x, (float)y, (float)z );
	}

	/// <summary>The curve's rate of change at a time, per millisecond, worked out from <see cref="Value"/>.</summary>
	public Vector3 Derivative( double time )
	{
		const double h = 0.001;
		double lo = Math.Max( time - h, times[0] ), hi = Math.Min( time + h, times[^1] );
		if ( hi <= lo )
			return Vector3.Zero;
		var a = ValueDouble( lo );
		var b = ValueDouble( hi );
		double scale = 1 / (hi - lo);
		return new Vector3( (float)((b.x - a.x) * scale), (float)((b.y - a.y) * scale), (float)((b.z - a.z) * scale) );
	}

	(double x, double y, double z) ValueDouble( double time )
	{
		int index = IndexForTime( time );
		Span<double> basis = stackalloc double[Order];
		Basis( index, time, basis );
		double x = 0, y = 0, z = 0, sum = 0;
		for ( int j = 0; j < Order; j++ )
		{
			var p = ValueForIndex( index - Order / 2 + j );
			x += basis[j] * p.x;
			y += basis[j] * p.y;
			z += basis[j] * p.z;
			sum += basis[j];
		}
		return sum == 0 ? (points[0].x, points[0].y, points[0].z) : (x / sum, y / sum, z / sum);
	}

	/// <summary>
	/// The basis functions (inlined in 0x1002c200): starting from 1 in the last slot, for each order r from 2 up, slot
	/// order - r is cleared and for each slot j from order - r + 1 up, with s the knot index going up from i - r + 1,
	/// w = (t - T(s)) / (T(s + r - 1) - T(s)), slot j - 1 gains (1 - w) of slot j and slot j keeps w of it.
	/// </summary>
	void Basis( int index, double time, Span<double> basis )
	{
		basis.Clear();
		basis[Order - 1] = 1;
		for ( int r = 2; r <= Order; r++ )
		{
			basis[Order - r] = 0;
			int s = index - r;
			for ( int j = Order - r + 1; j < Order; j++ )
			{
				s++;
				double t0 = TimeForIndex( s ), t1 = TimeForIndex( s + r - 1 );
				double w = (time - t0) / (t1 - t0);
				basis[j - 1] += (1 - w) * basis[j];
				basis[j] *= w;
			}
		}
	}

	/// <summary>The first knot at or after a time (idCurve::IndexForTime's binary search).</summary>
	int IndexForTime( double time )
	{
		int offset = 0, length = times.Length, result = 0;
		while ( length > 0 )
		{
			int mid = length >> 1;
			if ( time == times[offset + mid] )
				return offset + mid;
			if ( time > times[offset + mid] )
			{
				offset += mid;
				length -= mid;
				result = 1;
			}
			else
			{
				length -= mid;
				result = 0;
			}
			if ( mid == 0 )
				break;
		}
		return offset + result;
	}

	double TimeForIndex( int i )
	{
		int n = times.Length;
		if ( i < 0 )
			return times[0] + i * (times[1] - times[0]);
		if ( i > n - 1 )
			return times[n - 1] + (i - (n - 1)) * (times[n - 1] - times[n - 2]);
		return times[i];
	}

	Vector3 ValueForIndex( int i )
	{
		int n = points.Length;
		if ( i < 0 )
			return points[0] + (points[1] - points[0]) * i;
		if ( i > n - 1 )
			return points[n - 1] + (points[n - 1] - points[n - 2]) * (i - (n - 1));
		return points[i];
	}
}
