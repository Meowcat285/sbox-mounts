namespace IdTech4;

/// <summary>
/// Level changes: what <c>target_endLevel</c> starts, and what players keep and lose across one. The host's MapInstance is
/// given the next map in place, as Sandbox's own map changes do, and clients follow it as they follow any change of the
/// host's map (<see cref="Doom3EntitySync"/>, record 14, which says the load is a level change). Players aren't made
/// again, so Sandbox keeps their health, weapons, ammo and the weapon in hand, as the game does.
/// </summary>
/// <remarks>
/// <para>
/// idTarget_EndLevel's activate (base gamex86.dll 0x1009a9f0, d3xp around 0x100af848) reads only <c>endOfGame</c>,
/// <c>nextMap</c> and <c>devmap</c>. With <c>endOfGame</c> it sets <c>g_nightmare 1</c> and asks the session to
/// <c>disconnect</c>, which goes back to the main menu. Otherwise it asks the session for <c>map &lt;nextMap&gt;</c>, or
/// <c>devmap &lt;nextMap&gt;</c> when the <c>devmap</c> key is set; with no <c>nextMap</c> it only prints a warning. Neither
/// dll reads <c>guiName</c>. The session runs the command after the frame, so the change here waits for the next update.
/// </para>
/// <para>
/// Neither campaign ends through its <c>endOfGame</c> entity, though: only a camera view targets it, and a camera's activate
/// (base 0x1001acf0, d3xp 0x1001def0) doesn't activate its targets. What ends them is <c>guis/credits.gui</c>, whose last
/// command is <c>endGame</c> (Doom3.exe 0x532e90: <c>g_nightmare 1</c>, then <c>disconnect</c>). See <see cref="EndGame"/>.
/// </para>
/// <para>
/// What the game carries to the next map, from dhewm3's <c>persistent_info</c> (doom3-player-state:
/// mars_city1 to mc_underground, alphalabs4 to enpro, delta4 to hell1 to delta5, comm1 to recycling1 to recycling2 to
/// monorail, and Resurrection of Evil's erebus1 to erebus2): health, armor, every ammo type, weapons, the weapon in hand,
/// items such as keycards, PDAs, videos, emails and the level triggers. Powerups end (a berserk that was on was gone on
/// arrival in both games); stamina isn't saved. Base saves no clips: a clip arrives empty and is filled from what's
/// carried, which counts the clip, so a machine gun with 56 of 91 arrived with 60 of 91. Resurrection of Evil saves each
/// clip (<c>clip%i</c>, d3xp 0x1007aea5) and keeps it. Health and current weapon: base 0x1006f918 and 0x1006f939,
/// restored at 0x100857a6.
/// </para>
/// <para>
/// The player starts at the first <c>info_player_start</c> of the next map (base 0x100393df, the first entity of that
/// class; on enpro, which has two, dhewm3 put the player at the first), facing its <c>angle</c>. Several players here
/// start around it, each on its own spot (see <see cref="Spots"/>).
/// </para>
/// <para>
/// The host's next map runs from the moment it's there, while clients may still be building theirs, with their players
/// where they were in the old map. Until such a player has arrived, the new map has nothing to do with them (see
/// <see cref="IsComing"/>).
/// </para>
/// </remarks>
public sealed class Doom3LevelChange : GameObjectSystem<Doom3LevelChange>, Component.IDamageable.IEvents
{
	/// <summary>Sandbox's standing player, for the start spots (GameManager.PlayerHull).</summary>
	static readonly BBox PlayerHull = new( new Vector3( -16, -16, 0 ), new Vector3( 16, 16, 72 ) );

	/// <summary>How long players are held waiting for the next map before they're let go anyway, in seconds.</summary>
	const float HoldLimit = 180;

	/// <summary>On the host: the change asked for, run at the next update, and where to.</summary>
	MapInstance pendingInstance;
	string pendingPath;
	bool pendingKeepsClips;

