using IdTech4.Scripting;
using Sandbox.Diagnostics;

namespace IdTech4;

// How an actor flies (idAI's FlyMove, 0x100bb900 in base gamex86.dll): by a speed that's steered to where it goes, sways and
// seeks a height by its enemy's eyes, whatever it plays meanwhile. Its body leans into that.
public sealed partial class Doom3Actor
{
	static readonly ProfileScope ScopeFly = new( "Doom3Actor.Fly" );

	/// <summary>How far ahead it looks as it steers, in seconds, and which share of its speed the air takes in one (0x100ad9a0, 0x100adae0).</summary>
	const float SteersAhead = 0.3f, AirDrag = 0.15f;

	/// <summary>How long it keeps off its way once it was stopped on it, in milliseconds (0x100bbc61).</summary>
	const int StoppedTime = 500;

	/// <summary>How high over the enemy's eyes it flies (<c>fly_offset</c>, <c>setFlyOffset</c>; whole there, +0x11A0).</summary>
	int flyOffset;

	/// <summary>How strongly it's steered, and how it sways: how much, and how fast up and down and from side to side (+0x1194 on).</summary>
	float flySeekScale, flyBobStrength, flyBobUp, flyBobAside;

	/// <summary>How far it leans over and up or down at its full speed, and at most; and the joint that does, or null for all of it.</summary>
	float flyRoll, flyRollMax, flyPitch, flyPitchMax;
	string tiltJoint;

	/// <summary>Until when it goes by no way, having been stopped (+0xFC0).</summary>
	int stoppedUntil;

	/// <summary>Whether the direction that it wanders in also leads up (1) or down (-1), as <see cref="CanFly"/> found last.</summary>
	float wanderUp;

	/// <summary>How fast it goes, in all directions.</summary>
	Vector3 Velocity
	{
		get => lastVelocity.WithZ( -fallSpeed );
		set => (lastVelocity, fallSpeed) = (value.WithZ( 0 ), -value.z);
	}

	/// <summary>0x100bcd9d on.</summary>
	void SetUpFly()
	{
		flyOffset = Whole( "fly_offset" );
		flySeekScale = Number( "fly_seek_scale", 4 );
		flyBobStrength = Number( "fly_bob_strength", 50 );
		flyBobUp = Number( "fly_bob_horz", 2.7f );
		flyBobAside = Number( "fly_bob_vert", 2 );
	}

	/// <summary>A frame of flying.</summary>
	void Fly( int now )
	{
		using var profile = ScopeFly.Start();
		if ( move.Command != MoveCommand.None && HasReached( move.Destination, move.Command ) )
			StopMove( MoveStatus.Done );
		var velocity = Velocity;
		// Straight on, it keeps the speed that its script gave it.
		if ( move.Command != MoveCommand.ToPositionDirect )
		{
			var goal = WorldPosition;
			if ( move.Command is MoveCommand.Slide or MoveCommand.ToEnemyHeight )
				goal = move.Destination;
			else if ( NextPlace( now, out goal ) && !ignoresObstacles )
				goal = GoRound( goal, now ).WithZ( goal.z );
			if ( move.Speed != 0 )
				velocity += Steer( velocity, goal ) * flySeekScale;
			if ( flyBobStrength != 0 )
			{
				float t = (now + Entity.Number * 497) * 0.001f;
				var way = Rotation.FromYaw( yaw );
				velocity += (Vector3.Up * MathF.Sin( t * flyBobUp ) + way.Left * MathF.Sin( t * flyBobAside )) * (flyBobStrength * FrameSeconds);
			}
			if ( EnemyObject is not null && move.Command != MoveCommand.ToPosition )
				velocity += Rise( velocity, goal );
			velocity -= velocity * (AirDrag * FrameSeconds);
			float speed = velocity.Length;
			if ( speed > 0 )
			{
				float wanted = MathF.Max( speed + (move.Speed - speed) * FrameSeconds, 0 );
				velocity *= (move.Speed != 0 ? MathF.Min( wanted, move.Speed ) : wanted) / speed;
			}
		}

		// 0x100b21b0
		if ( move.Command == MoveCommand.FaceEnemy && enemy is not null )
			TurnToward( enemyAt );
		else if ( move.Command == MoveCommand.FaceEntity && Doom3EntityEvents.ObjectOf( move.Goal ) is { IsValid: true } faced )
			TurnToward( faced.WorldPosition );
		else if ( move.Speed > 0 && velocity.WithZ( 0 ).LengthSquared > 0.1f )
			idealYaw = MathF.Atan2( velocity.y, velocity.x ).RadianToDegree();
		Turn( now );
		if ( tiltJoint is null )
		{
			Lean( 1 );
			WorldRotation = Rotation.From( leanPitch, yaw, leanRoll );
		}

		var from = WorldPosition;
		var to = Glide( from, ref velocity, out var stopper, out bool stops );
		Velocity = velocity;
		if ( to != from )
			WorldPosition = to;
		if ( HurtByTouch() )
			stops = false;
		else if ( LooseOf( stopper ) is { } loose && loose.Components.Get<Rigidbody>() is { MotionEnabled: true } && !IsSomebody( loose ) )
			Kick( Rotation.FromYaw( yaw ).Forward, kickForce, loose );
		else if ( stops )
		{
			stoppedUntil = now + StoppedTime;
			SetFlag( blockedField, true );
		}
		if ( to != from )
			Doom3Actors.Get( Scene ).TouchedBy( this );
	}

