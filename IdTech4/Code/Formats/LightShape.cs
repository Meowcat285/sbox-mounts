namespace IdTech4.Formats;

/// <summary>
/// Where a light's images are on what it lights, as the game works it out (in <c>Doom3.exe</c>). A point is lit by
/// the projected image at <c>(S, T) / Q</c> and by the falloff image at <c>(Falloff, 0.5)</c>, each plane being taken
/// with the point as <c>(x, y, z, 1)</c>. Outside of 0 to 1 it isn't lit.
/// </summary>
public readonly record struct LightPlanes( Vector4 S, Vector4 T, Vector4 Q, Vector4 Falloff )
{
	/// <summary>Which way a projected light points, and how far that is to its target.</summary>
	public Vector3 Facing => new( Q.x, Q.y, Q.z );
	public float Distance { get; init; } = 1;

	/// <summary>A point light's: its image across its box's first two axes, and its falloff along the third.</summary>
	public static LightPlanes Point( Vector3 radius ) => new(
		new Vector4( 0.5f / radius.x, 0, 0, 0.5f ),
		new Vector4( 0, 0.5f / radius.y, 0, 0.5f ),
		new Vector4( 0, 0, 0, 1 ),
		new Vector4( 0, 0, 0.5f / radius.z, 0.5f ) );

	/// <summary>
	/// A projected light's: its image across a pyramid toward its target, as wide as right and up are there, with up
	/// at the top of the image; and its falloff from its start to its end.
	/// </summary>
	public static LightPlanes Projected( Vector3 target, Vector3 right, Vector3 up, Vector3 start, Vector3 end )
	{
		float rightLength = MathF.Max( right.Length, 0.001f ), upLength = MathF.Max( up.Length, 0.001f );
		var facing = Vector3.Cross( up / upLength, right / rightLength ).Normal;
		float distance = Vector3.Dot( target, facing );
		if ( distance < 0 )
		{
			facing = -facing;
			distance = -distance;
		}
		distance = MathF.Max( distance, 0.001f );

		var q = new Vector4( facing, 0 );
		var s = new Vector4( right / rightLength * (0.5f * distance / rightLength), 0 );
		var t = new Vector4( up / upLength * (-0.5f * distance / upLength), 0 );
		// So that the target is in the middle of the image.
		var at = new Vector4( target, 1 );
		s += q * (0.5f - Dot( s, at ) / Dot( q, at ));
		t += q * (0.5f - Dot( t, at ) / Dot( q, at ));

		var along = end - start;
		float lengthSquared = along.LengthSquared;
		var falloff = lengthSquared > 0 ? new Vector4( along / lengthSquared, 0 ) : default;
		falloff.w = -Vector3.Dot( start, new Vector3( falloff.x, falloff.y, falloff.z ) );
		return new LightPlanes( s, t, q, falloff ) { Distance = distance };
	}

	/// <summary>These for a light that's turned and moved from the origin.</summary>
	public LightPlanes ToWorld( Rotation rotation, Vector3 origin )
	{
		Vector4 Move( Vector4 plane )
		{
			var normal = rotation * new Vector3( plane.x, plane.y, plane.z );
			return new Vector4( normal, plane.w - Vector3.Dot( normal, origin ) );
		}
		return this with { S = Move( S ), T = Move( T ), Q = Move( Q ), Falloff = Move( Falloff ) };
	}

	/// <summary>Where a point is in the light's images, and whether it's in them at all.</summary>
	public bool TryProject( Vector3 point, out Vector2 image, out float falloff )
	{
		var p = new Vector4( point, 1 );
		float q = Dot( Q, p );
		image = q > 0 ? new Vector2( Dot( S, p ), Dot( T, p ) ) / q : default;
		falloff = Dot( Falloff, p );
		return q > 0 && image.x is >= 0 and <= 1 && image.y is >= 0 and <= 1 && falloff is >= 0 and <= 1;
	}

	static float Dot( Vector4 a, Vector4 b ) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
}

/// <summary>
/// How far out the images that lights are drawn with stay bright. A light's image covers its box, with the light in
/// the middle, and what it lights is as bright as the image is there.
/// </summary>
public static class LightShape
{
	/// <summary>
	/// The fraction of the way from the middle of an image to its edges at which it's half as bright as in the middle,
	/// along its middle row and, if it has one, its middle column. Null if it's dark in the middle.
	/// </summary>
	public static float? HalfWay( Image image, bool hasColumn = true )
	{
		float? row = HalfWay( image.Width, i => Value( image, i, image.Height / 2 ) );
		float? column = hasColumn ? HalfWay( image.Height, i => Value( image, image.Width / 2, i ) ) : null;
		return row is null ? column : column is null ? row : (row + column) / 2;
	}

	static float? HalfWay( int count, Func<int, float> value )
	{
		int middle = count / 2;
		float peak = value( middle );
		if ( count < 2 || peak <= 0 )
			return null;
		for ( int i = middle + 1; i < count; i++ )
		{
			float next = value( i );
			if ( next < peak / 2 )
			{
				// Between this one and the one before it.
				float before = value( i - 1 );
				float between = before > next ? (before - peak / 2) / (before - next) : 0;
				return (i - 1 - middle + between + 0.5f) / (count - middle);
			}
		}
		return 1;
	}

	static float Value( Image image, int x, int y )
	{
		int offset = (y * image.Width + x) * 4;
		return Math.Max( image.Pixels[offset], Math.Max( image.Pixels[offset + 1], image.Pixels[offset + 2] ) ) / 255f;
	}
}
