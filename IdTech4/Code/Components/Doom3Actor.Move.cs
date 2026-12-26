using IdTech4.Actors;
using IdTech4.Formats;
using IdTech4.Scripting;
using Sandbox.Diagnostics;

namespace IdTech4;

// Where an actor goes and how it gets there: the moves that its scripts have it make, the way there, and its steps, which are
// as far as its animations take it (idAI's AnimMove, 0x100baa30 in base gamex86.dll).
public sealed partial class Doom3Actor
{
	/// <summary>What it's doing with itself (moveCommand, +0xF74).</summary>
	enum MoveCommand
	{
		None, FaceEnemy, FaceEntity,
		ToEnemy, ToEnemyHeight, ToEntity, OutOfRange, ToAttackPosition, ToCover, ToPosition, ToPositionDirect, Slide, Wander,
	}

	/// <summary>A move (idMoveState, +0xF70 to +0xFD8): times in the game's milliseconds.</summary>
	struct ActorMove
	{
		public MoveCommand Command;
		public MoveStatus Status;
		public Vector3 Destination, Direction;
		public ScriptEntity Goal;

		/// <summary>Where <see cref="Goal"/> was when <see cref="Destination"/> was last worked out from it.</summary>
		public Vector3? GoalAt;
		public int Started, Duration;
		public float Range;

		/// <summary>How fast one that flies goes at most (+0xFB0), 0 for one that isn't to get anywhere.</summary>
		public float Speed;

		/// <summary>Which way it wanders, and until when it keeps to it.</summary>
		public float WanderYaw;
		public int NextWander;

		/// <summary>The animation of <c>moveToAttackPosition</c>.</summary>
		public string Animation;
	}

	/// <summary>A way that was looked for, and how far along it it has got.</summary>
	sealed class Way
	{
		public readonly List<Vector3> Corners = [];
		public Doom3Navigation.Answer Answer;
		public Vector3 To, Before;
		public int At, Made = int.MinValue / 2;
	}

	/// <summary>How high it steps, how steep a floor may be, and how far down one may be to walk on (idPhysics_Monster's, and the areas').</summary>
	internal const float StepHeight = 18, MinFloorCosine = 0.7f, MaxDrop = 64;

	/// <summary>How far it keeps from what it's stopped by.</summary>
	const float WallGap = 0.125f;

	/// <summary>Farther down than anything in a map is: no entity of the games' maps is more than 152736 units from the middle.</summary>
	const float WorldExtent = 1 << 18;

	/// <summary>How soon a way is looked for again when who it goes to has moved, and when nothing has changed.</summary>
	const int WayAgeMoved = 250, WayAge = 1500;

	static readonly ProfileScope ScopeMove = new( "Doom3Actor.Move" );

	/// <summary>Which of the map's areas it goes by (<c>use_aas</c>).</summary>
	string areasName;

	/// <summary>What it walks past, though not anybody or anything else.</summary>
	static readonly string[] walksPast = ["trigger", "ragdoll", MapBuilder.PlayerClipTag, "debris", ItemPrefabLoader.Tag];

	ActorMove move, savedMove;
	readonly Way moveWay = new(), enemyWay = new();
	readonly List<Vector3> triedWay = [];

	/// <summary>What stops it that isn't the world (+0xFC4).</summary>
	GameObject obstacle;

	/// <summary>Which side it's going round something by, or 0, and until when.</summary>
	float roundYaw;
	int roundUntil, nextLook;

	/// <summary>Where it last got on from, and when (+0xFC8), and what makes it think itself stuck (0x100b0c00).</summary>
	Vector3 lastMoveOrigin;
	int lastMoveTime;
	float blockedRadius = -1, kickForce;
	int blockedMoveTime = 750, blockedAttackTime = 750;

	/// <summary>When it last attacked (+0x11CC).</summary>
	int lastAttackTime;

	bool allowsMovement = true, ignoresObstacles;

	/// <summary>How fast it went in the last frame, and still does in the air.</summary>
	Vector3 lastVelocity;

	/// <summary><c>animTurn</c>'s angle, how much of it is left to turn, and where it faced (+0x106C).</summary>
	float animTurnAngles, animTurnAmount, animTurnYaw;

	internal float Height => Box.Maxs.z;

	/// <summary>What stops it, for traces: its command and status, where it goes, and what's in the way.</summary>
	internal (int Command, Vector3 Destination, GameObject Obstacle, int Corners) TracedMove => ((int)move.Command, move.Destination, obstacle, moveWay.Corners.Count);

	void SetUpMove()
	{
		blockedRadius = Number( "blockedRadius", -1 );
		blockedMoveTime = Whole( "blockedMoveTime", 750 );
		blockedAttackTime = Whole( "blockedAttackTime", 750 );
		kickForce = Number( "kick_force", 4096 );
		SetUpFly();
		ignoresObstacles = Whole( "ignore_obstacles" ) != 0;
		areasName = Key( "use_aas" );
	}

	/// <summary>Its move is over (0x100af970).</summary>
	void StopMove( MoveStatus status )
	{
		move = new ActorMove { Status = status, Destination = WorldPosition, WanderYaw = move.WanderYaw };
		roundUntil = 0;
		lastMoveTime = Scripts?.EventTime ?? 0;
		SetFlag( moveDoneField, true );
		SetFlag( forwardField, false );
		SetFlag( unreachableField, false );
		SetFlag( obstacleField, false );
		SetFlag( blockedField, false );
	}

	/// <summary>It can't get there, which its script is told (StopMove( 4 ) and AI_DEST_UNREACHABLE).</summary>
	bool Unreachable()
	{
		StopMove( MoveStatus.DestinationUnreachable );
		SetFlag( unreachableField, true );
		return false;
	}

	bool NotFound()
	{
		StopMove( MoveStatus.DestinationNotFound );
		return false;
	}

	/// <summary>On its way.</summary>
	bool Go( MoveCommand command, Vector3 to, ScriptEntity goal = null )
	{
		if ( move.Command != command )
		{
			move.Started = Scripts.EventTime;
			move.NextWander = 0;
		}
		(move.Command, move.Destination, move.Goal, move.Status, move.Speed) = (command, to, goal, MoveStatus.Moving, flySpeed);
		SetFlag( moveDoneField, false );
		SetFlag( unreachableField, false );
		SetFlag( forwardField, true );
		return true;
	}