	/// <summary>How its speed changes in a frame for it to come to a place, by where it's soon to be (0x100ad9a0).</summary>
	Vector3 Steer( Vector3 velocity, Vector3 to ) => (to - (WorldPosition + velocity * SteersAhead)) * FrameSeconds;

	/// <summary>
	/// What brings it to the height that it fights at (0x100b7fd0): down, where it could go down to its goal from here, else so
	/// far over its enemy's eyes, or as near as there's room for.
	/// </summary>
	Vector3 Rise( Vector3 velocity, Vector3 goal )
	{
		var at = WorldPosition;
		if ( at.z > goal.z )
		{
			var end = FlightTo( goal, goal.WithZ( at.z + 128 ) - at, out _ );
			if ( end.z < at.z )
				return Vector3.Up * Steer( velocity, end ).z;
		}
		var level = at.WithZ( enemyAt.z + enemyEyes.z + flyOffset );
		return Steer( velocity, Sweep( at, level, walksPast ).At );
	}

	/// <summary>
	/// A frame's way at a speed, along what's in it (idPhysics_Monster's SlideMove, 0x101167b0), which takes from the speed
	/// what goes into that. Stopped is one that comes up against three things in one frame.
	/// </summary>
	Vector3 Glide( Vector3 from, ref Vector3 velocity, out GameObject stopper, out bool stops )
	{
		stopper = null;
		stops = false;
		if ( !clips )
			return from + velocity * FrameSeconds;
		for ( int i = 0; i < 3; i++ )
		{
			var contact = Sweep( from, from + velocity * FrameSeconds, walksPast );
			from = contact.At;
			if ( !contact.Hit )
				return from;
			stopper = contact.Object;
			velocity = Along( velocity, contact.Normal );
		}
		stops = true;
		return from;
	}

	/// <summary>What's left of a speed that something facing so takes the rest of.</summary>
	static Vector3 Along( Vector3 velocity, Vector3 face )
	{
		float into = Vector3.Dot( velocity, face );
		return velocity - face * (into < 0 ? into * 1.001f : into / 1.001f);
	}

	/// <summary>
	/// Where it would get to if it flew that far from a place (PredictPath, 0x100c77a0), and what ended that early: the first
	/// thing in its way that's neither a floor to slide along nor low enough to step onto. On a map with areas it's kept in
	/// those (0x100c7460), which are for a wider one than a lost soul is.
	/// </summary>
	Vector3 FlightTo( Vector3 from, Vector3 by, out GameObject blocker )
	{
		// How far off a face of the areas it's kept.
		const float Gap = 0.03f;
		var areas = Doom3Navigation.Get( Scene )?.AllAreasOf( areasName );
		blocker = null;
		var (at, left) = (from, by);
		for ( int i = 0; i < 5; i++ )
		{
			var contact = Reach( at, at + left );
			if ( !contact.Hit )
				return contact.At;
			if ( contact.Normal.z <= MinFloorCosine )
			{
				var raised = Reach( at, at + Vector3.Up * StepHeight ).At;
				var over = Reach( raised, raised + left ).At;
				var onto = Reach( over, over + Vector3.Down * StepHeight );
				if ( !onto.Hit || onto.Normal.z < MinFloorCosine || onto.At.DistanceSquared( from ) - 0.1f < contact.At.DistanceSquared( from ) )
				{
					blocker = contact.Object ?? Scene;
					return contact.At;
				}
				contact = onto;
			}
			at = contact.At;
			left = Along( left, contact.Normal );
			if ( Vector3.Dot( left.WithZ( 0 ), by.WithZ( 0 ) ) < 0 )
				break;
		}
		blocker = Scene;
		return at;

		Contact Reach( Vector3 start, Vector3 end )
		{
			var contact = Sweep( start, end, walksPast );
			return areas?.Trace( start, contact.At, out var face ) is { } share and < 1
				? new Contact( true, Vector3.Lerp( start, contact.At, share ) + face * Gap, face, null, null ) : contact;
		}
	}

	/// <summary>
	/// Whether it could go 48 units one way, if need be further down or up (StepDirection, 0x100b03f0), or comes to who it goes
	/// to there. <see cref="wanderUp"/> says which.
	/// </summary>
	bool CanFly( float direction )
	{
		var by = Rotation.FromYaw( direction ).Forward * 48;
		var at = WorldPosition;
		wanderUp = 0;
		if ( IsFree( at ) )
			return true;
		wanderUp = -1;
		if ( IsFree( FlightTo( at, Vector3.Down * 1024, out _ ) ) )
			return true;
		wanderUp = 1;
		float ceiling = FlightTo( at, Vector3.Up * 256, out _ ).z;
		for ( float up = MathF.Min( at.z + 64, ceiling ); ; up = MathF.Min( up + 64, ceiling ) )
		{
			if ( IsFree( at.WithZ( up ) ) )
				return true;
			if ( up >= ceiling )
				return false;
		}

		bool IsFree( Vector3 from )
		{
			FlightTo( from, by, out var blocker );
			return blocker is null || move.Command is MoveCommand.ToEnemy or MoveCommand.ToEntity && IsPartOf( blocker, Doom3EntityEvents.ObjectOf( move.Goal ) );
		}
	}

