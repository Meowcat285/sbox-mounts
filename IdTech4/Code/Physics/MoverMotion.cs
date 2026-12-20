namespace IdTech4.Physics;

/// <summary>
/// The kinds of curve that the game's parametric physics extrapolates a position or angles along, as flags (base
/// gamex86.dll; the names are the ones the trace tool reports).
/// </summary>
[Flags]
public enum Extrapolation
{
	None = 0x01,
	Linear = 0x02,
	AccelLinear = 0x04,
	DecelLinear = 0x08,
	AccelSine = 0x10,
	DecelSine = 0x20,

	/// <summary>Keeps going after its duration instead of stopping there.</summary>
	NoStop = 0x40,
}

/// <summary>
/// A value moving from a base along one of the <see cref="Extrapolation"/> curves, as the game's parametric physics
/// moves movers, doors, bobbers and pendulums. Times are game milliseconds; speeds are units (or degrees) a second.
/// From base gamex86.dll: set at 0x10117f60 (the angular twin at 0x1011a050), evaluated at 0x1011ac2a, speed at
/// 0x10118530, end time at 0x1011b8f0.
/// <list type="bullet">
/// <item>Before its start it's at its base. Unless it's <see cref="Extrapolation.NoStop"/>, time is clamped to its end.</item>
/// <item>With f the fraction of its duration gone and d the duration in seconds, it's at base plus speed times:
/// linear (t - start) in seconds; accel-linear ½f²d; decel-linear (f - ½f²)d; accel-sine (1 - cos(f·π/2))·d·0.70710677;
/// decel-sine sin(f·π/2)·d·0.70710677. The constant is the dll's (0x101cce28), not 2/π, which would be exact.</item>
/// <item>The game also adds a base speed, which no mover, bobber or pendulum sets, so it's left out.</item>
/// </list>
/// </summary>
public struct Extrapolate
{
	public Extrapolation Type;
	public float StartTime, Duration;
	public Vector3 Base, Speed;

	public Extrapolate( Extrapolation type, float startTime, float duration, Vector3 start, Vector3 speed )
	{
		Type = type;
		StartTime = startTime;
		Duration = duration;
		Base = start;
		Speed = speed;
	}

	/// <summary>Not moving, at a value.</summary>
	public static Extrapolate At( Vector3 value ) => new( Extrapolation.None, 0, 0, value, Vector3.Zero );

	public readonly bool IsMoving => Type != Extrapolation.None;

	public readonly Vector3 ValueAt( float time )
	{
		if ( time < StartTime )
			return Base;
		if ( (Type & Extrapolation.NoStop) == 0 && time > StartTime + Duration )
			time = StartTime + Duration;
		float f = Duration != 0 ? (time - StartTime) / Duration : 0;
		float seconds = Duration * 0.001f;
		switch ( Type & ~Extrapolation.NoStop )
		{
			case Extrapolation.Linear:
				return Base + Speed * ((time - StartTime) * 0.001f);
			case Extrapolation.AccelLinear:
				return Duration == 0 ? Base : Base + Speed * (f * f * 0.5f * seconds);
			case Extrapolation.DecelLinear:
				return Duration == 0 ? Base : Base + Speed * ((f - f * f * 0.5f) * seconds);
			case Extrapolation.AccelSine:
				return Duration == 0 ? Base : Base + Speed * ((1 - MathF.Cos( f * MathF.PI / 2 )) * seconds * SineScale);
			case Extrapolation.DecelSine:
				return Duration == 0 ? Base : Base + Speed * (MathF.Sin( f * MathF.PI / 2 ) * seconds * SineScale);
			default:
				return Base;
		}
	}

	/// <summary>How fast it's going at a time (units a second), as the game reports it.</summary>
	public readonly Vector3 SpeedAt( float time )
	{
		if ( time < StartTime || Duration == 0 )
			return Vector3.Zero;
		if ( (Type & Extrapolation.NoStop) == 0 && time > StartTime + Duration )
			return Vector3.Zero;
		float f = (time - StartTime) / Duration;
		return (Type & ~Extrapolation.NoStop) switch
		{
			Extrapolation.Linear => Speed,
			Extrapolation.AccelLinear => Speed * f,
			Extrapolation.DecelLinear => Speed * (1 - f),
			Extrapolation.AccelSine => Speed * MathF.Sin( f * MathF.PI / 2 ),
			Extrapolation.DecelSine => Speed * MathF.Cos( f * MathF.PI / 2 ),
			_ => Vector3.Zero,
		};
	}

