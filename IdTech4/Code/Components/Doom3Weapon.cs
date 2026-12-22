using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// A weapon of Doom 3 (an entityDef with <c>weapon_scriptobject</c>). Players' weapons run their own script object on
/// the script VM (see <c>Doom3Weapon.Script.cs</c> and <see cref="Weapons.WeaponScript"/>); this side is what the script
/// acts on: the models, ammo, sounds, projectiles, melee and lights, from its entityDef.
/// </summary>
[Title( "Doom 3 Weapon" ), Category( "Doom 3" ), Icon( "sports_martial_arts" )]
public sealed partial class Doom3Weapon : BaseCombatWeapon
{
	/// <summary>How long the light of a shot lasts, when the weapon doesn't say (gamex86.dll).</summary>
	const float DefaultFlashTime = 0.25f;

	/// <summary>The impulse of a melee hit whose damage gives no push. Not taken from the game.</summary>
	const float BulletForce = 1500;

	/// <summary>The mount that it's from.</summary>
	[Property, Group( "Doom 3" )] public string Mount { get; set; } = "doom3";

	/// <summary>Its entityDef, such as <c>weapon_pistol</c>.</summary>
	[Property, Group( "Doom 3" )] public string Definition { get; set; }

	/// <summary>How it's turned in a holder's hand, from the way that its model faces.</summary>
	[Property, Group( "Doom 3" )] public Angles WorldModelAngles { get; set; } = new( 0, 0, 0 );

	/// <summary>
	/// For one whose pickup gives none of its ammo (its def has no <c>inv_&lt;ammoType&gt;</c>), what another of it from
	/// the spawn menu gives while one is carried: one use, its <c>ammoRequired</c>, except the soul cube's 1 soul, what a
	/// kill gives. Those are the soul cube (5 of ammo_souls, max_ammo_souls 5: base
	/// def/weapon_soulcube.def, def/player.def) and the artifact's four weapons (1000 of ammo_bloodstone, max 3000: d3xp
	/// def/weapon_bloodstone_*.def, def/d3xp-player.def), where the game's own artifact charge item, ammo_bloodstone_normal
	/// (d3xp def/d3xp-ammo.def), gives 1000 too. The game has no soul cube charge item: a kill charges it by 1
	/// (Doom3SoulCube). The mount's choice: Sandbox's repeat give adds a weapon's ammo, so it does
	/// here too. Zeroed once it's been carried, as <c>StartingAmmo</c> is.
	/// </summary>
	[Property, Hide] public int RepeatAmmo { get; set; }

	internal IdTech4Mount Game => Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount;
	internal WeaponDescription Weapon => Game?.FindWeapon( Definition );

	/// <summary>How its script's names start, such as <c>PISTOL</c>.</summary>
	string Prefix => (Weapon?.ScriptObject ?? "").Replace( "weapon_", "" ).ToUpperInvariant();

	/// <summary>A number that its script defines, by what's after its prefix, such as <c>FIRERATE</c>.</summary>
	float Define( string name, float fallback ) => Weapon?.Defines?.Get( $"{Prefix}_{name}", fallback ) ?? fallback;

	/// <summary>Set it up as the game has it, for its prefab.</summary>
	internal void Configure( IdTech4Mount mount, WeaponDescription weapon )
	{
		Mount = mount.Ident;
		Definition = weapon.Name;
		DisplayName = weapon.Title;
		PreferredSlot = weapon.Slot;
		// Sandbox's inventory has 6 slots by default and puts every slot past the last in it (the double-barrel's 5 and the
		// artifact's 12-15 share it); with equal SlotOrder, ties fall to hierarchy order, which a late joiner gets in network
		// order. The game's slot as the order keeps the list and number-key choice the same on every machine. Each game numbers
		// its own (Resurrection of Evil's player def renumbers them: its double-barrel is 5, as base's hand grenade is), so
		// with both games' weapons carried two could still tie: each game's numbers keep their order, and a tie goes to base.
		SlotOrder = Math.Max( weapon.Slot, 0 ) * 2 + mount.SlotOrderTieBreak;
		// The PDA below anything else: Sandbox takes out the best item left when a gun is empty or dropped, and the game never
		// chooses the PDA by itself (weapon12_best 0).
		Value = IsPda ? -1 : Math.Max( weapon.Slot, 0 );
		DeployTime = 0;

		var ammo = mount.FindAmmo( weapon.AmmoType );
		UsesAmmo = ammo is not null && weapon.AmmoRequired > 0;
		UsesClips = UsesAmmo && weapon.ClipSize > 0;
		ClipMaxSize = Math.Max( weapon.ClipSize, 0 );
		PrimaryAmmoType = UsesAmmo ? ammo : null;
		StartingAmmo = UsesAmmo ? weapon.StartingAmmo : 0;
		RepeatAmmo = !UsesAmmo || weapon.StartingAmmo > 0 ? 0
			: string.Equals( weapon.AmmoType, "ammo_souls", StringComparison.OrdinalIgnoreCase ) ? 1
			: weapon.AmmoRequired;
		AutoReload = true;
		CanCancelReload = false;

		DisplayIcon = HudIcons.GetValueOrDefault( weapon.Name ?? "" ) is { } icon ? mount.FindTexture( ImageProgram.Of( icon ) ) : null;

		HoldType = HoldTypes.GetValueOrDefault( weapon.ScriptObject ?? "", WeaponHolds.Pistol );
		Handedness = HoldType == WeaponHolds.Pistol ? WeaponHandedness.Right : WeaponHandedness.Both;

		// For NPCs, which pull the trigger themselves: the rate from the script's defines.
		float rate = Define( "FIRERATE", 0 ) is > 0 and var r ? r : Define( "FIREDELAY", 0 ) is > 0 and var d ? d : 0.5f;
		if ( Define( "FIRE_SKIPFRAMES", 0 ) is > 0 and var skip )
			rate = skip / (weapon.Defines?.Get( "GAME_FPS", 60 ) ?? 60);
		PrimaryDelay = rate;
		PrimaryAutomatic = true;
		// And how long their reload takes: the view model's, for the shotgun its loop for each two shells.
		float Seconds( string anim ) => FindAnim( anim ) is { } found ? Weapons.WeaponScript.AnimLength( found ) / 1000f : 0;
		if ( Seconds( "reload" ) is > 0 and var reload )
			ReloadTime = reload;
		else if ( Seconds( "reload_loop" ) is > 0 and var loop )
		{
			IncrementalReloading = true;
			ReloadStartTime = Seconds( "reload_start" );
			ReloadTime = loop / Math.Max( Define( "RELOADRATE", 1 ), 1 );
		}
		var projectile = weapon.Projectile;
		Ballistics = Ballistics with
		{
			Damage = weapon.Melee?.Damage ?? projectile?.Damage?.Damage ?? 0,
			Range = weapon.Melee is not null ? weapon.MeleeDistance : projectile?.IsBullet == true ? projectile.Range : 2048,
			Pellets = (int)Math.Max( 1, Define( "NUMPROJECTILES", 1 ) ),
			Radius = 0,
		};
		Npc = Npc with { MaxRange = weapon.Melee is not null ? NpcMeleeApproach : Npc.MaxRange };
		UsableByNpcs = weapon.ScriptObject is not ("weapon_flashlight" or "weapon_handgrenade" or "weapon_bfg" or "item_pda" or "weapon_soulcube"
			or "weapon_grabber") && weapon.ScriptObject?.StartsWith( "weapon_bloodstone_", StringComparison.OrdinalIgnoreCase ) != true;
	}

	/// <summary>
	/// The game's own HUD icon of each weapon, for Sandbox's weapon list and pickup notice (<see cref="BaseInventoryItem.DisplayIcon"/>).
	/// The weapon defs' <c>icon</c> (guis/assets/hud/wpn_N) names images neither game has, but for wpn_9 (a small chainsaw
	/// glyph, the chainsaw's <c>inv_icon</c>). Base's HUDs pick the icon by weapon number: hud.gui's weapon select
	/// (WeapIcon0..11 backgrounds) and mphud.gui's gui/hud/* materials (patd.mtr), which map these images. Resurrection of
	/// Evil's hud.mtr has gui/hud/shotgundouble, grabber and bloodstone mapping its three; what uses them wasn't found (no
	/// .gui or def names them, nor does its gamex86.dll), so those are assumed. The PDA's is the HUD's PDA icon.
	/// </summary>
	static readonly Dictionary<string, string> HudIcons = new( StringComparer.OrdinalIgnoreCase )
	{
		["weapon_fists"] = "guis/assets/hud/icons/fistw",
		["weapon_pistol"] = "guis/assets/hud/icons/pistolw",
		["weapon_shotgun"] = "guis/assets/hud/icons/shotgunw",
		["weapon_machinegun"] = "guis/assets/hud/icons/machinegunw",
		["weapon_chaingun"] = "guis/assets/hud/icons/chaingunw",
		["weapon_handgrenade"] = "guis/assets/hud/icons/grenadew",
		["weapon_plasmagun"] = "guis/assets/hud/icons/plasmagunw",
		["weapon_rocketlauncher"] = "guis/assets/hud/icons/rocketlauncherw",
		["weapon_bfg"] = "guis/assets/hud/icons/bfgw",
		["weapon_soulcube"] = "guis/assets/hud/icons/scubew",
		["weapon_chainsaw"] = "guis/assets/hud/icons/chainsaww",
		["weapon_flashlight"] = "guis/assets/hud/icons/flashlightw",
		["weapon_pda"] = "guis/assets/hud/icons/pda",
		["weapon_shotgun_double"] = "guis/assets/hud/icons/doublebarrelw",
		["weapon_grabber"] = "guis/assets/hud/icons/grabberw",
		["weapon_bloodstone_passive"] = "guis/assets/hud/icons/bloodorbw",
		["weapon_bloodstone_active1"] = "guis/assets/hud/icons/bloodorbw",
		["weapon_bloodstone_active2"] = "guis/assets/hud/icons/bloodorbw",
		["weapon_bloodstone_active3"] = "guis/assets/hud/icons/bloodorbw",
	};

	/// <summary>How the engine's bodies hold each of them.</summary>
	static readonly Dictionary<string, string> HoldTypes = new( StringComparer.OrdinalIgnoreCase )
	{
		["weapon_fists"] = WeaponHolds.Fists,
		["weapon_flashlight"] = WeaponHolds.Melee,
		["weapon_chainsaw"] = WeaponHolds.MeleeTwoHanded,
		["weapon_pistol"] = WeaponHolds.Pistol,
		["weapon_shotgun"] = WeaponHolds.Shotgun,
		["weapon_machinegun"] = WeaponHolds.Smg,
		["weapon_chaingun"] = WeaponHolds.Rifle,
		["weapon_handgrenade"] = WeaponHolds.Throwable,
		["weapon_plasmagun"] = WeaponHolds.Rifle,
		["weapon_rocketlauncher"] = WeaponHolds.Shoulder,
		["weapon_bfg"] = WeaponHolds.Rifle,
		["item_pda"] = WeaponHolds.Pistol,
		["weapon_shotgun_double"] = WeaponHolds.Shotgun,
		["weapon_grabber"] = WeaponHolds.Rifle,
	};

	#region Ammo

	/// <summary>
	/// What's carried of its ammo type in the game's terms, where what's in the clip counts as carried: here what's carried
	/// is apart from the clip, so the two are added up.
	/// </summary>
	int AmmoCount => !UsesAmmo ? 0 : (UsesPrimaryClip ? Math.Max( ClipSeen, 0 ) : 0) + Math.Min( Ammo1Pool, int.MaxValue / 2 );

