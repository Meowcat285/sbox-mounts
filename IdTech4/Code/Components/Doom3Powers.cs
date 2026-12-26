using IDamageable = Sandbox.Component.IDamageable;

namespace IdTech4;

/// <summary>
/// What Resurrection of Evil's artifact powers do besides their time, from d3xp's gamex86.dll: berserk (0) and invulnerability (4)
/// as the artifact's active2/active3 and charged passive give them, and helltime (5) without its slowed world
/// (no slow-mo in single or multiplayer). Which powers are on comes from the artifacts' synced
/// <see cref="Doom3Weapon.PowerupsOn"/>, so the host, the owner and late joiners agree without clocks.
/// </summary>
/// <remarks>
/// <para>
/// The game's own tests of the multiplayer flag (gameLocal 0x1058D550) pick its multiplayer behaviour: berserk forces the fists
/// (0x1008EE82), the <c>_berserk</c>/<c>_invuln</c> skins, the pickup messages, the third-person sounds on channel 10 and a
/// different screen effect (FullscreenFX_Multiplayer, textures/smf/multiplayer1). The mount's multiplayer is the campaign played
/// together, and the artifact is a single-player item, so the single-player branches are followed: none of those.
/// </para>
/// <para>
/// Single player, as found:
/// berserk: walk and run speed ×1.7 (idPlayer::PowerUpModifier 0x1007D790 case SPEED, read by 0x10080BC3 where the speed
/// goes to the physics; the crouch speed isn't scaled), melee damage ×30, melee distance ×2 and melee push ×1.7
/// (idWeapon melee 0x100B8BDC, 0x100B8D87, 0x100B8FD6; ×0.25 more against <c>monster_hunter_invul</c>), the damage ×30 only for
/// actors: a moveable or barrel takes ×1.7 (dhewm3 -game d3xp: 34 from the fists' 20), the fists'
/// <c>snd_hit_berserk</c> on what bleeds (0x100B909B), projectile damage ×2 on direct hits on actors by a player (idProjectile
/// 0x100A01F8, actors being idActor: typeinfo 0x1020F2F0) and on the BFG's beam ticks (0x100A474D) but not on splash.
/// Invulnerability: a player's damage becomes 0 unless the damage def has <c>noGod</c> (idPlayer::CalcDamagePoints 0x10081FC4),
/// as god mode does; armour isn't touched as nothing's left to take.
/// Helltime: only its sounds (start, loop on channel 10, stop) and the screen effect; the rest is the slowed world.
/// Each of the three has the screen effect's level (<see cref="Doom3PowerScreen"/>): invulnerability over berserk over helltime.
/// They stack: each is on for its own time, and the charged passive gives all three it has at once.
/// </para>
/// <para>
/// All three end together when helltime is on and the player teleports (0x100822F5) or enters a cinematic (0x10086352, from
/// EnterCinematic). The mount has neither for players yet, so that isn't hooked.
/// </para>
/// </remarks>
public sealed class Doom3Powers : GameObjectSystem<Doom3Powers>, IDamageable.IEvents
{
	public const int Berserk = 0, Invulnerability = 4, Helltime = 5;

	/// <summary>idPlayer::PowerUpModifier with berserk: SPEED 1.7, PROJECTILE_DAMAGE 2, MELEE_DAMAGE 30, MELEE_DISTANCE 2 (jump table 0x1007D824).</summary>
	public const float BerserkSpeed = 1.7f, BerserkProjectileDamage = 2, BerserkMeleeDamage = 30, BerserkMeleeDistance = 2;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeLocal = new( "Doom3Powers.UpdateLocal" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeHost = new( "Doom3Powers.UpdateHost" );

	/// <summary>
	/// Artifacts that have been taken out at least once, or whose synced mask has been on here (one carried but never taken
	/// out on a client stays disabled there), on every machine. A late joiner doesn't hear of masks already on when it
	/// joined (no change callback while an object loads), which only leaves out other players' artifacts: nothing a client
	/// reads (its own player's effects, its own melee) needs those.
	/// </summary>
	readonly HashSet<Doom3Weapon> artifacts = [];

	/// <summary>This machine's own player while berserk is on.</summary>
	PlayerController berserker;

	/// <summary>Whose speeds are the faster ones now: only during a fixed update (<see cref="SpeedUp"/>).</summary>
	PlayerController spedUp;
	float baseWalk, baseRun, setWalk, setRun;
	Doom3PowerScreen screen;

	public Doom3Powers( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 20, UpdateLocal, "Doom3Powers" );
		Listen( Stage.StartFixedUpdate, 0, SpeedUp, "Doom3Powers.SpeedUp" );
		Listen( Stage.FinishFixedUpdate, 0, SlowDown, "Doom3Powers.SlowDown" );
	}

