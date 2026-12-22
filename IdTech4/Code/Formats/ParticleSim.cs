namespace IdTech4.Formats;

/// <summary>
/// One particle as Doom3.exe's idParticleStage works it out (the game's particleGen_t): where it's emitted from and how
/// far through its life it is. Doom 3 particles are a pure function of this, so nothing else is kept between frames.
/// </summary>
public struct ParticleGen
{
	/// <summary>Where the emitter is, in the space the particle is drawn in (the entity's, or the world for smoke).</summary>
	public Vector3 Origin;
	/// <summary>The emitter's axes (the game's axis rows: forward, left, up) in that space.</summary>
	public Vector3 AxisX, AxisY, AxisZ;
	/// <summary>How far through its life it is, 0 to 1.</summary>
	public float Frac;
	/// <summary>Seconds since it was emitted.</summary>
	public float Age;
	/// <summary>The random sequence's state, which <see cref="ParticleSim.Origin"/> and the angle step through.</summary>
	public int Random;
	/// <summary>The state it started with (aimed trails start each step from it again).</summary>
	public int OriginalRandom;
	/// <summary>Which of the stage's <c>count</c> it is.</summary>
	public int Index;

	public static ParticleGen At( Vector3 origin ) => new() { Origin = origin, AxisX = Vector3.Forward, AxisY = Vector3.Left, AxisZ = Vector3.Up };
}

/// <summary>What a stage is drawn against: the viewer and the entity that has the system (the game's renderView and renderEntity).</summary>
public struct ParticleContext
{
	/// <summary>The camera's forward, left and up, in the particles' space.</summary>
	public Vector3 ViewForward, ViewLeft, ViewUp;
	/// <summary>The camera's position in the particles' space (aimed particles face it).</summary>
	public Vector3 ViewOrigin;
	/// <summary>The world's up in the particles' space, for <c>gravity world</c>.</summary>
	public Vector3 WorldUp;
	/// <summary>The entity's shader parms 0 to 3, for <c>entityColor</c>.</summary>
	public Vector4 EntityColor;

	public static ParticleContext Identity => new() { ViewForward = Vector3.Forward, ViewLeft = Vector3.Left, ViewUp = Vector3.Up, WorldUp = Vector3.Up, EntityColor = Vector4.One };
}

/// <summary>A corner of a quad of a particle: position in the particles' space, texture coordinate, colour in bytes.</summary>
public struct ParticleVertex
{
	public Vector3 Position;
	public Vector2 St;
	public Color32 Color;
}

/// <summary>A particle that faces the camera as one quad: what a sprite renderer needs.</summary>
public struct ParticleBillboard
{
	public Vector3 Origin;
	/// <summary>Half the quad's width and height.</summary>
	public float Width, Height;
	/// <summary>Degrees about the view direction, as the game turns <c>left</c> toward <c>up</c>.</summary>
	public float Angle;
	public Color32 Color;
	/// <summary>The animation frame and how far it is toward the next (0 without animation).</summary>
	public int Frame;
	public float FrameBlend;
}

/// <summary>
/// The game's particle maths, from Doom3.exe (all addresses there): ParticleOrigin 0x43a330, ParticleColors 0x43b480,
/// ParticleTexCoords 0x43b3c0, ParticleVerts 0x43cab0, CreateParticle 0x43d650, and the two ways particles are made:
/// a <c>.prt</c> model (idRenderModelPrt::InstantiateDynamicModel 0x4a7ae0) and the game's smoke system (gamex86.dll
/// idSmokeParticles::EmitSmoke 0x10095720, drawn by 0x10095b80).
/// </summary>
public static class ParticleSim
{
	const float DegToRad = MathF.PI / 180;

	/// <summary>The game's idRandom: <c>seed * 69069 + 1</c>, with the low 15 bits as the value.</summary>
	public static int Next( ref int seed )
	{
		seed = unchecked(seed * 0x10DCD + 1);
		return seed & 0x7FFF;
	}