	/// <summary>When it stops, or 0 if it doesn't (not moving, never stopping, or no duration).</summary>
	public readonly float EndTime => (Type & Extrapolation.NoStop) == 0 && Duration > 0 ? StartTime + Duration : 0;

	const float SineScale = 0.70710677f;
}

/// <summary>
/// An idMover's motion (<c>func_mover</c>), with none of the engine: where it is and how it's turned in what it's bound
/// to, and the script events that move it. <see cref="Doom3Mover"/> puts it on a GameObject. Everything is taken from
/// base gamex86.dll (addresses in each member); positions and angles are local to the bind master, as the game's are.
/// <para>
/// How it moves: a command (<c>move</c>, <c>rotateOnce</c>, ...) works out up to three stages, accelerating, steady and
/// decelerating, and starts the first as an <see cref="Extrapolate"/> from where it is now. Each frame the physics
/// evaluates the extrapolation, and when a stage's end time passes (previous frame &lt; end &lt;= this frame) the next
/// stage starts from there, at this frame's time. After the last, it's put exactly at its destination.
/// </para>
/// </summary>
public sealed class MoverMotion
{
	/// <summary>Game milliseconds per frame in the game's rounding of times: base gamex86.dll 0x100f39b0 rounds up to 16.</summary>
	public const int FrameMsec = 16;

	enum Command { None, Rotate, Move, Spline }

	enum Stage { Accelerating, Linear, Decelerating, Finished }

	struct Movement
	{
		public Stage Stage;
		public int Accel, Linear, Decel;
		public Vector3 Velocity;
	}

	/// <summary>Where it is, in what it's bound to.</summary>
	public Vector3 Origin { get; private set; }

	/// <summary>How it's turned, as pitch, yaw and roll in degrees, in what it's bound to.</summary>
	public Vector3 Angles { get; private set; }

	public Extrapolate LinearMotion { get; private set; }
	public Extrapolate AngularMotion { get; private set; }

	/// <summary>Game time now, in milliseconds: the last frame's, which commands start their stages at.</summary>
	public int Time { get; set; }

	/// <summary>Units a second, or 0 to use <see cref="MoveTime"/> instead (moves only; rotations always use the time).</summary>
	public float Speed { get; set; }

	/// <summary>Milliseconds a move or rotation takes, including accelerating and decelerating.</summary>
	public int MoveTime { get; set; } = 1000;

	public int AccelTime { get; set; }
	public int DecelTime { get; set; }

	public Vector3 DestPosition { get; private set; }
	public Vector3 DestAngles { get; private set; }

	/// <summary>Whether a script thread waits for the move or for the rotation to end.</summary>
	public bool MoveWaiting { get; private set; }
	public bool RotateWaiting { get; private set; }

	/// <summary>Told when a stage starts, with "accel", "move" or "decel", for the mover's sounds; and when it ends.</summary>
	public Action<string> StageStarted { get; set; }
	public Action Stopped { get; set; }

	/// <summary>A move (not a rotation) came to its end, after <see cref="Stopped"/>: what idMover::DoneMoving's overrides add (idElevator's, 0x10063770).</summary>
	public Action MoveDone { get; set; }

	/// <summary>Where the spline path drives it, if one does (<see cref="StartSpline"/>).</summary>
	public SplineMotion Spline { get; private set; }

	/// <summary>Whether a spline turns it to face along the path: on unless a script turns it off (idMover's constructor, 0x10060b19).</summary>
	public bool UseSplineAngles { get; set; } = true;

	Command lastCommand;
	Movement move, rotation;
	bool stopRotation;

	/// <summary>
	/// The stage before the current one of the same move or rotation, for a time between frames that falls before the
	/// current stage began (see <see cref="OriginAt"/>); null when the current stage is a command's first.
	/// </summary>
	Extrapolate? priorLinear, priorAngular;

	/// <param name="time">Game time now, in milliseconds.</param>
	public MoverMotion( Vector3 origin, Vector3 angles, int time )
	{
		Origin = origin;
		Angles = angles;
		Time = time;
		// idMover::Spawn (0x1005c200): its destination is where it starts, and it isn't moving.
		DestPosition = origin;
		DestAngles = angles;
		LinearMotion = Extrapolate.At( origin );
		AngularMotion = Extrapolate.At( angles );
	}