	/// <summary>On the host: the change asked for writes a checkpoint (it has no <c>devmap</c> key, see <see cref="Doom3Checkpoints"/>).</summary>
	bool pendingCheckpoint;

	/// <summary>
	/// On the host: the map a change by <c>target_endLevel</c> is going to, whose checkpoint is written once players are at
	/// its start. Not for a change that a loaded save goes on with (<see cref="Resume"/>), nor one that was given up.
	/// </summary>
	string checkpointFor;

	/// <summary>On the host: a change was started and the next map hasn't started yet.</summary>
	MapInstance changingInstance;

	/// <summary>This machine's own players, held where they were while the old map goes and the new one loads.</summary>
	readonly Dictionary<PlayerController, Vector3> held = [];
	RealTimeSince heldSince;

	/// <summary>Whether <see cref="held"/> is on: a player this machine gets meanwhile, spawned by the host, is held too.</summary>
	bool holding;

	/// <summary>A client on its way into the host's map.</summary>
	sealed class Arrival
	{
		/// <summary>Since the host first asked about it, or since it said it's there.</summary>
		public RealTimeSince Since;

		/// <summary>It has the map and has put its player at its place in it, which is <see cref="At"/>, null without a player.</summary>
		public bool Said;
		public Vector3? At;

		/// <summary>The fixed update (<see cref="steps"/>) at which the host first saw its player there.</summary>
		public long? SeenThere;

		public bool Arrived;
	}

	/// <summary>On the host: the clients asked about or heard from since its map load <see cref="arrivalsLoad"/>, by connection.</summary>
	readonly Dictionary<Guid, Arrival> arrivals = [];
	int arrivalsLoad;

	/// <summary>
	/// How near its place the host has to see a player whose client says it has arrived, and how long it waits for that at
	/// most, in seconds: a client busy with its new map can send where its player is more than a second after saying so
	/// (enpro).
	/// </summary>
	const float ArrivedDistance = 64;
	const float ArrivedTime = 10;

	/// <summary>
	/// How many fixed updates a player still counts as on the way once the host has it at its place: until the physics has
	/// stepped, a trigger it stood in goes on having it (a 1000-damage one of enpro's killed a client's player that way).
	/// </summary>
	const int ArrivedSteps = 2;

	/// <summary>Fixed updates so far, and on the host at which of them its own players were put at a map's start.</summary>
	long steps, placed = -ArrivedSteps;

	/// <summary>A map that started on this machine and that Sandbox's clean-up hasn't taken in yet (<see cref="Doom3Cleanup"/>).</summary>
	Doom3Entity notTakenIn;

	/// <summary>The next map's worldspawn once it's there, whose start the held players go to at the next update.</summary>
	Doom3Entity arrived;

	/// <summary>On the host: the game has ended on this map (see <see cref="EndGame"/>).</summary>
	bool gameEnded;

	/// <summary>On the host: a map that just started, which gets its spawn points at the next update.</summary>
	Doom3Entity needsSpawnPoints;

	/// <summary>
	/// The map whose start players go to who have none yet, and until when it's looked for them. Loading a save, Sandbox spawns
	/// those who aren't in it at once, before the map is there: with no spawn point yet, at the world's origin.
	/// </summary>
	Doom3Entity unplacedIn;
	TimeUntil unplacedUntil;
	const float UnplacedTime = 5;

	/// <summary>Those seen there. They're noted as soon as they are, since the map's walls then push them off the spot.</summary>
	readonly HashSet<PlayerController> unplaced = [];

	/// <summary>How many places a single-player map has for Sandbox to spawn players at, its start included.</summary>
	const int SpawnPlaces = 16;

	/// <summary>
	/// On the host: the level triggers given so far, in order. The game keeps a list per player and saves it with what's
	/// carried to the next map (<c>levelTriggers</c> in persistent_info); here one list is kept for the session.
	/// </summary>
	readonly List<(string Level, string Trigger)> levelTriggers = [];

