using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// A <c>func_elevator</c> (idElevator, an idMover): goes between floors that its keys place, closing its doors before it
/// sets off and opening those of the floor it arrives at. It sits beside the entity's <see cref="Doom3Mover"/>, which moves
/// it, and runs on the host, in the mover's game frames; clients get where it and its doors are through
/// <see cref="Doom3EntitySync"/> and its screens through its GUIs' state.
/// </summary>
/// <remarks>
/// From base gamex86.dll (type info 0x101a3000, event table 0x101e3470, vtable 0x101b91b4):
/// <list type="bullet">
/// <item>Keys (Spawn, 0x10063130): <c>floorPos_N</c> (any case: the maps write <c>floorpos_</c> too) places floor N in the
/// world, <c>floorDoor_N</c> names its outer door, <c>innerdoor</c> the door that rides with it, <c>floor</c> (1) the floor
/// it goes to when the map starts, <c>returnTime</c> (0) and <c>returnFloor</c> (0) a floor it goes back to that long after
/// arriving elsewhere, <c>pauseOnFloor</c> (-1) and <c>pauseTime</c> (0) a floor where it waits before opening its doors,
/// <c>statusGui</c>... entities whose GUIs are told the floor. Moves take the idMover keys.</item>
/// <item>Its GUIs' <c>movestate</c> (SetGuiStates, 0x1005c9b0, on its GUIs and its <c>guiTarget</c>s): "1" at floor 1, "2"
/// at another floor, "4" while going to floor 1, "3" while going to another (the strings at 0x101e3320).</item>
/// <item>A floor is asked for by the GUI command <c>changefloor N</c> (HandleSingleGuiCommand, 0x10064ec0) from its own GUI
/// or one that targets it, or the <c>gotoFloor</c> event. It goes once its inner door is shut, closing and locking the
/// doors (their enabled flag, <see cref="Doom3Door.UseEnabled"/>), and on arrival enables and opens the inner door and the
/// floor's door.</item>
/// <item>Not done: its touch (0x1005e140) and activation (0x100655c0) take it to <c>triggerFloor</c> when <c>trigger</c> is
/// set, which no base map does (activation is done, touch isn't); blocking (teamblocked, 0x10065630) as movers don't block;
/// a floor door's companion pointer (+0x868, set to the inner door when it starts) isn't done: idDoor's Hide and Show pass
/// on to it (0x1005edcf, 0x10061bd1), and 0x1006293a forwards a team-blocked event to it after a call into the door code
/// that wasn't identified; that it does nothing else (opening, closing) is assumed.</item>
/// </list>
/// </remarks>
[Title( "Doom 3 Elevator" ), Category( "Doom 3" ), Icon( "elevator" )]
public sealed class Doom3Elevator : Component, IDoom3ScriptEvents, IDoom3Activatable, IDoom3GuiCommands, IDoom3Saved
{
	enum State { Init, Idle, WaitingOnDoors }

	sealed class Floor
	{
		public int Number;
		public Vector3 Position;
		public string Door;
	}

	readonly List<Floor> floors = [];
	State state;
	int currentFloor, pendingFloor, returnFloor, pauseOnFloor;
	float returnTime, pauseTime;
	bool controlsDisabled, started;
	Doom3Entity entity;
	Doom3Mover mover;

	/// <summary>The floor it's at or last set off for (0 before it first moves).</summary>
	public int CurrentFloor => currentFloor;

	protected override void OnStart() => Init();

	string IDoom3Saved.StateName => "elevator";

	/// <summary>With the state past its first one, the doors it binds then aren't bound again.</summary>
	void IDoom3Saved.KeepState( Doom3StateFields fields )
	{
		Init();
		state = (State)fields.Value( "state", (int)state );
		currentFloor = fields.Value( "currentFloor", currentFloor );
		pendingFloor = fields.Value( "pendingFloor", pendingFloor );
		controlsDisabled = fields.Value( "controlsDisabled", controlsDisabled );
	}

