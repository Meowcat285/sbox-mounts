namespace IdTech4;

/// <summary>
/// A <c>func_door</c> (idDoor): slides between where it's placed and its open position, with the other doors of
/// its team. From <c>gamex86.dll</c>:
/// <list type="bullet">
/// <item>The team's first door spawns one trigger, the box around the whole team made <see cref="TriggerSize"/>
/// thicker on both sides along its thinnest axis (z counts), unless the door is <c>no_touch</c>, shot open
/// (<c>health</c>) or any door of the team toggles.</item>
/// <item>Touching it does nothing while the door is <c>no_touch</c>, locked or opening; otherwise it's used.</item>
/// <item>Using: closed opens; open restarts its wait (or closes now if it toggles, and does nothing if wait is
/// -1); closing opens again; opening closes again. The door's own targets are activated too.</item>
/// <item>Activating unlocks the team first; a door with <c>locked 2</c> only unlocks.</item>
/// <item><c>start_open</c> doors start at their open position, and opening moves them to where they're placed.</item>
/// </list>
/// It moves in the script system's game frames, by game time, as movers do: a move starts at the game time it's
/// asked for and is a straight line over its <see cref="Duration"/> (worked out by the map as the dll does, see
/// <c>MapBuilder.AddDoor</c>); an open door waits its <c>wait</c> from the frame it got there, and starts closing in the
/// first frame after that.
/// In multiplayer only the host's door moves, spawns its trigger and is used; <see cref="Doom3EntitySync"/> carries
/// where it is to the clients, whose copies only put themselves where they start.
/// </summary>
[Title( "Doom 3 Door" ), Category( "Doom 3" ), Icon( "door_sliding" )]
public sealed class Doom3Door : Component, IDoom3Activatable, IDoom3ScriptEvents, IDoom3Physics, IDoom3Saved
{
	/// <summary>Doors with the same team move together.</summary>
	[Property] public string Team { get; set; }

	/// <summary>The team's first door in the map, which spawns its trigger.</summary>
	[Property] public bool IsTeamMaster { get; set; } = true;

	/// <summary>From where it's placed to where it opens to, in the world.</summary>
	[Property] public Vector3 Move { get; set; }

	/// <summary>Seconds to open or close.</summary>
	[Property] public float Duration { get; set; } = 1;

	/// <summary>Seconds to stay open, or -1 to stay open.</summary>
	[Property] public float Wait { get; set; } = 3;

	[Property] public bool Toggle { get; set; }

	/// <summary>Its own <c>toggle</c> key was set in the map (a team can be made to toggle by another member's).</summary>
	[Property] public bool IsToggleKey { get; set; }

	[Property] public bool Crusher { get; set; }
	[Property] public bool NoTouch { get; set; }

	/// <summary>
	/// RoE's <c>player_only</c> key: only players open it by touch. Activation by targets, sys.trigger and script open/close
	/// aren't affected.
	/// </summary>
	/// <remarks>
	/// d3xp gamex86.dll reads it in Spawn (0x1006c8b0). The touch (0x1006dbc0) checks it after no_touch, locked and opening,
	/// at 0x1006dc19 → 0x1006a200: with the key set, a toucher that isn't an idPlayer (or a subclass; IsType against the type
	/// info 0x1064C5E8) doesn't use the door. That's the only caller. Its other use looks like monsters' navigation, not done
	/// here: in Spawn (0x1006cc8b, unless start_open), closePortal (0x10069880) and openPortal (0x10069820) it calls 0x1003bea0
	/// with the door's bounds, 4 and closed/open, which calls the same virtual on each entry of gameLocal's AAS list
	/// (presumably setting an area flag over the door while it's shut; read as such, not confirmed). Base's dll doesn't read
	/// it (see <c>MapBuilder.AddDoor</c>).
	/// </remarks>
	[Property] public bool PlayerOnly { get; set; }

	[Property] public bool StartOpen { get; set; }

	/// <summary>Shot open in the game, so no trigger.</summary>
	[Property] public bool ShootToOpen { get; set; }