	// ---- Its ways

	/// <summary>How high over a floor it takes the way there that somebody on foot would, where there's room.</summary>
	const float FlightHeight = 40;

	/// <summary>
	/// The corners of a way that it can fly: through the map's areas, whose files say where that is. Elsewhere straight there,
	/// or over the way that one on foot would go; where there's none, such as onto a roof, it finds its own (see
	/// <see cref="CanFly"/>), as the game has it do on a map without areas.
	/// </summary>
	Doom3Navigation.Answer FindFlight( Doom3Navigation navigation, Vector3 to, List<Vector3> corners )
	{
		if ( navigation.AllAreasOf( areasName ) is { } areas )
			return navigation.Find( areas, Box.Maxs.x, WorldPosition, to, corners, true );
		corners.Clear();
		var straight = Sweep( WorldPosition, to, walksPast );
		if ( !straight.Hit || LooseOf( straight.Object ) is not null )
		{
			corners.Add( to );
			return Doom3Navigation.Answer.Way;
		}
		if ( FloorBelow( WorldPosition ) is not { } start || FloorBelow( to ) is not { } end || navigation.Find( start, end, corners ) != Doom3Navigation.Answer.Way )
			return Doom3Navigation.Answer.NoMesh;
		navigation.MakeRoom( start, corners, Box.Maxs.x );
		for ( int i = 0; i < corners.Count - 1; i++ )
			corners[i] = Sweep( corners[i] + Vector3.Up, corners[i] + Vector3.Up * FlightHeight, walksPast ).At;
		corners[^1] = to;
		return Doom3Navigation.Answer.Way;
	}

	Vector3? FloorBelow( Vector3 at )
	{
		var hit = Scene.Trace.Ray( at + Vector3.Up, at + Vector3.Down * 1024 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( fallsPast ).Run();
		return hit.Hit && !hit.StartedSolid ? hit.EndPosition : null;
	}

	/// <summary>
	/// Where it goes for its enemy: from where that can be reached up to its own height by the enemy's eyes, or as far as
	/// there's room (0x100b2b16).
	/// </summary>
	Vector3 OverEnemy( Vector3 place ) => FlightTo( place, Vector3.Up * (enemyEyes.z + flyOffset), out _ );

	/// <summary>To the height that it fights at, where it is (0x100afc20); only for one that flies and has an enemy.</summary>
	bool MoveToEnemyHeight()
	{
		if ( moveType != MoveType.Fly || EnemyObject is not { } go )
			return NotFound();
		Go( MoveCommand.ToEnemyHeight, move.Destination.WithZ( enemyAt.z + (EyesOf( go ).z - go.WorldPosition.z) + flyOffset ), enemy );
		SetFlag( forwardField, false );
		move.Speed = 0;
		return true;
	}

	// ---- How it leans: by a joint on every machine (PlaceLook), or all of it on the host

	/// <summary>Where it was in the last frame that <see cref="Lean"/> ran in, for the machines that aren't told its speed.</summary>
	Vector3 leansFrom;

	/// <summary>How far it leans, up or down and to the side.</summary>
	float leanPitch, leanRoll;

	void SetUpLean()
	{
		flyRoll = Number( "fly_roll_scale", 90 );
		flyRollMax = Number( "fly_roll_max", 60 );
		flyPitch = Number( "fly_pitch_scale", 45 );
		flyPitchMax = Number( "fly_pitch_max", 30 );
		flySpeed = Number( "fly_speed", 100 );
		tiltJoint = Key( "bone_flytilt" ) is { Length: > 0 } joint ? joint : null;
		leansFrom = WorldPosition;
	}

	/// <summary>So many frames of leaning into its speed (0x100b1bd0).</summary>
	void Lean( int frames )
	{
		// Only the host knows how fast it goes; it's seen by the others.
		var velocity = script is not null ? Velocity : (WorldPosition - leansFrom) / (frames * FrameSeconds);
		leansFrom = WorldPosition;
		float roll = 0, pitch = 0;
		if ( velocity.Length >= 5 && flySpeed > 0 )
		{
			roll = Math.Clamp( -Vector3.Dot( velocity, Rotation.FromYaw( WorldRotation.Yaw() ).Left ) * flyRoll / flySpeed, -flyRollMax, flyRollMax );
			pitch = Math.Clamp( -velocity.z * flyPitch / flySpeed, -flyPitchMax, flyPitchMax );
		}
		float kept = MathF.Pow( 0.95f, frames );
		(leanPitch, leanRoll) = (leanPitch * kept + pitch * (1 - kept), leanRoll * kept + roll * (1 - kept));
	}
}
