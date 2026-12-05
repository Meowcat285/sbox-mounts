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
		}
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
		if ( NoTouch || IsLocked || state == State.Opening || !Doom3EntitySync.IsAuthority )
			return;
		Use( activator );
	}

	bool IsLocked => Locked != 0;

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
		Components.Get<Doom3Entity>()?.ActivateTargets( activator );
		var master = Master;
		master.Init();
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
	/// The door events that scripts call. What they do is taken from the comments in <c>doom_events.script</c> and
	/// assumed to apply to the whole team; not checked in gamex86.dll.
	/// </summary>
	bool IDoom3ScriptEvents.OnScriptEvent( ref Scripting.ScriptCall call )
	{
		Init();
		switch ( call.Name )
		{
			case "open":
				if ( Master.state is State.Closed or State.Closing )
					foreach ( var door in TeamMembers() )
						door.StartMoving( State.Opening );
				return true;
			case "close":
				if ( Master.state is State.Open or State.Opening )
					foreach ( var door in TeamMembers() )
						door.StartMoving( State.Closing );
				return true;
			case "lock":
				foreach ( var door in TeamMembers() )
					door.Locked = (int)call.Float( 0 );
				return true;
			case "isOpen":
				call.Return( Master.state != State.Closed );
				return true;
			case "isLocked":
				call.Return( (float)Locked );
				return true;
		}
		return false;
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