	/// <summary>0 unlocked, 1 opens when unlocked, 2 only unlocks when activated.</summary>
	[Property]
	public int Locked
	{
		get;
		set
		{
			field = value;
			UpdateWay();
		}
	}

	Sandbox.NavMeshArea noWay;

	/// <summary>
	/// Actors find no way through it while it's locked. In base Doom 3 they do, and stand in front of it (nothing in its
	/// dll tells the areas of a door); Resurrection of Evil's shuts those of its <see cref="PlayerOnly"/> doors, which here
	/// they're only stopped by.
	/// </summary>
	void UpdateWay()
	{
		if ( Scene is not { IsEditor: false } || !Active || !Doom3EntitySync.IsAuthority )
			return;
		bool stops = IsLocked && !StartOpen;
		if ( !noWay.IsValid() )
		{
			if ( !stops )
				return;
			// Down to the floor it stands on, and up to where a monster would reach.
			var go = new GameObject( true, $"{GameObject.Name} no way" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved;
			noWay = Doom3MapNavigation.Block( go, new BBox( Bounds.Mins - Vector3.Up * 16, Bounds.Maxs ) );
		}
		if ( noWay.Enabled != stops )
			noWay.Enabled = stops;
	}

	/// <summary>
	/// The item that whoever opens it has to carry (<c>requires</c>, its <c>inv_name</c>), which is used up with
	/// <c>removeItem</c>. The items are the session's (<see cref="Doom3Progression.RequirementMet"/>).
	/// </summary>
	[Property] public string Requires { get; set; }
	[Property] public bool RemoveItem { get; set; }

	[Property] public float TriggerSize { get; set; } = 60;

	/// <summary>
	/// Whether it can be used (idMover_Binary's enabled flag, set at spawn, 0x10061b47). Touching (0x10062983) and using
	/// (Use_BinaryMover 0x1006246c, on the team master) do nothing without it. Both the <c>enable</c> and the
	/// <c>disable</c> event clear it on the whole team (one handler, 0x1005b520, writes 0), so nothing sets it again. Only
	/// the host's matters.
	/// </summary>
	[Property] public bool UseEnabled { get; set; } = true;

	/// <summary>Its box in the world where it's placed.</summary>
	[Property] public BBox Bounds { get; set; }

	enum State { Closed, Open, Opening, Closing }

	State state;
	float wait;
	Vector3 closed, move, placed;
	bool started;
	GameObject trigger, soundTrigger;

	/// <summary>When the locked sound may play again, in game milliseconds.</summary>
	int nextLockedSound;

	/// <summary>Where the map put it in its parent, before anything moved it. Used on clients only (the host's door is where it was built when it starts).</summary>
	Vector3 builtLocal;
	bool hasBuiltLocal;

	/// <summary>The move under way: from what fraction of the way open, and from what game time in milliseconds.</summary>
	float moveFrom;
	int moveStart;

	/// <summary>When it was last fully open, or its wait restarted, in game milliseconds.</summary>
	int openedAt;

	/// <summary>A whole move in milliseconds: its duration rounded to a whole millisecond, at least 1.</summary>
	int MoveTime => Math.Max( (int)MathF.Round( Duration * 1000 ), 1 );

	static Doom3ScriptSystem Scripts( Scene scene ) => Doom3ScriptSystem.Get( scene );

	int Now => Scripts( Scene )?.EventTime ?? 0;

	/// <summary>How far open it is at a game time.</summary>
	float FractionAt( float time ) => state switch
	{
		State.Open => 1,
		State.Closed => 0,
		State.Opening => Math.Clamp( moveFrom + (time - moveStart) / MoveTime, 0, 1 ),
		_ => Math.Clamp( moveFrom - (time - moveStart) / MoveTime, 0, 1 ),
	};

	protected override void OnAwake()
	{
		builtLocal = LocalPosition;
		hasBuiltLocal = true;
	}

	protected override void OnStart() => Init();

	protected override void OnEnabled()
	{
		Scripts( Scene )?.AddPhysics( this );
		UpdateWay();
	}

	protected override void OnDisabled() => Scripts( Scene )?.RemovePhysics( this );

	string IDoom3Saved.StateName => "door";

	/// <summary>
	/// Its way (<c>closed</c> and <c>move</c>) changes too: it's in what the door is bound to, which a lift does to its inner
	/// door as it starts. Its triggers stay where they were made, so they're as they were.
	/// </summary>
	void IDoom3Saved.KeepState( Doom3StateFields fields )
	{
		Init();
		state = (State)fields.Value( "state", (int)state );
		wait = fields.Value( "wait", wait );
		closed = fields.Value( "closed", closed );
		move = fields.Value( "move", move );
		placed = fields.Value( "placed", placed );
		moveFrom = fields.Value( "moveFrom", moveFrom );
		moveStart = fields.Value( "moveStart", moveStart );
		openedAt = fields.Value( "openedAt", openedAt );
		nextLockedSound = fields.Value( "nextLockedSound", nextLockedSound );
		Locked = fields.Value( "locked", Locked );
		Toggle = fields.Value( "toggle", Toggle );
		UseEnabled = fields.Value( "enabled", UseEnabled );
	}

	bool IDoom3Physics.RunsEverywhere => false;

	(Vector3 Position, Rotation Rotation)? IDoom3Physics.LocalAt( float time ) =>
		started && state is State.Opening or State.Closing ? (closed + move * FractionAt( time ), LocalRotation) : null;

	void Init()
	{
		if ( started )
			return;
		started = true;
		// It moves in what it's bound to, if anything (its parent), so that it's carried along with that. Where the map put
		// it, as a client may have been sent where the host's is before this runs (a start_open door was moved its way twice
		// on clients that loaded comm1 while connected).
		var built = hasBuiltLocal && !Doom3EntitySync.IsAuthority ? builtLocal : LocalPosition;
		bool moved = LocalPosition != built;
		placed = GameObject.Parent is { } placedIn ? placedIn.WorldTransform.PointToWorld( built ) : built;
		closed = built;
		move = GameObject.Parent is { } parent ? parent.WorldRotation.Inverse * Move : Move;
		wait = Wait;
		if ( StartOpen )
		{
			// Where it's placed is where it opens to.
			closed += move;
			move = -move;
			if ( !moved )
				LocalPosition = closed;
		}

		// idDoor's spawn (gamex86.dll 0x10061a73) posts a Lock event with its own locked key when that isn't 0, and Lock
		// (0x10062630) gives every door of the team that value: a team is locked as a whole, so activating a member that has
		// no key of its own still unlocks (Alpha Labs 1's tim_func_door_177, whose mate 178 has locked 2, only plays
		// snd_unlocked in dhewm3). Lock also closes the team, which a door that's just been placed shut already is; a
		// start_open locked door isn't closed here.
		if ( Locked != 0 && Doom3EntitySync.IsAuthority )
		{
			foreach ( var door in TeamMembers() )
				door.Locked = Locked;
		}

		if ( IsTeamMaster && !NoTouch && !ShootToOpen && Doom3EntitySync.IsAuthority )
		{
			var team = TeamMembers().ToArray();
			if ( team.Any( x => x.Toggle ) )
			{
				foreach ( var door in team )
					door.Toggle = true;
			}
			else
				SpawnTrigger( team );
			HiddenChanged();
		}
		if ( IsTeamMaster && Doom3EntitySync.IsAuthority && Components.Get<Doom3Entity>() is { } entity && Doom3EntityEvents.Value( entity, "snd_locked" ) is { Length: > 0 } )
			soundTrigger = MakeTrigger( TeamMembers().ToArray(), TriggerSize * 0.5f, true );
	}

	/// <summary>
	/// A door sound on the team master, on SND_CHANNEL_ANY: idMover_Binary's state change (gamex86.dll 0x1005b220) plays
	/// <c>snd_open</c> when the team starts opening and <c>snd_close</c> when it starts closing, its reached-position event
	/// (0x100620a0) <c>snd_opened</c> when it's open, idDoor::Lock (0x10062630, which activation calls to unlock, 0x10062b10)
	/// <c>snd_unlocked</c> when a locked team is unlocked. On the host.
	/// </summary>
	void Sound( string key )
	{
		var master = Master;
		if ( !Doom3EntitySync.IsAuthority || master.Components.Get<Doom3Entity>() is not { } entity || Doom3EntityEvents.Value( entity, key ) is not { Length: > 0 } )
			return;
		Doom3SoundEmitter.For( entity )?.StartKey( key, 0 );
	}

	/// <summary>
	/// A player touched the team's sound trigger (spawned by idDoor 0x1005f430: the door trigger's box with half the trigger
	/// size, whether or not the door can be touched open): while the door is locked, <c>snd_locked</c>, at most every 10 s
	/// (0x10062a1e).
	/// </summary>
	internal void SoundTouched()
	{
		if ( !IsLocked || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		int now = scripts.EventTime;
		if ( now <= nextLockedSound )
			return;
		Sound( "snd_locked" );
		nextLockedSound = now + 10000;
	}

	/// <summary>Its team (doors with the same <see cref="Team"/>, or itself).</summary>
	public IEnumerable<Doom3Door> TeamDoors() => TeamMembers();

	/// <summary>Its entity was hidden or shown: a hidden door's trigger is off (idDoor::Hide 0x1005eda0, Show 0x10061b90).</summary>
	internal void HiddenChanged()
	{
		if ( trigger.IsValid() )
			trigger.Enabled = Components.Get<Doom3Entity>() is not { IsHidden: true };
	}

	protected override void OnDestroy()
	{
		if ( trigger.IsValid() )
			trigger.Destroy();
		if ( soundTrigger.IsValid() )
			soundTrigger.Destroy();
		if ( noWay.IsValid() )
			noWay.GameObject.Destroy();
	}

	IEnumerable<Doom3Door> TeamMembers() => string.IsNullOrEmpty( Team )
		? [this]
		: Scene.GetAllComponents<Doom3Door>().Where( x => x.Team == Team );

	Doom3Door Master => string.IsNullOrEmpty( Team ) ? this : TeamMembers().FirstOrDefault( x => x.IsTeamMaster ) ?? this;

	/// <summary>
	/// The game's trigger is put where the door is placed and doesn't move with it, so it isn't a child of the door.
	/// </summary>
	void SpawnTrigger( Doom3Door[] team ) => trigger = MakeTrigger( team, TriggerSize, false );

	GameObject MakeTrigger( Doom3Door[] team, float triggerSize, bool forSound )
	{
		var box = team.Aggregate( Bounds, ( b, x ) => b.AddBBox( x.Bounds ) );
		var size = box.Size;
		int axis = size.x > size.y ? 1 : 0;
		if ( size[axis] > size.z )
			axis = 2;
		var grow = Vector3.Zero;
		grow[axis] = triggerSize;
		box = new BBox( box.Mins - grow, box.Maxs + grow );

		var made = new GameObject( true, $"{GameObject.Name} {(forSound ? "sound trigger" : "trigger")}" );
		made.Flags |= GameObjectFlags.NotSaved;
		// The host's alone: the scene snapshot would otherwise give clients a copy of it.
		made.NetworkMode = NetworkMode.Never;
		made.WorldPosition = box.Center;
		var collider = made.AddComponent<BoxCollider>();
		collider.Scale = box.Size;
		collider.IsTrigger = true;
		var listener = made.AddComponent<Doom3DoorTrigger>( false );
		listener.Door = this;
		listener.ForSound = forSound;
		listener.TouchedIn = box;
		listener.Enabled = true;
		return made;
	}

	/// <summary>Something touched the team's trigger.</summary>
	public void Touched( GameObject activator )
	{
		Init();
		// The door's trigger is its own (owned by the team master) in the game, so TouchTriggers raises SIG_TOUCH on it
		// (0x1001f323) before the touch is handled, whether the door then opens or not.
		Doom3Signal.Raise( Components.Get<Doom3Entity>(), Doom3Signal.Touch );
		if ( NoTouch || !UseEnabled || IsLocked || state == State.Opening || !Doom3EntitySync.IsAuthority )
			return;
		// A player is anything with a PlayerController (idPlayer and its subclasses in the game).
		if ( PlayerOnly && activator?.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants ) is null )
			return;
		Use( activator );
	}

	/// <summary>Its <c>locked</c> key isn't 0 (idDoor::IsLocked, gamex86.dll 0x1005f000).</summary>
	public bool IsLocked => Locked != 0;

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		Init();
		int locked = Locked;
		if ( locked != 0 )
		{
			Sound( "snd_unlocked" );
			foreach ( var door in TeamMembers() )
				door.Locked = 0;
			if ( locked == 2 )
				return;
		}
		Use( activator );
	}