	/// <summary>0 to 1 (<c>(seed &amp; 0x7fff) / 32768</c>).</summary>
	public static float RandomFloat( ref int seed ) => Next( ref seed ) * (1f / 32768);

	/// <summary>-1 to 1 (<c>((seed &amp; 0x7fff) / 32768 - 0.5) * 2</c>).</summary>
	public static float CRandomFloat( ref int seed ) => (Next( ref seed ) * (1f / 32768) - 0.5f) * 2;

	/// <summary>Where a particle is, in the particles' space (0x43a330).</summary>
	public static Vector3 Origin( ParticleStage stage, ref ParticleGen g, in ParticleContext context )
	{
		var p = stage.DistributionParms;
		Vector3 origin;
		if ( stage.Path == ParticlePath.Standard )
		{
			switch ( stage.Distribution )
			{
				case ParticleDistribution.Sphere:
				{
					if ( stage.RandomDistribution )
					{
						// In the unit ball, by rejection (0x43a3e5).
						do origin = new Vector3( CRandomFloat( ref g.Random ), CRandomFloat( ref g.Random ), CRandomFloat( ref g.Random ) );
						while ( origin.LengthSquared > 1 );
					}
					else
						origin = Vector3.One;
					origin = Shell( origin, p[3], 3 );
					origin = new Vector3( origin.x * p[0], origin.y * p[1], origin.z * p[2] );
					break;
				}
				case ParticleDistribution.Cylinder:
				{
					float angle = (stage.RandomDistribution ? CRandomFloat( ref g.Random ) : 1) * MathF.PI * 2;
					// sin into x, cos into y (0x43a5a6, 0x43a5e6)
					origin = new Vector3( MathF.Sin( angle ), MathF.Cos( angle ), stage.RandomDistribution ? CRandomFloat( ref g.Random ) : 1 );
					origin = Shell( origin, p[3], 2 );
					origin = new Vector3( origin.x * p[0], origin.y * p[1], origin.z * p[2] );
					break;
				}
				default:
					origin = new Vector3(
						(stage.RandomDistribution ? CRandomFloat( ref g.Random ) : 1) * p[0],
						(stage.RandomDistribution ? CRandomFloat( ref g.Random ) : 1) * p[1],
						(stage.RandomDistribution ? CRandomFloat( ref g.Random ) : 1) * p[2] );
					break;
			}
			origin += stage.Offset;

			Vector3 dir;
			if ( stage.Direction == ParticleDirection.Cone )
			{
				// Degrees (0x2b20cd8 = pi / 180, 0x7483a2), a random angle off the axis up to the parm, around a random half turn
				float angle1 = CRandomFloat( ref g.Random ) * stage.DirectionParms[0] * DegToRad;
				float angle2 = CRandomFloat( ref g.Random ) * MathF.PI;
				float s1 = MathF.Sin( angle1 ), c1 = MathF.Cos( angle1 );
				dir = new Vector3( s1 * MathF.Cos( angle2 ), s1 * MathF.Sin( angle2 ), c1 );
			}
			else
			{
				// Away from the emitter, plus the parm upward (0x43a793), not normalized again.
				float length = origin.Length;
				dir = length > 0 ? origin / length : Vector3.Zero;
				dir.z += stage.DirectionParms[0];
			}

			// The speed integrated over the life so far, in units of the life (0x43ab01).
			float distance = stage.Speed.Integrate( g.Frac );
			origin += dir * distance * stage.Time;
		}
		else
		{
			var pp = stage.PathParms;
			switch ( stage.Path )
			{
				case ParticlePath.Helix:
				{
					// sizeX, sizeY, sizeZ, radialSpeed, climbRate (0x43ab9c)
					float r1 = CRandomFloat( ref g.Random );
					float r2 = CRandomFloat( ref g.Random );
					float angle = RandomFloat( ref g.Random ) * MathF.PI * 2 + r1 * pp[3] * g.Age;
					origin = new Vector3( MathF.Cos( angle ) * pp[0], MathF.Sin( angle ) * pp[1], RandomFloat( ref g.Random ) * pp[2] + r2 * pp[4] * g.Age );
					break;
				}
				case ParticlePath.Flies:
				{
					// radialSpeed, axialSpeed, size (0x43ad6d): the speed scale is crandom clamped to 0.4..1, one value is skipped
					float speed = Math.Clamp( CRandomFloat( ref g.Random ), 0.4f, 1 );
					Next( ref g.Random );
					float angle1 = RandomFloat( ref g.Random ) * MathF.PI * 2 + speed * pp[0] * g.Age;
					float angle2 = RandomFloat( ref g.Random ) * MathF.PI * 2 + speed * pp[1] * g.Age;
					float c2 = MathF.Cos( angle2 );
					origin = new Vector3( MathF.Cos( angle1 ) * c2, MathF.Sin( angle1 ) * c2, -MathF.Sin( angle2 ) ) * pp[2];
					break;
				}
				case ParticlePath.Orbit:
				{
					// radius, speed (0x43b0a5); the height is then made to give the radius, which is 0 here
					float angle = pp[1] * g.Age + RandomFloat( ref g.Random ) * MathF.PI * 2;
					origin = new Vector3( MathF.Cos( angle ) * pp[0], MathF.Sin( angle ) * pp[0], 0 );
					break;
				}
				default:
					// Drip (0x43b1f6): no token selects it.
					origin = new Vector3( 0, 0, -g.Age * pp[0] );
					break;
			}
			origin += stage.Offset;
		}

		// Into the emitter's frame (0x43b245)
		origin = g.Origin + g.AxisX * origin.x + g.AxisY * origin.y + g.AxisZ * origin.z;

		// Gravity pulls by gravity * age squared, no half (0x43b2a4, 0x43b388)
		if ( stage.WorldGravity )
			origin -= context.WorldUp * (stage.Gravity * g.Age * g.Age);
		else
			origin.z -= stage.Gravity * g.Age * g.Age;
		return origin;
	}

