using IdTech4.Formats;
using Sandbox.Diagnostics;
using IDamageable = Sandbox.Component.IDamageable;

namespace IdTech4;

/// <summary>
/// The players' air, as idPlayer::UpdateAir does it (base gamex86.dll 0x10073410, d3xp 0x10080460), on the host.
/// <para>
/// A map has airless places when it has an <c>info_vacuum</c> (idVacuumEntity::Spawn 0x10053cc0 keeps the area its origin is
/// in; a second one only warns). A living player is without air while the area they're in is joined to that one through
/// portals whose state doesn't block air (the renderer's AreasAreConnected with PS_BLOCK_AIR, Doom3.exe 0x4b76a0, which compares
/// the areas' flood numbers for that bit, 0x4b7640). What sets a portal's state, the last one to set it counting
/// (SetPortalState 0x10038f60): doors, shut 7 and open 0 (from when they start to open until they're shut again);
/// <c>func_portal</c>, 7 with <c>start_on</c> else 0, flipped when activated (idFuncPortal 0x10054a30, 0x10050aa0);
/// <c>info_vacuumSeparator</c>, 6 (location and air) until activated, then 0 (0x10053990, 0x10050580). Air is blocked by
/// bit 4, which 7 and 6 have.
/// </para>
/// <para>
/// Each game tic (60 a second) without air takes 1 from the player's air and, once it's gone, damage_noair hurts them whenever
/// the game time is more than its <c>delay</c> (3 s) past the last time it did (0 at first: at once); with air it gains 2, up to
/// pm_air (1800, 30 s); see <see cref="PlayerItems.AirTic"/>. Entering a place without air plays <c>snd_decompress</c> and
/// loops <c>snd_noAir</c>; leaving plays <c>snd_recompress</c> and stops it; damage with <c>no_air</c> plays
/// <c>snd_airGasp</c> instead of the pain sound (0x10075185). In Resurrection of Evil, enviro time (powerup 7) keeps the air.
/// A player's air is full again whenever they spawn (idPlayer::Init 0x1007fce7 via 0x10085adc), so a level change doesn't
/// carry it.
/// </para>
/// <para>
/// Idle without an info_vacuum in the scene: the frame listener returns at once, nothing is sent.
/// </para>
/// </summary>
public sealed class Doom3Air : GameObjectSystem<Doom3Air>
{
	static readonly ProfileScope ScopeUpdate = new( "Doom3Air.Update" );

	/// <summary>The air a player has at most, in game tics (pm_air).</summary>
	public const int MaxAir = PlayerItems.MaxAir;

	readonly List<Doom3Vacuum> vacuums = [];
	readonly List<Doom3PortalBlocker> blockers = [];

	sealed class PlayerAir
	{
		public int Air = MaxAir;
		public bool Airless;
		public int LastDamage = int.MinValue / 2;
		public int SentPercent = -1;
		public bool SentAirless;

		/// <summary>The connection whose player it is, to stop their breathing when the player goes.</summary>
		public Guid Owner;
	}

	readonly Dictionary<GameObject, PlayerAir> players = [];
	Doom3Entity world;
	int vacuumArea = -1;
	long lastFrame = -1;

	// The portals' air states: what last set each one (doors' and the blockers' stamps), and the flood from the vacuum's area.
	bool[] doorShut;
	long[] doorStamp;
	bool[] joined;
	bool dirty = true;
	DamageDescription noAir;
	int noAirDelayMs;
	PlayerSounds sounds;