	/// <summary>Put it somewhere without moving it there (setOrigin, restorePosition, or something else moved it).</summary>
	/// <remarks>
	/// What the game's parametric physics does when an entity is placed while it moves wasn't checked; a moving one
	/// carries on from the new place (its curve shifted), a still one stays there.
	/// </remarks>
	public void Teleport( Vector3 origin, Vector3 angles )
	{
		(priorLinear, priorAngular) = (null, null);
		// idPhysics_Parametric::SetOrigin (0x1011abf0) makes the new place the curve's base and evaluates it again.
		var linear = LinearMotion;
		linear.Base = origin;
		LinearMotion = linear;
		var angular = AngularMotion;
		angular.Base = angles;
		AngularMotion = angular;
		Origin = LinearMotion.ValueAt( Time );
		Angles = AngularMotion.ValueAt( Time );
	}

	/// <summary>
	/// Run the physics for a frame: where it is at this time, then the next stage of anything whose stage ended since
	/// the last frame (idEntity::RunPhysics, 0x100246c0).
	/// </summary>
	public void Step( int time ) => Step( time, Time );

	/// <summary>
	/// Run the physics for a frame whose clock was already moved on to <paramref name="time"/> (commands given at the
	/// start of the frame, before the physics, as the trace tool's input is).
	/// </summary>
	public void Step( int time, int previous )
	{
		Time = time;
		if ( Spline is not null )
		{
			Origin = Spline.PositionAt( time );
			if ( UseSplineAngles )
				Angles = Spline.AnglesAt( time );
			else
				Angles = AngularMotion.ValueAt( time );
		}
		else
		{
			Origin = LinearMotion.ValueAt( time );
			Angles = AngularMotion.ValueAt( time );
		}

		float end = LinearEndTime;
		if ( previous < end && time >= end )
		{
			priorLinear = LinearMotion;
			ReachedPosition();
		}
		end = AngularMotion.EndTime;
		if ( previous < end && time >= end )
		{
			priorAngular = AngularMotion;
			ReachedAngles();
		}
	}

	float LinearEndTime => Spline is not null ? Spline.EndTime : LinearMotion.EndTime;

	/// <summary>Everything of it that changes as it moves, for a save (see <see cref="IDoom3Saved"/>).</summary>
	internal void KeepState( Doom3StateFields state )
	{
		Extrapolate Curve( string name, Extrapolate curve ) => new(
			(Extrapolation)state.Value( name, (int)curve.Type ), state.Value( $"{name}Start", curve.StartTime ), state.Value( $"{name}Duration", curve.Duration ),
			state.Value( $"{name}Base", curve.Base ), state.Value( $"{name}Speed", curve.Speed ) );
		Movement Stages( string name, Movement of ) => new()
		{
			Stage = (Stage)state.Value( name, (int)of.Stage ), Accel = state.Value( $"{name}Accel", of.Accel ), Linear = state.Value( $"{name}Linear", of.Linear ),
			Decel = state.Value( $"{name}Decel", of.Decel ), Velocity = state.Value( $"{name}Velocity", of.Velocity ),
		};

		Origin = state.Value( "origin", Origin );
		Angles = state.Value( "angles", Angles );
		Time = state.Value( "time", Time );
		Speed = state.Value( "speed", Speed );
		MoveTime = state.Value( "moveTime", MoveTime );
		AccelTime = state.Value( "accelTime", AccelTime );
		DecelTime = state.Value( "decelTime", DecelTime );
		DestPosition = state.Value( "destPosition", DestPosition );
		DestAngles = state.Value( "destAngles", DestAngles );
		MoveWaiting = state.Value( "moveWaiting", MoveWaiting );
		RotateWaiting = state.Value( "rotateWaiting", RotateWaiting );
		UseSplineAngles = state.Value( "useSplineAngles", UseSplineAngles );
		lastCommand = (Command)state.Value( "command", (int)lastCommand );
		LinearMotion = Curve( "linear", LinearMotion );
		AngularMotion = Curve( "angular", AngularMotion );
		// No curve's type is 0.
		var prior = Curve( "priorLinear", priorLinear ?? default );
		priorLinear = prior.Type == 0 ? null : prior;
		prior = Curve( "priorAngular", priorAngular ?? default );
		priorAngular = prior.Type == 0 ? null : prior;
		move = Stages( "move", move );
		rotation = Stages( "rotation", rotation );
		stopRotation = state.Value( "stopRotation", stopRotation );

		// The path's points rather than the entity it's from, which may be gone by now.
		var culture = System.Globalization.CultureInfo.InvariantCulture;
		var points = state.Value( "spline", Spline is null ? null : string.Join( ' ', Spline.Points.SelectMany( x => new[] { x.x, x.y, x.z } ).Select( x => x.ToString( "R", culture ) ) ) );
		var started = Spline?.Started ?? default;
		started = (state.Value( "splineTime", started.Time ), state.Value( "splineMoveTime", started.MoveTime ), state.Value( "splineAccelTime", started.AccelTime ), state.Value( "splineDecelTime", started.DecelTime ));
		if ( !state.IsReading )
			return;
		Spline = null;
		if ( points is null )
			return;
		Spline = SplineMotion.FromPoints( points.Split( ' ' ).Select( x => float.Parse( x, culture ) ).Chunk( 3 ).Select( x => new Vector3( x[0], x[1], x[2] ) ) );
		Spline.Start( started.Time, started.MoveTime, started.AccelTime, started.DecelTime );
	}