	/// <summary>
	/// The shell of sphere and cylinder distributions (0x43a37f, 0x43a623): a point closer than the parm is scaled to
	/// <c>(1 - parm) * length + parm²</c> from the middle. <paramref name="components"/> is how many axes the length is over.
	/// </summary>
	static Vector3 Shell( Vector3 v, float parm, int components )
	{
		if ( parm <= 0 )
			return v;
		float dot = components == 3 ? v.LengthSquared : v.x * v.x + v.y * v.y;
		if ( !(dot < parm * parm) )
			return v;
		float length = MathF.Sqrt( dot ) / parm;
		float scale = ((1 - parm) * length + parm) * (1 / length);
		return components == 3 ? v * scale : new Vector3( v.x * scale, v.y * scale, v.z );
	}

	/// <summary>The particle's colour in bytes (0x43b480); a particle whose colour is all zero isn't drawn (0x43d7a7).</summary>
	public static Color32 Color( ParticleStage stage, in ParticleGen g, in ParticleContext context )
	{
		float fade = 1;
		if ( g.Frac < stage.FadeIn )
			fade = g.Frac / stage.FadeIn;
		float left = 1 - g.Frac;
		if ( left < stage.FadeOut )
			fade *= left / stage.FadeOut;
		if ( stage.FadeIndex != 0 )
		{
			float index = (stage.Count - g.Index) / (float)stage.Count;
			if ( index < stage.FadeIndex )
				fade *= index / stage.FadeIndex;
		}
		var entityColor = context.EntityColor;
		byte Channel( int i )
		{
			float from = stage.EntityColor ? entityColor[i] : stage.Color[i];
			float value = (from * fade + stage.FadeColor[i] * (1 - fade)) * 255;
			// fistp, which rounds to the nearest (even) integer
			int v = (int)MathF.Round( value, MidpointRounding.ToEven );
			return (byte)Math.Clamp( v, 0, 255 );
		}
		return new Color32( Channel( 0 ), Channel( 1 ), Channel( 2 ), Channel( 3 ) );
	}

