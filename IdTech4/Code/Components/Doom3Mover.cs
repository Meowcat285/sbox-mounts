using IdTech4.Physics;
using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// A <c>func_mover</c> (idMover) that scripts move and turn, or a <c>func_bobbing</c> (idBobber) or <c>func_pendulum</c>
/// (idPendulum), which move on their own. The motion is <see cref="MoverMotion"/>, taken from base gamex86.dll; this
/// puts it on the GameObject, in what it's bound to (its parent), so that what's bound to it rides along. It runs in
/// <see cref="Doom3ScriptSystem"/>'s frames, before the scripts, as the game runs physics before script threads. It needs
/// nothing from a Doom 3 map: a mover in any scene moves when a script tells it to.
/// <para>
/// In multiplayer a func_mover runs on the host only, where scripts move it, and <see cref="Doom3EntitySync"/> carries
/// where it is to the clients. Bobbers and pendulums move by game time alone, so every machine runs its own on the
/// host's game time (see <see cref="Doom3ScriptSystem.SetFrame"/>).
/// </para>
/// </summary>
[Title( "Doom 3 Mover" ), Category( "Doom 3" ), Icon( "open_with" )]
public sealed class Doom3Mover : Component, IDoom3ScriptEvents, IDoom3Activatable, IDoom3Physics, IDoom3Saved
{
	void IDoom3Physics.RunPhysics( int time ) => RunPhysics( time );
	bool IDoom3Physics.RunsEverywhere => RunsEverywhere;
	(Vector3 Position, Rotation Rotation)? IDoom3Physics.LocalAt( float time ) => LocalAt( time );

	public enum MoverKind
	{
		/// <summary>idMover: still until a script moves it.</summary>
		Mover,

		/// <summary>idBobber: bobs along <see cref="BobHeight"/> for ever.</summary>
		Bobbing,

		/// <summary>idPendulum: swings about its roll for ever.</summary>
		Pendulum,
	}

	[Property] public MoverKind Kind { get; set; }

	/// <summary>Whether every machine runs it (bobbers and pendulums, whose motion is a function of game time), not only the host.</summary>
	internal bool RunsEverywhere => Kind is MoverKind.Bobbing or MoverKind.Pendulum;

	/// <summary>Seconds a move or rotation takes (<c>move_time</c>, 1 by default; idMover::Spawn 0x1005c200).</summary>
	[Property] public float MoveTime { get; set; } = 1;

	/// <summary>Seconds spent speeding up and slowing down (<c>accel_time</c>, <c>decel_time</c>).</summary>
	[Property] public float AccelTime { get; set; }
	[Property] public float DecelTime { get; set; }

	/// <summary>Units a second for moves (<c>move_speed</c>), or 0 to use <see cref="MoveTime"/>.</summary>
	[Property] public float MoveSpeed { get; set; }

	/// <summary>func_bobbing: seconds of its cycle's quarter times two (<c>speed</c>), the axis and size (<c>height</c>, x_axis/y_axis), and where in the cycle it starts.</summary>
	[Property] public float BobSpeed { get; set; } = 4;
	[Property] public Vector3 BobHeight { get; set; } = new( 0, 0, 32 );

	/// <summary>func_pendulum: degrees a second (<c>speed</c>) and swings a second (<c>freq</c>, or worked out from its length).</summary>
	[Property] public float SwingSpeed { get; set; } = 30;
	[Property] public float SwingFrequency { get; set; } = 0.5f;

	/// <summary>0 to 1, where in its cycle a bobber or pendulum starts.</summary>
	[Property] public float Phase { get; set; }

	MoverMotion motion;
	Vector3 appliedPosition;
	Rotation appliedRotation;
	bool placedForPhysics;

	/// <summary>Its idElevator part, if it's a <c>func_elevator</c>.</summary>
	Doom3Elevator elevator;

	/// <summary>The motion, made the first time something needs it.</summary>
	public MoverMotion Motion
	{
		get
		{
			Init();
			return motion;
		}
	}

	protected override void OnStart() => Init();

	protected override void OnEnabled() => Doom3ScriptSystem.Get( Scene )?.AddPhysics( this );

	protected override void OnDisabled() => Doom3ScriptSystem.Get( Scene )?.RemovePhysics( this );