	/// <summary>Whether it's where it was going (ReachedPos, 0x100af370): next to who it goes to, or as good as on the spot.</summary>
	bool HasReached( Vector3 place, MoveCommand command )
	{
		var at = WorldPosition;
		if ( moveType == MoveType.Slide )
			return IsWithin( 4 );
		if ( command is not (MoveCommand.ToEnemy or MoveCommand.ToEntity) )
			return IsWithin( 16 );
		var box = Box;
		return MathF.Abs( place.x - at.x ) <= box.Maxs.x + 8 && MathF.Abs( place.y - at.y ) <= box.Maxs.y + 8 && place.z + 8 >= at.z + box.Mins.z && place.z - 8 <= at.z + box.Maxs.z;

		bool IsWithin( float across ) => MathF.Abs( place.x - at.x ) < across && MathF.Abs( place.y - at.y ) < across && place.z > at.z - 8 && place.z < at.z + 64;
	}

	// ---- Its ways

	/// <summary>
	/// The way to a place, looked for again only now and then: at once for the first, soon after the place has moved, else
	/// seldom. So who chases somebody asks some four times a second, and no more than a few ask again in one frame.
	/// </summary>
	Doom3Navigation.Answer FindWay( Way way, Vector3 to )
	{
		int now = Scripts.EventTime, age = now - way.Made;
		bool isNew = age is < 0 or > WayAge * 4;
		bool isDue = isNew || age >= WayAge || age >= WayAgeMoved && !way.To.AlmostEqual( to, 24 );
		if ( isDue && (isNew || Doom3Actors.Get( Scene ).MaySearch()) )
		{
			way.Answer = FindWayTo( to, way.Corners );
			(way.To, way.Before, way.At, way.Made) = (to, WorldPosition, 0, now);
		}
		return way.Answer;
	}

	/// <summary>The corners of a way from where it stands that there's room for it on.</summary>
	Doom3Navigation.Answer FindWayTo( Vector3 to, List<Vector3> corners ) =>
		moveType == MoveType.Fly && Doom3Navigation.Get( Scene ) is { } navigation ? FindFlight( navigation, to, corners ) : FindWay( WorldPosition, to, corners );

	/// <summary>The same from anywhere on a floor.</summary>
	Doom3Navigation.Answer FindWay( Vector3 from, Vector3 to, List<Vector3> corners )
	{
		if ( Doom3Navigation.Get( Scene ) is not { } navigation )
			return Doom3Navigation.Answer.NoMesh;
		if ( navigation.AreasOf( areasName ) is { } areas )
			return navigation.Find( areas, Box.Maxs.x, from, to, corners );
		var answer = navigation.Find( from, to, corners );
		if ( answer == Doom3Navigation.Answer.Way )
			navigation.MakeRoom( from, corners, Box.Maxs.x );
		return answer;
	}

	/// <summary>Whether it could walk somewhere now; without a navmesh it's taken to, as the game does without areas.</summary>
	bool CanReach( Vector3 to )
	{
		if ( move.Command == MoveCommand.ToEnemy )
			return FindWay( enemyWay, to ) != Doom3Navigation.Answer.NoWay;
		return FindWayTo( to, triedWay ) != Doom3Navigation.Answer.NoWay;
	}

	/// <summary>How far it is to walk somewhere, or null for no way there.</summary>
	float? WayLength( Vector3 to )
	{
		var answer = FindWayTo( to, triedWay );
		if ( answer == Doom3Navigation.Answer.NoWay )
			return null;
		if ( answer == Doom3Navigation.Answer.NoMesh )
			return WorldPosition.Distance( to );
		return LengthOf( WorldPosition, triedWay );
	}

	static float LengthOf( Vector3 from, List<Vector3> corners )
	{
		float length = 0;
		foreach ( var corner in corners )
		{
			length += from.Distance( corner );
			from = corner;
		}
		return length;
	}

	/// <summary>The next corner of a way. One is behind it once it's near it, or has gone past the line across the way there.</summary>
	Vector3 NextCorner( Way way, Vector3 to )
	{
		// One that flies has to be as high as the corner is too, and swings past it.
		bool flies = moveType == MoveType.Fly;
		float level = flies ? 1 : 0, near = flies ? 24 : 12;
		var at = WorldPosition.WithZ( WorldPosition.z * level );
		while ( way.At < way.Corners.Count - 1 )
		{
			var corner = way.Corners[way.At].WithZ( way.Corners[way.At].z * level );
			if ( corner.DistanceSquared( at ) > near * near && Vector3.Dot( at - corner, corner - way.Before.WithZ( way.Before.z * level ) ) < 0 )
				break;
			way.Before = way.Corners[way.At++];
		}
		return way.At < way.Corners.Count - 1 ? way.Corners[way.At] : to;
	}

	// ---- The moves

	/// <summary>
	/// To its enemy, as far as it knows where that is (0x100b6f20). Asked for again on the way, it's still that move.
	/// </summary>
	bool MoveToEnemy()
	{
		if ( EnemyObject is not { } go )
			return NotFound();
		if ( HasReached( enemyGoal, MoveCommand.ToEnemy ) )
		{
			if ( !HasReached( enemyAt, MoveCommand.ToEnemy ) || !SeesEnemy )
				return Unreachable();
			StopMove( MoveStatus.Done );
			return true;
		}
		switch ( FindWay( enemyWay, enemyGoal ) )
		{
			case Doom3Navigation.Answer.NoWay:
				return Unreachable();
			case Doom3Navigation.Answer.NoMesh when move.Command == MoveCommand.ToEnemy:
				return false;
			case Doom3Navigation.Answer.NoMesh when !NewWanderDirection( enemyGoal ):
				return Unreachable();
		}
		return Go( MoveCommand.ToEnemy, enemyGoal, enemy );
	}

	/// <summary>To somebody or something, wherever they go (0x100b7180).</summary>
	bool MoveToEntity( ScriptEntity to )
	{
		if ( Doom3EntityEvents.ObjectOf( to ) is not { IsValid: true } go )
			return NotFound();
		var place = move.Command == MoveCommand.ToEntity && move.Goal == to && move.GoalAt == go.WorldPosition ? move.Destination
			: moveType == MoveType.Fly ? go.WorldPosition : FloorUnder( go ) ?? go.WorldPosition;
		if ( HasReached( place, MoveCommand.ToEntity ) )
		{
			StopMove( MoveStatus.Done );
			return true;
		}
		var answer = FindWay( moveWay, place );
		if ( answer == Doom3Navigation.Answer.NoWay || answer == Doom3Navigation.Answer.NoMesh && move.Command != MoveCommand.ToEntity && !NewWanderDirection( place ) )
			return Unreachable();
		Go( MoveCommand.ToEntity, place, to );
		move.GoalAt = go.WorldPosition;
		return true;
	}