	void Use( GameObject activator )
	{
		// idDoor::Use (0x100625b0): nothing at all without the item it requires, touched or activated.
		if ( !string.IsNullOrEmpty( Requires ) && Doom3Progression.Get( Scene )?.RequirementMet( activator, Requires, RemoveItem ) == false )
			return;
		// idDoor's activate (0x10062a60) activates its targets, then Use_BinaryMover, which does nothing unless the team
		// master is enabled.
		Components.Get<Doom3Entity>()?.ActivateTargets( activator );
		var master = Master;
		master.Init();
		if ( !master.UseEnabled )
			return;
		switch ( master.state )
		{
			case State.Closed:
				foreach ( var door in TeamMembers() )
					door.StartMoving( State.Opening );
				break;
			case State.Open:
				if ( master.Wait == -1 )
					break;
				foreach ( var door in TeamMembers() )
				{
					door.openedAt = Now;
					door.wait = door.Toggle ? 0 : door.Wait;
				}
				break;
			case State.Closing:
				foreach ( var door in TeamMembers() )
					door.StartMoving( State.Opening );
				break;
			case State.Opening:
				foreach ( var door in TeamMembers() )
					door.StartMoving( State.Closing );
				break;
		}
	}

	void StartMoving( State to ) => StartMoving( to, Now );