	/// <summary>
	/// Where it is at a game time between frames: on the stage's curve, and past the stage's end on at the speed the stage
	/// ends with, which is the speed the next stage (started at the next frame) starts with. Not the game's: for placing
	/// its collider at the physics' own steps, so that what stands on it is carried at an even speed.
	/// </summary>
	/// <remarks>
	/// A time before the current stage began (things are drawn up to two physics steps behind the game frames, see
	/// Doom3ScriptSystem's DrawTime) is on the stage before it, carried on to where this one starts. Held at the current
	/// stage's start instead, comm1's lift is drawn 6 units ahead for a frame where it goes into its deceleration, then
	/// stands still for one.
	/// </remarks>
	/// <param name="time">The game time, in milliseconds.</param>
	/// <param name="nextFrame">The time of the first game frame at or after a time (where the next stage starts).</param>
	public Vector3 OriginAt( float time, Func<float, float> nextFrame = null ) => Spline is not null ? Spline.PositionAt( (int)time )
		: time < LinearMotion.StartTime && priorLinear is { } prior ? Continue( prior, time, true, nextFrame )
		: Continue( LinearMotion, time, move.Stage != Stage.Finished, nextFrame );

	/// <summary>Its angles at a game time between frames, as <see cref="OriginAt"/>.</summary>
	public Vector3 AnglesAt( float time, Func<float, float> nextFrame = null ) => Spline is not null && UseSplineAngles ? Spline.AnglesAt( (int)time )
		: time < AngularMotion.StartTime && priorAngular is { } prior ? Continue( prior, time, true, nextFrame )
		: Continue( AngularMotion, time, rotation.Stage != Stage.Finished, nextFrame );

	/// <summary>How long before a stage's end <see cref="Continue"/> starts taking up the wait for the next stage.</summary>
	const float StageWindow = 100;

	/// <summary>
	/// The motion at a time, carried on past its end if another stage follows, else held there. The next stage starts at
	/// the first frame at or after the end, from where this one ended, so the motion waits there for up to a frame (16 ms).
	/// Carried straight on, it would be that far ahead of the next stage and fall back to it in one physics step (a step at
	/// a third less speed going into comm1's lift's deceleration, which leaves a rider in the air for 3 steps). With
	/// <paramref name="nextFrame"/> the wait is spread over the <see cref="StageWindow"/> before it (at most 14% less
	/// speed), so that it meets the next stage where it starts.
	/// </summary>
	static Vector3 Continue( Extrapolate motion, float time, bool more, Func<float, float> nextFrame )
	{
		float end = motion.EndTime;
		if ( end == 0 || !more )
			return motion.ValueAt( time );
		if ( nextFrame is not null )
		{
			float start = Math.Max( nextFrame( end ), end );
			float from = Math.Max( end - StageWindow, motion.StartTime );
			if ( time > from && start > end && start > from )
				time -= (start - end) * Math.Clamp( (time - from) / (start - from), 0, 1 );
		}
		if ( time <= end )
			return motion.ValueAt( time );
		return motion.ValueAt( end ) + motion.SpeedAt( end ) * ((time - end) * 0.001f);
	}

	/// <summary>
	/// Whether its position changes: on a curve, or on a spline that hasn't reached its end. A spline that ended stays where
	/// it ended (dhewm3, `review1\probe1`: origin and angles unchanged from the end tic on), so it isn't moving any more and
	/// isn't placed again each physics step.
	/// </summary>
	public bool IsMoving => LinearMotion.IsMoving || Spline is not null && !Spline.IsDoneAt( Time );

	/// <summary>
	/// The script's <c>isMoving</c> (0x1005b0c0): whether its position is on a curve. A spline isn't (its curve drives the
	/// position, not a linear extrapolation): dhewm3 gives 0 all through a spline and after it (`review1\probe1`, "SP" lines),
	/// and 1 for a move whose time rounds to 0, which never ends ("ZS", `review1\probe2`).
	/// </summary>
	public bool IsMovingForScript => LinearMotion.IsMoving;
	public bool IsRotating => AngularMotion.IsMoving;