	static int Int( string text, int fallback ) => text is null ? fallback : (int)Doom3EntityEvents.LeadingNumber( text, true );

	static float Float( string text, float fallback ) => text is null ? fallback : Doom3EntityEvents.LeadingNumber( text, false );

	string Value( string key ) => entity is null ? null : Doom3EntityEvents.Value( entity, key );

	void Init()
	{
		if ( started )
			return;
		started = true;
		entity = Components.Get<Doom3Entity>();
		mover = Components.Get<Doom3Mover>();
		// Spawn (0x10063130): the floor to go to first, the return and the floors in the order of their keys.
		pendingFloor = Int( Value( "floor" ), 1 );
		returnTime = Float( Value( "returnTime" ), 0 );
		returnFloor = Int( Value( "returnFloor" ), 0 );
		pauseOnFloor = Int( Value( "pauseOnFloor" ), -1 );
		pauseTime = Float( Value( "pauseTime" ), 0 );
		if ( entity?.Keys is { } keys )
		{
			foreach ( var (key, value) in keys )
			{
				if ( !key.StartsWith( "floorPos_", StringComparison.OrdinalIgnoreCase ) )
					continue;
				int number = (int)Doom3EntityEvents.LeadingNumber( key[9..], true );
				floors.Add( new Floor { Number = number, Position = Doom3EntityEvents.Vector( value ), Door = Value( $"floorDoor_{number}" ) ?? "" } );
			}
		}
		if ( !Doom3EntitySync.IsAuthority || Scene.IsEditor )
			return;
		SetGuiStates( pendingFloor == 1 ? "1" : "2" );
		// idMover's posted <initguitargets> (0x1005ca10), which idElevator keeps: "1" whatever the floor.
		Doom3ScriptSystem.Get( Scene )?.Post( this, 0, Doom3PostedEvents.InitGuiTargets );
	}

	internal void InitGuiTargets() => SetGuiStates( "1" );

	Floor FloorOf( int number ) => floors.FirstOrDefault( x => x.Number == number );

	/// <summary>
	/// The team master of the door named (GetDoor, 0x1005e260): an idDoor's own, or null for anything else. What the
	/// elevator opens, closes, waits for and enables.
	/// </summary>
	Doom3Door DoorNamed( string name )
	{
		if ( string.IsNullOrEmpty( name ) || Doom3ScriptSystem.Get( Scene )?.Find( name, GameObject ) is not { } found )
			return null;
		return found.Components.Get<Doom3Door>()?.TeamMaster;
	}

	Doom3Door InnerDoor => DoorNamed( Value( "innerdoor" ) );

	IEnumerable<Doom3Door> FloorDoors() => floors.Select( x => DoorNamed( x.Door ) ).Where( x => x is not null );

	/// <summary>
	/// One game frame, before its physics (idElevator::Think, 0x10065450). The first binds the inner door's team to it,
	/// silences the inner door (its <c>snd_open</c>, <c>snd_close</c> and <c>snd_opened</c> become empty) and sends it to its
	/// first floor; while it waits for its inner door to shut, it sets off once that's shut.
	/// </summary>
	internal void Think()
	{
		Init();
		var inner = InnerDoor;
		switch ( state )
		{
			case State.Init:
				state = State.Idle;
				if ( inner is not null )
				{
					// BindTeam (0x1005b4f0): every door of the team.
					foreach ( var door in inner.TeamDoors().ToArray() )
						door.BindTo( GameObject );
					if ( inner.Components.Get<Doom3Entity>() is { } innerEntity )
						foreach ( var key in new[] { "snd_open", "snd_close", "snd_opened" } )
							Doom3EntitySync.SetKey( innerEntity, key, "" );
				}
				GotoFloor( pendingFloor );
				DisableAllDoors();
				SetGuiStates( pendingFloor == 1 ? "1" : "2" );
				break;
			case State.WaitingOnDoors:
				if ( inner is not null && !inner.IsClosed )
					break;
				// The game also keeps the floor it left (+0x7d4), which only its blocked handler uses.
				state = State.Idle;
				currentFloor = pendingFloor;
				if ( FloorOf( pendingFloor ) is { } floor )
					MoveToPos( floor.Position );
				break;
		}
	}