	/// <summary>See <see cref="levelTriggers"/>; <see cref="Doom3SaveState"/> saves them.</summary>
	internal IReadOnlyList<(string Level, string Trigger)> LevelTriggers => levelTriggers;

	/// <summary>On the host: the level triggers are those of the save being loaded.</summary>
	internal void RestoreLevelTriggers( IEnumerable<(string, string)> saved )
	{
		levelTriggers.Clear();
		levelTriggers.AddRange( saved );
	}

	/// <summary>On the host: from when a level change starts until its players are at the next map's start.</summary>
	internal bool IsChanging => changingInstance is not null || arrived is not null;

	/// <summary>
	/// On the host: whether a player hasn't arrived in its Doom 3 map yet, so that nothing in it may touch or hurt them, or be
	/// set off or blocked by them, and nothing else hurts them either. That's everyone during a level change until they're put
	/// at the next map's start, and a client's player until that client has said that it has built the host's map (someone
	/// joining, or a map changed otherwise) and, after a level change, put its player at the start. One that never says so
	/// counts as arrived after <see cref="HoldLimit"/>.
	/// </summary>
	internal static bool IsComing( PlayerController player ) =>
		player.IsValid() && Doom3EntitySync.IsAuthority && Get( player.Scene ) is { } system && (system.IsChanging || system.steps - system.placed < ArrivedSteps || system.IsOnTheWay( player ));

	bool IsOnTheWay( PlayerController player )
	{
		// Nobody waits for a player without an owner, and the host's own is there as soon as its map is.
		if ( !Networking.IsActive || player.Network.Owner is not { IsHost: false } owner || Doom3EntitySync.Get( Scene )?.MapLoadNow is not { } load )
			return false;
		var arrival = ArrivalOf( owner.Id, load );
		if ( arrival.Arrived )
			return false;
		if ( arrival.Said && arrival.At is { } at && player.WorldPosition.Distance( at ) < ArrivedDistance )
			arrival.SeenThere ??= steps;
		arrival.Arrived = !arrival.Said ? arrival.Since > HoldLimit
			: arrival.At is null || steps - arrival.SeenThere >= ArrivedSteps || arrival.Since > ArrivedTime;
		return !arrival.Arrived;
	}

	Arrival ArrivalOf( Guid connection, int load )
	{
		if ( arrivalsLoad != load )
		{
			arrivals.Clear();
			arrivalsLoad = load;
		}
		if ( !arrivals.TryGetValue( connection, out var arrival ) )
			arrivals[connection] = arrival = new Arrival { Since = 0 };
		return arrival;
	}

	/// <summary>
	/// On the host: a client has built the map of a load, and its player is at its place in it. A client says so once a load
	/// (<see cref="TellArrived"/>), so only the first counts: one that went on saying it, for a place its player isn't at,
	/// would never arrive and so never be hurt.
	/// </summary>
	internal void ClientArrived( Connection client, int load, Vector3? at )
	{
		if ( Doom3EntitySync.Get( Scene )?.MapLoadNow != load )
			return;
		var arrival = ArrivalOf( client.Id, load );
		if ( arrival.Said )
			return;
		(arrival.Said, arrival.At, arrival.Since) = (true, at is { IsFinite: true } ? at : null, 0);
	}

	/// <summary>On a client: tells the host that its map is here and its player in it.</summary>
	void TellArrived()
	{
		if ( Doom3EntitySync.IsAuthority || Doom3EntitySync.Get( Scene )?.MapLoadHere is not { } load )
			return;
		var player = LocalPlayers().FirstOrDefault();
		Doom3Entity.ClientArrived( load, player is not null, player?.WorldPosition ?? default );
	}