	/// <summary>Starts opening or closing from where it is, at a game time.</summary>
	void StartMoving( State to, int time )
	{
		Init();
		if ( to == State.Opening && state == State.Open || to == State.Closing && state == State.Closed )
			return;
		bool changed = state != to;
		moveFrom = FractionAt( time );
		moveStart = time;
		state = to;
		if ( changed && IsTeamMaster )
			Sound( to == State.Opening ? "snd_open" : "snd_close" );
		// idMover_Binary::SetMoverState (0x1005b220) raises the state's signal on each door of the team: opening is
		// SIG_MOVER_1TO2, closing SIG_MOVER_2TO1.
		Doom3Signal.Raise( Components.Get<Doom3Entity>(), to == State.Opening ? Doom3Signal.Mover1To2 : Doom3Signal.Mover2To1 );
	}

	/// <summary>
	/// A game frame, on the host (a client's copy is put where the host's is): where the move has got to by now, the end of
	/// a move, and an open door's wait running out.
	/// </summary>
	void IDoom3Physics.RunPhysics( int time )
	{
		Init();
		if ( !Doom3EntitySync.IsAuthority )
			return;
		switch ( state )
		{
			case State.Opening:
				if ( FractionAt( time ) >= 1 )
				{
					// The reached-position event (0x100620a0) is handled in the first frame at or after the move's end, and
					// posts the return for the wait from then (PostEventSec at 0x10062160), so the wait counts from this frame.
					openedAt = time;
					state = State.Open;
					wait = Toggle ? -1 : Wait;
					if ( IsTeamMaster )
						Sound( "snd_opened" );
					// SetMoverState( MOVER_POS2 ): SIG_MOVER_POS2.
					Doom3Signal.Raise( Components.Get<Doom3Entity>(), Doom3Signal.MoverPos2 );
				}
				break;
			case State.Open:
				if ( wait >= 0 && time >= openedAt + (int)MathF.Round( wait * 1000 ) )
					StartMoving( State.Closing, time );
				break;
			case State.Closing:
				if ( !Crusher && IsBlocked() )
				{
					foreach ( var door in TeamMembers() )
						door.StartMoving( State.Opening, time );
					break;
				}
				if ( FractionAt( time ) <= 0 )
				{
					state = State.Closed;
					// SetMoverState( MOVER_POS1 ): SIG_MOVER_POS1.
					Doom3Signal.Raise( Components.Get<Doom3Entity>(), Doom3Signal.MoverPos1 );
				}
				break;
		}
		var position = closed + move * FractionAt( time );
		if ( position != LocalPosition )
			LocalPosition = position;
	}