	/// <summary>
	/// The animation frame and the fraction toward the next (0x43b3c0): with a rate, <c>age * rate</c>, else
	/// <c>frames * frac</c>. Frames are side by side across the image; the frame number isn't wrapped.
	/// </summary>
	public static (int Frame, float Blend) AnimationFrame( ParticleStage stage, in ParticleGen g )
	{
		if ( stage.AnimationFrames <= 1 )
			return (0, 0);
		float frame = stage.AnimationRate != 0 ? g.Age * stage.AnimationRate : stage.AnimationFrames * g.Frac;
		int whole = (int)frame;
		return (whole, frame - whole);
	}

	/// <summary>
	/// The angle and the half sizes of a quad that isn't aimed (0x43cab0, 0x43d016): size and aspect go from their first to
	/// their last value over the life; the angle is <c>angle</c> or a random one, turned by the rotation integrated over
	/// the life, one way for odd particles and the other for even ones.
	/// </summary>
	public static (float Width, float Height, float Angle) Shape( ParticleStage stage, ref ParticleGen g )
	{
		float size = stage.Size.Evaluate( g.Frac );
		float height = size * stage.Aspect.Evaluate( g.Frac );
		if ( stage.Orientation == ParticleOrientation.Aimed )
			return (size, height, 0);
		float angle = stage.InitialAngle != 0 ? stage.InitialAngle : RandomFloat( ref g.Random ) * 360;
		float turn = stage.Rotation.Integrate( g.Frac ) * stage.Time;
		angle = (g.Index & 1) != 0 ? angle + turn : angle - turn;
		return (size, height, angle);
	}

	/// <summary>
	/// A particle that faces the camera, for a sprite renderer: what <see cref="Create"/> would make, without the corners.
	/// Gives false if the game wouldn't draw it (its colour is all zero).
	/// </summary>
	public static bool Billboard( ParticleStage stage, ParticleGen g, in ParticleContext context, out ParticleBillboard billboard )
	{
		billboard = default;
		var color = Color( stage, g, context );
		if ( color.r == 0 && color.g == 0 && color.b == 0 && color.a == 0 )
			return false;
		var origin = Origin( stage, ref g, context );
		var (frame, blend) = AnimationFrame( stage, g );
		var (width, height, angle) = Shape( stage, ref g );
		billboard = new ParticleBillboard { Origin = origin, Width = width, Height = height, Angle = angle, Color = color, Frame = frame, FrameBlend = blend };
		return true;
	}