	/// <summary>
	/// idMover::MoveToPos (0x1005d420) to the floor's place, made local to what it's bound to, through idElevator::BeginMove
	/// (0x10065110): the controls are off, every door is closed and disabled, status GUIs show no floor, and the GUIs say
	/// it's moving, then the move.
	/// </summary>
	void MoveToPos( Vector3 world )
	{
		controlsDisabled = true;
		CloseAllDoors();
		DisableAllDoors();
		SetStatusGuis( "" );
		SetGuiStates( pendingFloor == 1 ? "4" : "3" );
		var local = GameObject.Parent is { } parent ? parent.WorldTransform.PointToLocal( world ) : world;
		mover?.Motion.MoveTo( local );
	}

	/// <summary>
	/// The move ended (idElevator::DoneMoving, 0x10063770): the inner door and the floor's door are enabled, status GUIs
	/// show the floor, and the doors open now, or <c>pauseTime</c> later on <c>pauseOnFloor</c>.
	/// </summary>
	internal void DoneMoving()
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		EnableProperDoors();
		SetStatusGuis( currentFloor.ToString() );
		if ( pauseOnFloor == currentFloor )
			Doom3ScriptSystem.Get( Scene )?.Post( this, pauseTime, Doom3PostedEvents.PostArrival );
		else
			PostArrival();
	}

	/// <summary>
	/// postArrival (0x100636b0): opens the floor's door and the inner door, the GUIs say which floor, the controls are on
	/// again, and with a <c>returnTime</c> it's sent back to <c>returnFloor</c> after it.
	/// </summary>
	internal void PostArrival()
	{
		DoorNamed( FloorOf( currentFloor )?.Door )?.Open();
		InnerDoor?.Open();
		SetGuiStates( currentFloor == 1 ? "1" : "2" );
		controlsDisabled = false;
		if ( returnTime > 0 && returnFloor != currentFloor )
			Doom3ScriptSystem.Get( Scene )?.Post( this, returnTime, Doom3PostedEvents.GotoFloor, returnFloor );
	}

	/// <summary>
	/// gotoFloor (0x10065070): a floor it hasn't got does nothing; while the inner door is open, opening, closing or blocked
	/// it asks again 0.5 s later; otherwise every door is disabled and closed and it waits for the inner door to be shut
	/// (<see cref="Think"/>). Doors in the mount are never blocked (they turn back from a player instead), so that's left out.
	/// </summary>
	internal void GotoFloor( int floor )
	{
		if ( !Doom3EntitySync.IsAuthority || FloorOf( floor ) is null )
			return;
		if ( InnerDoor is { IsClosed: false } )
		{
			Doom3ScriptSystem.Get( Scene )?.Post( this, 0.5, Doom3PostedEvents.GotoFloor, floor );
			return;
		}
		DisableAllDoors();
		CloseAllDoors();
		state = State.WaitingOnDoors;
		pendingFloor = floor;
	}

	/// <summary>CloseAllDoors (0x100638e0): the inner door, then each floor's.</summary>
	void CloseAllDoors()
	{
		InnerDoor?.Close();
		foreach ( var door in FloorDoors() )
			door.Close();
	}

	/// <summary>DisableAllDoors (0x1005e2e0): clears the enabled flag of the inner door and of each floor's.</summary>
	void DisableAllDoors()
	{
		if ( InnerDoor is { } inner )
			inner.UseEnabled = false;
		foreach ( var door in FloorDoors() )
			door.UseEnabled = false;
	}

	/// <summary>EnableProperDoors (0x1005e360): sets the enabled flag of the inner door and of the first door found of the floor it's at.</summary>
	void EnableProperDoors()
	{
		if ( InnerDoor is { } inner )
			inner.UseEnabled = true;
		foreach ( var floor in floors )
		{
			if ( floor.Number != currentFloor || DoorNamed( floor.Door ) is not { } door )
				continue;
			door.UseEnabled = true;
			break;
		}
	}

	/// <summary>SetGuiStates (0x1005c9b0): <c>movestate</c> on its <c>guiTarget</c>s' GUIs, then on its own.</summary>
	void SetGuiStates( string value )
	{
		if ( entity is null )
			return;
		foreach ( var (key, name) in entity.Keys.ToArray() )
			if ( key.StartsWith( "guiTarget", StringComparison.OrdinalIgnoreCase ) && Doom3ScriptSystem.Get( Scene )?.Find( name, GameObject ) is { } target )
				SetGuiState( target, "movestate", value );
		SetGuiState( entity, "movestate", value );
	}

	/// <summary>The GUIs of each entity its <c>statusGui</c> keys name are given the floor (BeginMove and DoneMoving).</summary>
	void SetStatusGuis( string value )
	{
		if ( entity is null )
			return;
		foreach ( var (key, name) in entity.Keys.ToArray() )
			if ( key.StartsWith( "statusGui", StringComparison.OrdinalIgnoreCase ) && Doom3ScriptSystem.Get( Scene )?.Find( name, GameObject ) is { } target )
				SetGuiState( target, "floor", value );
	}

	static void SetGuiState( Doom3Entity target, string key, string value )
	{
		foreach ( var gui in target.Guis.ToArray() )
			if ( gui.IsValid() && gui.Slot is >= 1 and <= 3 )
				gui.SetState( key, value );
	}

	/// <summary>
	/// <c>changefloor N</c> from a GUI (HandleSingleGuiCommand, 0x10064ec0), which its own GUI or one whose entity targets it
	/// passes on: ignored while the controls are off; the floor it's at opens its doors again; another is gone to now, or
	/// 0.5 s later while the inner door isn't shut.
	/// </summary>
	bool IDoom3GuiCommands.OnGuiCommand( IReadOnlyList<string> words, GameObject player )
	{
		Init();
		if ( words.Count < 2 || !string.Equals( words[0], "changefloor", StringComparison.OrdinalIgnoreCase ) )
			return false;
		// Its command either way; while the controls are off it does nothing.
		if ( controlsDisabled || !Doom3EntitySync.IsAuthority )
			return true;
		int floor = (int)Doom3EntityEvents.LeadingNumber( words[1], true );
		if ( floor == currentFloor )
		{
			InnerDoor?.Open();
			DoorNamed( FloorOf( currentFloor )?.Door )?.Open();
		}
		else if ( InnerDoor is { IsClosed: false } )
			Doom3ScriptSystem.Get( Scene )?.Post( this, 0.5, Doom3PostedEvents.GotoFloor, floor );
		else
			GotoFloor( floor );
		return true;
	}

	/// <summary>Activated (0x100655c0): to <c>triggerFloor</c> if <c>trigger</c> is set and it isn't there. No base map sets them.</summary>
	public void Activate( GameObject activator )
	{
		Init();
		int floor = Int( Value( "triggerFloor" ), 0 );
		if ( Int( Value( "trigger" ), 0 ) != 0 && floor != currentFloor )
			GotoFloor( floor );
	}

	bool IDoom3ScriptEvents.OnScriptEvent( ref ScriptCall call )
	{
		switch ( call.Name )
		{
			case "gotoFloor":
				Init();
				GotoFloor( (int)call.Float( 0 ) );
				return true;
			// RoE's (d3xp gamex86.dll: event 0x1064B948 in idElevator's table, handler 0x10069430): SetGuiStates (0x10067b00)
			// with "1" if its current floor (+0x8B4) is 1, else "2", whatever it's doing. erebus4 calls it after setGui.
			case "setGuiStates":
				Init();
				if ( Doom3EntitySync.IsAuthority )
					SetGuiStates( currentFloor == 1 ? "1" : "2" );
				return true;
		}
		return false;
	}
}