	/// <summary>To a place (0x100b76e0).</summary>
	bool MoveToPosition( Vector3 to, MoveCommand command = MoveCommand.ToPosition, ScriptEntity goal = null )
	{
		if ( HasReached( to, command ) )
		{
			StopMove( MoveStatus.Done );
			return true;
		}
		// Not one that was looked for on the way somewhere else.
		if ( move.Command != command )
			moveWay.Made = int.MinValue / 2;
		var answer = FindWay( moveWay, to );
		if ( answer == Doom3Navigation.Answer.NoWay || answer == Doom3Navigation.Answer.NoMesh && !NewWanderDirection( to ) )
			return Unreachable();
		return Go( command, to, goal );
	}

	/// <summary>Straight to a place, whatever is in between (0x100afa60).</summary>
	bool MoveDirectly( Vector3 to )
	{
		if ( HasReached( to, MoveCommand.ToPositionDirect ) )
		{
			StopMove( MoveStatus.Done );
			return true;
		}
		return Go( MoveCommand.ToPositionDirect, to );
	}

	/// <summary>Further than so far from somebody (0x100b7450), from where it last knew its enemy to be.</summary>
	bool MoveOutOfRange( ScriptEntity from, float range )
	{
		if ( Doom3EntityEvents.ObjectOf( from ) is not { IsValid: true } go )
			return Unreachable();
		var away = from == enemy ? enemyAt : go.WorldPosition;
		bool found = Doom3Navigation.Get( Scene ).FindPlace( WorldPosition, range * 2 + 256, x => x.DistanceSquared( away ) > range * range, FindWayTo, out var place );
		if ( !found || !MoveToPosition( place, MoveCommand.OutOfRange, from ) )
			return Unreachable();
		move.Range = range;
		return true;
	}

	/// <summary>
	/// To where it could hit somebody from with an attack (0x100afd10), which starts where the animation launches it.
	/// </summary>
	bool MoveToAttackPosition( ScriptEntity whom, string animation )
	{
		if ( Doom3EntityEvents.ObjectOf( whom ) is not { IsValid: true } go )
			return Unreachable();
		var target = whom == enemy ? enemyAt : go.WorldPosition;
		var launch = bodyAnimator.Find( animation ) is > 0 and var clip ? bodyModel.LaunchOffset( clip ) : Vector3.Zero;
		bool found = Doom3Navigation.Get( Scene ).FindPlace( WorldPosition, 1024, Hits, FindWayTo, out var place );
		if ( !found )
			return Unreachable();
		// Where it stands already is a move too, that's over in the next frame: only this one doesn't ask whether it's there (0x100afed1).
		if ( HasReached( place, MoveCommand.ToAttackPosition ) )
			Go( MoveCommand.ToAttackPosition, place, whom );
		else if ( !MoveToPosition( place, MoveCommand.ToAttackPosition, whom ) )
			return Unreachable();
		move.Animation = animation;
		return true;

		bool Hits( Vector3 from )
		{
			var way = target - from;
			return Aim( from + Rotation.FromYaw( MathF.Atan2( way.y, way.x ).RadianToDegree() ) * launch, go, out _ );
		}
	}

	/// <summary>
	/// To where somebody at a place couldn't see it (0x100affd0): in an area that nothing of theirs is in sight of, not just
	/// behind something (0x100ae460). Where the scene has no areas, behind something will do.
	/// </summary>
	bool MoveToCover( ScriptEntity from, Vector3 at )
	{
		if ( Doom3EntityEvents.ObjectOf( from ) is not { IsValid: true } go )
			return Unreachable();
		var eyes = at + (from == enemy ? enemyEyes : EyesOf( go ) - go.WorldPosition);
		var hides = Doom3Actors.Get( Scene ).HiddenFrom( at ) ?? (x => !IsClear( eyes, x + Vector3.Up * eyeHeight, go ));
		bool found = Doom3Navigation.Get( Scene ).FindPlace( WorldPosition, 2048, hides, FindWayTo, out var place );
		return found && MoveToPosition( place, MoveCommand.ToCover, from ) || Unreachable();
	}

	/// <summary>Moved to a place in so many seconds, whatever it plays meanwhile (0x100b0200).</summary>
	void SlideTo( Vector3 to, float seconds )
	{
		StopMove( MoveStatus.Done );
		int now = Scripts.EventTime;
		(move.Command, move.Destination, move.Status, move.Started, move.Duration) = (MoveCommand.Slide, to, MoveStatus.Moving, now, Math.Max( (int)(seconds * 1000), 1 ));
		move.Direction = (to - WorldPosition) / (move.Duration * 0.001f);
		if ( moveType != MoveType.Fly )
			move.Direction.z = 0;
		move.Speed = move.Direction.Length;
		SetFlag( moveDoneField, false );
		SetFlag( unreachableField, false );
	}

	/// <summary>About, as it comes (0x100b7880).</summary>
	bool WanderAround()
	{
		StopMove( MoveStatus.Done );
		var ahead = WorldPosition + Rotation.FromYaw( yaw ).Forward * 256;
		return NewWanderDirection( ahead ) ? Go( MoveCommand.Wander, ahead ) : Unreachable();
	}

	/// <summary>Goes on with what <c>saveMove</c> put away (0x100c1ba0).</summary>
	void RestoreMove()
	{
		var saved = savedMove;
		switch ( saved.Command )
		{
			case MoveCommand.None: StopMove( saved.Status ); break;
			case MoveCommand.FaceEnemy: Face( MoveCommand.FaceEnemy, null ); break;
			case MoveCommand.FaceEntity: Face( MoveCommand.FaceEntity, saved.Goal ); break;
			case MoveCommand.ToEnemy: MoveToEnemy(); break;
			case MoveCommand.ToEnemyHeight: MoveToEnemyHeight(); break;
			case MoveCommand.ToEntity: MoveToEntity( saved.Goal ); break;
			case MoveCommand.OutOfRange: MoveOutOfRange( saved.Goal, saved.Range ); break;
			case MoveCommand.ToAttackPosition: MoveToAttackPosition( saved.Goal, saved.Animation ); break;
			case MoveCommand.ToCover: MoveToCover( saved.Goal, enemyAt ); break;
			case MoveCommand.ToPosition: MoveToPosition( saved.Destination ); break;
			case MoveCommand.ToPositionDirect: MoveDirectly( saved.Destination ); break;
			case MoveCommand.Slide: SlideTo( saved.Destination, saved.Duration * 0.001f ); break;
			case MoveCommand.Wander: WanderAround(); break;
		}
	}