	/// <summary>
	/// The quads of one particle, four vertices each, as CreateParticle makes them (0x43d650): colour, origin, texture
	/// coordinates, then the corners; an animated stage gets a second set for the next frame, the two colours scaled by how
	/// far it is between them. Gives how many vertices were added: none if its colour is all zero.
	/// </summary>
	public static int Create( ParticleStage stage, ParticleGen g, in ParticleContext context, List<ParticleVertex> output )
	{
		var color = Color( stage, g, context );
		if ( color.r == 0 && color.g == 0 && color.b == 0 && color.a == 0 )
			return 0;
		var origin = Origin( stage, ref g, context );

		float s = 0, width = 1;
		var (frame, blend) = AnimationFrame( stage, g );
		if ( stage.AnimationFrames > 1 )
		{
			width = 1f / stage.AnimationFrames;
			s = frame * width;
		}

		int start = output.Count;
		if ( stage.Orientation == ParticleOrientation.Aimed )
			AimedVerts( stage, g, context, origin, color, s, width, output );
		else
		{
			var (w, h, angle) = Shape( stage, ref g );
			float radians = angle * DegToRad;
			float sin = MathF.Sin( radians ), cos = MathF.Cos( radians );
			Vector3 left, up;
			switch ( stage.Orientation )
			{
				case ParticleOrientation.Z: left = new Vector3( sin, cos, 0 ); up = new Vector3( cos, -sin, 0 ); break;
				case ParticleOrientation.X: left = new Vector3( 0, cos, sin ); up = new Vector3( 0, -sin, cos ); break;
				case ParticleOrientation.Y: left = new Vector3( cos, 0, sin ); up = new Vector3( -sin, 0, cos ); break;
				default:
					left = context.ViewLeft * cos + context.ViewUp * sin;
					up = context.ViewUp * cos - context.ViewLeft * sin;
					break;
			}
			left *= w;
			up *= h;
			output.Add( new ParticleVertex { Position = origin - left + up, St = new Vector2( s, 0 ), Color = color } );
			output.Add( new ParticleVertex { Position = origin + left + up, St = new Vector2( s + width, 0 ), Color = color } );
			output.Add( new ParticleVertex { Position = origin - left - up, St = new Vector2( s, 1 ), Color = color } );
			output.Add( new ParticleVertex { Position = origin + left - up, St = new Vector2( s + width, 1 ), Color = color } );
		}

		int added = output.Count - start;
		if ( stage.AnimationFrames > 1 )
		{
			// The next frame on the same corners, the colours split between the two (0x43d7ff..)
			for ( int i = 0; i < added; i++ )
			{
				var v = output[start + i];
				var next = v;
				next.St.x += width;
				next.Color = Scale( v.Color, blend );
				v.Color = Scale( v.Color, 1 - blend );
				output[start + i] = v;
				output.Add( next );
			}
			added *= 2;
		}
		return added;
	}

	static Color32 Scale( Color32 c, float f ) => new( (byte)(c.r * f), (byte)(c.g * f), (byte)(c.b * f), (byte)(c.a * f) );

	/// <summary>How long an aimed particle's strip goes back.</summary>
	static float TrailTime( ParticleStage stage ) => stage.OrientationParms[1] == 0 ? 0.5f : stage.OrientationParms[1];

	/// <summary>Takes an aimed particle back to where the end of a piece of its strip is.</summary>
	static void SetTrail( ParticleStage stage, ref ParticleGen g, float age, int trail )
	{
		g.Random = g.OriginalRandom;
		g.Age = age - (trail + 1) * TrailTime( stage ) / ((int)stage.OrientationParms[0] + 1);
		g.Frac = g.Age / stage.Time;
	}

	/// <summary>
	/// An aimed particle (0x43cb4a): a strip through where it was over the last <c>trailTime</c> seconds (0.5 if not given),
	/// in <c>trails + 1</c> pieces, each worked out again from the particle's first random state, facing the camera
	/// across its length, <c>size</c> wide each way; the image's t runs along it.
	/// </summary>
	static void AimedVerts( ParticleStage stage, ParticleGen g, in ParticleContext context, Vector3 head, Color32 color, float s, float width, List<ParticleVertex> output )
	{
		int trails = (int)stage.OrientationParms[0];
		float size = stage.Size.Evaluate( g.Frac );
		float age = g.Age;
		float tStep = 1f / (trails + 1);
		float t = 0;
		var previous = head;
		Vector3 previousRight = default;
		for ( int i = 0; i <= trails; i++ )
		{
			SetTrail( stage, ref g, age, i );
			var point = Origin( stage, ref g, context );

			// Across the piece (0x43cc3b..0x43cdf1): along = previous − point; n = along less its part along the view's forward
			// axis V (the renderView's viewaxis[0], +0x28, turned into the entity's space), made unit; right = n × V, size long.
			// V is the view's axis, not the direction to the camera: with the direction to the camera the cross product points
			// the other way, every piece faces away and is culled with the quads' winding, and no aimed stage is drawn (seen:
			// sparks.prt worked out 64 particles and 256 vertices, nothing on screen).
			var along = previous - point;
			var view = context.ViewForward;
			var n = along - view * Vector3.Dot( view, along );
			float length = n.Length;
			var right = length > 0 ? Vector3.Cross( n / length, view ) * size : Vector3.Zero;
			if ( i == 0 )
				previousRight = right;

			// The exe's corners (0x43ce29..0x43cf56): previous − right, previous + right, point − right, point + right.
			output.Add( new ParticleVertex { Position = previous - previousRight, St = new Vector2( s, t ), Color = color } );
			output.Add( new ParticleVertex { Position = previous + previousRight, St = new Vector2( s + width, t ), Color = color } );
			output.Add( new ParticleVertex { Position = point - right, St = new Vector2( s, t + tStep ), Color = color } );
			output.Add( new ParticleVertex { Position = point + right, St = new Vector2( s + width, t + tStep ), Color = color } );
			t += tStep;
			previous = point;
			previousRight = right;
		}
	}