	internal void AddArtifact( Doom3Weapon weapon ) => artifacts.Add( weapon );

	internal void RemoveArtifact( Doom3Weapon weapon ) => artifacts.Remove( weapon );

	/// <summary>On the host: a player's powers, when each ends (scene time, 0 for off), and the artifact that started helltime's sounds.</summary>
	sealed class Owned
	{
		public readonly float[] Ends = new float[8];
		public Doom3Weapon HelltimeBy;

		public int Mask
		{
			get
			{
				int mask = 0;
				for ( int i = 0; i < Ends.Length; i++ )
					if ( Ends[i] > 0 )
						mask |= 1 << i;
				return mask;
			}
		}
	}

	/// <summary>
	/// On the host: the powers by player. The game's powerups belong to the player (idPlayer::GivePowerUp, d3xp 0x10092E80),
	/// so they run out on time whatever becomes of the artifact that gave them. Keeping them in the artifact instead breaks
	/// when it's dropped mid-power: it has no inventory left to copy the end to, and the artifacts still carried keep the
	/// power for good.
	/// </summary>
	readonly Dictionary<GameObject, Owned> owned = [];

	/// <summary>On the host: whether an artifact's synced mask may still be on, so <see cref="UpdateHost"/> has to look at them.</summary>
	bool anyOn;

	/// <summary>
	/// On the host: a power on for <paramref name="holder"/> for so many seconds, from <paramref name="by"/>'s launchPowerup.
	/// Given again while on, its time starts again from now (dhewm3 -game d3xp: helltime_start again). Every artifact the
	/// holder carries is watched from now, so each one's synced mask (<see cref="Doom3Weapon.PowerupsOn"/>) is the holder's
	/// powers, which its script asks about (isPowerupActive) whether or not it has been taken out yet.
	/// </summary>
	internal void Give( GameObject holder, int number, float seconds, Doom3Weapon by )
	{
		if ( !holder.IsValid() || number is < 0 or >= 8 )
			return;
		if ( !owned.TryGetValue( holder, out var powers ) )
			owned[holder] = powers = new Owned();
		// Kept above 0, which reads as off.
		powers.Ends[number] = Math.Max( Time.Now + seconds, float.Epsilon );
		if ( number == Helltime )
			powers.HelltimeBy = by;
		artifacts.Add( by );
		foreach ( var other in by.Inventory?.Items.OfType<Doom3Weapon>() ?? [] )
			if ( other.IsArtifact )
				artifacts.Add( other );
		UpdateHost();
	}