	/// <summary>Times are rounded up to whole 16 ms frames (0x100f39b0).</summary>
	public static int FrameRound( int msec )
	{
		int t = msec + FrameMsec - 1;
		return t - t % FrameMsec;
	}

	/// <summary>Seconds to milliseconds as the time events do it: rounded to nearest with x87's fistp (0x1005af70).</summary>
	public static int Milliseconds( float seconds ) => (int)MathF.Round( seconds * 1000, MidpointRounding.ToEven );

	// ---- Moving ----

	/// <summary>Move to a place in what it's bound to (moveTo and moveToPos give the world one, made local).</summary>
	public void MoveTo( Vector3 destination )
	{
		DestPosition = destination;
		BeginMove();
	}

	/// <summary>
	/// <c>move( angle, distance )</c> (0x1005d470): from where it is, along the direction <see cref="MoveDirection"/>
	/// gives.
	/// </summary>
	public void Move( Vector3 direction, float distance ) => MoveTo( Origin + direction * distance );

	/// <summary>
	/// The direction <c>move</c> takes for an angle (0x1005c600), in what it's bound to. The angle is cut to a whole
	/// number first. UP -1 and DOWN -2 are straight up and down, and so are REL_UP -7 and REL_DOWN -8. LEFT -3, RIGHT -4,
	/// FORWARD -5 and BACK -6 turn its own yaw (+90, -90, 0, +180) and ignore its pitch and roll. REL_LEFT -9,
	/// REL_RIGHT -10, REL_FORWARD -11 and REL_BACK -12 are its own left, right, forward and back with all its angles.
	/// Any other angle is a yaw in the world, which <paramref name="worldToLocal"/> turns into what it's bound to.
	/// </summary>
	public Vector3 MoveDirection( float angle, Func<Vector3, Vector3> worldToLocal )
	{
		int which = (int)angle;
		var own = Angles;
		switch ( which )
		{
			case -1:
			case -7:
				return Vector3.Up;
			case -2:
			case -8:
				return Vector3.Down;
			case -3:
				return Forward( new Vector3( 0, own.y + 90, 0 ) );
			case -4:
				return Forward( new Vector3( 0, own.y - 90, 0 ) );
			case -5:
				return Forward( new Vector3( 0, own.y, 0 ) );
			case -6:
				return Forward( new Vector3( 0, own.y + 180, 0 ) );
			case -9:
				return -Right( own );
			case -10:
				return Right( own );
			case -11:
				return Forward( own );
			case -12:
				return -Forward( own );
			default:
				var world = Forward( new Vector3( 0, angle, 0 ) );
				return worldToLocal is null ? world : worldToLocal( world );
		}
	}

	/// <summary>idMover::BeginMove (0x1005cb80).</summary>
	void BeginMove()
	{
		lastCommand = Command.Move;
		priorLinear = null;
		// The game forgets which thread waited on the move here, so it would never wake; the mount wakes it instead.
		MoveWaiting = false;
		var delta = DestPosition - Origin;
		if ( delta == Vector3.Zero )
		{
			DoneMoving();
			return;
		}

		// Accelerating and decelerating are rounded to whole frames, and the move takes as much longer as they grew.
		int accel = FrameRound( AccelTime );
		MoveTime += accel - AccelTime;
		AccelTime = accel;
		int decel = FrameRound( DecelTime );
		MoveTime += decel - DecelTime;
		DecelTime = decel;

		// With a speed, the time is what covers the distance at that speed, the ramps counting half.
		if ( Speed != 0 )
		{
			float distance = delta.Length;
			float rampDistance = (accel + decel) * Speed * 0.0005f;
			MoveTime = rampDistance >= distance ? accel + decel : (int)((distance - rampDistance) / Speed * 1000 + (accel + decel));
		}
		MoveTime = FrameRound( MoveTime );

		move = Plan( delta, accel, decel );
		ReachedPosition();
	}

