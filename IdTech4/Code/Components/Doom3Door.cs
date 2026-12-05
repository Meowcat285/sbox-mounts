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
/// In multiplayer only the host's door moves, spawns its trigger and is used; <see cref="Doom3EntitySync"/> carries
/// where it is to the clients, whose copies only put themselves where they start.
/// </summary>
[Title( "Doom 3 Door" ), Category( "Doom 3" ), Icon( "door_sliding" )]
public sealed class Doom3Door : Component, IDoom3Activatable, IDoom3ScriptEvents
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
	[Property] public bool Crusher { get; set; }
	[Property] public bool NoTouch { get; set; }
	[Property] public bool StartOpen { get; set; }

	/// <summary>Shot open in the game, so no trigger.</summary>
	[Property] public bool ShootToOpen { get; set; }

	/// <summary>0 unlocked, 1 opens when unlocked, 2 only unlocks when activated.</summary>
	[Property] public int Locked { get; set; }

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
	float fraction;
	TimeSince sinceOpened;
	float wait;
	Vector3 closed, move, placed;
	bool started;
	GameObject trigger;

	protected override void OnStart() => Init();

	void Init()
	{
		if ( started )
			return;
		started = true;
		placed = WorldPosition;
		// It moves in what it's bound to, if anything (its parent), so that it's carried along with that.
		closed = LocalPosition;
		move = GameObject.Parent is { } parent ? parent.WorldRotation.Inverse * Move : Move;
		wait = Wait;
		if ( StartOpen )
		{
			// Where it's placed is where it opens to.
			closed += move;
			move = -move;
			LocalPosition = closed;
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
	}

	IEnumerable<Doom3Door> TeamMembers() => string.IsNullOrEmpty( Team )
		? [this]
		: Scene.GetAllComponents<Doom3Door>().Where( x => x.Team == Team );

	Doom3Door Master => string.IsNullOrEmpty( Team ) ? this : TeamMembers().FirstOrDefault( x => x.IsTeamMaster ) ?? this;

	/// <summary>
	/// The game's trigger is put where the door is placed and doesn't move with it, so it isn't a child of the door.
	/// </summary>
	void SpawnTrigger( Doom3Door[] team )
	{
		var box = team.Aggregate( Bounds, ( b, x ) => b.AddBBox( x.Bounds ) );
		var size = box.Size;
		int axis = size.x > size.y ? 1 : 0;
		if ( size[axis] > size.z )
			axis = 2;
		var grow = Vector3.Zero;
		grow[axis] = TriggerSize;
		box = new BBox( box.Mins - grow, box.Maxs + grow );

		trigger = new GameObject( true, $"{GameObject.Name} trigger" );
		trigger.Flags |= GameObjectFlags.NotSaved;
		// The host's alone: the scene snapshot would otherwise give clients a copy of it.
		trigger.NetworkMode = NetworkMode.Never;
		trigger.WorldPosition = box.Center;
		var collider = trigger.AddComponent<BoxCollider>();
		collider.Scale = box.Size;
		collider.IsTrigger = true;
		trigger.AddComponent<Doom3DoorTrigger>().Door = this;
	}

	/// <summary>Something touched the team's trigger.</summary>
	public void Touched( GameObject activator )
	{
		Init();
		if ( NoTouch || !UseEnabled || IsLocked || state == State.Opening || !Doom3EntitySync.IsAuthority )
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
			foreach ( var door in TeamMembers() )
				door.Locked = 0;
			if ( locked == 2 )
				return;
		}
		Use( activator );
	}

	void Use( GameObject activator )
	{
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
					door.sinceOpened = 0;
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

	void StartMoving( State to )
	{
		Init();
		if ( to == State.Opening && state == State.Open || to == State.Closing && state == State.Closed )
			return;
		state = to;
	}

	protected override void OnFixedUpdate()
	{
		Init();
		// A client's copy is put where the host's is, which this would fight.
		if ( !Doom3EntitySync.IsAuthority )
			return;
		float step = Time.Delta / MathF.Max( Duration, 0.001f );
		switch ( state )
		{
			case State.Opening:
				fraction = MathF.Min( 1, fraction + step );
				if ( fraction >= 1 )
				{
					state = State.Open;
					sinceOpened = 0;
					wait = Toggle ? -1 : Wait;
				}
				break;
			case State.Open:
				if ( wait >= 0 && sinceOpened >= wait )
					state = State.Closing;
				break;
			case State.Closing:
				if ( !Crusher && IsBlocked() )
				{
					foreach ( var door in TeamMembers() )
						door.StartMoving( State.Opening );
					break;
				}
				fraction = MathF.Max( 0, fraction - step );
				if ( fraction <= 0 )
					state = State.Closed;
				break;
		}
		LocalPosition = closed + move * fraction;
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
			// 0x10062b90 → 0x100623a0, on the team master: closed starts opening, closing turns back; open or opening
			// does nothing. Locked doesn't matter.
			case "open":
				if ( Master.state is State.Closed or State.Closing )
					foreach ( var door in TeamMembers() )
						door.StartMoving( State.Opening );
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
	/// The <c>close</c> event (0x10062ba0 → 0x100622c0, on the team master): open drops the team's pending return and,
	/// unless the master's <c>toggle</c> key is set, closes now; opening turns back; closed or closing does nothing.
	/// </summary>
	void Close()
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

	/// <summary>Its own <c>toggle</c> key was set in the map (a team can be made to toggle by another member's).</summary>
	[Property] public bool IsToggleKey { get; set; }

	/// <summary>
	/// idDoor::Lock (0x10062630): every door of the team gets the value as its <c>locked</c> key; locking closes the team
	/// (0x10062766), unlocking doesn't open it. The locked/unlocked sounds and the area portal wait for sounds and portals.
	/// </summary>
	public void Lock( int locked )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		Init();
		foreach ( var door in TeamMembers() )
			door.Locked = locked;
		if ( locked != 0 )
			Close();
	}

	bool IDoom3ScriptEvents.IsScriptBusy => state is State.Opening or State.Closing;

	/// <summary>Whether a player is in the way of it closing. What's bound to it isn't checked.</summary>
	bool IsBlocked()
	{
		var box = Bounds.Translate( WorldPosition - placed ).Grow( 1 );
		return Scene.FindInPhysics( box ).Any( x => x.Components.GetInAncestorsOrSelf<PlayerController>() is not null );
	}
}

/// <summary>The trigger that a door's team spawns on the host, which opens it when a player touches it.</summary>
[Title( "Doom 3 Door Trigger" ), Category( "Doom 3" ), Icon( "sensor_door" )]
public sealed class Doom3DoorTrigger : Component, Component.ITriggerListener
{
	[Property] public Doom3Door Door { get; set; }

	readonly HashSet<PlayerController> touching = [];

	void ITriggerListener.OnTriggerEnter( Collider other )
	{
		if ( Doom3Entity.PlayerOf( other ) is { } player )
			touching.Add( player );
	}

	void ITriggerListener.OnTriggerExit( Collider other )
	{
		if ( Doom3Entity.PlayerOf( other ) is { } player )
			touching.Remove( player );
	}

	// The game touches triggers every frame that something is in them.
	protected override void OnFixedUpdate()
	{
		touching.RemoveWhere( x => !x.IsValid() );
		if ( !Door.IsValid() || !Doom3EntitySync.IsAuthority )
			return;
		foreach ( var player in touching.ToArray() )
			Door.Touched( player.GameObject );
	}
}