	/// <summary>
	/// On the host, each frame before the weapons' (from <see cref="Doom3ScriptSystem"/>): powers whose time is up go off,
	/// with helltime's stop sound, and every artifact's synced mask becomes its holder's powers: 0 for one that's been
	/// dropped or whose holder has none.
	/// </summary>
	internal void UpdateHost()
	{
		if ( owned.Count == 0 && !anyOn || !Networking.IsHost )
			return;
		using var _ = ScopeHost.Start();
		float now = Time.Now;
		foreach ( var (holder, powers) in owned )
		{
			for ( int i = 0; i < powers.Ends.Length; i++ )
			{
				if ( powers.Ends[i] <= 0 || powers.Ends[i] > now && holder.IsValid() )
					continue;
				powers.Ends[i] = 0;
				if ( i == Helltime && powers.HelltimeBy.IsValid() )
					powers.HelltimeBy.HelltimeEnded();
			}
			// Removing while going through is allowed for a Dictionary.
			if ( powers.Mask == 0 )
			{
				owned.Remove( holder );
				continue;
			}
			// An artifact picked up while a power is on carries it too.
			if ( holder.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants ) is { } inventory )
				foreach ( var item in inventory.Items )
					if ( item is Doom3Weapon { IsArtifact: true } artifact )
						artifacts.Add( artifact );
		}
		anyOn = false;
		artifacts.RemoveWhere( x => !x.IsValid() );
		foreach ( var weapon in artifacts )
		{
			int mask = weapon.Holder?.GameObject is { } holder && owned.TryGetValue( holder, out var powers ) ? powers.Mask : 0;
			if ( weapon.PowerupsOn != mask )
				weapon.PowerupsOn = mask;
			anyOn |= mask != 0;
		}
	}

	/// <summary>On the host: the powers a player has on and how many seconds each has left.</summary>
	internal List<(int Number, float Seconds)> TimesLeft( GameObject holder )
	{
		var left = new List<(int, float)>();
		if ( owned.TryGetValue( holder, out var powers ) )
			for ( int i = 0; i < powers.Ends.Length; i++ )
				if ( powers.Ends[i] > Time.Now )
					left.Add( (i, powers.Ends[i] - Time.Now) );
		return left;
	}

	/// <summary>
	/// On the host: every player's powers end now, with helltime's stop sound, as on a level change (the game carries no
	/// powerup to the next map; dhewm3, erebus1 to erebus2 with berserk on).
	/// </summary>
	internal void EndAll() => End( -1 );

	/// <summary>On the host: one power ends now for everybody, or all of them by a negative number.</summary>
	internal void End( int number )
	{
		if ( !Networking.IsHost )
			return;
		foreach ( var powers in owned.Values )
			for ( int i = 0; i < powers.Ends.Length; i++ )
				if ( powers.Ends[i] > 0 && (number < 0 || i == number) )
					powers.Ends[i] = float.Epsilon;
		UpdateHost();
	}

	/// <summary>The powers on for whoever <paramref name="actor"/> is (its artifacts' synced mask), as bits by number.</summary>
	public static int PowersOf( GameObject actor )
	{
		if ( actor is null || Get( actor.Scene ) is not { } system )
			return 0;
		int mask = 0;
		foreach ( var weapon in system.artifacts )
			if ( weapon.IsValid() && weapon.PowerupsOn != 0 && weapon.Holder?.GameObject == actor )
				mask |= weapon.PowerupsOn;
		return mask;
	}

	public static bool Has( GameObject actor, int power ) => (PowersOf( actor ) & (1 << power)) != 0;

	/// <summary>
	/// On the host, before a player's health drops: invulnerability takes all of it, as god mode does (idPlayer::CalcDamagePoints
	/// 0x10081FC4). Damage with <c>noGod</c> still hurts there: the mount has none of those damage defs yet (telefrag,
	/// suicide, crush, gib), and Sandbox's suicide (the <c>kill</c> command, <see cref="float.MaxValue"/>) is let through as the
	/// game's <c>damage_suicide</c> is.
	/// </summary>
	void IDamageable.IEvents.OnDamaging( IDamageable.DamageEvent e )
	{
		if ( artifacts.Count == 0 || !Networking.IsHost || e.Cancelled || e.DamageInfo is not { } info || info.Damage >= float.MaxValue )
			return;
		if ( Has( e.Victim, Invulnerability ) )
			e.AcceptedDamage = 0;
	}

	/// <summary>On every machine, for its own player only: berserk's speed and the screen effect.</summary>
	void UpdateLocal()
	{
		if ( artifacts.Count == 0 && berserker is null && screen is null || Scene.IsEditor )
			return;
		using var _ = ScopeLocal.Start();
		int mask = 0;
		PlayerController local = null;
		Doom3Weapon any = null;
		if ( artifacts.Count > 0 )
		{
			artifacts.RemoveWhere( x => !x.IsValid() );
			foreach ( var weapon in artifacts )
				if ( !weapon.IsProxy && weapon.Holder is PlayerController controller )
				{
					local = controller;
					mask |= weapon.PowerupsOn;
					any ??= weapon;
				}
		}
		berserker = (mask & (1 << Berserk)) != 0 ? local : null;
		int level = (mask & (1 << Invulnerability)) != 0 ? 2 : (mask & (1 << Berserk)) != 0 ? 1 : (mask & (1 << Helltime)) != 0 ? 0 : -1;
		if ( level >= 0 && screen is null && any?.Game is { } game )
			screen = new Doom3PowerScreen( game );
		if ( screen is not null && !screen.Update( Scene, level ) )
		{
			screen.Dispose();
			screen = null;
		}
	}

	/// <summary>
	/// Berserk's walk and run speed on the owner's controller, only while a fixed update moves the player: the controller's
	/// speeds are its own properties, so left on they'd go into a save and be raised again after the load.
	/// </summary>
	void SpeedUp()
	{
		SlowDown();
		if ( !berserker.IsValid() )
			return;
		spedUp = berserker;
		baseWalk = spedUp.WalkSpeed;
		baseRun = spedUp.RunSpeed;
		spedUp.WalkSpeed = setWalk = baseWalk * BerserkSpeed;
		spedUp.RunSpeed = setRun = baseRun * BerserkSpeed;
	}

	/// <summary>The speeds as they were, unless something else changed them meanwhile, which then stays.</summary>
	void SlowDown()
	{
		if ( spedUp is null )
			return;
		if ( spedUp.IsValid() )
		{
			if ( spedUp.WalkSpeed == setWalk ) spedUp.WalkSpeed = baseWalk;
			if ( spedUp.RunSpeed == setRun ) spedUp.RunSpeed = baseRun;
		}
		spedUp = null;
	}
}