	/// <summary>What scripts ask of its legs.</summary>
	bool TryCallMove( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			case "moveStatus":
				c.Return( (float)move.Status );
				return true;
			case "stopMove":
				StopMove( MoveStatus.Done );
				return true;
			// 0x100c0620. These forget the last move first, unless it's the same.
			case "moveToEnemy":
				Forget( MoveCommand.ToEnemy );
				MoveToEnemy();
				return true;
			// 0x100bf1d0
			case "moveToEnemyHeight":
				Forget( MoveCommand.ToEnemyHeight );
				MoveToEnemyHeight();
				return true;
			case "moveToEntity":
				Forget( MoveCommand.ToEntity );
				MoveToEntity( c.Entity( 0 ) );
				return true;
			case "moveOutOfRange":
				MoveOutOfRange( c.Entity( 0 ), c.Float( 1 ) );
				return true;
			case "moveToAttackPosition":
				MoveToAttackPosition( c.Entity( 0 ), c.String( 1 ) );
				return true;
			case "moveToCover":
				MoveToCover( enemy, enemyAt );
				return true;
			case "moveToPosition":
				MoveToPosition( c.Vector( 0 ) );
				return true;
			case "slideTo":
				SlideTo( c.Vector( 0 ), c.Float( 1 ) );
				return true;
			case "wander":
				WanderAround();
				return true;
			// 0x100bf330: until there's no move any more, those that only face somebody included (0x100ad800).
			case "waitMove":
				if ( move.Command != MoveCommand.None )
					c.Thread?.WaitUntilIdle( Entity.Script );
				return true;
			// 0x100c1b80
			case "saveMove":
				savedMove = move;
				return true;
			case "restoreMove":
				RestoreMove();
				return true;
			// 0x100c2660
			case "getObstacle":
				c.Return( obstacle.IsValid() ? Doom3Actors.Get( Scene ).EntityOf( obstacle ) : null );
				return true;
			// 0x100c2510
			case "kickObstacles":
			{
				var kicked = Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } named ? named : obstacle;
				Kick( kicked.IsValid() ? (kicked.WorldPosition - WorldPosition).Normal : Rotation.FromYaw( yaw ).Forward, c.Float( 1 ), kicked );
				return true;
			}
			// 0x100c2770
			case "canReachPosition":
				c.Return( CanReach( c.Vector( 0 ) ) );
				return true;
			// 0x100c2820
			case "canReachEntity":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } wanted && FloorUnder( wanted ) is { } stands && CanReach( stands ) );
				return true;
			// 0x100c2930
			case "canReachEnemy":
				c.Return( EnemyObject is { } fought && StandsAt( fought, false ) is { } below && CanReach( below ) );
				return true;
			// 0x100c2a20
			case "getReachableEntityPosition":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } there ? FloorUnder( there ) ?? Vector3.Zero : Vector3.Zero );
				return true;
			// 0x100c1590
			case "testAnimMove":
				c.Return( MovementOf( c.String( 0 ) ) is { } ahead && CanGo( Rotation.FromYaw( idealYaw ) * ahead, exactly: true ) );
				return true;
			// 0x100c1280
			case "testAnimMoveTowardEnemy":
				c.Return( EnemyObject is not null && MovementOf( c.String( 0 ) ) is { } toward && CanGo( Rotation.FromYaw( YawTo( enemyAt ) ) * toward, exactly: true ) );
				return true;
			// 0x100c1810
			case "testMoveToPosition":
				c.Return( CanGo( c.Vector( 0 ) - WorldPosition, exactly: true ) );
				return true;
			// 0x100bf6c0
			case "allowMovement":
				allowsMovement = c.Bool( 0 );
				return true;
			case "animTurn":
				AnimTurn( c.Float( 0 ) );
				return true;
			// 0x100bf780: what it's on its way with goes at the new speed too, unless that's another one.
			case "setFlySpeed":
				if ( move.Speed == flySpeed )
					move.Speed = c.Float( 0 );
				flySpeed = c.Float( 0 );
				return true;
			// 0x100bf7c0, 0x100bf7d0
			case "setFlyOffset":
				flyOffset = (int)c.Float( 0 );
				return true;
			case "clearFlyOffset":
				flyOffset = Whole( "fly_offset" );
				return true;
		}
		return false;

		void Forget( MoveCommand unless )
		{
			if ( move.Command != unless )
				StopMove( MoveStatus.DestinationNotFound );
		}
	}

	/// <summary>How far an animation takes it from beginning to end.</summary>
	Vector3? MovementOf( string animation )
	{
		if ( bodyAnimator.Find( animation ) is > 0 and var clip )
			return bodyAnimator.Clips[clip - 1].Movement;
		Log.Warning( $"Doom 3: missing '{animation}' animation on '{Entity.EntityName}'" );
		return null;
	}

	// ---- One frame of it

	/// <summary>A game frame of turning and moving, whatever its script has it do.</summary>
	void Move( int now, int previous )
	{
		using var profile = ScopeMove.Start();
		SetFlag( blockedField, false );
		if ( move.Command < MoveCommand.ToEnemy )
			(lastMoveOrigin, lastMoveTime) = (Vector3.Zero, now);
		obstacle = null;
		if ( moveType == MoveType.Fly && !Entity.IsBound )
		{
			Fly( now );
			return;
		}
		switch ( move.Command )
		{
			case MoveCommand.FaceEnemy when enemy is not null:
				TurnToward( enemyAt );
				break;
			case MoveCommand.FaceEntity when Doom3EntityEvents.ObjectOf( move.Goal ) is { IsValid: true } faced:
				TurnToward( faced.WorldPosition );
				break;
			default:
				if ( NextPlace( now, out var place ) )
					TurnToward( move.Command == MoveCommand.Wander || ignoresObstacles ? place : GoRound( place, now ) );
				break;
		}
		// One that slides turns the way it gets instead (0x100bb5f7), so it isn't led round what's in its way.
		var slide = moveType == MoveType.Slide && !Entity.IsBound && move.Command != MoveCommand.Slide ? SlideBy() : Vector3.Zero;
		Turn( now );
		// Those that stay where they are only turn.
		if ( moveType == MoveType.Static || Entity.IsBound )
		{
			(fallSpeed, lastVelocity) = (0, Vector3.Zero);
			return;
		}

		var by = Vector3.Zero;
		if ( move.Command == MoveCommand.Slide )
		{
			int left = move.Started + move.Duration - now;
			by = move.Destination - move.Direction * (Math.Max( left, 0 ) * 0.001f) - WorldPosition;
			if ( left <= 0 )
				StopMove( MoveStatus.Done );
		}
		else if ( moveType == MoveType.Slide )
			by = slide;
		else if ( allowsMovement )
		{
			by = Rotation.FromYaw( yaw ) * bodyAnimator.MovementBetween( previous, now, bodyModel.RootChannel );
			// Not past where it's going (0x100bacb1).
			if ( move.Command == MoveCommand.ToPosition && (move.Destination - WorldPosition).WithZ( 0 ) is var rest && by.WithZ( 0 ).LengthSquared >= rest.LengthSquared )
				by = rest.WithZ( by.z );
		}

		var from = WorldPosition;
		Walk( by );
		if ( obstacle.IsValid() && obstacle.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors ) is { MotionEnabled: true } && !IsSomebody( obstacle ) )
			Kick( Rotation.FromYaw( yaw ).Forward, kickForce, obstacle );
		HurtByTouch();
		PushWithBody();
		CheckBlocked( now );
		SetFlag( onGroundField, onGround );
		// 0x100baf39
		if ( WorldPosition != from )
			Doom3Actors.Get( Scene ).TouchedBy( this );
	}

	/// <summary>
	/// Whether it hasn't got on for a while though it wants to (BlockedFailSafe, 0x100b0c00), by which its script tries
	/// something else.
	/// </summary>
	void CheckBlocked( int now )
	{
		if ( blockedRadius < 0 )
			return;
		if ( !onGround || enemy is null || WorldPosition.DistanceSquared( lastMoveOrigin ) >= blockedRadius * blockedRadius )
			(lastMoveOrigin, lastMoveTime) = (WorldPosition, now);
		if ( lastMoveTime >= now - blockedMoveTime || lastAttackTime >= now - blockedAttackTime )
			return;
		SetFlag( blockedField, true );
		lastMoveTime = now;
	}

	/// <summary>
	/// Where it heads for in this frame, if it goes anywhere (GetMovePos, 0x100b79e0): the next corner of its way; without a
	/// way or a mesh, whichever direction it can go in that's the most toward where it wants to be.
	/// </summary>
	bool NextPlace( int now, out Vector3 place )
	{
		place = WorldPosition;
		if ( move.Command == MoveCommand.ToEntity && (!MoveToEntity( move.Goal ) || move.Command != MoveCommand.ToEntity) )
			return false;
		switch ( move.Command )
		{
			case MoveCommand.None or MoveCommand.FaceEnemy or MoveCommand.FaceEntity or MoveCommand.Slide:
				return false;
			case MoveCommand.Wander:
				move.Destination = WorldPosition + Rotation.FromYaw( yaw ).Forward * 256;
				break;
			default:
				if ( !HasReached( move.Destination, move.Command ) )
					break;
				StopMove( MoveStatus.Done );
				return false;
		}
		move.Status = MoveStatus.Moving;
		if ( move.Command == MoveCommand.ToPositionDirect )
		{
			place = move.Destination;
			return true;
		}
		if ( move.Command != MoveCommand.Wander && now >= stoppedUntil )
		{
			var way = move.Command == MoveCommand.ToEnemy ? enemyWay : moveWay;
			// While its enemy can't be reached the way kept is one to where it is, not to the nearest it could be.
			// One that flies goes over its enemy at the end of that way.
			var to = moveType == MoveType.Fly && move.Command == MoveCommand.ToEnemy ? enemyGoal : move.Destination;
			if ( way == enemyWay && way.Answer == Doom3Navigation.Answer.NoWay && !way.To.AlmostEqual( to, 24 ) )
				way = moveWay;
			var answer = FindWay( way, to );
			if ( answer == Doom3Navigation.Answer.Way )
			{
				move.NextWander = 0;
				if ( way != moveWay || move.Command != MoveCommand.ToEnemy )
					SetFlag( unreachableField, false );
				place = NextCorner( way, move.Destination );
				return true;
			}
			if ( answer == Doom3Navigation.Answer.NoWay )
				SetFlag( unreachableField, true );
		}
		if ( (now > move.NextWander || !CanGo( move.WanderYaw )) && !NewWanderDirection( move.Destination ) )
			return Unreachable();
		place = WorldPosition + Rotation.FromYaw( move.WanderYaw ).Forward * 2048;
		if ( moveType == MoveType.Fly )
			place.z += wanderUp * 2048;
		return true;
	}

	/// <summary>
	/// A direction to try for half a second to a second (NewWanderDir, 0x100b07c0): straight for the place by eighths of a
	/// turn, else along either axis toward it, else as it was going, else any that's free, and back only as the last.
	/// </summary>
	bool NewWanderDirection( Vector3 to )
	{
		var random = Random.Shared;
		move.NextWander = Scripts.EventTime + 500 + (int)(random.NextSingle() * 500);
		float old = MathX.NormalizeDegrees( MathF.Round( yaw / 45 ) * 45 ), back = MathX.NormalizeDegrees( old - 180 );
		var way = to - WorldPosition;
		const float None = -1;
		float across = way.x > 10 ? 0 : way.x < -10 ? 180 : None, along = way.y < -10 ? 270 : way.y > 10 ? 90 : None;
		if ( across != None && along != None )
		{
			float diagonal = across == 0 ? along == 90 ? 45 : 315 : along == 90 ? 135 : 225;
			if ( diagonal != back && Try( diagonal ) )
				return true;
		}
		if ( random.Next( 256 ) > 200 || MathF.Abs( way.y ) > MathF.Abs( way.x ) )
			(across, along) = (along, across);
		if ( across != None && across != back && Try( across ) || along != None && along != back && Try( along ) || Try( old ) )
			return true;
		bool ascends = random.Next( 2 ) == 0;
		for ( int i = 0; i < 8; i++ )
		{
			float any = (ascends ? i : 7 - i) * 45;
			if ( any != back && Try( any ) )
				return true;
		}
		return Try( back );

		bool Try( float direction )
		{
			if ( !CanGo( direction ) )
				return false;
			move.WanderYaw = direction;
			return true;
		}
	}

	/// <summary>Whether it could go 48 units one way (StepDirection, 0x100b03f0), up to who it goes to at most.</summary>
	bool CanGo( float direction, bool byAreas = true ) => moveType == MoveType.Fly ? CanFly( direction ) :
		CanGo( Rotation.FromYaw( direction ).Forward * 48, move.Command is MoveCommand.ToEnemy or MoveCommand.ToEntity ? Doom3EntityEvents.ObjectOf( move.Goal ) : null, byAreas );

	/// <summary>
	/// Whether it could go so far in one move without being stopped or coming to a drop (PredictPath, 0x100c77a0). By a ledge
	/// of the map, or outside where its kind can be, it can't go anywhere: who wanders stops there, before a turn takes it over.
	/// </summary>
	/// <remarks>
	/// To the game a wall that it can't walk up is in its way however it slides along it (0x100e15d8 in d3xp). Asked by
	/// scripts it's so here (<paramref name="exactly"/>): the helltime hunter's dodge along a step isn't one. Who looks for a
	/// way on may be turned a little: a wall that only takes a tenth of it doesn't count.
	/// </remarks>
	bool CanGo( Vector3 by, GameObject except = null, bool byAreas = true, bool exactly = false )
	{
		var to = Step( WorldPosition, by.WithZ( 0 ), out var stopper );
		if ( IsPartOf( stopper, except ) )
			return true;
		if ( byAreas && moveType != MoveType.Fly && Doom3Navigation.Get( Scene )?.Allows( areasName, WorldPosition, by.WithZ( 0 ) ) == false )
			return false;
		if ( exactly ? (to - WorldPosition - by).WithZ( 0 ).LengthSquared > 1 : (to - WorldPosition).WithZ( 0 ).LengthSquared < by.WithZ( 0 ).LengthSquared * 0.9f )
			return false;
		return moveType == MoveType.Fly || !hasGravity || Sweep( to, to + Vector3.Down * MaxDrop, fallsPast ).Hit;
	}

	// ---- What's in its way

	/// <summary>
	/// Round whoever or whatever stands in the way that isn't part of the map (0x100b16a0): past the side that's free, and
	/// for a moment on the same one. With none free it goes on and is stopped, which its status says. The game works out a
	/// path round all that's near (0x100c8610); this looks at eight directions.
	/// </summary>
	Vector3 GoRound( Vector3 place, int now )
	{
		const float Ahead = 48;
		var at = WorldPosition;
		var way = (place - at).WithZ( 0 );
		float distance = way.Length;
		if ( distance < 1 )
			return place;
		if ( now < nextLook )
			return now < roundUntil ? at + Rotation.FromYaw( roundYaw ).Forward * Ahead : place;
		// Not each frame: it doesn't get far in one, and everyone looks at another time.
		nextLook = now + 64;
		SetFlag( obstacleField, false );
		var blocker = Blocker( way / distance, MathF.Min( Ahead, distance ) );
		if ( blocker is null )
		{
			roundUntil = 0;
			return place;
		}
		SetFlag( obstacleField, true );
		float ahead = MathF.Atan2( way.y, way.x ).RadianToDegree();
		float side = now < roundUntil && new Angles( 0, roundYaw - ahead, 0 ).Normal.yaw < 0 ? -1 : 1;
		foreach ( float turn in stackalloc float[] { 30 * side, 60 * side, 90 * side, -30 * side, -60 * side, -90 * side } )
		{
			var direction = Rotation.FromYaw( ahead + turn ).Forward;
			// The areas aren't asked: the way it's on may well lead along a ledge.
			if ( Blocker( direction, Ahead ) is not null || !CanGo( ahead + turn, false ) )
				continue;
			(roundYaw, roundUntil) = (ahead + turn, now + 300);
			return at + direction * Ahead;
		}
		roundUntil = 0;
		obstacle = blocker;
		move.Status = blocker == EnemyObject ? MoveStatus.BlockedByEnemy
			: IsSomebody( blocker ) ? MoveStatus.BlockedByMonster : MoveStatus.BlockedByObject;
		return place;
	}

	/// <summary>Who or what that's loose is so near in a direction, other than who it's going to.</summary>
	GameObject Blocker( Vector3 direction, float distance )
	{
		var up = Vector3.Up * StepHeight;
		var box = Box;
		box = new BBox( box.Mins, box.Maxs.WithZ( MathF.Max( box.Maxs.z - StepHeight, box.Mins.z + 1 ) ) );
		var hit = Scene.Trace.Box( box, WorldPosition + up, WorldPosition + up + direction * distance ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( walksPast ).Run();
		if ( !hit.Hit && !hit.StartedSolid || LooseOf( hit.GameObject ) is not { } loose )
			return null;
		return move.Command is MoveCommand.ToEnemy or MoveCommand.ToEntity && loose == Doom3EntityEvents.ObjectOf( move.Goal ) ? null : loose;
	}

	/// <summary>The actor, player, NPC or loose thing that something is part of, or null for the map and its doors.</summary>
	static GameObject LooseOf( GameObject go )
	{
		if ( !go.IsValid() )
			return null;
		if ( go.Components.GetInAncestorsOrSelf<Doom3Actor>() is { } actor )
			return actor.GameObject;
		if ( Doom3Entity.PlayerOf( go ) is { } player )
			return player.GameObject;
		return go.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is { } npc ? npc.GameObject
			: go.Components.GetInAncestorsOrSelf<Rigidbody>() is { MotionEnabled: true } body ? body.GameObject : null;
	}

	static bool IsSomebody( GameObject go ) => go.IsValid() && (Doom3Entity.PlayerOf( go ) is not null || go.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is not null);

	/// <summary>
	/// Pushes the loose things in front of it away (KickObstacles, 0x100aedb0), and one in particular wherever it is: the
	/// force is a speed there, as it's multiplied by their mass. Never players, NPCs or other actors.
	/// </summary>
	void Kick( Vector3 direction, float force, GameObject always )
	{
		var box = Box.Translate( WorldPosition );
		var ahead = direction * 32;
		var reach = new BBox( Vector3.Min( box.Mins, box.Mins + ahead ), Vector3.Max( box.Maxs, box.Maxs + ahead ) );
		var kicked = new HashSet<Rigidbody>();
		if ( always.IsValid() && always.Components.GetInAncestorsOrSelf<Rigidbody>() is { } first )
			kicked.Add( first );
		foreach ( var go in Scene.FindInPhysics( reach ) )
			if ( go.Components.GetInAncestorsOrSelf<Rigidbody>() is { } body )
				kicked.Add( body );
		foreach ( var body in kicked )
		{
			if ( !body.MotionEnabled || body.IsProxy || IsSomebody( body.GameObject ) || body.Components.GetInAncestorsOrSelf<Doom3Actor>() is not null
				|| body.GameObject.Tags.Has( "ragdoll" ) )
				continue;
			var away = (body.WorldPosition - WorldPosition).Normal + Vector3.Random * 0.1f;
			body.Velocity += away.Normal * force;
		}
	}

	// ---- Its steps

	/// <summary>What stopped a sweep of its box (or what it was inside of already), where it got to and which way what stopped it faces.</summary>
	readonly record struct Contact( bool Hit, Vector3 At, Vector3 Normal, GameObject Object, string Surface, bool IsInside = false );

	/// <summary>
	/// Its box moved as far as it goes, a little short of what stops it. Who or what it's in already only stops it from
	/// getting further in: nobody is left stuck in anybody.
	/// </summary>
	Contact Sweep( Vector3 from, Vector3 to, string[] past, bool namesSurface = false )
	{
		var by = to - from;
		bool isUpright = by.x == 0 && by.y == 0;
		var box = Box;
		var trace = Scene.Trace.Box( box, from, to ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( past );
		if ( IsBig )
			trace = trace.WithoutTags( "npc", "player" );
		if ( owner is not null && Doom3EntityEvents.ObjectOf( owner ) is { IsValid: true } master )
			trace = trace.IgnoreGameObjectHierarchy( master );
		var hit = trace.Run();
		// Those it's in don't count as tries: among several it would run out of them, and go through a floor.
		for ( int tries = 0, others = 0; hit.StartedSolid && tries < 4 && others < 32; )
		{
			if ( LooseOf( hit.GameObject ) is { } loose )
			{
				var toward = (loose.WorldPosition - from).WithZ( 0 );
				if ( Vector3.Dot( toward, by ) > 0 )
					return new Contact( true, from, -toward.Normal, loose, null );
				trace = trace.IgnoreGameObjectHierarchy( loose );
				others++;
				hit = trace.Run();
				continue;
			}
			tries++;
			if ( !isUpright && box == Box && BesideWall( from, trace.WithoutTags( "npc", "player" ) ) is { } beside )
			{
				// Along a wall it gets as near as touching it, which already counts as inside.
				(from, to) = (beside, beside + by);
				trace = trace.FromTo( from, to );
			}
			else
			{
				// Deeper than that, as one that's put with its head in a ceiling: a smaller box, so that it gets out. Up or down
				// it stays as high as it is, to stand where it does, and touching walls it's first hardly narrower: it may drop
				// through a shaft just as wide as it is (alphalabs2's trites).
				var less = !isUpright ? new Vector3( 2 ) : box == Box ? new Vector3( 0.125f, 0.125f, 0 ) : new Vector3( 2, 2, 0 );
				box = new BBox( box.Mins + less, box.Maxs - less );
				trace = trace.Size( box );
			}
			hit = trace.Run();
		}
		// Going down, only what's at its feet holds it: a web or a duct's ceiling higher up its box counts as what it's in
		// here, and the game's one-sided faces let it through that way (dhewm3: alphalabs4's trites that hang in webs).
		if ( hit.StartedSolid && isUpright && by.z < 0 )
			hit = trace.Size( new BBox( box.Mins, box.Maxs.WithZ( box.Mins.z + 1 ) ) ).Run();
		// Nor does what it's far in from the side: then what's under its middle holds it (alphalabs2's trite in a pipe).
		var feet = box.Center.WithZ( box.Mins.z );
		if ( hit.StartedSolid && isUpright && by.z < 0 )
			hit = trace.Size( new BBox( feet - new Vector3( 4, 4, 0 ), feet + new Vector3( 4, 4, 1 ) ) ).Run();
		// In the floor itself: it stands where it is.
		if ( hit.StartedSolid && isUpright )
			return new Contact( true, from, Vector3.Up, hit.GameObject, namesSurface ? Doom3Surfaces.TypeOf( hit ) : null, true );
		float share = hit.Hit && !hit.StartedSolid ? hit.Fraction : 1;
		var normal = hit.Normal;
		var stopper = hit.GameObject;
		if ( Doom3Navigation.Get( Scene )?.Map is { IsValid: true } map && map.Clips.Sweep( Box, from, to, out var face ) is var clipped && clipped < share )
			(share, normal, stopper) = (clipped, face, map.GameObject);
		if ( share >= 1 )
			return new Contact( false, to, default, null, null );
		float closing = -Vector3.Dot( by, normal );
		float gap = isUpright ? FloorGap : WallGap;
		if ( closing > 0 )
			share = MathF.Max( share - gap / closing, 0 );
		return new Contact( true, from + by * share, normal, stopper, namesSurface ? Doom3Surfaces.TypeOf( hit ) : null );
	}

	/// <summary>
	/// The nearest place, up to 2 units away, where its box is out of the wall or door that it touches, or the floor or ceiling
	/// if it flies; null for none.
	/// </summary>
	Vector3? BesideWall( Vector3 at, SceneTrace trace )
	{
		int levels = moveType == MoveType.Fly ? 3 : 1;
		for ( float far = WallGap; far <= 2; far *= 4 )
			for ( int level = 0; level < levels; level++ )
				for ( int i = level == 0 ? 1 : 0; i <= 8; i++ )
				{
					// First the four that a wall mostly faces, then those out of a corner. In several directions at once it's as far in each.
					var way = i == 0 ? default : i <= 4 ? Rotation.FromYaw( (i - 1) * 90 ).Forward : new Vector3( i is 5 or 6 ? 1 : -1, i is 5 or 7 ? 1 : -1, 0 );
					var beside = at + way.WithZ( level switch { 1 => 1, 2 => -1, _ => 0 } ) * far;
					if ( !trace.FromTo( beside, beside ).Run().StartedSolid )
						return beside;
				}
		var above = at + Vector3.Up * WallGap;
		return trace.FromTo( above, above ).Run().StartedSolid ? null : above;
	}

	/// <summary>Along what it's stopped by, at most round two corners (idPhysics_Monster's SlideMove, 0x101167b0).</summary>
	Vector3 SlideAlong( Vector3 from, Vector3 by, out GameObject stopper )
	{
		stopper = null;
		var wanted = by;
		for ( int i = 0; i < 3 && !by.IsNearlyZero( 0.001f ); i++ )
		{
			var contact = Sweep( from, from + by, walksPast );
			by -= contact.At - from;
			from = contact.At;
			if ( !contact.Hit )
				return from;
			// What it can walk up doesn't stop it.
			if ( contact.Normal.z < MinFloorCosine )
				stopper = contact.Object;
			// Walking, it isn't pushed up what's too steep: with no speed of its own up or down, nothing would bring it back.
			var face = wanted.z == 0 && contact.Normal.z is > 0 and < MinFloorCosine ? contact.Normal.WithZ( 0 ).Normal : contact.Normal;
			by -= face * (Vector3.Dot( by, face ) * 1.001f);
			if ( Vector3.Dot( by, wanted ) <= 0 )
				return from;
		}
		return from;
	}

	/// <summary>
	/// A step (StepMove, 0x101169e0): straight on, else, unless it's somebody that stops it, up to a step's height, on and
	/// down again, if that gets it further and onto a floor.
	/// </summary>
	Vector3 Step( Vector3 from, Vector3 by, out GameObject stopper )
	{
		var straight = SlideAlong( from, by, out stopper );
		if ( stopper is null || IsSomebody( stopper ) )
			return straight;
		var up = Sweep( from, from + Vector3.Up * StepHeight, walksPast ).At;
		var over = SlideAlong( up, by, out var above );
		var down = Sweep( over, over + Vector3.Down * (up.z - from.z + StepHeight), walksPast );
		if ( !down.Hit || down.Normal.z < MinFloorCosine || (over - from).WithZ( 0 ).LengthSquared <= (straight - from).WithZ( 0 ).LengthSquared + 0.0001f )
			return straight;
		stopper = above;
		return down.At;
	}

	/// <summary>
	/// A frame of going so far, on the floor or in the air, and riding on what it stands on (idPhysics_Monster's Evaluate,
	/// 0x101172e0). Nothing is traced while it's at rest on a floor that hasn't moved.
	/// </summary>
	void Walk( Vector3 by )
	{
		var from = WorldPosition;
		lastVelocity = lastVelocity.WithZ( 0 );
		if ( !clips )
		{
			// Through everything, up and down too where its animation does without gravity.
			fallSpeed = 0;
			Put( from + (hasGravity ? by.WithZ( 0 ) : by) );
			return;
		}
		if ( !hasGravity )
		{
			fallSpeed = 0;
			var slid = SlideAlong( from, by, out var stop );
			obstacle ??= LooseOf( stop );
			// One that nothing stopped is set down on a floor within a step below it (0x10116ae7). So one whose animation gives
			// way to another before the frame that turns gravity on again still comes to the floor.
			onGround = false;
			if ( stop is null && !by.IsNearlyZero( 0.001f ) && Sweep( slid, slid + Vector3.Down * StepHeight, fallsPast ) is { Hit: true } floorBelow )
				(slid, onGround) = (floorBelow.At, true);
			Put( slid );
			return;
		}
		by = by.WithZ( 0 );
		var at = from;
		if ( onGround && from == restAt && floor.IsValid() )
		{
			var floorNow = floor.WorldTransform;
			if ( floorNow != floorAt )
				at += floorNow.Position - floorAt.Position;
			else if ( by.IsNearlyZero( 0.0001f ) )
			{
				lastVelocity = Vector3.Zero;
				return;
			}
		}
		bool wasOnGround = onGround;
		if ( onGround )
		{
			lastVelocity = by / FrameSeconds;
			if ( !by.IsNearlyZero( 0.0001f ) )
			{
				at = Step( at, by, out var stopper );
				obstacle ??= LooseOf( stopper );
			}
		}
		else if ( !lastVelocity.IsNearlyZero() )
		{
			at = SlideAlong( at, lastVelocity * FrameSeconds, out var stopper );
			// What it leapt against keeps the rest of its speed.
			if ( stopper is not null )
				lastVelocity = (at - from).WithZ( 0 ) / FrameSeconds;
		}
		fallSpeed += Gravity * FrameSeconds;
		if ( !wasOnGround && fallSpeed < 0 )
		{
			// Still going up from a leap, unless a ceiling ends that.
			var rise = Sweep( at, at + Vector3.Down * (fallSpeed * FrameSeconds), fallsPast );
			if ( rise.Hit )
				fallSpeed = 0;
			Put( rise.At );
			return;
		}
		// Up a little first, so that a lift that has come up into it doesn't count as something it's stuck in.
		float raised = wasOnGround ? 1 : 0;
		var top = at + Vector3.Up * raised;
		float reach = !wasOnGround ? fallSpeed * FrameSeconds + FloorGap : by.IsNearlyZero( 0.0001f ) ? 2 : StepHeight;
		var below = Sweep( top, at + Vector3.Down * reach, fallsPast, true );
		// Not on what's too steep to stand on: it slides off that.
		bool lands = below.Hit && below.Normal.z >= MinFloorCosine;
		if ( lands )
		{
			fallSpeed = 0;
			lastVelocity = wasOnGround ? lastVelocity : Vector3.Zero;
			// Not lifted off a floor it was put closer to than it would come to rest, nor for having its head in a ceiling.
			at = (!wasOnGround || below.IsInside) && below.At.z > at.z ? at : below.At;
			floor = below.Object;
			floorAt = floor.IsValid() ? floor.WorldTransform : default;
			floorType = below.Surface;
			restAt = at;
		}
		else if ( below.Hit )
			at = SlideAlong( below.At.WithZ( MathF.Min( below.At.z, at.z ) ), below.Normal.WithZ( 0 ).Normal * (fallSpeed * FrameSeconds), out _ );
		else if ( !wasOnGround )
			at = below.At + Vector3.Up * FloorGap;
		onGround = lands;
		Put( at );
		// Sandbox takes away what the physics lets fall out of the world, such as when the map under it went other than by a
		// level change, which takes it along.
		if ( at.z < -WorldExtent && Doom3Spawner.IsOwn( Entity ) )
			GameObject.Destroy();

		void Put( Vector3 to )
		{
			if ( to != from )
				WorldPosition = to;
		}
	}

	/// <summary>
	/// How far one that moves by speed instead of its animations gets (SlideMove, 0x100bb0c0): it speeds up toward where it's
	/// going, looking .3 s ahead, and not past its <c>fly_speed</c>.
	/// </summary>
	Vector3 SlideBy()
	{
		var velocity = lastVelocity.WithZ( 0 );
		var goal = move.Command == MoveCommand.FaceEnemy ? move.Destination : move.Command < MoveCommand.ToEnemy ? WorldPosition : move.Destination;
		velocity += (goal - (WorldPosition + velocity * 0.3f)).WithZ( 0 ) * FrameSeconds - velocity * (0.15f * FrameSeconds);
		float limit = flySpeed;
		velocity = limit == 0 ? Vector3.Zero : velocity.ClampLength( limit );
		if ( move.Command > MoveCommand.FaceEntity && velocity.LengthSquared > 0.1f )
			idealYaw = MathF.Atan2( velocity.y, velocity.x ).RadianToDegree();
		return velocity * FrameSeconds;
	}

	/// <summary>How fast it flies or slides (<c>fly_speed</c>, <c>setFlySpeed</c>).</summary>
	float flySpeed;

	// ---- Turning with an animation

	/// <summary>
	/// Animations that turn it themselves take it round by so many degrees at most from now on, or no more for 0 (0x100bfa20).
	/// </summary>
	void AnimTurn( float angles )
	{
		turnSpeed = 0;
		animTurnAngles = angles;
		if ( angles == 0 )
		{
			animTurnAmount = 0;
			return;
		}
		animTurnYaw = yaw;
		animTurnAmount = MathF.Min( MathF.Abs( new Angles( 0, yaw - idealYaw, 0 ).Normal.yaw ), angles );
	}
}