	/// <summary>
	/// The door events that scripts call, from idDoor's event table (base gamex86.dll 0x101e3508) and idMover_Binary's
	/// (0x101e34a8).
	/// </summary>
	bool IDoom3ScriptEvents.OnScriptEvent( ref Scripting.ScriptCall call )
	{
		Init();
		switch ( call.Name )
		{
			case "open":
				Open();
				return true;
			case "close":
				Close();
				return true;
			// 0x10062bb0 → Lock 0x10062630 (int argument).
			case "lock":
				Lock( (int)call.Float( 0 ) );
				return true;
			// 0x1005bda0: its mover state isn't pos1 (closed), so true while opening and closing too.
			case "isOpen":
				call.Return( state != State.Closed );
				return true;
			// 0x1005f6b0: atoi of its own "locked" spawnArg.
			case "isLocked":
				call.Return( (float)Locked );
				return true;
			// idMover_Binary 0x1005b520, both events: see UseEnabled.
			case "enable":
			case "disable":
				foreach ( var door in TeamMembers() )
					door.UseEnabled = false;
				return true;
		}
		return false;
	}

	/// <summary>
	/// The <c>open</c> event (0x10062b90 → 0x100623a0, on the team master): closed starts opening, closing turns back; open
	/// or opening does nothing. Locked doesn't matter. idElevator opens its doors with the same function.
	/// </summary>
	internal void Open()
	{
		Init();
		if ( Master.state is State.Closed or State.Closing )
			foreach ( var door in TeamMembers() )
				door.StartMoving( State.Opening );
	}