	/// <summary>
	/// The game's ammoClip: what's in the clip, 0 for a weapon with ammo but no clip, -1 for one with neither (the dhewm3
	/// traces' fists).
	/// </summary>
	int AmmoInClip => UsesPrimaryClip ? Math.Max( ClipSeen, 0 ) : UsesAmmo ? 0 : -1;

	/// <summary>
	/// What the owner's own script last made the clip, until the host's copy says the same (or a second passes). Clip1 is
	/// synced from the host and a client's write to it is dropped, so without this a client's script would see its reload's
	/// addToClip a tic or more late and take the empty branch (the double-barrel would go out of ammo with a full clip).
	/// </summary>
	int ownerClip = -1;
	RealTimeSince ownerClipSince;

	int ClipSeen
	{
		get
		{
			if ( ownerClip < 0 )
				return Clip1;
			if ( Clip1 == ownerClip || ownerClipSince > 1f )
			{
				ownerClip = -1;
				return Clip1;
			}
			return ownerClip;
		}
	}

	/// <summary>
	/// The owner's own reserve spends, per inventory and ammo type, until the host's pool moves from what it was at the
	/// spend (or a second passes), as <see cref="ClipSeen"/> does for the clip: the inventory's ammo is synced from the host,
	/// so a client's script would see its reload take from what's carried a tic or two after the clip filled. Shared by every
	/// Doom 3 weapon of the inventory, as the pool is. A move of the host's pool up (a pickup), or to or past the prediction,
	/// ends it; ended only by reaching the predicted value, it would hide a pickup on the host meanwhile for up to the second.
	/// A move down that stops short is an earlier of several spends in flight, and the prediction stays.
	/// </summary>
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BaseInventoryComponent, Dictionary<BaseAmmoResource, (int Value, int HostAtSpend, RealTimeSince Since)>> ownerReserve = new();

	/// <summary>
	/// The reserve as others see it (<see cref="BaseCombatWeapon.Ammo1"/>, which Sandbox's HUD and pickup notices show): the
	/// pool, but for Resurrection of Evil's artifact its uses, charge / 1000 and at most 3, as the game's HUD shows them
	/// (d3xp UpdateHudAmmo 0x1007cd60; it has no clip, so the HUD's clip is off, the game's "--"). The scripts and every spend
	/// read the pool in points (<see cref="Reserve"/>).
	/// </summary>
	protected override int GetReserveAmmo( BaseAmmoResource ammoType )
	{
		int pool = Reserve( ammoType );
		return IsArtifact && ammoType is not null && ammoType == PrimaryAmmoType ? Math.Clamp( pool / 1000, 0, 3 ) : pool;
	}

	/// <summary>What's carried of the weapon's own ammo, in the game's points: what the scripts read and spend.</summary>
	int Ammo1Pool => Reserve( PrimaryAmmoType );

	/// <summary>The pool of an ammo type as this machine sees it: the host's, or the owner's own spends until the host agrees.</summary>
	int Reserve( BaseAmmoResource ammoType )
	{
		int host = base.GetReserveAmmo( ammoType );
		if ( Networking.IsHost || ammoType is null || Inventory is not { } inventory || !ownerReserve.TryGetValue( inventory, out var seen )
			|| !seen.TryGetValue( ammoType, out var mine ) )
			return host;
		// The host's pool going down but not yet to the prediction is an earlier spend of several in flight: keep predicting
		// from there. Anything else that moves it (up, a pickup; to or past the prediction) ends it.
		if ( host < mine.HostAtSpend && host > mine.Value && mine.Since <= 1f )
		{
			seen[ammoType] = mine with { HostAtSpend = host };
			return mine.Value;
		}
		if ( host != mine.HostAtSpend || mine.Since > 1f )
		{
			seen.Remove( ammoType );
			return host;
		}
		return mine.Value;
	}

	/// <summary>On a client only what's seen here goes down: <see cref="SetAmmo"/>, its one caller there, tells the host.</summary>
	protected override int TakeReserveAmmo( BaseAmmoResource ammoType, int amount )
	{
		if ( Networking.IsHost || ammoType is null || Inventory is not { } inventory )
			return base.TakeReserveAmmo( ammoType, amount );
		int before = Reserve( ammoType );
		int taken = Math.Min( before, amount );
		if ( taken <= 0 )
			return 0;
		// What the host's pool is now: a second spend before the host answers the first keeps the first's, as the pool
		// hasn't moved since.
		var seen = ownerReserve.GetOrCreateValue( inventory );
		int hostAtSpend = seen.TryGetValue( ammoType, out var pending ) ? pending.HostAtSpend : base.GetReserveAmmo( ammoType );
		seen[ammoType] = (before - taken, hostAtSpend, 0);
		return taken;
	}

	void SetOwnerClip( int clip )
	{
		if ( Networking.IsHost )
			return;
		ownerClip = Math.Max( clip, 0 );
		ownerClipSince = 0;
	}

	/// <summary>
	/// Make what's carried (the clip counted) and what's in the clip so: shots take from the clip, or from what's carried
	/// for a weapon without one; loading moves from what's carried into the clip. Never adds to what's carried. The owner
	/// does it at once and the host is told (the clip and the reserve are the host's).
	/// </summary>
	void SetAmmo( int count, int clip )
	{
		if ( !UsesAmmo || PrimaryAmmoType is null )
			return;
		if ( !UsesPrimaryClip )
		{
			if ( count < Ammo1Pool )
				TellReserveTaken( TakeReserveAmmo( PrimaryAmmoType, Ammo1Pool - count ) );
			return;
		}
		int oldClip = Math.Max( ClipSeen, 0 );
		int reserve = count - clip;
		if ( reserve < Ammo1Pool )
		{
			int moved = TakeReserveAmmo( PrimaryAmmoType, Ammo1Pool - reserve );
			if ( clip > oldClip )
				clip = oldClip + Math.Min( clip - oldClip, moved );
			// What goes into the clip the host takes as it loads it (HostLoadClip).
			TellReserveTaken( moved - Math.Max( clip - oldClip, 0 ) );
		}
		else if ( clip > oldClip )
		{
			clip = oldClip;
		}
		if ( clip < oldClip )
		{
			if ( Networking.IsHost )
				TakePrimaryAmmo( oldClip - clip );
			else
			{
				SetOwnerClip( clip );
				HostTakeClip( oldClip - clip );
			}
		}
		else if ( clip > oldClip )
		{
			Clip1 = clip;
			if ( !Networking.IsHost )
			{
				SetOwnerClip( clip );
				HostLoadClip( clip - oldClip );
			}
		}
	}

	/// <summary>
	/// On the host, on a base game level change: the clip is filled from what's carried, which stays the same in all. Base
	/// saves no clips for the next map, and what it saves of each ammo type counts the clip, so the weapon comes back with
	/// as full a clip as that allows (dhewm3, alphalabs4 to enpro: a machine gun with 56 in the clip and 91 in all arrived
	/// with 60 and 91). Only the weapon in hand was seen; the others are assumed to do the same.
	/// </summary>
	internal void FillClipFromCarried()
	{
		if ( !Networking.IsHost || !UsesPrimaryClip || PrimaryAmmoType is null )
			return;
		int clip = Math.Max( Clip1, 0 );
		int moved = base.TakeReserveAmmo( PrimaryAmmoType, Math.Max( ClipMaxSize - clip, 0 ) );
		if ( moved > 0 )
			Clip1 = clip + moved;
	}

	/// <summary>On a client, tells the host what the owner took from what's carried, through the inventory's own RPC.</summary>
	void TellReserveTaken( int amount )
	{
		if ( amount > 0 && !Networking.IsHost )
			base.TakeReserveAmmo( PrimaryAmmoType, amount );
	}

	/// <summary>What the owner moved into the clip. It comes out of what's carried here, so the clip gets no more than that has.</summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostLoadClip( int amount )
	{
		if ( !UsesPrimaryClip || PrimaryAmmoType is null )
			return;
		int clip = Math.Max( Clip1, 0 );
		int moved = base.TakeReserveAmmo( PrimaryAmmoType, Math.Clamp( amount, 0, Math.Max( ClipMaxSize - clip, 0 ) ) );
		if ( moved > 0 )
			Clip1 = clip + moved;
	}

	/// <summary>
	/// What the owner's shot took from the clip. The base's TakePrimaryAmmo checks the clip it sees, which on a client lags
	/// the owner's own changes, so the owner sends the spend itself.
	/// </summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostTakeClip( int amount )
	{
		if ( amount > 0 )
			Clip1 = Math.Max( 0, Math.Max( Clip1, 0 ) - amount );
	}