	/// <summary>
	/// The particles a <c>.prt</c> model draws at a time (0x4a7ae0), for a stage: <paramref name="timeMs"/> is the view's
	/// time; the rest are the entity's shader parms 4 (a time offset in seconds), 5 (the diversity) and 8 (the time after
	/// which no new particle is drawn, in seconds, when not 0). Each particle that's drawn is handed to
	/// <paramref name="visit"/>.
	/// </summary>
	public static void ForEachInModel( ParticleStage stage, int timeMs, float timeOffsetParm, float diversityParm, float stopTimeParm, Action<ParticleGen> visit )
	{
		int cycleMsec = stage.CycleMsec;
		if ( cycleMsec == 0 || stage.Count <= 0 )
			return;
		int stageAge = (int)(timeMs + timeOffsetParm * 1000 - stage.TimeOffset * 1000);
		int stageCycle = stageAge / cycleMsec;
		int diversity = (int)(diversityParm * 32767);
		int inCycleRandom = ((stageCycle & 0x1F) << 10) ^ diversity;
		int prevCycleRandom = ((unchecked(stageCycle << 10) - 0x400) & 0x7FFF) ^ diversity;
		float lifeMs = stage.Time * 1000;
		for ( int index = 0; index < stage.Count; index++ )
		{
			Next( ref prevCycleRandom );
			Next( ref inCycleRandom );
			int bunchOffset = (int)(index * stage.Time * stage.Bunching * 1000 / stage.Count);
			int particleAge = stageAge - bunchOffset;
			int particleCycle = particleAge / cycleMsec;
			if ( particleCycle < 0 )
				continue;
			if ( stage.Cycles != 0 && particleCycle >= stage.Cycles )
				continue;
			int random = particleCycle == stageCycle ? inCycleRandom : prevCycleRandom;
			int inCycleTime = particleAge - particleCycle * cycleMsec;
			if ( stopTimeParm != 0 && timeMs - inCycleTime >= stopTimeParm * 1000 )
				continue;
			float frac = inCycleTime / lifeMs;
			if ( frac < 0 || frac > 1 )
				continue;
			var g = ParticleGen.At( Vector3.Zero );
			g.Frac = frac;
			g.Age = frac * stage.Time;
			g.Random = g.OriginalRandom = random;
			g.Index = index;
			visit( g );
		}
	}