	void Init()
	{
		if ( motion is not null )
			return;
		var system = Doom3ScriptSystem.Get( Scene );
		motion = new MoverMotion( LocalPosition, AnglesOf( LocalRotation ), system?.GameTime ?? 0 )
		{
			MoveTime = MoverMotion.Milliseconds( MoveTime ),
			AccelTime = MoverMotion.Milliseconds( AccelTime ),
			DecelTime = MoverMotion.Milliseconds( DecelTime ),
			Speed = MoveSpeed,
		};
		if ( Kind == MoverKind.Bobbing )
			motion.StartBobbing( BobSpeed, Phase, BobHeight );
		else if ( Kind == MoverKind.Pendulum )
			motion.StartSwinging( SwingSpeed, Phase, SwingFrequency );
		else
		{
			motion.StageStarted = MoveSound;
			// DoneMoving (0x1005adc0) and DoneRotating (0x1005ae60) stop SND_CHANNEL_BODY too, stopMoving included.
			motion.Stopped = () => MoveSound( null );
			elevator = Components.Get<Doom3Elevator>();
			if ( elevator is not null )
				motion.MoveDone = elevator.DoneMoving;
		}
		appliedPosition = LocalPosition;
		appliedRotation = LocalRotation;
	}

	/// <summary>Whether something else placed it since its last frame (see <see cref="CatchUp"/>).</summary>
	bool PlacedElsewhere => LocalPosition != appliedPosition || LocalRotation != appliedRotation;

	/// <summary>
	/// Where the last game frame had it, as it's drawn somewhere else between them (<see cref="PlaceForDrawing"/>). Null if
	/// something else placed it since: then it's where it is.
	/// </summary>
	internal (Vector3 Position, Rotation Rotation)? FramePlace
	{
		get
		{
			if ( motion is null || PlacedElsewhere )
				return null;
			var rotation = RotationOf( motion.Angles );
			// Where it already is as good as there, the frame left it alone.
			return (LocalPosition == motion.Origin ? LocalPosition : motion.Origin, LocalRotation == rotation ? LocalRotation : rotation);
		}
	}