	/// <summary>
	/// The stages of a move or rotation over <paramref name="delta"/>: if the ramps are longer than the whole time,
	/// they're shrunk in proportion (the accelerating one rounded to frames); the steady velocity is what covers
	/// <paramref name="delta"/> with the ramps counting half (0x1005cdae / 0x1005d1fe).
	/// </summary>
	Movement Plan( Vector3 delta, int accel, int decel )
	{
		var stage = accel != 0 ? Stage.Accelerating : MoveTime <= decel ? Stage.Decelerating : Stage.Linear;
		if ( accel + decel > MoveTime )
		{
			int scaled = FrameRound( MoveTime * accel / (accel + decel) );
			decel = MoveTime - scaled;
			accel = scaled;
		}
		float scale = 1000f / (MoveTime - (accel + decel) * 0.5f);
		return new Movement
		{
			Stage = stage,
			Accel = accel,
			Linear = MoveTime - decel - accel,
			Decel = decel,
			Velocity = delta * scale,
		};
	}

	/// <summary>The next stage of a move (EV_ReachedPos, 0x1005ca20).</summary>
	void ReachedPosition()
	{
		StageStarted?.Invoke( move.Stage switch { Stage.Accelerating => "accel", Stage.Linear => "move", Stage.Decelerating => "decel", _ => null } );
		switch ( move.Stage )
		{
			case Stage.Accelerating:
				LinearMotion = new Extrapolate( Extrapolation.AccelLinear, Time, move.Accel, Origin, move.Velocity );
				move.Stage = move.Linear > 0 ? Stage.Linear : move.Decel <= 0 ? Stage.Finished : Stage.Decelerating;
				break;
			case Stage.Linear:
				LinearMotion = new Extrapolate( Extrapolation.Linear, Time, move.Linear, Origin, move.Velocity );
				move.Stage = move.Decel != 0 ? Stage.Decelerating : Stage.Finished;
				break;
			case Stage.Decelerating:
				LinearMotion = new Extrapolate( Extrapolation.DecelLinear, Time, move.Decel, Origin, move.Velocity );
				move.Stage = Stage.Finished;
				break;
			case Stage.Finished:
				DoneMoving();
				break;
		}
	}

	/// <summary>idMover::DoneMoving (0x1005adc0): put it at its destination, unless a spline drove it.</summary>
	void DoneMoving()
	{
		if ( lastCommand != Command.Spline )
		{
			LinearMotion = Extrapolate.At( DestPosition );
			Origin = DestPosition;
		}
		lastCommand = Command.None;
		MoveWaiting = false;
		Stopped?.Invoke();
		MoveDone?.Invoke();
	}

	/// <summary><c>stopMoving</c> (0x1005ada0): stays where it is now.</summary>
	public void StopMoving()
	{
		DestPosition = Origin;
		DoneMoving();
	}

	// ---- Rotating ----

	/// <summary><c>rotateOnce( angles )</c> (0x1005dbd0): turn by that much.</summary>
	public void RotateOnce( Vector3 angles )
	{
		if ( RotateWaiting )
			DoneRotating();
		DestAngles = Angles + angles;
		BeginRotation( true );
	}

	/// <summary>
	/// <c>rotate( angles )</c> (0x1005db00): turn at that many degrees a second. Without a deceleration it keeps
	/// turning; with one it stops after the move time. The destination is how far the steady speed goes in the move
	/// time less half the ramps (whole milliseconds, from the times as they were set).
	/// </summary>
	public void Rotate( Vector3 degreesPerSecond )
	{
		if ( RotateWaiting )
			DoneRotating();
		int msec = MoveTime - (AccelTime + DecelTime) / 2;
		DestAngles = Angles + degreesPerSecond * (msec * 0.001f);
		BeginRotation( false );
	}

	/// <summary><c>rotateTo( angles )</c> (0x1005dac0).</summary>
	public void RotateTo( Vector3 angles )
	{
		DestAngles = angles;
		BeginRotation( true );
	}

	/// <summary>
	/// <c>rotateUpTo( axis, angle )</c> (0x1005da40) and <c>rotateDownTo</c> (0x1005d9c0): turn one axis (0 pitch,
	/// 1 yaw, 2 roll) to an angle, going up (adding 360 if it's below where it is) or down (taking 360 off if it's above).
	/// The other axes go to where the last rotation was headed, not where it is.
	/// </summary>
	public void RotateAxisTo( int axis, float angle, bool up )
	{
		var dest = DestAngles;
		dest[axis] = angle;
		if ( up && angle < Angles[axis] )
			dest[axis] += 360;
		else if ( !up && angle > Angles[axis] )
			dest[axis] -= 360;
		DestAngles = dest;
		BeginRotation( true );
	}