	/// <summary>The team's first door, whose state and enabled flag count for the team (idElevator's GetDoor, 0x1005e260, gives it).</summary>
	internal Doom3Door TeamMaster => Master;

	/// <summary>Whether it's shut: its mover state is pos1, not open, opening or closing (idMover_Binary +0x294 is 0).</summary>
	internal bool IsClosed => state == State.Closed;

	/// <summary>
	/// Whether it's where it shuts, on every machine (a client's door has no state of its own, only where the host's is, see
	/// <see cref="Doom3EntitySync"/>), for its area portal (<see cref="Doom3Areas"/>). In the game the portal is shut at spawn
	/// unless start_open (idDoor::Spawn 0x10061a5f), opened when the team starts to open (0x100623ed, 0x100624c9) and shut
	/// again when the team master gets back to pos1 (0x10062210); taken here from where the door is, which is the same within
	/// a frame. Anything not exactly there counts as open. A start_open door never counts: the game leaves its portal open at
	/// spawn, and its pos1 (where <see cref="closed"/> is for it) is where it looks open; whether the game shuts the portal
	/// when such a door gets back to pos1 isn't settled, so it's left open (it can only draw more).
	/// </summary>
	internal bool IsAtShutPosition => !StartOpen && (!started || (LocalPosition - closed).LengthSquared < 0.01f);

	/// <summary>
	/// Binds it to something that moves, keeping it where it is: where it's shut and its way open become the new parent's,
	/// so that it opens and shuts in it and rides along (idElevator binds its inner door's team to itself, 0x1005b4f0).
	/// </summary>
	internal void BindTo( GameObject master )
	{
		Init();
		var parent = GameObject.Parent;
		var worldClosed = parent is not null ? parent.WorldTransform.PointToWorld( closed ) : closed;
		var worldMove = parent is not null ? parent.WorldRotation * move : move;
		GameObject.SetParent( master, true );
		closed = master.WorldTransform.PointToLocal( worldClosed );
		move = master.WorldRotation.Inverse * worldMove;
	}