	public Doom3Air( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 41, Update, "Doom3Air" );
	}

	/// <summary>
	/// On the host, as a map's world starts (before a load puts players' air back): everyone's air is full again, as the
	/// game's players spawn with it, and the map's portals are looked at anew.
	/// </summary>
	internal void MapStarted( Doom3Entity mapWorld )
	{
		Forget();
		world = mapWorld;
		doorShut = null;
		noAir = null;
		sounds = null;
		lastFrame = -1;
		dirty = true;
	}

	/// <summary>
	/// On the host: every player's air is let go of (full again). Anyone who heard the breathing stops, and every HUD's air is
	/// 100 again, as nothing will send it while there's no airless place. Nothing is sent when nobody had any.
	/// </summary>
	void Forget()
	{
		if ( players.Count == 0 )
			return;
		players.Clear();
		StopNoAir( Guid.Empty );
		SendAir( 100, false );
	}

	internal void AddVacuum( Doom3Vacuum vacuum )
	{
		if ( vacuums.Contains( vacuum ) )
			return;
		vacuums.Add( vacuum );
		var parent = Doom3EntitySync.MapParentOf( vacuum.GameObject );
		if ( vacuums.Count( x => x.IsValid() && Doom3EntitySync.MapParentOf( x.GameObject ) == parent ) > 1 )
			Log.Warning( $"Doom 3: multiple info_vacuum entities in the map; '{vacuum.GameObject.Name}' isn't used" );
		dirty = true;
	}

	internal void RemoveVacuum( Doom3Vacuum vacuum )
	{
		vacuums.Remove( vacuum );
		dirty = true;
		if ( vacuums.Count > 0 )
			return;
		// The last one went (the Doom 3 map was left): the listener idles from now on. A client that left the server isn't
		// told so by anyone.
		if ( Doom3EntitySync.IsAuthority )
			Forget();
		(LocalAirPercent, LocalAirless) = (100, false);
	}

	internal void AddBlocker( Doom3PortalBlocker blocker )
	{
		if ( !blockers.Contains( blocker ) )
			blockers.Add( blocker );
		// One that comes after the portals were first looked at finds its own at the next update, once the areas are its map's.
		refindBlockers = true;
		dirty = true;
	}

	bool refindBlockers;

	internal void RemoveBlocker( Doom3PortalBlocker blocker )
	{
		blockers.Remove( blocker );
		dirty = true;
	}

	/// <summary>A portal's state changed (a blocker was activated or restored).</summary>
	internal void PortalChanged() => dirty = true;

	/// <summary>The game frame now, which stamps what last set a portal's state.</summary>
	internal long FrameNow => Doom3ScriptSystem.Get( Scene )?.Frame ?? 0;

	/// <summary>
	/// On the host: a player's air in game tics (0 to <see cref="MaxAir"/>), full for one the map has never taken any from.
	/// For the HUD's air on a client, see <see cref="LocalAirPercent"/>.
	/// </summary>
	public int AirOf( GameObject player ) => player is not null && players.TryGetValue( player, out var state ) ? state.Air : MaxAir;

	/// <summary>On the host: whether a player is somewhere without air now.</summary>
	public bool IsAirless( GameObject player ) => player is not null && players.TryGetValue( player, out var state ) && state.Airless;

	/// <summary>On the host: sets a player's air (a load; see <see cref="Doom3SaveState"/>).</summary>
	internal void SetAir( GameObject player, int air )
	{
		if ( player is null )
			return;
		if ( !players.TryGetValue( player, out var state ) )
			players[player] = state = new PlayerAir();
		state.Air = Math.Clamp( air, 0, MaxAir );
	}

	/// <summary>
	/// An air canister's <c>inv_air</c> on the host (idPlayer::Give): false when the player's air is full already.
	/// </summary>
	internal bool Give( GameObject player, string value )
	{
		var state = players.GetValueOrDefault( player );
		if ( PlayerItems.GiveAir( state?.Air ?? MaxAir, value ) is not { } air )
			return false;
		if ( state is null )
			players[player] = state = new PlayerAir();
		state.Air = air;
		return true;
	}

	/// <summary>
	/// The local player's air as the HUD shows it (player_air: air × 100 / pm_air), as the host last sent it; 100 until it
	/// has.
	/// </summary>
	public static int LocalAirPercent { get; private set; } = 100;

	void Update()
	{
		if ( vacuums.Count == 0 )
			return;
		if ( !Doom3EntitySync.IsAuthority || Scene.IsEditor || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		using var _ = ScopeUpdate.Start();
		var areas = Doom3Areas.Get( Scene );
		// Until the areas are this map's (they look for a new map at most once a second).
		if ( !world.IsValid() || areas is null || areas.MapWorld != world )
			return;

		long frame = scripts.Frame;
		if ( lastFrame < 0 || frame < lastFrame || scripts.IsHeld )
		{
			lastFrame = frame;
			return;
		}
		int tics = (int)Math.Min( frame - lastFrame, 60 );
		lastFrame = frame;
		if ( tics <= 0 )
			return;

		UpdatePortals( areas );
		if ( dirty )
		{
			dirty = false;
			var parent = Doom3EntitySync.MapParentOf( world.GameObject );
			var vacuum = vacuums.FirstOrDefault( x => x.IsValid() && Doom3EntitySync.MapParentOf( x.GameObject ) == parent );
			vacuumArea = vacuum is null ? -1 : areas.AreaOf( vacuum.WorldPosition );
			if ( vacuumArea < 0 || !areas.Flood( vacuumArea, Blocked, ref joined ) )
				joined = null;
		}

		if ( sounds is null )
		{
			sounds = PlayerSounds.Read( world.Game );
			noAir = world.Game is { } game ? WeaponDecls.ReadDamage( game.Decls, "damage_noair" ) : null;
			// GetFloat "delay" (default 0) of the def, in seconds.
			var delay = noAir is null ? null : world.Game.Decls.ValueOf( world.Game.Decls.Entities["damage_noair"], "delay" );
			noAirDelayMs = (int)(Lexer.TryParse( delay?.Trim() ?? "", out float seconds ) ? seconds * 1000 : 0);
		}

		foreach ( var player in Doom3Ammo.PlayersNow( Scene ) )
		{
			if ( !player.IsValid() || player.GameObject.Components.GetInDescendantsOrSelf<IDamageable>() is not { MaxHealth: > 0 } damageable )
				continue;
			var go = player.GameObject;
			if ( !players.TryGetValue( go, out var state ) )
				players[go] = state = new PlayerAir();
			state.Owner = go.Network.OwnerId;
			// The game's dead player's air stays as it was (UpdateAir returns). Their breathing stops here (the mount's
			// choice: Sandbox's dead player isn't the one who comes back).
			if ( damageable.Health <= 0 )
			{
				if ( state.Airless )
				{
					state.Airless = false;
					StopNoAir( go.Network.OwnerId );
					// Their HUD's air indicator goes with it.
					Send( go, state, PlayerItems.AirPercent( state.Air ) );
				}
				continue;
			}
			int area = joined is null ? -1 : areas.AreaOf( player.WorldPosition + Vector3.Up );
			bool airless = area >= 0 && area < joined.Length && joined[area]
				&& !(world.Game is ResurrectionOfEvilMount && Doom3Powers.Has( go, EnviroTime ));
			if ( airless != state.Airless )
			{
				state.Airless = airless;
				if ( airless )
				{
					PlaySound( world.Mount, sounds.Decompress, player.WorldPosition, go.Network.OwnerId, false );
					PlaySound( world.Mount, sounds.NoAir, player.WorldPosition, go.Network.OwnerId, true );
				}
				else
					StopLoop( state, player );
			}
			for ( int i = 0; i < tics; i++ )
			{
				state.Air = PlayerItems.AirTic( state.Air, airless, out bool empty );
				if ( empty && noAir is not null && scripts.GameTime > state.LastDamage + noAirDelayMs )
				{
					state.LastDamage = scripts.GameTime;
					Hurt( player, damageable );
				}
			}
			int percent = PlayerItems.AirPercent( state.Air );
			if ( percent != state.SentPercent || state.Airless != state.SentAirless )
				Send( go, state, percent );
		}
		// Players that went (a death Sandbox destroyed before it was seen here, a disconnect): their breathing stops.
		if ( players.Count > 0 && players.Keys.Any( x => !x.IsValid() ) )
		{
			foreach ( var gone in players.Keys.Where( x => !x.IsValid() ).ToArray() )
			{
				if ( players[gone].Airless )
					StopNoAir( players[gone].Owner );
				players.Remove( gone );
			}
		}
	}

	void StopLoop( PlayerAir state, PlayerController player )
	{
		if ( player is not null )
			PlaySound( world?.Mount ?? "", sounds?.Recompress ?? "", player.WorldPosition, player.GameObject.Network.OwnerId, false );
		StopNoAir( player?.GameObject.Network.OwnerId ?? Guid.Empty );
	}

	void Hurt( PlayerController player, IDamageable damageable )
	{
		float amount = Doom3Vitals.Amount( player.GameObject, noAir, 1, true, false );
		if ( amount <= 0 )
			return;
		// noArmor 1: the game takes it all from health. Sandbox's armour takes it first (its rule, which the
		// mount keeps for armor, has no way past it).
		var info = new DamageInfo( amount, null, null ) { Origin = player.WorldPosition, Position = player.WorldPosition };
		info.Tags.Add( "doom3_noair" );
		damageable.OnDamage( info );
		PlaySound( world.Mount, sounds.AirGasp, player.WorldPosition, player.GameObject.Network.OwnerId, false );
	}

	/// <summary>Resurrection of Evil's enviro time powerup (see <see cref="Doom3Powers"/>).</summary>
	const int EnviroTime = 7;

	/// <summary>Brings the portals' states up to date: a door that opened or shut since last time set its portal's state now.</summary>
	void UpdatePortals( Doom3Areas areas )
	{
		if ( areas.DoorStates() is not var (shut, numbers) )
			return;
		if ( doorShut is null || doorShut.Length != shut.Length )
		{
			doorShut = shut.ToArray();
			doorStamp = new long[shut.Length];
			// Set as the map spawned, in the order of the entities' numbers (before anything the game did since).
			for ( int i = 0; i < shut.Length; i++ )
				doorStamp[i] = numbers[i] >= 0 ? SpawnStamp( numbers[i] ) : long.MinValue;
			dirty = true;
			refindBlockers = true;
		}
		if ( refindBlockers )
		{
			refindBlockers = false;
			var parent = Doom3EntitySync.MapParentOf( world.GameObject );
			foreach ( var blocker in blockers )
				if ( blocker.IsValid() )
					blocker.FindPortal( areas, Doom3EntitySync.MapParentOf( blocker.GameObject ) == parent );
			dirty = true;
			return;
		}
		long now = FrameNow;
		for ( int i = 0; i < shut.Length; i++ )
		{
			if ( shut[i] != doorShut[i] )
			{
				doorShut[i] = shut[i];
				doorStamp[i] = now;
				dirty = true;
			}
		}
	}

	/// <summary>When an entity's spawn set its portal's state: before every frame, in the order of its number.</summary>
	internal static long SpawnStamp( int number ) => long.MinValue / 2 + number;

	/// <summary>Whether air doesn't go through a portal now: whatever set its state last.</summary>
	bool Blocked( int portal )
	{
		long stamp = long.MinValue;
		bool blocked = false;
		if ( doorShut is not null && portal < doorShut.Length && doorStamp[portal] > long.MinValue )
		{
			stamp = doorStamp[portal];
			blocked = doorShut[portal];
		}
		foreach ( var blocker in blockers )
		{
			if ( blocker.Portal == portal && blocker.Stamp > stamp )
			{
				stamp = blocker.Stamp;
				blocked = blocker.BlocksAir;
			}
		}
		return blocked;
	}

	/// <summary>The player sounds the air plays, from the player's entityDef.</summary>
	sealed class PlayerSounds
	{
		public string Decompress = "", Recompress = "", NoAir = "", AirGasp = "";

		public static PlayerSounds Read( IdTech4Mount game )
		{
			var sounds = new PlayerSounds();
			if ( game?.Decls.Entities.GetValueOrDefault( "player_doommarine" ) is not { } def )
				return sounds;
			sounds.Decompress = game.Decls.ValueOf( def, "snd_decompress" ) ?? "";
			sounds.Recompress = game.Decls.ValueOf( def, "snd_recompress" ) ?? "";
			sounds.NoAir = game.Decls.ValueOf( def, "snd_noAir" ) ?? "";
			sounds.AirGasp = game.Decls.ValueOf( def, "snd_airGasp" ) ?? "";
			return sounds;
		}
	}

	/// <summary>
	/// Whether the local player is somewhere without air, as the host last sent it: what the HUD's <c>noAir</c> and <c>Air</c>
	/// follow (UpdateAir raises them as the player goes airless and comes out, base gamex86.dll 0x100734cf and 0x100735b9).
	/// </summary>
	public static bool LocalAirless { get; private set; }

	/// <summary>A player's air for their HUD: to them, or here if they're this machine's.</summary>
	static void Send( GameObject go, PlayerAir state, int percent )
	{
		state.SentPercent = percent;
		state.SentAirless = state.Airless;
		if ( Networking.IsActive && go.Network.Owner is { } owner && owner != Connection.Local )
		{
			using ( Rpc.FilterInclude( owner ) )
				SendAir( percent, state.Airless );
		}
		else
			(LocalAirPercent, LocalAirless) = (percent, state.Airless);
	}

	/// <summary>The local player's air, from the host, as it changes.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void SendAir( int percent, bool airless ) => (LocalAirPercent, LocalAirless) = (percent, airless);

	static SoundHandle noAirLoop;

	/// <summary>
	/// One of a player's air sounds, for everyone: where the player is, and as their own for that player. The breathing loop
	/// (<paramref name="loop"/>) is only for the player whose air it is, who hears it as their own: it follows them that way.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void PlaySound( string mount, string sound, Vector3 position, Guid player, bool loop )
	{
		if ( Application.IsDedicatedServer || string.IsNullOrEmpty( sound ) || Sandbox.Mounting.Directory.Get( mount ) is not IdTech4Mount game )
			return;
		bool own = Connection.Local is null || Connection.Local.Id == player;
		if ( loop && !own )
			return;
		if ( loop )
			noAirLoop?.Stop();
		var handle = game.FindSound( sound ) is { } shader ? Sandbox.Sound.Play( shader, position )
			: game.FindSoundFile( sound, loop ) is { } file ? Sandbox.Sound.PlayFile( file ) : null;
		if ( !handle.IsValid() )
			return;
		handle.Position = position;
		handle.DopplerScale = 0;
		if ( own )
			handle.SpacialBlend = 0;
		if ( loop )
			noAirLoop = handle;
	}

	/// <summary>The breathing loop stops for the player whose air it is.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void StopNoAir( Guid player )
	{
		if ( Connection.Local is not null && Connection.Local.Id != player && player != Guid.Empty )
			return;
		noAirLoop?.Stop();
		noAirLoop = null;
	}
}