	string IDoom3Saved.StateName => "mover";

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		Init();
		motion.KeepState( state );
		// Its next frame carries on from where it was placed, which it knows by the place it had itself.
		bool elsewhere = state.Value( "placedElsewhere", PlacedElsewhere );
		var position = state.Value( "lastPosition", elsewhere ? appliedPosition : default );
		var rotation = state.Value( "lastRotation", elsewhere ? appliedRotation : default );
		if ( !state.IsReading )
			return;
		placedForPhysics = false;
		if ( elsewhere )
		{
			(appliedPosition, appliedRotation) = (position, rotation);
			return;
		}
		LocalPosition = motion.Origin;
		LocalRotation = RotationOf( motion.Angles );
		appliedPosition = LocalPosition;
		appliedRotation = LocalRotation;
	}

	/// <summary>
	/// idMover's sounds for the stage of a move or rotation that's starting (gamex86.dll 0x1005aea0, called
	/// by EV_ReachedPos 0x1005ca20 and EV_ReachedAng 0x1005ce80): accelerating plays <c>snd_accel</c> on SND_CHANNEL_BODY2
	/// and <c>snd_move</c> on SND_CHANNEL_BODY; moving steadily plays <c>snd_move</c> on BODY; decelerating stops BODY and plays
	/// <c>snd_decel</c> on BODY2; the end (<paramref name="stage"/> null) stops BODY. The <c>accelSound</c>, <c>decelSound</c>
	/// and <c>moveSound</c> events do nothing in idMover (0x100f39a0), so only the keys count. On the host, where movers run.
	/// </summary>
	void MoveSound( string stage )
	{
		const int Body = 3, Body2 = 4;
		if ( Components.Get<Doom3Entity>() is not { } entity || !Doom3EntitySync.IsAuthority )
			return;
		var emitter = Components.Get<Doom3SoundEmitter>();
		void Start( string key, int channel )
		{
			if ( Doom3EntityEvents.Value( entity, key ) is { Length: > 0 } )
				(emitter ??= Doom3SoundEmitter.For( entity )).StartKey( key, channel );
		}
		switch ( stage )
		{
			case "accel":
				Start( "snd_accel", Body2 );
				Start( "snd_move", Body );
				break;
			case "move":
				Start( "snd_move", Body );
				break;
			case "decel":
				emitter?.Stop( Body );
				Start( "snd_decel", Body2 );
				break;
			default:
				emitter?.Stop( Body );
				break;
		}
	}

	/// <summary>
	/// Doom 3's angles (pitch, yaw, roll) of a rotation. s&amp;box's agree with the game's on the rotation keys that were
	/// compared; that they match idMat3::ToAngles for every rotation is assumed.
	/// </summary>
	static Vector3 AnglesOf( Rotation rotation )
	{
		var a = rotation.Angles();
		return new Vector3( a.pitch, a.yaw, a.roll );
	}

	static Rotation RotationOf( Vector3 angles ) => Rotation.From( new Angles( angles.x, angles.y, angles.z ) );

	/// <summary>One game frame of physics, at a game time in milliseconds.</summary>
	internal void RunPhysics( int time )
	{
		Init();
		CatchUp();
		if ( elevator is not null )
		{
			// idElevator::Think (0x10065450) does its part before running its physics, so a move it begins starts in this
			// frame (the dhewm3 trace: a gotoFloor given at the start of tic 300 has the move start at that tic's time).
			int previous = motion.Time;
			motion.Time = time;
			elevator.Think();
			motion.Step( time, previous );
		}
		else
			motion.Step( time );
		var position = motion.Origin;
		var rotation = RotationOf( motion.Angles );
		if ( position != LocalPosition )
			LocalPosition = position;
		if ( rotation != LocalRotation )
			LocalRotation = rotation;
		appliedPosition = LocalPosition;
		appliedRotation = LocalRotation;
	}

	/// <summary>
	/// Something else placed it since its last frame (setOrigin, restorePosition, the editor, or being bound or unbound,
	/// which keeps it where it is in the world but changes what its position is relative to): carry on from there. Before
	/// each frame and each event, so that a <c>move</c> right after an <c>unbind</c> in the same script frame starts from
	/// where it is in its new parent (mc_underground's bridge floor pieces otherwise end up at the map's origin).
	/// </summary>
	void CatchUp()
	{
		if ( LocalPosition != appliedPosition || LocalRotation != appliedRotation )
			motion.Teleport( LocalPosition, LocalRotation != appliedRotation ? AnglesOf( LocalRotation ) : motion.Angles );
		appliedPosition = LocalPosition;
		appliedRotation = LocalRotation;
	}

	/// <summary>
	/// Where it is and how it's turned in what it's bound to at a game time in milliseconds, which may fall between
	/// frames, as its motion has it then; null if it isn't moving, or something else placed it since its last frame. For
	/// what the host sends clients (see <see cref="Doom3EntitySync"/>).
	/// </summary>
	internal (Vector3 Position, Rotation Rotation)? LocalAt( float time )
	{
		if ( motion is not { } m || !m.IsMoving && !m.IsRotating || LocalPosition != appliedPosition || LocalRotation != appliedRotation )
			return null;
		return (m.OriginAt( time, Doom3ScriptSystem.NextFrameTime ), RotationOf( m.AnglesAt( time, Doom3ScriptSystem.NextFrameTime ) ));
	}

	/// <summary>
	/// Puts it where its motion has it at a game time between frames (see <see cref="MoverMotion.OriginAt"/>), right before
	/// a physics step, so that its collider (a keyframed body, which the engine moves to wherever the object is at each
	/// step) goes at the speed it moves at. Placed in 60 Hz frames alone it would move 0, 1 or 2 frames' way per 50 Hz step,
	/// giving a player standing on it 0, 54 or 108 units a second on a 64 units a second move: they bounce on a lift and
	/// slide off one moving sideways. The next frame puts it back where the frame has it.
	/// </summary>
	internal void PlaceForPhysics( float time )
	{
		if ( LocalAt( time ) is not { } local )
			return;
		// What's set in a fixed update is otherwise smoothed toward for drawing, and reads back as the smoothed place until
		// it gets there, which CatchUp would take for something else moving it (starting the curve again from there every
		// frame, so a lift shoots off).
		GameObject.Flags |= GameObjectFlags.NoInterpolation;
		LocalPosition = local.Position;
		LocalRotation = local.Rotation;
		appliedPosition = LocalPosition;
		appliedRotation = LocalRotation;
		placedForPhysics = true;
	}

	/// <summary>
	/// Each render frame, after the game frames: drawn where its motion has it at a game time between frames, the one its
	/// riders are drawn at (see <see cref="Doom3ScriptSystem"/>'s DrawTime), so it moves evenly every render frame.
	/// </summary>
	internal void PlaceForDrawing( float time )
	{
		if ( LocalAt( time ) is not { } local )
			return;
		GameObject.Flags |= GameObjectFlags.NoInterpolation;
		LocalPosition = local.Position;
		LocalRotation = local.Rotation;
		appliedPosition = LocalPosition;
		appliedRotation = LocalRotation;
	}

	/// <summary>
	/// Right after the physics step it was placed for (<see cref="PlaceForPhysics"/>): back where the last game frame has
	/// it. The keyframed body has taken the step's place by then (ScenePhysicsSystem.UpdatePhysics reads the transforms
	/// before world.Step), so the collider still moves evenly, but what's drawn is only ever the frames' places: the
	/// steps' places are on another clock (<see cref="SteppedClock"/>), up to 27 ms behind the frame's after a 200 ms
	/// hitch, and near a stage's end on a slower curve, so drawing them would step a lift back by up to 5 units for a
	/// frame at 115 frames a second.
	/// </summary>
	/// <param name="always">Also when it wasn't placed for physics: at the start of an update, before the game frames run,
	/// as it's drawn somewhere else between them (<see cref="PlaceForDrawing"/>) and the frames' events and scripts read
	/// where it is.</param>
	internal void RestoreFramePlace( bool always = false )
	{
		if ( !placedForPhysics && !always )
			return;
		placedForPhysics = false;
		// Something else placed it since (setOrigin, a bind): leave that.
		if ( motion is null || LocalPosition != appliedPosition || LocalRotation != appliedRotation )
			return;
		LocalPosition = motion.Origin;
		LocalRotation = RotationOf( motion.Angles );
		appliedPosition = LocalPosition;
		appliedRotation = LocalRotation;
	}

	/// <summary>A point in the world, in what it's bound to (idEntity::GetLocalCoordinates, 0x10021c80).</summary>
	Vector3 ToLocal( Vector3 world ) => GameObject.Parent is { } parent ? parent.WorldTransform.PointToLocal( world ) : world;

	/// <summary>A direction in the world, in what it's bound to (idEntity::GetLocalVector, 0x10021d50).</summary>
	Vector3 DirectionToLocal( Vector3 world ) => GameObject.Parent is { } parent ? parent.WorldRotation.Inverse * world : world;

	/// <summary>
	/// The script events of idMover (its event table at gamex86.dll 0x101e3330). Warnings are those the game gives; it
	/// carries on after them, as here.
	/// </summary>
	bool IDoom3ScriptEvents.OnScriptEvent( ref ScriptCall call )
	{
		Init();
		CatchUp();
		var m = motion;
		switch ( call.Name )
		{
			case "time":
				// 0x1005af70: the time replaces the speed.
				// A script error in the game (dhewm3, `review1\probe1`: script_error, the map stops), so the thread ends here
				// as other script errors end it. A time of 0 would make a move that never ends.
				if ( call.Float( 0 ) <= 0 )
				{
					call.Runtime.Fail( call.Thread, "Cannot set time less than or equal to 0." );
					return true;
				}
				m.Speed = 0;
				m.MoveTime = MoverMotion.Milliseconds( call.Float( 0 ) );
				return true;
			case "speed":
				// 0x1005af30: the speed replaces the time.
				if ( call.Float( 0 ) <= 0 )
					call.Runtime.Warn( call.Thread, "Cannot set speed less than or equal to 0." );
				m.Speed = call.Float( 0 );
				m.MoveTime = 0;
				return true;
			case "accelTime":
				if ( call.Float( 0 ) < 0 )
					call.Runtime.Warn( call.Thread, "Cannot set acceleration time less than 0." );
				m.AccelTime = MoverMotion.Milliseconds( call.Float( 0 ) );
				return true;
			case "decelTime":
				if ( call.Float( 0 ) < 0 )
					call.Runtime.Warn( call.Thread, "Cannot set deceleration time less than 0." );
				m.DecelTime = MoverMotion.Milliseconds( call.Float( 0 ) );
				return true;
			case "move":
				m.Move( m.MoveDirection( call.Float( 0 ), DirectionToLocal ), call.Float( 1 ) );
				return true;
			case "moveTo":
				// 0x1005d3a0: to where the entity is in the world. The game stops with an error for a null entity.
				if ( call.Entity( 0 )?.Handler is not Doom3Entity target || !target.IsValid() )
				{
					call.Runtime.Warn( call.Thread, "Entity not found" );
					return true;
				}
				m.MoveTo( ToLocal( target.WorldPosition ) );
				return true;
			case "moveToPos":
				m.MoveTo( ToLocal( call.Vector( 0 ) ) );
				return true;
			case "rotateOnce":
				m.RotateOnce( call.Vector( 0 ) );
				return true;
			case "rotate":
				m.Rotate( call.Vector( 0 ) );
				return true;
			case "rotateTo":
				m.RotateTo( call.Vector( 0 ) );
				return true;
			case "rotateUpTo":
			case "rotateDownTo":
			{
				int axis = (int)call.Float( 0 );
				if ( axis < 0 || axis > 2 )
				{
					// The game warns and goes on to write outside the angles; the mount stops there.
					call.Runtime.Warn( call.Thread, "Invalid axis" );
					return true;
				}
				m.RotateAxisTo( axis, call.Float( 1 ), call.Name == "rotateUpTo" );
				return true;
			}
			case "stopMoving":
				m.StopMoving();
				return true;
			case "stopRotating":
				m.StopRotating();
				return true;
			case "isMoving":
				// 0x1005b0c0 / 0x1005b0f0: whether its position or angles are on a curve at all (not a spline, see IsMovingForScript).
				call.Return( m.IsMovingForScript );
				return true;
			case "isRotating":
				call.Return( m.IsRotating );
				return true;
			case "bob":
				m.Bob( call.Float( 0 ), call.Float( 1 ), call.Vector( 2 ) );
				return true;
			case "sway":
				m.Sway( call.Float( 0 ), call.Float( 1 ), call.Vector( 2 ) );
				return true;
			case "startSpline":
				StartSpline( call.Entity( 0 )?.Handler as Doom3Entity );
				return true;
			case "stopSpline":
				m.StopSpline();
				return true;
			case "enableSplineAngles":
				m.UseSplineAngles = true;
				return true;
			case "disableSplineAngles":
				m.UseSplineAngles = false;
				return true;
			case "removeInitialSplineAngles":
				m.RemoveInitialSplineAngles();
				return true;
			case "accelSound":
			case "decelSound":
			case "moveSound":
				// idMover answers these with a function that does nothing (0x100f39a0).
				return true;
			case "openPortal":
			case "closePortal":
				// Area portals aren't in the mount; nothing to open or close.
				return true;
		}
		return false;
	}

	bool IDoom3ScriptEvents.IsScriptBusy => motion is not null && motion.IsWaitedOn;

	bool IDoom3ScriptEvents.StartScriptWait() => Motion.StartWaiting();

	/// <summary>
	/// Being activated (0x10061430) shows it (vfunc 0x4C) and starts it along its own curve, if it has one (0x100612C0).
	/// dhewm3 (`review2\probes\moveract`): a hidden func_mover triggered by sys.trigger was shown, a hidden func_bobbing
	/// stayed hidden. An idElevator's activation is its own (see <see cref="Doom3Elevator"/>).
	/// </summary>
	public void Activate( GameObject activator )
	{
		if ( Components.Get<Doom3Elevator>() is not null )
			return;
		var entity = Components.Get<Doom3Entity>();
		// Through the sync system, as the script's show is, so clients and late joiners see it too. Only idMover's: bobbers
		// and pendulums share this component, and a bobber stayed hidden in the probe above (pendulums not checked).
		if ( entity.IsValid() && entity.IsHidden && entity.SpawnClass == "idMover" && Doom3EntitySync.IsAuthority )
			Doom3EntitySync.Hide( entity, false );
		StartSpline( entity );
	}

	void StartSpline( Doom3Entity path )
	{
		// The curve's points are in the world, which is what the mover's own space is unless it's bound to something.
		if ( path is null || !path.IsValid() || SplineMotion.FromKeys( path.Keys ) is not { } spline )
			return;
		Motion.StartSpline( spline );
	}
}