	/// <summary>A player who hasn't arrived isn't hurt, by the map or by anything else.</summary>
	void Component.IDamageable.IEvents.OnDamaging( Component.IDamageable.DamageEvent e )
	{
		if ( !e.Cancelled && Doom3Vitals.PlayerOf( e.Victim ) is { } player && IsComing( player ) )
			e.Cancelled = true;
	}

	/// <summary>
	/// On the host, as a map starts: forgets a level change whose MapInstance is gone, as when a save was loaded in the
	/// middle of it. Its next map never comes, and the one starting now isn't it.
	/// </summary>
	internal void ForgetLost()
	{
		if ( changingInstance is null || changingInstance.IsValid() )
			return;
		changingInstance = null;
		checkpointFor = null;
		Doom3EntitySync.Get( Scene )?.LevelChangeFailed();
		Release();
	}

	/// <summary>
	/// On the host: a save made during a level change was loaded, and the map they were going to is about to start, so
	/// everyone goes to its start as they would have.
	/// </summary>
	internal void Resume( MapInstance instance )
	{
		changingInstance = instance;
		heldSince = 0;
		checkpointFor = null;
		Doom3EntitySync.Get( Scene )?.LevelChangeStarted();
	}

	public Doom3LevelChange( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 30, Update, "Doom3LevelChange" );
		Listen( Stage.FinishFixedUpdate, 30, Hold, "Doom3LevelChangeHold" );
	}

	/// <summary>On the host: <c>target_endLevel</c> activated (see the class).</summary>
	internal void EndLevel( Doom3Entity entity )
	{
		if ( !Doom3EntitySync.IsAuthority || Scene.IsEditor )
			return;
		if ( Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "endOfGame" ) ?? "0", true ) != 0 )
		{
			EndGame( $"{entity.EntityName} (endOfGame)" );
			return;
		}
		var nextMap = Doom3EntityEvents.Value( entity, "nextMap" );
		if ( string.IsNullOrWhiteSpace( nextMap ) )
		{
			Log.Warning( $"Doom 3: {entity.EntityName} has no nextMap key" );
			return;
		}
		if ( pendingInstance is not null || changingInstance is not null )
			return;
		var world = Doom3ScriptSystem.Get( Scene )?.WorldOf( entity.GameObject );
		if ( world is null || world.Game is not { } game )
			return;
		var instance = world.Components.Get<MapInstance>( FindMode.EverythingInAncestors );
		if ( instance is null )
		{
			Log.Warning( $"Doom 3: {entity.EntityName} goes to {nextMap}, but this map wasn't loaded by a MapInstance, so it can't change" );
			return;
		}
		// The game's map command takes a path under maps/, with or without .map.
		var name = nextMap.Trim().Replace( '\\', '/' ).ToLowerInvariant();
		if ( name.EndsWith( ".map" ) )
			name = name[..^".map".Length];
		if ( game.Files is not { } files || !files.Has( $"maps/{name}.map" ) || !files.Has( $"maps/{name}.proc" ) )
		{
			Log.Warning( $"Doom 3: {entity.EntityName} goes to {nextMap}, which {world.Mount} doesn't have" );
			return;
		}
		pendingInstance = instance;
		pendingPath = MapSceneLoader.WorldPath( world.Mount, name );
		pendingKeepsClips = game is ResurrectionOfEvilMount;
		pendingCheckpoint = Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "devmap" ) ?? "0", true ) == 0;
		Log.Info( $"Doom 3: {entity.EntityName} ends {world.MapName}; going to {name}" );
	}

	/// <summary>
	/// On the host: the campaign is over, from the credits' <c>endGame</c> or an <c>endOfGame</c> entity. The game unlocks
	/// its Nightmare skill and goes to its main menu. The mount has neither, and the session isn't its to close, so players
	/// stay on the map and can play on. Said once a map, as either can come again.
	/// </summary>
	internal void EndGame( string by )
	{
		if ( gameEnded || !Doom3EntitySync.IsAuthority || Scene.IsEditor )
			return;
		gameEnded = true;
		Log.Info( $"Doom 3: the game ends here, by {by}; the map stays loaded" );
	}

	/// <summary>
	/// On the host: <c>target_levelTrigger</c> activated (idTarget_LevelTrigger, base gamex86.dll 0x1009a580; d3xp reads
	/// <c>triggerName</c> at 0x100af2d7). Every player gets its <c>levelName</c> and <c>triggerName</c> added to their list
	/// (0x100843b0), unless either is missing or empty (0x100843d0 to 0x100843f5); the same pair given twice is kept twice
	/// (dhewm3, comm1).
	/// </summary>
	internal void AddLevelTrigger( Doom3Entity entity )
	{
		var level = Doom3EntityEvents.Value( entity, "levelName" );
		var trigger = Doom3EntityEvents.Value( entity, "triggerName" );
		if ( string.IsNullOrEmpty( level ) || string.IsNullOrEmpty( trigger ) )
			return;
		levelTriggers.Add( (level, trigger) );
	}

	/// <summary>
	/// On the host: a map's worldspawn started. The players of a level change are placed at its start, then the level
	/// triggers for this map go off. The game posts that from the player's spawn (0x10086f62, event <c>levelTrigger</c>,
	/// handler 0x10078410): from the last given to the first, each whose level is this map's name without its path
	/// activates the first entity of its trigger name, with the player as activator (here
	/// <see cref="Doom3ScriptSystem.LocalPlayer"/>). They're never taken off the list, so
	/// they go off again whenever that map starts (dhewm3 activated recycling2's <c>bertchange1</c> twice a tic after
	/// spawn, once per pair given).
	/// </summary>
	internal void MapStarted( Doom3Entity world )
	{
		if ( !Doom3EntitySync.IsAuthority || Scene.IsEditor )
			return;
		needsSpawnPoints = notTakenIn = world;
		gameEnded = false;
		if ( changingInstance is not null && world.Components.Get<MapInstance>( FindMode.EverythingInAncestors ) == changingInstance )
		{
			changingInstance = null;
			arrived = world;
			// The game spawns its player again in the next map: health raised to the skill's floor, damage scale back to 1.
			Doom3Vitals.Get( Scene )?.LevelStarted();
		}
		if ( levelTriggers.Count == 0 || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		var map = System.IO.Path.GetFileName( world.MapName ?? "" );
		for ( int i = levelTriggers.Count - 1; i >= 0; i-- )
		{
			var (level, trigger) = levelTriggers[i];
			if ( !string.Equals( level, map, StringComparison.OrdinalIgnoreCase ) )
				continue;
			scripts.Post( world, 0, Doom3PostedEvents.LevelTrigger, trigger );
		}
	}

	void Update()
	{
		if ( arrived is not null )
		{
			var world = arrived;
			arrived = null;
			var checkpoint = checkpointFor;
			checkpointFor = null;
			if ( world.IsValid() )
			{
				Place( world );
				placed = steps;
				TellArrived();
				// After the frames of this update (see Doom3ScriptSystem.Update), with players where they start and what they carry.
				if ( checkpoint is not null && world.Components.Get<MapInstance>( FindMode.EverythingInAncestors )?.MapName == checkpoint )
					Doom3Checkpoints.Write( world );
			}
			else
				Release();
		}
		if ( needsSpawnPoints is not null )
		{
			var world = needsSpawnPoints;
			needsSpawnPoints = null;
			if ( world.IsValid() )
				AddSpawnPoints( world );
		}
		if ( unplacedIn is not null )
		{
			NoteUnplaced();
			unplaced.RemoveWhere( x => !x.IsValid() );
			if ( unplacedIn.IsValid() && !holding && unplaced.Count > 0 )
			{
				Place( unplacedIn, unplaced.ToList() );
				unplaced.Clear();
			}
			if ( unplacedUntil || !unplacedIn.IsValid() )
			{
				unplacedIn = null;
				unplaced.Clear();
			}
		}
		// After those, which are the map's.
		try
		{
			if ( notTakenIn is not null && (!notTakenIn.IsValid() || Doom3Cleanup.TakeIn( notTakenIn )) )
				notTakenIn = null;
		}
		catch ( Exception ex )
		{
			// Not tried again: it's Sandbox's own code by reflection, which would fail the same way every update.
			notTakenIn = null;
			Log.Warning( $"Doom 3: Sandbox's clean-up couldn't take in the map: {ex}" );
		}
		if ( (holding || changingInstance is not null) && heldSince > HoldLimit )
		{
			Log.Warning( "Doom 3: the next map didn't come; letting players go" );
			changingInstance = null;
			checkpointFor = null;
			Doom3EntitySync.Get( Scene )?.LevelChangeFailed();
			Doom3SaveState.ChangeFailed( Scene );
			Release();
		}
		if ( pendingInstance is null )
			return;
		var instance = pendingInstance;
		var path = pendingPath;
		pendingInstance = null;
		if ( !instance.IsValid() )
			return;
		changingInstance = instance;
		checkpointFor = pendingCheckpoint ? path : null;
		Doom3EntitySync.Get( Scene )?.LevelChangeStarted();
		Leaving();
		if ( !pendingKeepsClips )
			foreach ( var inventory in Scene.GetAllComponents<BaseInventoryComponent>() )
				foreach ( var weapon in inventory.Items.OfType<Doom3Weapon>() )
					weapon.FillClipFromCarried();
		// Given the path it already has, a MapInstance does nothing; unloaded, it loads it again.
		if ( instance.MapName == path )
			instance.UnloadMap();
		else
			instance.MapName = path;
	}

	/// <summary>
	/// On every machine, as its map is about to go for the next one: its own players are held where they are, so they don't
	/// fall while there's no map, and what was flying is taken away, as the game frees every entity of the old map. On the
	/// host, powers end (Resurrection of Evil's artifact; base's powerups aren't in the mount), and monsters from the spawn
	/// menu go, dead or alive, as NPCs do with the other mounts, whose level changes load the scene again.
	/// </summary>
	internal void Leaving()
	{
		held.Clear();
		holding = true;
		heldSince = 0;
		foreach ( var player in LocalPlayers() )
		{
			held[player] = player.WorldPosition;
			if ( player.Body.IsValid() )
				player.Body.Velocity = 0;
		}
		foreach ( var projectile in Scene.GetAllComponents<Doom3Projectile>().ToArray() )
			if ( !projectile.IsProxy )
				projectile.GameObject.Destroy();
		if ( !Networking.IsHost )
			return;
		Doom3Powers.Get( Scene )?.EndAll();
		foreach ( var actor in Scene.GetAllComponents<Doom3Actor>().ToArray() )
			if ( actor.IsValid() && actor.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is { } entity && Doom3Spawner.IsOwn( entity ) )
				entity.Remove();
	}

	/// <summary>
	/// On a client, once the host's map is built here. After a level change its own players go to the start at the next
	/// update, once the rest of the map has started too.
	/// </summary>
	internal void MapFollowed( Doom3Entity world, bool levelChange )
	{
		notTakenIn = world;
		if ( levelChange )
			arrived = world;
		else
			TellArrived();
	}

	/// <summary>This machine's own players go to the map's start, facing its angle, each on the spot of its slot.</summary>
	void Place( Doom3Entity world )
	{
		var players = LocalPlayers().ToList();
		Release();
		Place( world, players );
	}

	/// <summary>On every machine, as a map's worldspawn starts: its own players who have no place yet get one soon.</summary>
	internal void WorldStarted( Doom3Entity world )
	{
		if ( Scene.IsEditor )
			return;
		unplacedIn = world;
		unplacedUntil = UnplacedTime;
		NoteUnplaced();
	}

	/// <summary>Notes this machine's players who are where Sandbox puts one without a spawn point, or have only fallen from there.</summary>
	void NoteUnplaced() => unplaced.UnionWith( LocalPlayers().Where( x => x.WorldPosition.WithZ( 0 ).Length < 0.01f ) );

	void Place( Doom3Entity world, List<PlayerController> players )
	{
		if ( players.Count > 0 && Start( world ) is { } start )
			Place( players, start.WorldPosition, start.WorldRotation.Yaw() );
	}

	/// <summary>On every machine, as the host says so: its own players go to a place in the map, unless they're between maps.</summary>
	internal void MovePlayers( Vector3 place, float yaw )
	{
		if ( !holding )
			Place( LocalPlayers().ToList(), place, yaw );
	}

	void Place( List<PlayerController> players, Vector3 start, float yaw )
	{
		if ( players.Count == 0 )
			return;
		// Every machine numbers the players the same way, by their connections, so two machines never put theirs on one spot.
		var connections = Connection.All.OrderBy( x => x.Id ).ToList();
		int Slot( PlayerController player, int fallback ) =>
			player.Network.Owner is { } owner && connections.IndexOf( owner ) is >= 0 and var index ? index : fallback;
		var slots = players.Select( ( x, i ) => Slot( x, i ) ).ToList();
		// For everyone connected, not only this machine's, as the list can depend on how many it's for.
		var spots = Spots( start, Math.Max( connections.Count, slots.Max() + 1 ) );
		for ( int i = 0; i < players.Count; i++ )
		{
			var player = players[i];
			player.WorldPosition = spots[Math.Min( slots[i], spots.Count - 1 )];
			player.EyeAngles = new Angles( 0, yaw, 0 );
			if ( player.Body.IsValid() )
				player.Body.Velocity = 0;
			player.Transform.ClearInterpolation();
		}
	}

	void Release()
	{
		held.Clear();
		holding = false;
	}

	/// <summary>Keeps the held players where they were, after each physics step.</summary>
	void Hold()
	{
		steps++;
		if ( !holding )
			return;
		foreach ( var player in LocalPlayers() )
			held.TryAdd( player, player.WorldPosition );
		foreach ( var (player, position) in held )
		{
			if ( !player.IsValid() )
				continue;
			player.WorldPosition = position;
			if ( player.Body.IsValid() )
				player.Body.Velocity = 0;
		}
	}

	/// <summary>The players this machine moves: its own.</summary>
	IEnumerable<PlayerController> LocalPlayers() =>
		Scene.GetAllComponents<PlayerController>().Where( x => x.IsValid() && !x.IsProxy );

	/// <summary>
	/// The map's start: its spawn point of the highest priority, which MapBuilder gives the first <c>info_player_start</c>
	/// of a single-player map.
	/// </summary>
	static SpawnPoint Start( Doom3Entity world )
	{
		var parent = Doom3EntitySync.MapParentOf( world.GameObject );
		return (parent ?? world.GameObject).Components.GetAll<SpawnPoint>( FindMode.EverythingInDescendants )
			.OrderByDescending( x => x.Priority ).FirstOrDefault();
	}

	/// <summary>
	/// Where so many players start: the start spot and the nearest places around it. Found by walking a standing player's
	/// hull outward from the start in 8-unit steps, up to 256 units, so a place is never behind a wall. If taking the
	/// nearest first leaves too few (alphalabs2 starts in a room with 64 by 80 units to stand in, where that gives two),
	/// they're taken from one corner on, which gives more. With no room even then, the rest share the last place and the
	/// engine pushes them apart. Players don't count, so machines agree on the list as long as what moves in the map (a lift
	/// under the start, say) is in the same place on each.
	/// </summary>
	List<Vector3> Spots( Vector3 origin, int count )
	{
		const int step = 8, reach = 32;
		// With no floor near the start (hellhole's is in the air), players start in the air beside it too.
		var first = Trace( origin + Vector3.Up * 16, origin - Vector3.Up * 64 );
		var floor = first.Hit && !first.StartedSolid ? first.EndPosition : origin;
		bool inAir = !first.Hit;
		var nearest = new List<Vector3> { floor };
		if ( count <= 1 )
			return nearest;
		var places = new List<(int X, int Y, Vector3 Position)> { (0, 0, floor) };
		var seen = new HashSet<(int, int)> { (0, 0) };
		for ( int at = 0; at < places.Count && nearest.Count < count; at++ )
		{
			var (x, y, from) = places[at];
			foreach ( var (dx, dy) in Steps )
			{
				var cell = (X: x + dx, Y: y + dy);
				if ( Math.Abs( cell.X ) > reach || Math.Abs( cell.Y ) > reach || !seen.Add( cell ) )
					continue;
				// Level or down a stair from the floor of the step before, else up one (the lift can hit a low ceiling).
				var beside = new Vector3( origin.x + cell.X * step, origin.y + cell.Y * step, from.z );
				var down = Trace( beside + Vector3.Up, beside - Vector3.Up * 18 );
				if ( down.StartedSolid )
					down = Trace( beside + Vector3.Up * 18, beside );
				if ( down.StartedSolid || !down.Hit && !inAir )
					continue;
				var place = down.Hit ? down.EndPosition : beside;
				places.Add( (cell.X, cell.Y, place) );
				if ( IsClear( nearest, place ) )
					nearest.Add( place );
			}
		}
		if ( nearest.Count >= count )
			return nearest;
		var packed = new List<Vector3>();
		foreach ( var place in places.OrderBy( p => p.X ).ThenBy( p => p.Y ) )
			if ( IsClear( packed, place.Position ) )
				packed.Add( place.Position );
		return packed.Count > nearest.Count ? packed : nearest;
	}

	/// <summary>
	/// On the host: gives a single-player map more spawn points, at the places around its start (<see cref="Spots"/>).
	/// Sandbox spawns a player who joins or respawns at the first spawn point with nobody on it, and with none free at the
	/// first of all, inside whoever stands there; these maps have one <c>info_player_start</c>. The multiplayer maps, whose
	/// spawn points all have priority 0, keep their own.
	/// </summary>
	void AddSpawnPoints( Doom3Entity world )
	{
		if ( Start( world ) is not { Priority: > 0 } start )
			return;
		foreach ( var place in Spots( start.WorldPosition, SpawnPlaces ) )
		{
			if ( place.WithZ( 0 ).Distance( start.WorldPosition.WithZ( 0 ) ) < 1 )
				continue;
			var go = new GameObject( world.GameObject, true, "start place" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.WorldPosition = place;
			go.WorldRotation = start.WorldRotation;
			go.AddComponent<SpawnPoint>().Priority = start.Priority - 1;
		}
	}

	static readonly (int X, int Y)[] Steps = [(1, 0), (0, 1), (-1, 0), (0, -1)];

	/// <summary>
	/// Whether a standing player at a place is clear of those at the others: 32 units apart on an axis would touch.
	/// </summary>
	static bool IsClear( List<Vector3> others, Vector3 place )
	{
		foreach ( var other in others )
			if ( Math.Abs( other.x - place.x ) < 33 && Math.Abs( other.y - place.y ) < 33 )
				return false;
		return true;
	}

	/// <summary>A standing player's hull swept through everything solid but players and triggers.</summary>
	SceneTraceResult Trace( Vector3 from, Vector3 to )
	{
		var trace = Scene.Trace.Box( PlayerHull, from, to ).WithoutTags( "trigger", "player" );
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			trace = trace.IgnoreGameObjectHierarchy( player.GameObject );
		return trace.Run();
	}
}