	/// <summary>
	/// The box the game culls a stage by, around its emitter (worked out as the decl is read, 0x43b860): where one particle
	/// is every 16 ms of its life, grown by the stage's largest size, 8 and <c>boundsExpansion</c>.
	/// </summary>
	/// <remarks>
	/// It doesn't hold everything the stage draws, and the game hides effects still in view by it. It goes through the
	/// particle's life 1000 times but starts the random sequence from 0 each time, so every pass gives the same places: one is
	/// enough. The sequence isn't started again between the steps, so each step is another random particle. Gravity pulls along
	/// the emitter's own axis even for a stage the world's gravity pulls, the emitter being taken as not turned. An aimed
	/// stage's strip isn't in it.
	/// </remarks>
	public static BBox Bounds( ParticleStage stage )
	{
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		var context = ParticleContext.Identity;
		var g = ParticleGen.At( Vector3.Zero );
		int life = (int)(stage.Time * 1000.0);
		for ( int time = 0; time < life; time += 16 )
		{
			// The last step is at the end of the life (0x43ba66)
			if ( time + 16 > life )
				time = life - 1;
			g.Frac = (float)(time / (stage.Time * 1000.0));
			g.Age = time * 0.001f;
			var origin = Origin( stage, ref g, context );
			min = Vector3.Min( min, origin );
			max = Vector3.Max( max, origin );
		}
		float size = 0;
		for ( int i = 0; i <= 64; i++ )
			size = MathF.Max( size, stage.Size.Evaluate( i / 64f ) * MathF.Max( stage.Aspect.Evaluate( i / 64f ), 1 ) );
		float grow = size + 8 + stage.BoundsExpansion;
		return new BBox( min - grow, max + grow );
	}

	/// <summary>
	/// At least how far from where it was let go a stage's particle can be drawn, whichever way it's turned: for what mustn't
	/// be hidden while it's in view, which <see cref="Bounds"/> doesn't give.
	/// </summary>
	public static float Reach( ParticleStage stage )
	{
		// An aimed particle's strip starts out as long before its life as the trail is
		float before = stage.Orientation == ParticleOrientation.Aimed ? TrailTime( stage ) : 0;
		float age = MathF.Max( stage.Time, before );
		float start, distance = 0, size = 0;
		if ( stage.Path == ParticlePath.Standard )
		{
			var p = stage.DistributionParms;
			start = new Vector3( p[0], p[1], p[2] ).Length;
			for ( int i = 0; i <= 64; i++ )
				distance = MathF.Max( distance, MathF.Abs( stage.Speed.Integrate( (i / 64f * (stage.Time + before) - before) / stage.Time ) ) );
			distance *= stage.Time * (stage.Direction == ParticleDirection.Cone ? 1 : 1 + MathF.Abs( stage.DirectionParms[0] ));
		}
		else
		{
			// The sizes, and the helix's climb rate
			var p = stage.PathParms;
			start = MathF.Abs( p[0] ) + MathF.Abs( p[1] ) + MathF.Abs( p[2] );
			distance = MathF.Abs( p[4] ) * age;
		}
		for ( int i = 0; i <= 64; i++ )
		{
			float aspect = stage.Aspect.Evaluate( i / 64f );
			size = MathF.Max( size, MathF.Abs( stage.Size.Evaluate( i / 64f ) ) * MathF.Sqrt( 1 + aspect * aspect ) );
		}
		return stage.Offset.Length + start + distance + MathF.Abs( stage.Gravity ) * age * age + size;
	}
}

/// <summary>
/// The game's smoke system for one emitter (gamex86.dll idSmokeParticles, EmitSmoke 0x10095720): particles are let go
/// one by one over <c>cycleMsec * bunching</c> from a start time, each keeping the place, axes and random state it was
/// let go with, and each is drawn until its life is over. Muzzle smoke, projectile trails and wounds use it.
/// </summary>
public sealed class ParticleSmoke
{
	public readonly record struct Single( int Stage, int Index, int StartMs, int Random, Vector3 Origin, Vector3 AxisX, Vector3 AxisY, Vector3 AxisZ );

	public readonly List<Single> Singles = [];

	public ParticleDecl Decl { get; }

	public ParticleSmoke( ParticleDecl decl ) => Decl = decl;

	/// <summary>
	/// The game's tic (USERCMD_MSEC): EmitSmoke takes the previous call to have been this long before the current one
	/// (0x10095835). A caller starting a system sets its <c>previousMs</c> to the start minus this, as if called a tic
	/// before.
	/// </summary>
	public const int TicMs = 16;