	/// <summary>
	/// What comes with it goes to what's carried, as in the game, and it comes loaded out of that. Whether the game loads a
	/// new weapon wasn't checked.
	/// </summary>
	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		Doom3EntitySync.Get( Scene )?.WeaponMade( this );
		// The base seeds what's carried only when there's none of it yet, and fills the clip from nothing.
		bool isNew = UsesPrimaryClip && Clip1 < 0;
		if ( isNew )
			Clip1 = 0;
		int given = UsesAmmo ? StartingAmmo : 0;
		StartingAmmo = 0;
		RepeatAmmo = 0;
		base.OnAdded( inventory );
		if ( given > 0 && PrimaryAmmoType is not null )
			given = inventory.GiveAmmo( PrimaryAmmoType, given );
		if ( isNew )
			Clip1 += TakeReserveAmmo( PrimaryAmmoType, Math.Min( ClipMaxSize, Ammo1Pool ) );
		KeepsClip = Doom3SaveState.WillKeepClip( this, inventory );
		GivePersonalPda();
		if ( mapTargets is { } targets )
		{
			mapTargets = null;
			TellPickup( inventory, PrimaryAmmoType is not null ? given : 0 );
			Doom3Entity.ActivateTargets( Scene, targets, TakerOf( inventory ) );
		}
	}

	/// <summary>
	/// On the host: the game's own notice of a map's weapon, on the HUD of the player who has it now: the name of the ammo that
	/// came with it, or its own if none did (GiveItem, base gamex86.dll 0x10080ead: the item's name only if what it gave
	/// added none).
	/// </summary>
	void TellPickup( BaseInventoryComponent inventory, int ammo )
	{
		if ( ammo > 0 )
			Doom3Hud.TellPickup( TakerOf( inventory ), PrimaryAmmoType.Title, "" );
		else if ( Game is { } game && game.Decls.Entities.GetValueOrDefault( Definition?.ToLowerInvariant() ?? "" ) is { } def )
			Doom3Hud.TellPickup( TakerOf( inventory ), game.SpawnArgOf( def, "inv_name" ), game.SpawnArgOf( def, "inv_icon" ) );
	}

	/// <summary>The player whose inventory it is, as what's activated by taking a weapon is given it.</summary>
	static GameObject TakerOf( BaseInventoryComponent inventory ) => Doom3Entity.PlayerOf( inventory.GameObject )?.GameObject ?? inventory.GameObject;

	/// <summary>
	/// A map's may have to be activated first (<see cref="Doom3Item"/>), and isn't for a player who hasn't arrived in the map
	/// yet (<see cref="Doom3LevelChange.IsComing"/>). Only the host knows either.
	/// </summary>
	protected override bool OnCanPickup( BaseInventoryComponent inventory ) =>
		!(Doom3EntitySync.IsAuthority && Components.Get<Doom3Item>() is { } item
			&& (!item.CanBeTaken || Doom3LevelChange.IsComing( Doom3Entity.PlayerOf( inventory.GameObject ) ))) && base.OnCanPickup( inventory );

	/// <summary>Picking up one that's carried already gives what ammo it comes with, as the game does.</summary>
	protected override bool OnAdding( BaseInventoryComponent inventory )
	{
		var existing = inventory.GetComponentsInChildren<Doom3Weapon>( true ).FirstOrDefault( x => x != this && x.Definition == Definition && x.Inventory == inventory );
		if ( existing is null )
		{
			if ( !base.OnAdding( inventory ) )
				return false;
			LeaveMap();
			return true;
		}
		// A map's item gives what the game's does: nothing more than its def's ammo.
		bool fromMap = Components.Get<Doom3Entity>() is { Number: >= 0 };
		int amount = StartingAmmo > 0 ? StartingAmmo : fromMap ? 0 : RepeatAmmo;
		if ( existing.UsesAmmo && existing.PrimaryAmmoType is not null && amount > 0 && inventory.GiveAmmo( existing.PrimaryAmmoType, amount ) > 0 )
		{
			if ( Components.Get<Doom3Item>() is { } item )
			{
				Doom3Hud.TellPickup( TakerOf( inventory ), existing.PrimaryAmmoType.Title, "" );
				item.Taken( TakerOf( inventory ) );
			}
			else
				GameObject.Destroy();
		}
		return false;
	}

	/// <summary>
	/// Taken on the host to be kept. It's a map entity no longer, so once it's dropped again it's a weapon like any other: it
	/// activates nothing, and needn't be activated. One that the map bound to another entity is a local copy on every machine (see
	/// <c>MapBuilder</c>): clients remove theirs, and the host's becomes a network object, as what's in an inventory has to be.
	/// </summary>
	void LeaveMap()
	{
		// Every weapon picked up comes here; only one that lay in the map is the map's.
		if ( Components.Get<Doom3Entity>() is not { Number: >= 0 } entity )
			return;
		fromMap = true;
		SetSaved();
		mapTargets = entity.Targets.ToArray();
		bool networked = Doom3EntitySync.IsNetworked( GameObject );
		if ( !networked )
			Doom3EntitySync.Get( Scene )?.Removed( entity );
		foreach ( var part in new Component[] { entity, Components.Get<Doom3Item>() } )
		{
			if ( !part.IsValid() )
				continue;
			part.Destroy();
			// On clients too: left there it has the id that the map's own gets when the same map is loaded again, and that
			// one then comes without its weapon's definition.
			if ( GameObject.Network.Active )
				GameObject.Network.Refresh( part );
		}
		if ( networked )
			return;
		GameObject.SetParent( null, true );
		if ( GetComponent<Rigidbody>( true ) is { } body )
			body.MotionEnabled = true;
		GameObject.NetworkMode = NetworkMode.Object;
		GameObject.NetworkSpawn();
	}

	/// <summary>On the host: whether it was taken from its map in this session, whose object it was until then.</summary>
	bool fromMap;

	/// <summary>On the host: what the map's weapon it was targets, until it's in the inventory that took it.</summary>
	string[] mapTargets;

	/// <summary>
	/// A weapon taken from a map is saved like any other, so that one that's dropped lies there after a load. With the map
	/// itself not saved it would lie there twice, as the map then has its own again.
	/// </summary>
	void SetSaved()
	{
		if ( !fromMap )
			return;
		if ( Doom3SaveState.SavesMap )
			GameObject.Flags &= ~GameObjectFlags.NotSaved;
		else
			GameObject.Flags |= GameObjectFlags.NotSaved;
	}

	/// <summary><see cref="Doom3SaveState.SavesMap"/> was changed: what's been taken from maps is saved or not as it says now.</summary>
	internal static void SavesMapChanged( Scene scene )
	{
		foreach ( var weapon in scene?.Components.GetAll<Doom3Weapon>( FindMode.EverythingInSelfAndDescendants ).ToArray() ?? [] )
			weapon.SetSaved();
	}

	/// <summary>The HUD of this machine's player's weapon (BaseCombatWeapon calls it each frame it's held): the game's crosshair GUI, see <see cref="Doom3Crosshair"/>.</summary>
	public override void DrawHud( Painter painter, Vector2 crosshair )
	{
		// Hidden whenever Sandbox hides its own (BaseSandboxWeapon.DrawHud): the crosshair setting off, photo mode, driving or
		// a camera view. Sandbox keeps it in third person, so the mount does too (the game has
		// none there).
		if ( IsActive && IsHeld && GameShowsCrosshair() )
			Doom3Crosshair.Get( Scene )?.Want( this, crosshair );
	}

	/// <summary>
	/// The game's own <c>Hud.IsVisible( HudElement.Crosshair )</c> where it has one (Sandbox: game/addons/sandbox/Code/Utility/HUD.cs),
	/// found through the type library as the mount can't name the game's types (as <see cref="Doom3Ammo.GiveAmmo"/>); a game
	/// without it shows the crosshair.
	/// </summary>
	static bool GameShowsCrosshair()
	{
		if ( !crosshairQueryFound )
		{
			crosshairQueryFound = true;
			var element = TypeLibrary.GetType( "HudElement" );
			if ( element?.TargetType is { IsEnum: true } enumType && Enum.TryParse( enumType, "Crosshair", out var value ) )
			{
				crosshairElement = value;
				crosshairQuery = TypeLibrary.GetType( "Hud" )?.Methods.FirstOrDefault( x => x.Name == "IsVisible" && x.IsStatic
					&& x.ReturnType == typeof( bool ) && x.Parameters.Length == 1 && x.Parameters[0].ParameterType == enumType );
			}
		}
		return crosshairQuery is null || crosshairQuery.InvokeWithReturn<bool>( null, [crosshairElement] );
	}

	static bool crosshairQueryFound;
	static MethodDescription crosshairQuery;
	static object crosshairElement;

	/// <summary>The base reloads for an NPC, which has no script; a player's weapon is reloaded by its script.</summary>
	public override bool CanReload() => Holder is not PlayerController && base.CanReload();

	#endregion

	#region Models

	/// <summary>Making the view model: the first raise of each weapon in a session stalls in here (model, materials, screens).</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeCreateView = new( "Doom3Weapon.CreateViewModel" );

	/// <summary>Making the model in hands.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeCreateWorld = new( "Doom3Weapon.CreateWorldModel" );

	protected override void CreateViewModel()
	{
		if ( ViewModel.IsValid() || IsProxy || Holder is not PlayerController || Weapon is not { } weapon )
			return;
		using var scope = ScopeCreateView.Start();
		if ( Game.Decls.Models.GetValueOrDefault( weapon.ViewModel ?? "" ) is not { } decl || Game.Decls.Resolve( decl ).Mesh is not { } mesh )
			return;
		var model = Model.Load( $"mount://{Mount}/{mesh}.vmdl" );
		if ( model is null || model.IsError )
			return;

		var go = new GameObject( GameObject, false, $"{DisplayName} (view)" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
		go.Tags.Add( "firstperson", "viewmodel" );
		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		renderer.PlaybackRate = 0;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		var view = go.AddComponent<Doom3WeaponView>();
		view.Renderer = renderer;
		view.Weapon = this;
		view.Offset = Game.Decls.Resolve( decl ).Offset;
		CreateScreens( go, mesh );
		CreateGuiLight( go );
		go.Enabled = true;
		ViewModel = go;
		ApplySkin();
	}

	protected override void CreateWorldModel()
	{
		using var scope = ScopeCreateWorld.Start();
		DestroyWorldModel();
		var holder = HolderRenderer;
		if ( !holder.IsValid() || Weapon is not { } weapon )
			return;
		// Its model in hands is the one for third person, or else the one that lies in the world.
		string path = Game.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is { } decl && Game.Decls.Resolve( decl ).Mesh is { } mesh ? mesh : weapon.PickupModel;
		var model = path is null ? null : Model.Load( $"mount://{Mount}/{path}.vmdl" );
		if ( model is null || model.IsError )
			return;

		// Its origin at the player's attach joint (the def's joint_attach), as the game binds it. With the marine's own holds
		// (Doom3Weapon.Holds.cs) the hold bone is that joint, turned as the marine's animations turn it, so the model sits on
		// it as it is (the rocket launcher on the left hand's). Otherwise (an NPC, or a body without the hold slot) it's held
		// in one of the engine's stances, turned to point along the hand bone by its idle pose (HandTurn).
		bool held = UsesHolds( holder );
		var bone = holder.GetBoneObject( held ? Holds.HoldBone : HoldBone ) ?? holder.GameObject;
		var go = new GameObject( bone, true, DisplayName );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.LocalTransform = new Transform( 0, WorldModelAngles.ToRotation() * (held ? Rotation.Identity : HandTurn( weapon )) );
		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		// Posed by its idle animation, as the game plays it on the model in the hand. The mesh's own bind pose is where the
		// gun was in the scene it was cut from (worldpistol's body joint 50 units above and 17 to the side of its origin,
		// turned a quarter); the animation's base frame has it at the origin, which is the hand's attach joint (its
		// ATTACHER joint renamed origin, -clearorigin).
		var idle = IdleSequence( weapon, model );
		if ( idle is not null )
		{
			renderer.Sequence.Name = idle;
			renderer.Sequence.Looping = true;
			// Posed now: the engine's animation pass may have run this frame already, which would draw the bind pose once.
			if ( renderer.SceneModel.IsValid() )
				renderer.SceneModel.Update( 0 );
		}
		// From then on it plays what the script plays (Doom3Weapon.WorldAnim.cs); a player's in the marine's holds starts in
		// its bind pose, as the game's does. Set as the world model first: the setup starts what's synced through it, so set
		// after, it would leave a late joiner's copy of a weapon already out in its bind pose until its next animation (the
		// plasma gun held by a client).
		WorldModel = go;
		SetUpWorldPose( renderer, idle, held && Holder is PlayerController );
		if ( HasGroup( model, MeshBuilder.GroupWithoutLast( null ) ) )
			UseGroup( renderer, MeshBuilder.GroupWithoutLast( null ) );
		worldParms.Reset();
		worldParms.Bind( renderer );
		AddWorldSprites( renderer, path );
	}

	/// <summary>
	/// The world model's sequence for its <c>idle</c> animation. The model takes each animation file once, under the first name
	/// its declaration gives it (SkinnedModelLoader), so worldmodel_plasmagun's idle is its "raise", which comes first with the
	/// same file. Null if it has none.
	/// </summary>
	string IdleSequence( WeaponDescription weapon, Model model )
	{
		var names = model.AnimationNames;
		if ( names.Contains( "idle" ) )
			return "idle";
		if ( Game.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is not { } decl )
			return null;
		var animations = Game.Decls.Resolve( decl ).Animations;
		var idle = animations.FirstOrDefault( x => x.Name.Equals( "idle", StringComparison.OrdinalIgnoreCase ) ).Paths;
		if ( idle is not { Count: > 0 } )
			return null;
		return animations.Where( x => x.Paths.Count > 0 && x.Paths[0] == idle[0] ).Select( x => x.Name ).FirstOrDefault( names.Contains );
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		if ( ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { } weaponView )
			weaponView.Place( camera, view );
	}

	string skin;

	/// <summary>Draw the view model with a skin, by its name (<c>setSkin</c>). Empty is its own materials.</summary>
	void SetSkin( string name )
	{
		skin = string.IsNullOrWhiteSpace( name ) ? null : DeclName.Normalize( name );
		ApplySkin();
	}

	void ApplySkin()
	{
		if ( !ViewModel.IsValid() || ViewModel.GetComponent<SkinnedModelRenderer>() is not { } renderer )
			return;
		// Skins are material groups, named without "skins/" (see ModelSkins). Each has a copy without what's drawn last (the
		// screens that read the GUI), used where the model has one. The muzzle flashes and glows stay: they're drawn by the
		// model's shader parms (see Doom3Weapon.Parms.cs), as the game draws them.
		var group = skin is null ? "default" : skin.StartsWith( "skins/" ) ? skin["skins/".Length..] : skin;
		if ( !HasGroup( renderer.Model, group ) )
			group = "default";
		var withoutLast = MeshBuilder.GroupWithoutLast( group );
		viewParms.Release();
		UseGroup( renderer, HasGroup( renderer.Model, withoutLast ) ? withoutLast : group );
		viewParms.Bind( renderer );
	}

	internal static bool HasGroup( Model model, string group ) =>
		model is not null && Enumerable.Range( 0, model.MaterialGroupCount ).Any( x => model.GetMaterialGroupName( x ) == group );

	/// <summary>
	/// Draw a renderer's model with one of its material groups, by putting each of the group's materials in place of
	/// the first group's. Choosing the group by name (<see cref="ModelRenderer.MaterialGroup"/>) has the engine draw
	/// some surfaces with another surface's material: once any group was chosen, even "default", the chaingun's
	/// muzzle flash came out as a square of the gun's own texture, and choosing none again didn't undo it.
	/// </summary>
	internal static void UseGroup( ModelRenderer renderer, string group )
	{
		var model = renderer.Model;
		if ( model is null || model.MaterialGroupCount == 0 )
			return;
		var first = model.GetMaterials( 0 ).ToArray();
		int index = model.GetMaterialGroupIndex( group ?? "" );
		var chosen = index > 0 ? model.GetMaterials( index ).ToArray() : first;
		var all = model.Materials;
		for ( int i = 0; i < all.Length; i++ )
		{
			int slot = Array.IndexOf( first, all[i] );
			renderer.Materials.SetOverride( i, slot >= 0 && slot < chosen.Length && chosen[slot] != first[slot] ? chosen[slot] : null );
		}
	}

	#endregion

	#region Animation

	/// <summary>What the view model is playing, which its script started at a game time (the weapon clock's milliseconds).</summary>
	sealed class Playing
	{
		public string Sequence;
		public float Duration;
		public bool IsCycle;
		public int StartMs;

		/// <summary>How long it takes to blend in from what was playing, in seconds.</summary>
		public float BlendTime;

		/// <summary>Which one it is, so that an animation played again is seen to start over.</summary>
		public int Serial;

		/// <summary>Its md5anim file, or null.</summary>
		public string Path;
	}

	Playing playing;
	int playSerial;

	/// <summary>Parsed view model animations, by mount and file, for <see cref="TryPendingViewJoint"/>.</summary>
	static readonly Dictionary<(string Mount, string Path), Md5Anim> pendingAnims = [];

	/// <summary>What was read from a mount's animations goes, as it's shut down; the other mount's is read again.</summary>
	internal static void ForgetFiles()
	{
		pendingAnims.Clear();
		handTurns.Clear();
		idleViewJoints.Clear();
	}

	/// <summary>
	/// The sequence of the view model, how far into it it is, which time it's been played and how long it blends in
	/// over, for <see cref="Doom3WeaponView"/>. How far in is from the weapon clock between its frames, so the drawn
	/// animation goes on smoothly whatever the frame rate.
	/// </summary>
	internal (string Sequence, float Time, int Serial, float BlendTime) AnimationPose
	{
		get
		{
			if ( playing is null )
				return default;
			double now = Doom3ScriptSystem.Get( Scene )?.WeaponDrawMs ?? playing.StartMs;
			float elapsed = (float)Math.Max( 0, (now - playing.StartMs) / 1000.0 );
			float time = playing.IsCycle && playing.Duration > 0 ? elapsed % playing.Duration : Math.Min( elapsed, playing.Duration );
			return (playing.Sequence, time, playing.Serial, playing.BlendTime);
		}
	}

	/// <summary>
	/// The animation that a name stands for, as the game finds it (gamex86.dll). A name that ends in a digit is that
	/// animation alone. Any other stands for every animation that's it, or it followed by digits, one of which is chosen
	/// at random: the scripts play "fire", "raise" and "reload_loop", which models have as "fire1" to "fire3", "raise1"
	/// and "reload_loop1" to "reload_loop3".
	/// </summary>
	Weapons.WeaponAnim FindAnim( string name )
	{
		if ( Weapon is not { } weapon || Game.Decls.Models.GetValueOrDefault( weapon.ViewModel ?? "" ) is not { } decl || string.IsNullOrEmpty( name ) )
			return null;
		var animations = Game.Decls.Resolve( decl ).Animations;
		var found = char.IsAsciiDigit( name[^1] )
			? animations.Where( x => x.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) ).ToArray()
			: animations.Where( x => x.Name.TrimEnd( "0123456789".ToCharArray() ).Equals( name, StringComparison.OrdinalIgnoreCase ) ).ToArray();
		if ( found.Length == 0 )
			return null;

		var (animName, paths) = found[System.Random.Shared.Next( found.Length )];
		int index = System.Random.Shared.Next( paths.Count );
		var (frames, rate) = Game.AnimationLength( paths[index] );
		var commands = FrameCommandsOf( decl, animName )
			.Select( x => new Weapons.WeaponFrameCommand( x.Frame, x.Command, x.Arguments.Count > 0 ? string.Join( " ", x.Arguments ) : null ) ).ToArray();
		// Named as the script asked for it, as the dhewm3 traces name it ("fire" for the pistol's fire1).
		return new Weapons.WeaponAnim( name, paths.Count > 1 ? $"{animName}_{index + 1}" : animName, frames, rate, commands );
	}

	IReadOnlyList<FrameCommand> FrameCommandsOf( ModelDecl decl, string animation )
	{
		for ( int depth = 0; decl is not null && depth < 16; depth++ )
		{
			if ( decl.FrameCommands.TryGetValue( animation, out var commands ) )
				return commands.OrderBy( x => x.Frame ).ToArray();
			decl = decl.Parent is null ? null : Game.Decls.Models.GetValueOrDefault( decl.Parent );
		}
		return [];
	}

	/// <summary>The view model starts an animation that the script played, from a game time, blending in over so long.</summary>
	void AnimStarted( Weapons.WeaponAnim anim, int startMs, int blendMs, bool cycle )
	{
		playing = new Playing
		{
			Sequence = anim.Sequence,
			Duration = Weapons.WeaponScript.AnimLength( anim ) / 1000f,
			IsCycle = cycle,
			StartMs = startMs,
			BlendTime = Math.Max( blendMs, 0 ) / 1000f,
			Serial = ++playSerial,
			Path = AnimPath( anim.Sequence ),
		};
		// The world model plays the same name, with the same blend (playAnim/playCycle, 0x100a2d65..0x100a2dcd).
		WorldAnimStarted( anim.Name, blendMs, cycle );
	}

	/// <summary>The md5anim file of a view model sequence as <see cref="FindAnim"/> names it (<c>name</c>, or <c>name_N</c> for the Nth file).</summary>
	string AnimPath( string sequence )
	{
		if ( Weapon is not { } weapon || Game.Decls.Models.GetValueOrDefault( weapon.ViewModel ?? "" ) is not { } decl || string.IsNullOrEmpty( sequence ) )
			return null;
		foreach ( var (name, paths) in Game.Decls.Resolve( decl ).Animations )
		{
			if ( paths.Count == 0 )
				continue;
			if ( name.Equals( sequence, StringComparison.OrdinalIgnoreCase ) )
				return paths[0];
			for ( int i = 0; i < paths.Count; i++ )
			{
				if ( sequence.Equals( $"{name}_{i + 1}", StringComparison.OrdinalIgnoreCase ) )
					return paths[i];
			}
		}
		return null;
	}

	/// <summary>
	/// A view model joint, in the model's space, when the script has just started an animation without a blend that the
	/// model hasn't been posed with yet: then from the animation's file at how far in it is. The game poses the joints of a
	/// new animation as soon as they're asked for: dhewm3 (view joint <c>barrel</c>, <c>record smoke</c>) has the BFG's
	/// barrel smoke and its ball's launch at the <c>fire</c> animation's first frame on the tic its script plays it, right
	/// before <c>launchProjectiles</c>, 5.8 units higher and 2.7 back from where the idle pose had it a tic before. Here the
	/// bones are posed with the frame, after the script, so a launch in the same script frame would read last frame's pose
	/// (the ball and its smoke would leave 5.6 units low). Weapons that launch before playing their fire animation (pistol,
	/// plasma gun) aren't touched by this.
	/// </summary>
	internal bool TryPendingViewJoint( string joint, out Transform local )
	{
		local = default;
		if ( playing is not { BlendTime: <= 0, Path: { } path } || !ViewModel.IsValid()
			|| ViewModel.GetComponent<Doom3WeaponView>() is not { } view || view.PosedSerial == playing.Serial || Game is not { } game )
			return false;
		if ( !pendingAnims.TryGetValue( (Mount, path), out var animation ) )
		{
			try
			{
				animation = game.Files.Has( path ) ? new Md5Anim( game.Files.ReadText( path ) ) : null;
			}
			catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
			{
				Log.Warning( $"Doom 3: can't read {path}: {ex.Message}" );
			}
			pendingAnims[(Mount, path)] = animation;
		}
		if ( animation is not { FrameCount: > 0 } )
			return false;
		int index = -1;
		for ( int i = 0; i < animation.Joints.Count; i++ )
		{
			if ( animation.Joints[i].Name.Equals( joint, StringComparison.OrdinalIgnoreCase ) )
			{
				index = i;
				break;
			}
		}
		if ( index < 0 )
			return false;
		var (_, time, _, _) = AnimationPose;
		var frame = animation.ReadFrame( Math.Clamp( (int)(time * animation.FrameRate), 0, animation.FrameCount - 1 ) );
		// As the model loader poses it (see HandTurn): the origin stays where it is
		frame[0] = frame[0].WithPosition( Vector3.Zero );
		local = Md5Anim.ToModel( frame, x => animation.Joints[x].Parent )[index];
		return true;
	}

	#endregion

	#region Sounds

	readonly Dictionary<string, SoundHandle> channels = [];
	readonly Dictionary<string, (IdTech4Mount Game, SoundEvent Sound)> foundSounds = [];
	readonly List<SoundHandle> anyLoops = [];

	/// <summary>Profiler scope for starting a weapon sound on a machine (the broadcast's handler), per sound.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeSound = new( "Doom3Weapon.Sound" );

	/// <summary>A sound shader that it names by a key, such as <c>snd_lowammo</c>, or by itself.</summary>
	SoundEvent FindSound( string shaderOrKey )
	{
		if ( string.IsNullOrWhiteSpace( shaderOrKey ) || Game is not { } game )
			return null;
		// Kept per name: the mount's lookup trims, lowers and builds a path each time (every shot, on every machine)
		if ( foundSounds.TryGetValue( shaderOrKey, out var found ) && found.Game == game )
			return found.Sound;
		var shader = shaderOrKey.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) ? Weapon?.Sounds.GetValueOrDefault( shaderOrKey ) : shaderOrKey;
		var sound = game.FindSound( shader );
		foundSounds[shaderOrKey] = (game, sound);
		return sound;
	}

	/// <summary>The sound shader a key of the weapon names, or the shader itself; null if a key names none.</summary>
	string SoundShader( string shaderOrKey ) =>
		shaderOrKey?.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) == true ? Weapon?.Sounds.GetValueOrDefault( shaderOrKey ) : shaderOrKey;

	/// <summary>
	/// Play a sound from the weapon, for everyone (<c>startSound</c>). A sound on a channel stops what was playing on it;
	/// channel 0 (<c>SND_CHANNEL_ANY</c>) stops nothing.
	/// </summary>
	void PlaySound( string shader, int channel )
	{
		if ( string.IsNullOrWhiteSpace( shader ) )
			return;
		TraceSoundStart( shader, channel );
		if ( destroying )
			return;
		// One the others' copies of the world model play from its own animation (the plasma gun's fire, reload and dry fire,
		// which the game starts on both models) is kept here, so nobody hears it twice.
		if ( WorldModelPlays( shader ) )
			StartSoundHere( shader, channel );
		else
			BroadcastSound( shader, channel );
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void BroadcastSound( string shader, int channel ) => StartSoundHere( shader, channel );

	/// <summary>Start a weapon sound on this machine: a sound on a channel stops what was playing on it.</summary>
	void StartSoundHere( string shader, int channel )
	{
		using var _ = ScopeSound.Start();
		if ( Application.IsDedicatedServer || FindSound( shader ) is not { } sound )
			return;
		if ( IsProxy && Doom3WeaponTrace.Counting is { } counts )
			counts.RemoteSounds++;
		var key = channel > 0 ? Weapons.SoundChannel.Name( channel ) : null;
		if ( key is not null && channels.Remove( key, out var previous ) && previous.IsValid() )
			previous.Stop();
		var handle = GameObject.PlaySound( sound );
		if ( handle.IsValid() && !IsProxy && Holder is PlayerController )
			handle.SpacialBlend = 0;
		if ( key is not null && handle.IsValid() )
			channels[key] = handle;
		// A looping shader on channel 0 (SND_CHANNEL_ANY) has no channel to stop it by; kept so that putting the weapon
		// away or removing it stops it, as it does the channels' sounds.
		else if ( handle.IsValid() && IsLoopingShader( shader ) )
		{
			anyLoops.RemoveAll( x => !x.IsValid() );
			anyLoops.Add( handle );
		}
	}

	bool IsLoopingShader( string shaderOrKey )
	{
		var name = shaderOrKey.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) ? Weapon?.Sounds.GetValueOrDefault( shaderOrKey ) : shaderOrKey;
		return name is not null && Game?.FindSoundShader( name ) is { IsLooping: true };
	}

	/// <summary>
	/// The script's <c>stopSound</c>: traced always, sent to every machine only if something plays on that channel here.
	/// The plasma gun stops its hum every frame it isn't ready (WeaponScript, PresentWeapon 0x100a685d), which would send
	/// 60 stops a second to everyone. A sound on a channel is started on every machine by the owner (or, for those its
	/// world model plays, also here), so nothing playing here means there's nothing for the others to stop either.
	/// </summary>
	void StopSound( int channel )
	{
		TraceSoundStop( channel );
		if ( channels.TryGetValue( Weapons.SoundChannel.Name( channel ), out var handle ) && handle.IsValid() )
			BroadcastStop( channel );
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void BroadcastStop( int channel )
	{
		if ( channels.Remove( Weapons.SoundChannel.Name( channel ), out var handle ) && handle.IsValid() )
			handle.Stop();
	}

	void StopAllSounds()
	{
		foreach ( var handle in channels.Values )
		{
			if ( handle.IsValid() )
				handle.Stop();
		}
		channels.Clear();
		foreach ( var handle in anyLoops )
		{
			if ( handle.IsValid() )
				handle.Stop();
		}
		anyLoops.Clear();
	}

	#endregion

	#region Attacks

	/// <summary>An NPC's shots and strikes start at its eyes: the world model has no muzzle, so the base's would start at its feet.</summary>
	public override Transform GetMuzzleTransform() => Holder is Sandbox.Npcs.BaseNpc npc
		? new Transform( npc.EyePosition, npc.WorldRotation ) : base.GetMuzzleTransform();

	/// <summary>The range an NPC comes near for with a melee weapon, and the one it strikes in (<see cref="UpdateNpcRange"/>).</summary>
	const float NpcMeleeApproach = 48, NpcMeleeReach = 125;

	/// <summary>
	/// An NPC stops at 0.8 of its weapon's range from its target's bounds, which reach some 40 units ahead of a player with
	/// a gun and 85 with the flashlight, but strikes only within that range of the target's origin: with the game's own
	/// distances (the fists' 48, the chainsaw's 64) it stands before an armed player and never strikes. So it comes near
	/// for a short range and has a longer one once it's there.
	/// </summary>
	void UpdateNpcRange()
	{
		if ( !Networking.IsHost || Weapon?.Melee is null || Holder is not Sandbox.Npcs.BaseNpc npc )
			return;
		bool near = npc.ActiveSchedule is Sandbox.Npcs.Schedules.CombatEngageSchedule engage && engage.Target.IsValid()
			&& npc.WorldPosition.Distance( engage.Target.WorldPosition ) <= NpcMeleeReach;
		Npc = Npc with { MaxRange = near ? NpcMeleeReach : NpcMeleeApproach };
	}

	/// <summary>Where shots come from: the eye of whoever holds it.</summary>
	Ray Eye => Holder is PlayerController player ? player.EyeTransform.ForwardRay : AimRay;

	/// <summary>The barrel of the view model, if it has one, else the eye.</summary>
	Vector3 Barrel
	{
		get
		{
			if ( ViewModel.IsValid() && ViewModel.GetComponent<SkinnedModelRenderer>() is { } renderer
				&& (renderer.TryGetBoneTransform( "barrel", out var barrel ) || renderer.TryGetBoneTransform( "flash", out barrel )) )
				return barrel.Position;
			return Eye.Position;
		}
	}

	/// <summary>
	/// Where the game has the barrel joint, its muzzle origin for <c>launchFromBarrel</c> projectiles (gamex86.dll
	/// 0x100a6b58..0x100a6b71: the view weapon's joint in the world, 0x100a0f60): the view model's bone without the squash
	/// that <see cref="Doom3WeaponView"/> puts on the model to fill the screen as the game's did, placed at the holder's eye
	/// plus the model's offset, as the game's view weapon is. Not where the view model is drawn: that follows the camera
	/// (<see cref="Doom3WeaponView.Place"/>), which isn't the eye when the camera is held elsewhere or in third person (a
	/// camera held 20.8 units back launched rockets 20.8 units back). Else the eye.
	/// </summary>
	Vector3 GameBarrel
	{
		get
		{
			var eye = EyeTransform;
			if ( BarrelFromEye() is { } offset )
				return eye.Position + eye.Rotation * offset;
			// Its view model gone (a death: Sandbox destroys the player, view model and all, before the weapon is disabled),
			// where it was last weapon frame (RememberBarrel).
			return barrelSeen is { } seen ? eye.Position + eye.Rotation * seen : eye.Position;
		}
	}

	/// <summary>The game's barrel joint from the eye, in the eye's space; null without a view model with one.</summary>
	Vector3? BarrelFromEye()
	{
		if ( ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { } pending
			&& (TryPendingViewJoint( "barrel", out var joint ) || TryPendingViewJoint( "flash", out joint )) )
			return pending.Offset + joint.Position;
		if ( ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { Renderer: { } renderer } view
			&& (renderer.TryGetBoneTransform( "barrel", out var barrel ) || renderer.TryGetBoneTransform( "flash", out barrel )) )
			return view.Offset + renderer.WorldTransform.PointToLocal( barrel.Position );
		return null;
	}

	/// <summary>
	/// The barrel as of the last weapon frame, for a launch from <c>OwnerDied</c> (the cooked grenade let go where the hand
	/// is: dhewm3 launched it from the view weapon's barrel joint, 20 units to the side of the eye).
	/// Kept only for weapons whose projectile starts at the barrel.
	/// </summary>
	Vector3? barrelSeen;

	void RememberBarrel()
	{
		if ( Weapon?.Projectile is { LaunchFromBarrel: true } )
			barrelSeen = BarrelFromEye() ?? barrelSeen;
	}

	/// <summary>The eye of whoever holds it, turned as it looks (the aim ray's, for a holder that isn't a player).</summary>
	Transform EyeTransform => Holder is PlayerController player ? player.EyeTransform : new Transform( AimRay.Position, Rotation.LookAt( AimRay.Forward ) );

	/// <summary>
	/// Where projectiles start (idWeapon's launch, gamex86.dll 0x100a7204..0x100a7433): 2 units on along the view from the
	/// muzzle origin (the eye, or the barrel joint for <c>launchFromBarrel</c>), then short of whatever is in the way. The
	/// game traces the projectile's clip model there from where the view leaves the owner's bounds grown by the clip
	/// model's (the bounds sum at 0x100a726b..0x100a72fd, their ray intersection at 0x100a7304; the bounds' centre when the
	/// ray misses), so the clip model starts in front of the owner and never in a wall behind it. Here the same from the
	/// player's body box (<see cref="LaunchFrom"/>), with its clip model (<see cref="Doom3Projectile.Sweep"/>, turned as
	/// the shot), and a unit back from where it stops, so the projectile's first sweep starts clear of the wall and hits
	/// it rather than starting inside. A sweep from the eye would start inside a wall 8 units behind a player who fired away
	/// from it (the BFG's clip model is 20 units wide), so the projectile would start at the eye inside that wall and blow up
	/// on its first step; dhewm3 can't get its eye that close (the game's player box is 32 wide, s&amp;box's 16).
	/// </summary>
	Vector3 LaunchOrigin( Vector3 muzzle, Transform eye, ProjectileDescription projectile )
	{
		var start = muzzle + eye.Rotation.Forward * 2;
		var from = LaunchFrom( eye, projectile );
		var tr = LaunchSweep( projectile, eye, from, start );
		// Where the grown box ends inside what's in front (a wall closer than the box's edge), as from the eye
		if ( tr.StartedSolid && from != eye.Position )
		{
			from = eye.Position;
			tr = LaunchSweep( projectile, eye, from, start );
		}
		if ( !tr.Hit )
			return start;
		var back = tr.EndPosition - from;
		return from + back.Normal * MathF.Max( back.Length - 1, 0 );
	}

	SceneTraceResult LaunchSweep( ProjectileDescription projectile, Transform eye, Vector3 from, Vector3 to )
	{
		var trace = Doom3Projectile.Sweep( Scene, projectile, Rotation.LookAt( eye.Rotation.Forward ), from, to )
			.WithoutTags( Doom3Projectile.PassedTags );
		if ( Holder?.GameObject is { } holder )
			trace = trace.IgnoreGameObjectHierarchy( holder );
		return trace.Run();
	}

	/// <summary>
	/// Where the launch sweep starts: where the view from the eye leaves the player's body box grown by the projectile's
	/// clip bounds (the game's owner bounds plus clip bounds, see <see cref="LaunchOrigin"/>); the eye for a holder that
	/// isn't a player, an eye outside the box (a camera held elsewhere) or a projectile without clip bounds.
	/// </summary>
	Vector3 LaunchFrom( Transform eye, ProjectileDescription projectile )
	{
		if ( Holder is not PlayerController player || !projectile.HasClip )
			return eye.Position;
		var body = player.BodyBox();
		var box = new BBox( player.WorldPosition + body.Mins + projectile.Clip.Mins, player.WorldPosition + body.Maxs + projectile.Clip.Maxs );
		var p = eye.Position;
		if ( !box.Contains( p ) )
			return p;
		var d = eye.Rotation.Forward;
		float exit = float.MaxValue;
		for ( int i = 0; i < 3; i++ )
		{
			if ( d[i] > 1e-5f ) exit = MathF.Min( exit, (box.Maxs[i] - p[i]) / d[i] );
			else if ( d[i] < -1e-5f ) exit = MathF.Min( exit, (box.Mins[i] - p[i]) / d[i] );
		}
		return exit == float.MaxValue ? box.Center : p + d * exit;
	}

	/// <summary>
	/// Launch so many projectiles, as the game does (gamex86.dll), once the ammo's been spent. Bullets are projectiles too.
	/// They start at the eye, or at the barrel if they're <c>launchFromBarrel</c> (see <see cref="LaunchOrigin"/>), with the
	/// speed of whoever holds it added to theirs. Each is off from where the eye looks by an angle of up to
	/// <paramref name="spread"/> degrees, chosen evenly, in a direction chosen evenly around it.
	/// </summary>
	/// <param name="fuseOffset">How much of a projectile's fuse has burnt already.</param>
	/// <param name="launchPower">What its speed is multiplied by.</param>
	/// <param name="damagePower">What its damage is multiplied by.</param>
	void LaunchProjectiles( int count, float spread, float fuseOffset, float launchPower, float damagePower )
		=> LaunchProjectiles( count, spread, -1, fuseOffset, launchPower, damagePower );

	/// <summary>
	/// <c>launchProjectilesEllipse</c> (Resurrection of Evil's gamex86.dll 0x100BAFD0): as <see cref="LaunchProjectiles(int,float,float,float,float)"/>
	/// but each off the view by an angle up to <paramref name="spreadA"/> degrees across and <paramref name="spreadB"/> up and
	/// down (see <see cref="EllipseSpread"/>), with damage power 1. The game traces the launch origin out of the owner's bounds
	/// once, for the first (0x100BB2F8), and starts the rest there too, as here.
	/// </summary>
	void Weapons.IWeaponWorld.LaunchProjectilesEllipse( int count, float spreadA, float spreadB, float fuseOffset, float launchPower )
		=> LaunchProjectiles( count, spreadA, MathF.Max( spreadB, 0 ), fuseOffset, launchPower, 1 );

	/// <param name="spreadB">Negative for the base game's spread, a cone of <paramref name="spread"/>; else an ellipse's up-and-down half.</param>
	void LaunchProjectiles( int count, float spread, float spreadB, float fuseOffset, float launchPower, float damagePower )
	{
		if ( Weapon?.Projectile is not { } projectile )
			return;
		TimeSinceShoot = 0;
		ShowFlash();
		ShotParms();
		var eye = EyeTransform;
		var origin = LaunchOrigin( projectile.LaunchFromBarrel ? GameBarrel : eye.Position, eye, projectile );
		var velocity = Holder is PlayerController holder ? holder.Velocity : Vector3.Zero;
		count = Math.Clamp( count, 1, 64 );
		// The soul cube's own launch moves it on (Doom3Projectile.SoulCubeStart), before dhewm3's record of it
		var traced = Doom3Projectile.IsSoulCube( projectile ) ? Doom3Projectile.SoulCubeStart( projectile, origin, eye.Rotation.Forward ) : origin;
		TraceProjectiles( projectile, count, traced - eye.Position, eye.Rotation, launchPower );
		// A client's weapon whose holder is dying (OwnerDied, Doom3Weapon.Death.cs) is gone on the host before this arrives.
		if ( dying && !Networking.IsHost )
			HostLaunchDetached( Mount, projectile.Name, origin, eye.Rotation, count, spread, spreadB, fuseOffset, launchPower, damagePower, velocity, Holder?.GameObject );
		else
			HostLaunch( projectile.Name, origin, eye.Rotation, count, spread, spreadB, fuseOffset, launchPower, damagePower, velocity );
		ShootEffects();
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostLaunch( string projectile, Vector3 origin, Rotation aim, int count, float spread, float spreadB, float fuseOffset, float launchPower, float damagePower, Vector3 velocity )
	{
		if ( PutAwayAsClient || !IsLaunchOf( Weapon, projectile, origin, aim, velocity, spread, spreadB, fuseOffset, launchPower, damagePower ) )
			return;
		launchPower = Math.Clamp( launchPower, 0, MaxPower( Weapon ) );
		damagePower = Math.Clamp( damagePower, 0, MaxPower( Weapon ) );
		LaunchOnHost( Scene, Game, projectile, origin, aim, count, spread, spreadB, fuseOffset, launchPower, damagePower, velocity, Holder?.GameObject ?? GameObject, GameObject );
	}

	/// <summary>In a host RPC: a client asks with a weapon that isn't in its hands. The host's own may launch as they go (OwnerDied).</summary>
	bool PutAwayAsClient => Rpc.Caller is { IsHost: false } && !IsActive;

	/// <summary>Whether a launch that a client asks for is of the projectile its weapon's def names, with numbers that are numbers.</summary>
	static bool IsLaunchOf( WeaponDescription weapon, string projectile, Vector3 origin, Rotation aim, Vector3 velocity, params ReadOnlySpan<float> numbers )
	{
		foreach ( var number in numbers )
			if ( !float.IsFinite( number ) )
				return false;
		return origin.IsFinite && aim.IsFinite && velocity.IsFinite && weapon?.Projectile is { } launched && string.Equals( launched.Name, projectile, StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>The most a weapon's script multiplies speed or damage by: its MAXPOWER define (the grenade's 6, the BFG's 4), else 1.</summary>
	static float MaxPower( WeaponDescription weapon ) =>
		Math.Max( 1, weapon.Defines?.Get( $"{weapon.ScriptObject?.Replace( "weapon_", "" ).ToUpperInvariant()}_MAXPOWER", 1 ) ?? 1 );

	static void LaunchOnHost( Scene scene, IdTech4Mount game, string projectile, Vector3 origin, Rotation aim, int count, float spread, float spreadB, float fuseOffset, float launchPower, float damagePower, Vector3 velocity, GameObject attacker, GameObject weapon )
	{
		if ( scene is null || game is null )
			return;
		for ( int i = 0; i < Math.Min( count, 64 ); i++ )
		{
			if ( Doom3WeaponTrace.Counting is { } counts )
				counts.HostProjectiles++;
			var direction = spreadB < 0 ? Spread( aim, spread ) : EllipseSpread( aim, spread, spreadB );
			Doom3Projectile.Launch( scene, game, projectile, origin, Rotation.LookAt( direction, aim.Up ), fuseOffset, launchPower, damagePower, attacker, weapon, velocity );
		}
	}

	/// <summary>A direction up to so many degrees from where something aims, as the game chooses it.</summary>
	static Vector3 Spread( Rotation aim, float degrees )
	{
		float angle = MathF.Sin( (System.Random.Shared.Float( 0, 1 ) * degrees).DegreeToRadian() );
		float spin = System.Random.Shared.Float( 0, 1 ) * MathF.PI * 2;
		return (aim.Forward + aim.Up * (angle * MathF.Sin( spin )) - aim.Right * (angle * MathF.Cos( spin ))).Normal;
	}

	/// <summary>
	/// A direction for <c>launchProjectilesEllipse</c> (d3xp 0x100BB1E0..0x100BB2B0): three even randoms r1, r2, r3; a spin of
	/// r1 turns, then forward + up·sin(r3·<paramref name="up"/>°)·sin(spin) − across·sin(r2·<paramref name="across"/>°)·cos(spin),
	/// made unit length. So each axis has its own angle as well as its own limit, and the spread fills an ellipse.
	/// </summary>
	static Vector3 EllipseSpread( Rotation aim, float across, float up )
	{
		var random = System.Random.Shared;
		float spin = random.Float( 0, 1 ) * MathF.PI * 2;
		float a = MathF.Sin( (random.Float( 0, 1 ) * across).DegreeToRadian() );
		float b = MathF.Sin( (random.Float( 0, 1 ) * up).DegreeToRadian() );
		return (aim.Forward + aim.Up * (b * MathF.Sin( spin )) - aim.Right * (a * MathF.Cos( spin ))).Normal;
	}

	/// <summary>
	/// The game's Damage knockback for a player struck in melee, on the host (a client's own hit reaches the host as a
	/// claim, which carries no knockback). Its direction is level along the striker's facing: dhewm3 doom3-mp-run, the
	/// server's knockback record of a client's fists, dir (-1, 0, 0) for a client facing yaw 180 with pitch 5 and with
	/// pitch 30. Facing, not striker to target, is inferred (both were the same in that run).
	/// <para>
	/// The damage too, as the game's Damage does it after the knockback: the host works out the player's amount at the skill
	/// (<see cref="Doom3Vitals"/>), which a client's claim couldn't carry, so a struck player is never claimed.
	/// </para>
	/// </summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void MeleeStrike( GameObject target, Vector3 position, Vector3 normal, bool berserk )
	{
		if ( PutAwayAsClient || !position.IsFinite || !normal.IsFinite )
			return;
		if ( Weapon?.Melee is not { } damage || Holder?.GameObject is not { } striker
			|| target?.Components.Get<PlayerController>() is not { } player || player.WorldPosition.Distance( striker.WorldPosition ) > 256 )
			return;
		var facing = Holder is PlayerController controller ? controller.EyeAngles : EyeTransform.Rotation.Angles();
		Doom3Projectile.Knockback( player, facing.WithPitch( 0 ).Forward, damage, player.GameObject == striker );
		// Berserk as the striker's machine saw it, held to what the host knows of the striker's powers.
		berserk &= Doom3Powers.Has( striker, Doom3Powers.Berserk );
		float amount = Doom3Vitals.Amount( player.GameObject, damage, berserk ? Doom3Powers.BerserkMeleeDamage : 1, false, player.GameObject == striker );
		if ( amount <= 0 || player.GameObject.Components.Get<Component.IDamageable>( FindMode.EverythingInSelfAndDescendants ) is not { } damageable )
			return;
		var info = new DamageInfo( amount, Attacker, GameObject ) { Position = position, Normal = normal };
		info.Tags.Add( "melee" );
		damageable.OnDamage( info );
	}

	/// <summary>
	/// <c>melee</c>: hit whatever's within <c>melee_distance</c> of the eye, with the damage of <c>def_melee</c>. Its
	/// sound, from that damage, is chosen as the game does (gamex86.dll): <c>snd_miss</c> if nothing's hit or the
	/// weapon isn't <c>impact_damage_effect</c>; else <c>snd_hit</c> for what bleeds, which characters are taken to
	/// do (<c>snd_hit_berserk</c> instead with berserk on, 0x100B909B); else <c>snd_&lt;type&gt;</c> for what the surface is made
	/// of, then <c>snd_metal</c>. Berserk (see <see cref="Doom3Powers"/>) makes the distance ×2, the damage ×30 (×1.7 on what isn't an actor) and the push ×1.7.
	/// Whether something was hit.
	/// </summary>
	bool Melee()
	{
		if ( Weapon is not { Melee: { } damage } weapon )
			return false;
		bool berserk = Holder?.GameObject is { } holder && Doom3Powers.Has( holder, Doom3Powers.Berserk );
		float distance = Holder is PlayerController ? weapon.MeleeDistance * (berserk ? Doom3Powers.BerserkMeleeDistance : 1) : NpcMeleeReach;
		var tr = BulletTrace( Eye, distance, 0 ).Run();
		PostWeaponEvent( WeaponEvents.Attack );
		// On the weapon's body2 channel (the dhewm3 traces: the fists' fist_whoosh on player1_weapon, channel body2).
		var sound = damage.Sounds.GetValueOrDefault( "snd_miss" );
		if ( !tr.Hit )
		{
			PlaySound( sound, Weapons.SoundChannel.Body2 );
			return false;
		}
		// A player struck gets the game's knockback alone (see MeleeStrike), not Sandbox's impulse on its body.
		var struck = tr.GameObject?.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors );
		float push = struck.IsValid() ? 0 : damage.Push > 0 ? damage.Push / 10 : BulletForce;
		// A player struck takes the game's whole amount at the skill, which the host works out (see MeleeStrike); anything
		// else the def's damage, as below.
		if ( struck.IsValid() )
			MeleeStrike( struck.GameObject, tr.HitPosition, tr.Normal, berserk );
		else
		{
			// What takes damage as the game's entities do finds the def by this weapon (Doom3Damage.Of).
			if ( berserk )
				ShootBullet( tr, damage.Damage * (Doom3Projectile.HitsActor( tr.GameObject ) ? Doom3Powers.BerserkMeleeDamage : Doom3Powers.BerserkSpeed), push * Doom3Powers.BerserkSpeed, ["melee"], false );
			else
				ShootBullet( tr, damage.Damage, push, ["melee"], false );
		}
		if ( weapon.ImpactDamageEffect )
		{
			var type = Doom3Surfaces.TypeOf( tr );
			bool bleeds = Doom3Surfaces.Bleeds( tr.GameObject );
			sound = bleeds ? damage.Sounds.GetValueOrDefault( berserk ? "snd_hit_berserk" : "snd_hit" )
				: (type is null ? null : damage.Sounds.GetValueOrDefault( $"snd_{type}" )) ?? damage.Sounds.GetValueOrDefault( "snd_metal" );
			// What doesn't bleed smokes where it was struck (see BroadcastStrike), 0.25 back along the trace as dhewm3 has it
			if ( !bleeds && weapon.SmokeStrike is not null )
				BroadcastStrike( tr.HitPosition - tr.Direction * 0.25f );
		}
		PlaySound( sound, Weapons.SoundChannel.Body2 );
		return true;
	}

	/// <summary>Radius damage from the eye of whoever holds it, by a damage entityDef (the grenade in the hand, the BFG's overcharge).</summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostRadiusDamage( string damage )
	{
		// Who asked, read before the damage: what the damage sets off (its RPCs to everyone) leaves Rpc.Caller naming the host
		// afterwards, so read after it, a surviving client's script would wait for an answer that never comes (seen: 2 s, then
		// the timeout).
		bool fromClient = Rpc.Caller is { IsHost: false };
		if ( Game is not { } game || PutAwayAsClient || !NamesDef( game, Definition, damage ) || WeaponDecls.ReadDamage( game.Decls, damage ) is not { } description )
		{
			if ( fromClient && IsValid )
				RadiusDamageAnswered();
			return;
		}
		var origin = Holder is PlayerController player ? player.EyeTransform.Position : WorldPosition;
		Doom3Projectile.RadiusDamage( Scene, origin, description, 1, Holder?.GameObject ?? GameObject, GameObject );
		// The client's script waits for this (see WeaponScript.AddSystemNatives). If the damage killed the holder, it isn't
		// answered: the owner hears of the death instead (OwnerDiedRpc, then the weapon's destruction), which ends the wait.
		// Answering then could let the script run on before the death arrived, if Sandbox's death came later than this call.
		if ( fromClient && IsValid && !HolderDead )
			RadiusDamageAnswered();
	}

	/// <summary>The host has applied the radius damage this client's weapon asked for (<see cref="HostRadiusDamage"/>) and the holder lived.</summary>
	[Rpc.Owner( NetFlags.HostOnly )]
	void RadiusDamageAnswered() => script?.DamageAnswered();

	/// <summary>Shots are projectiles, whose impacts are their own.</summary>
	protected override void OnShootImpact( in ShotEffect shot ) { }

	PointLight flash;
	Doom3LightRecord flashRecord;

	/// <summary>The flash light's material stage (<c>mtr_flashShader</c>), worked out once per material.</summary>
	MaterialStage flashStage;
	string flashStageOf;

	/// <summary>The game time (ms) the light of the last shot came on, and when it goes off.</summary>
	int flashStartMs, flashEndMs;
	bool flashOn, flashSteady;

	/// <summary>The light's parms: <c>flashColor</c>, 1, minus the time it came on (s), as dhewm3's light dumps show them.</summary>
	readonly float[] flashParms = new float[Expression.ParmCount];

	/// <summary>The flash light's images, held while the weapon is.</summary>
	readonly List<Resource> flashImages = [];

	static readonly Sandbox.Diagnostics.ProfileScope ScopeFlashLight = new( "Doom3Weapon.FlashLight" );

	/// <summary>What the lights' placing traces pass through, as one array (a <c>params</c> list would be a new one every frame).</summary>
	static readonly string[] LightPassesTags = ["trigger", "playerclip"];

	/// <summary>When the light of the last shot goes out, on the weapon clock (for traces).</summary>
	int flashUntilMs = -1;

	string spectrumOf;
	bool spectrumLightsNothing;

	/// <summary>The light of a shot, at the muzzle, for <c>flashTime</c>.</summary>
	void ShowFlash()
	{
		if ( Weapon is { FlashRadius: > 0, FlashIsPointLight: true } weapon && Doom3ScriptSystem.Get( Scene ) is { } system )
			flashUntilMs = system.WeaponTimeMs + (int)((weapon.FlashTime > 0 ? weapon.FlashTime : DefaultFlashTime) * 1000);
		BroadcastFlash();
	}

	/// <summary>
	/// Where the light of a shot is: as in the game (gamex86.dll), at the view model's <c>flash</c> bone, brought back
	/// toward the eye by 8 units, and short of whatever's between. Without a view model, at the barrel. Turned as the bone
	/// is (dhewm3's light dump: the pistol's muzzle light's axes are its flash joint's, forward along the view); without a
	/// view model, as the weapon is.
	/// </summary>
	Transform FlashTransform
	{
		get
		{
			if ( Holder is not PlayerController player || !ViewModel.IsValid() || ViewModel.GetComponent<SkinnedModelRenderer>() is not { } renderer
				|| !renderer.TryGetBoneTransform( "flash", out var bone ) )
				return new Transform( Barrel, WorldRotation );
			var eye = player.EyeTransform.Position;
			var tr = Scene.Trace.Ray( eye, bone.Position ).WithoutTags( LightPassesTags ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
			var reach = tr.EndPosition - eye;
			return new Transform( eye + reach.Normal * MathF.Max( reach.Length - 8, 0 ), bone.Rotation );
		}
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void BroadcastFlash()
	{
		if ( IsProxy && Doom3WeaponTrace.Counting is { } counts )
			counts.RemoteFlashes++;
		LightFlash( false );
	}

	/// <summary>
	/// The muzzle light on, on this machine: for a shot, for <c>flashTime</c>; or <paramref name="steady"/>, as long as the
	/// script's <c>flashlight</c> is on, for a weapon whose flash is a point light (Resurrection of Evil's artifact: its Raise
	/// turns it on, its Lower off; dhewm3 -game d3xp has its flash on from the end of its raise).
	/// </summary>
	void LightFlash( bool steady )
	{
		if ( Application.IsDedicatedServer || Weapon is not { FlashRadius: > 0, FlashIsPointLight: true } weapon )
			return;
		if ( FlashLightsNothing( weapon.FlashShader ) )
			return;
		if ( Doom3ScriptSystem.Get( Scene ) is not { } system )
			return;
		if ( !flash.IsValid() )
		{
			var go = new GameObject( GameObject, true, "muzzle flash" );
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			flash = go.AddComponent<PointLight>();
			// The game's muzzle light casts shadows (its muzzleflash material isn't noshadows); one light per firing weapon
			flash.Shadows = true;
		}
		// Its material's light stage and images, as an fx light's (Doom3Fx.MakeLight), once per material.
		if ( flashStageOf != weapon.FlashShader && Game is { } mount )
		{
			flashStageOf = weapon.FlashShader;
			var material = flashStageOf is null ? null : mount.Decls.FindDeclaredMaterial( flashStageOf );
			flashStage = Doom3Light.LightStage( material );
			if ( !flashRecord.IsValid() )
				flashRecord = flash.GameObject.AddComponent<Doom3LightRecord>( false );
			flashRecord.Enabled = false;
			var (image, falloff) = MapBuilder.RecordImages( mount, flashStageOf is null ? null : mount.Decls.FindMaterial( flashStageOf ), false, flashImages );
			flashRecord.Image = image?.Index ?? -1;
			flashRecord.FalloffImage = falloff?.Index ?? -1;
			flashRecord.Repeat = Doom3LightRecord.RepeatOf( flashStage, material );
		}
		if ( flashRecord.IsValid() )
		{
			var planes = LightPlanes.Point( new Vector3( weapon.FlashRadius ) );
			(flashRecord.S, flashRecord.T, flashRecord.Q, flashRecord.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
		}
		flash.Radius = new Vector3( weapon.FlashRadius ).Length;
		flash.WorldTransform = FlashTransform;
		if ( flashRecord.IsValid() )
		{
			// Enabling makes its texture only the first time; written again here for this shot's place, planes and images.
			flashRecord.Enabled = true;
			flashRecord.Rewrite();
		}
		// The game's muzzle light (dhewm3's light dumps of the pistol and chaingun): parms flashColor, 1, minus the time it came
		// on; its material (muzzleflash: a flicker table read from that time, 0.45, 1, 0.65 ... 0.30, 0 over 0.25 s) does the
		// fading, and it's there for flashTime (0.25 s by default: 15 frames). On the scene's clock, as the view model's parms
		// are (Doom3Weapon.Parms): the game clock stands still on a machine with nothing of Doom 3's to run (a client watching
		// another player fire on an s&box map), where the light would never go out.
		flashStartMs = FlashNowMs;
		flashEndMs = steady ? int.MaxValue : flashStartMs + (int)((weapon.FlashTime > 0 ? weapon.FlashTime : DefaultFlashTime) * 1000);
		flashSteady = steady;
		(flashParms[0], flashParms[1], flashParms[2], flashParms[3], flashParms[4]) = (weapon.FlashColor.r, weapon.FlashColor.g, weapon.FlashColor.b, 1, -flashStartMs * 0.001f);
		DrawFlash( system );
	}

	/// <summary>
	/// Whether a flash material is of another spectrum than the surfaces (all 0 here), so its light lights nothing, as an
	/// fx light's (Doom3Fx.MakeLight). Resurrection of Evil's artifact: its mtr_flashShader lights/d3xp/lights/bloodstonelight
	/// is <c>spectrum 666</c> (d3xp materials/bloodstone.mtr), for its hidden spectrum-666 decals; dhewm3 -game d3xp with the
	/// artifact raised in a test room dumped the map's two lights and no light of the weapon
	/// lighting anything. Without this the mount would draw it as a bright point light lighting everything.
	/// </summary>
	bool FlashLightsNothing( string shader )
	{
		if ( spectrumOf != shader && Game is { } mount )
		{
			spectrumOf = shader;
			spectrumLightsNothing = shader is not null && mount.Decls.FindDeclaredMaterial( shader ) is { Spectrum: not 0 };
		}
		return spectrumLightsNothing;
	}

	/// <summary>The muzzle light's clock: the scene's time in milliseconds.</summary>
	static int FlashNowMs => (int)(Time.NowDouble * 1000);

	/// <summary>The muzzle light now: its stage's colour from the parms at the scene's time, as Doom3Fx draws an fx light; off after flashTime.</summary>
	void DrawFlash( Doom3ScriptSystem system )
	{
		using var profile = ScopeFlashLight.Start();
		int now = FlashNowMs;
		flashOn = now < flashEndMs;
		if ( !flashOn )
		{
			// The record too, which would otherwise be written again every frame its holder moves.
			flash.Enabled = false;
			if ( flashRecord.IsValid() )
				flashRecord.Enabled = false;
			return;
		}
		var color = Doom3Light.StageColor( flashStage, now * 0.001f, flashParms, system.GlobalParms );
		flash.LightColor = new Color( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
		flash.Enabled = color.x > 0 || color.y > 0 || color.z > 0;
	}

	SpotLight flashlight;

	/// <summary><c>flashlight</c>: whether the owner's script has the light of the flashlight on.</summary>
	[Sync] public bool FlashlightOn { get; set; }

	/// <summary>The flashlight's light parm 3 (<c>setLightParm( 3, ... )</c>): how bright it is, which a map can dim.</summary>
	[Sync] public float FlashlightIntensity { get; set; } = 1;

	/// <summary>How far in front of the eye the flashlight's light is, to be clear of the holder's head.</summary>
	const float FlashlightAhead = 16;

	/// <summary>The flashlight's record (its material's projected and falloff images over its frustum), light stage and parms.</summary>
	Doom3LightRecord flashlightRecord;
	MaterialStage flashlightStage;
	readonly float[] flashlightParms = new float[Expression.ParmCount];
	readonly List<Resource> flashlightImages = [];
	string flashlightStageOf;
	/// <summary>When it came on (parm 4 is minus this, in seconds); below 0 while it's off.</summary>
	int flashlightOnMs = -1;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeFlashlight = new( "Doom3Weapon.Flashlight" );

	/// <summary>
	/// The flashlight's light: the weapon's muzzle light held on, a projected light (dhewm3's light dumps of weapon_flashlight,
	/// test room, game 1516/2016/2033: <c>muzzle_flash</c>, projected, target 0 0 1280, right -640 0 0, up 0 640 0, material
	/// <c>lights/flashlight5</c> with falloff <c>lights/flashoff</c>, parms flashColor, 1, minus the time it came on, no_shadows
	/// false, stage colour 0.609 / 0.744 / 0.749 from the material's <c>bathroomtable[ time * .05 ] * parm3</c>). Its axes are
	/// the view model's <c>flash</c> joint's, the frustum along the joint's third axis: in the dump 12° right of and 4° below
	/// the view. Its colour and image come from the material each frame, as map, fx and muzzle lights' do; parm 3 is the
	/// intensity a map sets. Placed in front of the eye rather than at the joint (see below).
	/// </summary>
	void UpdateLights()
	{
		// A point-light weapon's flashlight is its muzzle light held on (see LightFlash).
		bool steady = FlashlightOn && IsActive && IsHeld && Weapon is { FlashIsPointLight: true };
		if ( steady && !(flashOn && flashSteady) )
			LightFlash( true );
		else if ( !steady && flashSteady )
		{
			flashSteady = false;
			flashEndMs = 0;
		}
		if ( flash.IsValid() && (flashOn || flash.Enabled) && Doom3ScriptSystem.Get( Scene ) is { } system )
		{
			flash.WorldTransform = FlashTransform;
			DrawFlash( system );
		}

		bool shown = FlashlightOn && IsActive && IsHeld && Weapon is { FlashIsPointLight: false } && !Application.IsDedicatedServer;
		if ( !shown )
		{
			if ( flashlight.IsValid() )
				flashlight.Enabled = false;
			if ( flashlightRecord.IsValid() )
				flashlightRecord.Enabled = false;
			flashlightOnMs = -1;
			return;
		}
		using var _ = ScopeFlashlight.Start();
		var weapon = Weapon;
		var target = weapon.FlashTarget.IsNearlyZero() ? new Vector3( 0, 0, 1280 ) : weapon.FlashTarget;
		if ( !flashlight.IsValid() )
		{
			var go = new GameObject( GameObject, true, "flashlight" );
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			flashlight = go.AddComponent<SpotLight>();
			flashlight.Shadows = true;
		}
		if ( flashlightStageOf != weapon.FlashShader && Game is { } mount )
		{
			flashlightStageOf = weapon.FlashShader;
			var material = flashlightStageOf is null ? null : mount.Decls.FindDeclaredMaterial( flashlightStageOf );
			flashlightStage = Doom3Light.LightStage( material );
			if ( !flashlightRecord.IsValid() )
				flashlightRecord = flashlight.GameObject.AddComponent<Doom3LightRecord>( false );
			flashlightImages.Clear();
			var (image, falloff) = MapBuilder.RecordImages( mount, flashlightStageOf is null ? null : mount.Decls.FindMaterial( flashlightStageOf ), true, flashlightImages );
			flashlightRecord.Image = image?.Index ?? -1;
			flashlightRecord.FalloffImage = falloff?.Index ?? -1;
			flashlightRecord.Repeat = Doom3LightRecord.RepeatOf( flashlightStage, material );
			var planes = LightPlanes.Projected( target, weapon.FlashRight, weapon.FlashUp, Vector3.Zero, target );
			(flashlightRecord.S, flashlightRecord.T, flashlightRecord.Q, flashlightRecord.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
			// Wide enough for the engine to find all its frustum reaches: to the far corners, at their angle off the target
			// (35.3° for the flashlight's 1280 / ±640)
			float cone = 1, reach = target.Length;
			for ( int i = 0; i < 4; i++ )
			{
				var corner = target + weapon.FlashRight * (i < 2 ? 1 : -1) + weapon.FlashUp * (i % 2 == 0 ? 1 : -1);
				cone = MathF.Max( cone, Vector3.GetAngle( corner, target ) );
				reach = MathF.Max( reach, corner.Length );
			}
			flashlight.Radius = reach;
			flashlight.ConeOuter = Math.Clamp( cone, 1, 89 );
			flashlight.ConeInner = flashlight.ConeOuter * 0.5f;
		}
		if ( flashlightOnMs < 0 )
			flashlightOnMs = FlashNowMs;
		var c = weapon.FlashColor;
		(flashlightParms[0], flashlightParms[1], flashlightParms[2], flashlightParms[3], flashlightParms[4]) = (c.r, c.g, c.b, FlashlightIntensity, -flashlightOnMs * 0.001f);
		var color = Doom3Light.StageColor( flashlightStage, FlashNowMs * 0.001f, flashlightParms, Doom3ScriptSystem.Get( Scene )?.GlobalParms );
		flashlight.LightColor = new Color( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
		flashlight.Enabled = color.x > 0 || color.y > 0 || color.z > 0;
		// In front of the head, not at the eye: s&box lights can't leave one body out of their shadows, and from inside
		// the head the holder's own body (drawn for its shadow) shadows much of what the light reaches. Short of walls.
		// The game's is at the flash joint (the dump: 4 right of, 4.6 below and 0.75 behind the eye), turned as that joint.
		var eye = Holder is PlayerController holder ? holder.EyeTransform : WorldTransform;
		var origin = eye.Position;
		if ( Holder is PlayerController player )
		{
			var tr = Scene.Trace.Ray( origin, origin + eye.Forward * FlashlightAhead ).WithoutTags( LightPassesTags )
				.IgnoreGameObjectHierarchy( player.GameObject ).Run();
			origin += eye.Forward * MathF.Max( tr.Distance - 4, 0 );
		}
		// The light's own axes (the game's: x to the left, y up, z along its target): the joint's, else the view's made so
		var axes = FromViewAxes( eye.Rotation );
		if ( Holder is PlayerController && ViewModel.IsValid() && ViewModel.GetComponent<SkinnedModelRenderer>() is { } viewRenderer
			&& viewRenderer.TryGetBoneTransform( "flash", out var joint ) )
			axes = joint.Rotation.Normal; // the blended joint's quaternion is ~0.15% long (editor, Mars City 1)
		flashlight.WorldTransform = new Transform( origin, Rotation.LookAt( axes.Up, axes.Left ) );
		if ( flashlightRecord.IsValid() )
		{
			flashlightRecord.Turn = flashlight.WorldRotation.Inverse * axes;
			if ( flashlightStage is { Matrix.IsIdentity: false } )
			{
				var (s, t) = Doom3LightRecord.MatrixOf( flashlightStage, FlashNowMs * 0.001f, flashlightParms, Doom3ScriptSystem.Get( Scene )?.GlobalParms );
				flashlightRecord.SetMatrix( s, t );
			}
			flashlightRecord.Enabled = flashlight.Enabled;
			flashlightRecord.Rewrite();
		}
	}

	/// <summary>
	/// The game's light axes for a light along the view: x to the view's left, y up, z forward (so <c>flashRight</c>
	/// -640 0 0 is to the right, <c>flashUp</c> 0 640 0 up and <c>flashTarget</c> 0 0 1280 ahead), as an s&amp;box rotation
	/// whose Forward, Left and Up are those x, y and z.
	/// </summary>
	static Rotation FromViewAxes( Rotation view ) => Rotation.LookAt( view.Left, view.Forward );

	#endregion

	/// <summary>
	/// For NPCs and others that pull the trigger without the script: one shot or swing, from the def, spending what a shot
	/// needs.
	/// </summary>
	public override void PrimaryAttack()
	{
		if ( Weapon is not { } weapon )
			return;
		if ( weapon.Melee is not null )
		{
			Melee();
			return;
		}
		if ( IsHeld && UsesAmmo && !TakePrimaryAmmo( Math.Max( weapon.AmmoRequired, 1 ) ) )
			return;
		LaunchProjectiles( (int)Define( "NUMPROJECTILES", 1 ), weapon.Spread, 0, 1, 1 );
		// No script to play it: the world model's fire, then back to idle (the mount's choice; the game's monsters don't hold
		// idWeapons). The barrels don't spin.
		if ( !RunsScript )
			WorldAnimStarted( "fire", 0, false, true );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( GetComponent<ModelRenderer>( true ) is { } loose )
			loose.Enabled = !IsHeld;
		UpdateLights();
		UpdateWorldAnim();
		UpdateModelParms();
		UpdateSmoke();
		UpdateWeaponFx();
		UpdateHeldContents();
		UpdateStrike();
		UpdateBrass();
		UpdateNpcRange();
	}

	protected override bool OnDrop()
	{
		var player = Owner;
		if ( !player.IsValid() )
			return base.OnDrop();
		var eye = player.EyeTransform;
		Network.DropOwnership();
		GameObject.SetParent( null, true );
		GameObject.Enabled = true;
		WorldPosition = eye.Position + eye.Forward * 32;
		if ( GetComponent<Rigidbody>( true ) is { } body )
			body.Velocity = player.Velocity + eye.Forward * 200 + Vector3.Up * 100;
		return true;
	}
}