	/// <summary>
	/// The <c>close</c> event (0x10062ba0 → 0x100622c0, on the team master): open drops the team's pending return and,
	/// unless the master's <c>toggle</c> key is set, closes now; opening turns back; closed or closing does nothing.
	/// </summary>
	internal void Close()
	{
		var master = Master;
		master.Init();
		switch ( master.state )
		{
			case State.Open:
				foreach ( var door in TeamMembers() )
					door.wait = -1;
				if ( master.IsToggleKey )
					break;
				foreach ( var door in TeamMembers() )
					door.StartMoving( State.Closing );
				break;
			case State.Opening:
				foreach ( var door in TeamMembers() )
					door.StartMoving( State.Closing );
				break;
		}
	}

	/// <summary>
	/// idDoor::Lock (0x10062630): every door of the team gets the value as its <c>locked</c> key; locking closes the team
	/// (0x10062766), unlocking doesn't open it; unlocking a locked team plays the master's <c>snd_unlocked</c>. The area portal
	/// waits for portals.
	/// </summary>
	public void Lock( int locked )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		Init();
		if ( locked == 0 && Master.IsLocked )
			Sound( "snd_unlocked" );
		foreach ( var door in TeamMembers() )
			door.Locked = locked;
		if ( locked != 0 )
			Close();
	}

	bool IDoom3ScriptEvents.IsScriptBusy => state is State.Opening or State.Closing;

	/// <summary>Whether a player who has arrived in the map, or a living actor, is in the way of it closing. What's bound to it isn't checked.</summary>
	bool IsBlocked()
	{
		var box = Bounds.Translate( WorldPosition - placed ).Grow( 1 );
		return Scene.FindInPhysics( box ).Any( x => x.Components.GetInAncestorsOrSelf<PlayerController>() is { } player && !Doom3LevelChange.IsComing( player )
			|| x.Components.GetInAncestorsOrSelf<Doom3Actor>() is { IsDead: false } );
	}
}

/// <summary>The trigger that a door's team spawns on the host, which opens it when a player or a monster touches it.</summary>
[Title( "Doom 3 Door Trigger" ), Category( "Doom 3" ), Icon( "sensor_door" )]
public sealed class Doom3DoorTrigger : Component, Component.ITriggerListener, IDoom3TouchedByActors
{
	/// <summary>Its box in the world.</summary>
	[Property] public BBox TouchedIn { get; set; }

	void IDoom3TouchedByActors.TouchedBy( Doom3Actor actor )
	{
		if ( Door.IsValid() )
			Door.Touched( actor.GameObject );
	}

	protected override void OnEnabled()
	{
		if ( !ForSound )
			Doom3Actors.Get( Scene )?.Add( this );
	}

	protected override void OnDisabled() => Doom3Actors.Get( Scene )?.Remove( this );

	[Property] public Doom3Door Door { get; set; }

	/// <summary>It's the team's sound trigger, which plays the locked sound rather than opening the door.</summary>
	[Property] public bool ForSound { get; set; }

	readonly Doom3TouchingPlayers touching = new();

	void ITriggerListener.OnTriggerEnter( GameObject other )
	{
		// The locked sound only when a player comes in: in a dhewm3 trace (Mars City 1, tim_func_door_97) a player standing in
		// the sound trigger for 12 s heard it once, not again after the 10 s limit.
		if ( touching.Enter( other ) && ForSound && Door.IsValid() && Doom3EntitySync.IsAuthority && !Doom3LevelChange.IsComing( Doom3Entity.PlayerOf( other ) ) )
			Door.SoundTouched();
	}

	void ITriggerListener.OnTriggerExit( GameObject other ) => touching.Exit( other );

	// The game touches triggers every frame that something is in them.
	protected override void OnFixedUpdate()
	{
		if ( !Door.IsValid() || !Doom3EntitySync.IsAuthority )
			return;
		if ( ForSound || touching.IsEmpty || Doom3ScriptSystem.Get( Scene ) is { IsHeld: true } )
			return;
		// From a copy kept on it, as a touch can change the set.
		foreach ( var player in touching.Now() )
			Door.Touched( player.GameObject );
	}
}