/// <summary>An <c>info_vacuum</c>: the map's places joined to the area it's in have no air (see <see cref="Doom3Air"/>).</summary>
[Title( "Doom 3 Vacuum" ), Category( "Doom 3" ), Icon( "air" )]
public sealed class Doom3Vacuum : Component
{
	protected override void OnEnabled()
	{
		if ( !Scene.IsEditor )
			Doom3Air.Get( Scene )?.AddVacuum( this );
	}

	protected override void OnDisabled() => Doom3Air.Get( Scene )?.RemoveVacuum( this );
}

/// <summary>
/// A <c>func_portal</c> or an <c>info_vacuumSeparator</c>: what it does to the air through the portal it touches (see
/// <see cref="Doom3Air"/>). Only the air is done: the mount draws through every func_portal (see <see cref="Doom3Areas"/>).
/// </summary>
[Title( "Doom 3 Portal Blocker" ), Category( "Doom 3" ), Icon( "door_sliding" )]
public sealed class Doom3PortalBlocker : Component, IDoom3Activatable, IDoom3Saved
{
	/// <summary>An info_vacuumSeparator, which lets air through for good once activated; otherwise a func_portal, which flips.</summary>
	[Property] public bool IsSeparator { get; set; }

	/// <summary>Whether it blocks air when the map starts (a func_portal's <c>start_on</c>; always for a separator).</summary>
	[Property] public bool StartOn { get; set; }