	/// <summary>
	/// Lets go the particles due by <paramref name="nowMs"/> for a system started at <paramref name="startMs"/>
	/// (EmitSmoke 0x10095720). Gives whether any stage has more to let go, which is false once the system is done (the
	/// caller then clears the start time, or starts it again at the current time).
	/// </summary>
	/// <remarks>
	/// The game keeps nothing per system: per stage it lets go the particles from
	/// <c>floor((delta - 16) / final * count) + 1</c> (at least 0) to <c>floor(delta / final * count)</c> (at most
	/// count - 1), delta being the time since the start and final <c>cycleMsec * bunching</c>: every tic those that came
	/// due since the last tic. Frames here aren't tics, so the
	/// time of this system's last call is passed in <paramref name="previousMs"/> instead of now - 16 and updated; a new
	/// system starts with it at <c>startMs - </c><see cref="TicMs"/>. As in the game, a system started again where the
	/// last ended (the caller's restart at the current time) doesn't let go its particle 0, which only a call at the
	/// start itself does, and a stage whose <c>final</c> is 0 lets go all its particles at the start and none after
	/// (0x100957df: only when the time is the start time). The system is seeded with <c>diversity * 65535</c>
	/// (0x1009575b) and stepped once per particle let go, across stages.
	/// </remarks>
	public bool Emit( int startMs, ref int previousMs, float diversity, Vector3 origin, Vector3 axisX, Vector3 axisY, Vector3 axisZ, int nowMs )
	{
		if ( startMs > nowMs )
			return false;
		bool more = false;
		int seed = (int)(diversity * 65535);
		int delta = nowMs - startMs;
		int previousDelta = previousMs - startMs;
		previousMs = nowMs;
		for ( int s = 0; s < Decl.Stages.Count; s++ )
		{
			var stage = Decl.Stages[s];
			// Skipped without counting toward "more" (0x10095798..0x100957b7)
			if ( stage.CycleMsec == 0 || stage.Time <= 0 )
				continue;
			int final = (int)(stage.CycleMsec * stage.Bunching);
			int nowCount, prevCount;
			if ( final == 0 )
			{
				// All at the start, none after (0x100957e1)
				if ( previousDelta < 0 )
				{
					prevCount = -1;
					nowCount = stage.Count - 1;
				}
				else
				{
					prevCount = stage.Count;
					nowCount = stage.Count - 1;
				}
			}
			else
			{
				nowCount = Math.Min( (int)MathF.Floor( delta / (float)final * stage.Count ), stage.Count - 1 );
				prevCount = Math.Max( (int)MathF.Floor( previousDelta / (float)final * stage.Count ), -1 );
			}
			if ( prevCount >= stage.Count )
				continue;
			if ( nowCount < stage.Count - 1 )
				more = true;
			for ( int i = prevCount + 1; i <= nowCount; i++ )
			{
				int start = startMs + (final == 0 ? 0 : i * final / stage.Count);
				Singles.Add( new Single( s, i, start, seed, origin, axisX, axisY, axisZ ) );
				ParticleSim.Next( ref seed );
			}
		}
		return more;
	}

	/// <summary>
	/// Hands every particle that's still alive at <paramref name="nowMs"/> to <paramref name="visit"/> with its stage's
	/// index (0x10095c70), and forgets those whose life is over.
	/// </summary>
	public void ForEach( int nowMs, Action<int, ParticleGen> visit )
	{
		for ( int i = Singles.Count - 1; i >= 0; i-- )
		{
			var single = Singles[i];
			var stage = Decl.Stages[single.Stage];
			float frac = (nowMs - single.StartMs) / (stage.Time * 1000);
			if ( frac >= 1 )
			{
				Singles.RemoveAt( i );
				continue;
			}
			if ( frac < 0 )
				continue;
			var g = new ParticleGen
			{
				Origin = single.Origin, AxisX = single.AxisX, AxisY = single.AxisY, AxisZ = single.AxisZ,
				Frac = frac, Age = frac * stage.Time, Random = single.Random, OriginalRandom = single.Random, Index = single.Index,
			};
			visit( single.Stage, g );
		}
	}

	public bool IsEmpty => Singles.Count == 0;
}