	/// <summary>idMover::BeginRotation (0x1005d090). Rotations ignore <see cref="Speed"/>.</summary>
	void BeginRotation( bool stop )
	{
		priorAngular = null;
		lastCommand = Command.Rotate;
		RotateWaiting = false;
		if ( MoveTime == 0 )
			MoveTime = 1;
		var delta = DestAngles - Angles;
		if ( delta == Vector3.Zero )
		{
			DestAngles = Normalize360( DestAngles );
			AngularMotion = Extrapolate.At( DestAngles );
			Angles = DestAngles;
			stopRotation = false;
			DoneRotating();
			return;
		}

		int accel = FrameRound( AccelTime );
		MoveTime += accel - AccelTime;
		AccelTime = accel;
		int decel = FrameRound( DecelTime );
		MoveTime += decel - DecelTime;
		DecelTime = decel;
		MoveTime = FrameRound( MoveTime );

		rotation = Plan( delta, accel, decel );
		stopRotation = stop || rotation.Decel != 0;
		ReachedAngles();
	}

	/// <summary>The next stage of a rotation (EV_ReachedAng, 0x1005ce80).</summary>
	void ReachedAngles()
	{
		StageStarted?.Invoke( rotation.Stage switch { Stage.Accelerating => "accel", Stage.Linear => "move", Stage.Decelerating => "decel", _ => null } );
		switch ( rotation.Stage )
		{
			case Stage.Accelerating:
				AngularMotion = new Extrapolate( Extrapolation.AccelLinear, Time, rotation.Accel, Angles, rotation.Velocity );
				rotation.Stage = rotation.Linear > 0 ? Stage.Linear : rotation.Decel <= 0 ? Stage.Finished : Stage.Decelerating;
				break;
			case Stage.Linear:
				// Turning that doesn't stop goes on past its time.
				var type = !stopRotation && rotation.Decel == 0 ? Extrapolation.Linear | Extrapolation.NoStop : Extrapolation.Linear;
				AngularMotion = new Extrapolate( type, Time, rotation.Linear, Angles, rotation.Velocity );
				rotation.Stage = rotation.Decel != 0 ? Stage.Decelerating : Stage.Finished;
				break;
			case Stage.Decelerating:
				AngularMotion = new Extrapolate( Extrapolation.DecelLinear, Time, rotation.Decel, Angles, rotation.Velocity );
				rotation.Stage = Stage.Finished;
				break;
			case Stage.Finished:
				lastCommand = Command.None;
				if ( stopRotation )
				{
					DestAngles = Normalize360( DestAngles );
					AngularMotion = Extrapolate.At( DestAngles );
					Angles = DestAngles;
					stopRotation = false;
				}
				else if ( (AngularMotion.Type & ~Extrapolation.NoStop) == Extrapolation.AccelLinear )
				{
					// Only accelerated: carry on at the speed it reached.
					AngularMotion = new Extrapolate( Extrapolation.Linear | Extrapolation.NoStop, Time, 0, Angles, rotation.Velocity );
				}
				DoneRotating();
				break;
		}
	}

	/// <summary>idMover::DoneRotating (0x1005ae60).</summary>
	void DoneRotating()
	{
		lastCommand = Command.None;
		RotateWaiting = false;
		Stopped?.Invoke();
	}

	/// <summary><c>stopRotating</c> (0x1005ae20): stays turned as it is now (not normalised).</summary>
	public void StopRotating()
	{
		DestAngles = Angles;
		AngularMotion = Extrapolate.At( DestAngles );
		DoneRotating();
	}

	// ---- Bobbing and swaying ----

	/// <summary>
	/// <c>bob( speed, phase, depth )</c> (0x1005dc50): a decel-sine that never stops, starting at game time
	/// speed·phase seconds, lasting speed/2 seconds, at speed depth·2. Doesn't count as a command.
	/// </summary>
	public void Bob( float speed, float phase, Vector3 depth )
	{
		LinearMotion = new Extrapolate( Extrapolation.DecelSine | Extrapolation.NoStop, (int)(speed * phase * 1000), (int)(speed * 500), Origin, depth * 2 );
	}

	/// <summary>
	/// <c>sway( speed, phase, depth )</c> (0x1005dcd0): a decel-sine of the angles that never stops. With q =
	/// |depth|/speed it lasts q seconds from game time q·phase seconds, at speed depth/(0.70710677·q), so it swings
	/// exactly by depth each way.
	/// </summary>
	public void Sway( float speed, float phase, Vector3 depth )
	{
		float q = depth.Length / speed;
		float k = 1 / (0.70710677f * q);
		AngularMotion = new Extrapolate( Extrapolation.DecelSine | Extrapolation.NoStop, (int)(q * phase * 1000), (int)(1000 * q), Angles, depth * k );
	}