	/// <summary>Half the size of the box about its origin that finds its portal: 32 for func_portal (its bounds grown by 32, taken to be a point), 16 for a separator.</summary>
	[Property] public float Reach { get; set; } = 16;

	/// <summary>Whether it blocks air now.</summary>
	public bool BlocksAir { get; private set; }

	/// <summary>The portal it touches, or -1.</summary>
	internal int Portal { get; private set; } = -1;

	/// <summary>When it last set its portal's state (see <see cref="Doom3Air"/>).</summary>
	internal long Stamp { get; private set; }

	string IDoom3Saved.StateName => "portalBlocker";

	protected override void OnEnabled()
	{
		if ( Scene.IsEditor )
			return;
		BlocksAir = StartOn;
		Stamp = Doom3Air.SpawnStamp( Components.Get<Doom3Entity>()?.Number ?? 0 );
		Doom3Air.Get( Scene )?.AddBlocker( this );
	}

	protected override void OnDisabled() => Doom3Air.Get( Scene )?.RemoveBlocker( this );

	/// <summary>Finds the portal it touches in the map the areas are of; none if it's another map's (one going away).</summary>
	internal void FindPortal( Doom3Areas areas, bool ofThisMap )
	{
		Portal = -1;
		if ( !ofThisMap )
			return;
		Portal = areas.FindPortal( BBox.FromPositionAndSize( WorldPosition, Reach * 2 ) );
		if ( Portal < 0 && IsSeparator )
			Log.Warning( $"Doom 3: info_vacuumSeparator '{GameObject.Name}' isn't touching a portal" );
	}

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || Doom3Air.Get( Scene ) is not { } air )
			return;
		BlocksAir = !IsSeparator && !BlocksAir;
		Stamp = air.FrameNow;
		air.PortalChanged();
	}

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		// Only what differs from the map's start is kept: an entity a save has nothing of (no record, or a save from before
		// this) reads as it spawned, not as zeros.
		bool flipped = state.Value( "flipped", BlocksAir != StartOn );
		long stamp = state.Value( "stamp", flipped ? Stamp : 0 );
		if ( !state.IsReading )
			return;
		BlocksAir = flipped ? !StartOn : StartOn;
		Stamp = flipped ? stamp : Doom3Air.SpawnStamp( Components.Get<Doom3Entity>()?.Number ?? 0 );
		Doom3Air.Get( Scene )?.PortalChanged();
	}
}