	/// <summary>
	/// Set up a func_bobbing (idBobber spawn, 0x10060100): a decel-sine of the position that never stops, from game time
	/// phase seconds, lasting speed/2 seconds, at speed 2·height along the axis.
	/// </summary>
	public void StartBobbing( float speed, float phase, Vector3 height )
	{
		LinearMotion = new Extrapolate( Extrapolation.DecelSine | Extrapolation.NoStop, (int)(phase * 1000), (int)(speed * 500), Origin, height * 2 );
	}

	/// <summary>
	/// Set up a func_pendulum (idPendulum spawn, 0x100603e0): a decel-sine of the roll that never stops, from game time
	/// phase seconds, lasting 0.5/frequency seconds, at 2·speed degrees a second.
	/// </summary>
	public void StartSwinging( float speed, float phase, float frequency )
	{
		AngularMotion = new Extrapolate( Extrapolation.DecelSine | Extrapolation.NoStop, (int)(phase * 1000), (int)(500 / frequency), Angles, new Vector3( 0, 0, speed * 2 ) );
	}

	// ---- Splines ----

	/// <summary>
	/// <c>startSpline( path )</c> (0x100612c0): follow a curve over the move time. If the ramps are longer than the time
	/// they become half of it each (not rounded to frames, and kept). The curve's points are spread evenly over the
	/// time from now.
	/// </summary>
	public void StartSpline( SplineMotion spline )
	{
		if ( spline is null )
			return;
		lastCommand = Command.Spline;
		MoveWaiting = false;
		if ( AccelTime + DecelTime > MoveTime )
		{
			AccelTime = MoveTime / 2;
			DecelTime = MoveTime - AccelTime;
		}
		move = new Movement { Stage = Stage.Finished, Accel = AccelTime, Decel = DecelTime, Linear = MoveTime };
		spline.Start( Time, MoveTime, AccelTime, DecelTime );
		Spline = spline;
		LinearMotion = Extrapolate.At( DestPosition );
	}

	/// <summary><c>stopSpline</c> (0x1005deb0): drop the curve; it stays where it is.</summary>
	public void StopSpline()
	{
		Spline = null;
		LinearMotion = Extrapolate.At( Origin );
	}

	/// <summary>
	/// <c>removeInitialSplineAngles</c> (0x1005de30): the angles become minus those of the curve's direction at its
	/// start.
	/// </summary>
	public void RemoveInitialSplineAngles()
	{
		if ( Spline is null )
			return;
		AngularMotion = Extrapolate.At( -Spline.InitialAngles );
	}

	// ---- Waiting ----

	/// <summary>
	/// What <c>sys.waitFor</c> does to a mover (its script callback, 0x1005ad10): it waits for whichever its last
	/// command was, a rotation or a move (or spline), if nothing waits on that yet, and the command is then forgotten,
	/// so a second waitFor returns at once. Gives whether the thread has to wait.
	/// </summary>
	public bool StartWaiting()
	{
		if ( lastCommand == Command.Rotate && !RotateWaiting )
		{
			lastCommand = Command.None;
			RotateWaiting = true;
			return true;
		}
		if ( lastCommand is Command.Move or Command.Spline && !MoveWaiting )
		{
			lastCommand = Command.None;
			MoveWaiting = true;
			return true;
		}
		return false;
	}

	public bool IsWaitedOn => MoveWaiting || RotateWaiting;

	// ---- Angles ----

	/// <summary>idAngles::Normalize360 (0x1014a960): each angle into [0, 360).</summary>
	public static Vector3 Normalize360( Vector3 a )
	{
		for ( int i = 0; i < 3; i++ )
		{
			float v = a[i];
			if ( v >= 360 || v < 0 )
			{
				v -= MathF.Floor( v / 360 ) * 360;
				if ( v >= 360 )
					v -= 360;
				if ( v < 0 )
					v += 360;
			}
			a[i] = v;
		}
		return a;
	}

	/// <summary>The way angles face (pitch down positive), as s&amp;box's and the game's rotation keys agree.</summary>
	public static Vector3 Forward( Vector3 angles )
	{
		float p = angles.x * MathF.PI / 180, y = angles.y * MathF.PI / 180;
		return new Vector3( MathF.Cos( p ) * MathF.Cos( y ), MathF.Cos( p ) * MathF.Sin( y ), -MathF.Sin( p ) );
	}

	/// <summary>Their right, assumed to be the usual Quake convention (as <c>angToRight</c> in the runtime).</summary>
	public static Vector3 Right( Vector3 angles ) => Scripting.ScriptRuntime.AngleVectors( angles ).Right;
}
