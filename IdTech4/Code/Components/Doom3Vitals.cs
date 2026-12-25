using IdTech4.Formats;
using IDamageable = Sandbox.Component.IDamageable;

namespace IdTech4;

/// <summary>
/// Players' health as the game handles it, on the host: the skill level, how much a damageDef takes from a player
/// (<see cref="PlayerDamage"/>, with the game's dynamic protection), Nightmare's health drain and the skill's health floor at
/// a level's start. Health and armour themselves are Sandbox's player's (<see cref="IDamageable"/>); armour absorbs by
/// Sandbox's rule, not the game's (<see cref="PlayerDamage.ArmorSave"/>, for the record).
/// </summary>
/// <remarks>
/// <para>
/// Nothing runs here until a Doom 3 weapon or trigger hurts a player or a level change arrives: the per-player state is made
/// then, and the frame listener returns at once unless the skill is Nightmare and a Doom 3 map is in the scene.
/// </para>
/// <para>
/// <b>Dynamic protection</b> (<c>g_useDynamicProtection</c>, default 1, which the mount always has; see
/// <see cref="PlayerDamage.DynamicProtection"/>): the game has one <c>g_damageScale</c> for its one player; here each player
/// has their own. The game applies it after armor; here before Sandbox's armour. dhewm3 (doom3-player-state):
/// standing in comm1's trigger_hurt_7 at Marine, 14 of damage_triggerhurt_15's 15 every second, eight times.
/// </para>
/// <para>
/// Sandbox's player may still refuse a hit after this has worked it out (spawn protection, god mode, PvP off): the hit
/// still counts for dynamic protection then, where in the game god mode makes it 0 in CalcDamagePoints first.
/// </para>
/// </remarks>
public sealed class Doom3Vitals : GameObjectSystem<Doom3Vitals>, IDamageable.IEvents
{
	/// <summary>
	/// The engine hurts whoever is run into at speed. Something loose of a map does so only by its <c>def_damage</c>
	/// (<see cref="Doom3Damageable"/>): what a Vagary throws takes 9 of a Marine (dhewm3), not 27 more.
	/// </summary>
	void IDamageable.IEvents.OnDamaging( IDamageable.DamageEvent e )
	{
		if ( !e.Cancelled && e.DamageInfo is { } info && info.Tags.Has( "impact" ) && info.Attacker?.GetComponentInParent<Doom3Damageable>() is not null )
			e.Cancelled = true;
	}

	/// <summary>
	/// The game's <c>g_skill</c>. Only the host's counts: damage and the rest are worked out there. Kept in saves, as the
	/// game's are (SaveGame, base 0x10039a1e; a load sets it, 0x1003e9dd).
	/// </summary>
	[ConVar( "doom3_skill", ConVarFlags.Saved, Min = 0, Max = 3, Help = "Doom 3 skill level, as the original's g_skill: 0 Recruit, 1 Marine (default), 2 Veteran, 3 Nightmare. Scales the damage Doom 3 weapons and monsters deal to players, sets the health floor at a level's start and Nightmare's health drain. The host's setting counts, and a save keeps it" )]
	public static int SkillSetting { get; set; } = 1;

	/// <summary><see cref="SkillSetting"/>, held to 0..3.</summary>
	public static int Skill => Math.Clamp( SkillSetting, 0, 3 );

	/// <summary>The skill's health floor at a level's start, below Veteran (idPlayer::Spawn, base 0x10086f96..0x10086fa5).</summary>
	public const int StartHealthFloor = 25;

	/// <summary>Nightmare's drain: g_healthTakeTime 5 s, g_healthTakeAmt 5, g_healthTakeLimit 25 (their cvars' defaults).</summary>
	public const int HealthTakeMs = 5000, HealthTakeAmount = 5, HealthTakeLimit = 25;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeDrain = new( "Doom3Vitals.Drain" );

	sealed class PlayerState
	{
		/// <summary>The player's g_damageScale.</summary>
		public readonly PlayerDamage.DynamicProtection Protection = new();

		/// <summary>Nightmare's next drain (ms of the game clock), or -1 until it's set.</summary>
		public int NextHealthTake = -1;

		/// <summary>When a monster's blow was last made to miss (+0x1250), or null.</summary>
		public int? SavedAt;
	}

	readonly Dictionary<GameObject, PlayerState> players = [];

	public Doom3Vitals( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 40, Drain, "Doom3Vitals" );
	}

	/// <summary>Milliseconds: the game clock while a Doom 3 map runs, else scene time.</summary>
	int Now => Doom3ScriptSystem.Get( Scene ) is { HasWorld: true } scripts ? scripts.EventTime : (int)(Time.NowDouble * 1000);

	PlayerState StateOf( GameObject player )
	{
		if ( !players.TryGetValue( player, out var state ) )
		{
			// Players that are gone go when one is added (rare), not on every look-up.
			foreach ( var gone in players.Keys.Where( x => !x.IsValid() ).ToArray() )
				players.Remove( gone );
			players[player] = state = new PlayerState();
		}
		return state;
	}

	/// <summary>The player a target belongs to, if it's a player.</summary>
	internal static PlayerController PlayerOf( GameObject target ) =>
		target?.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors )
		?? target?.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants );

	/// <summary>
	/// On the host, as a hit is dealt: the health a damageDef takes from a player (whole, after skill, the caller's scale,
	/// <c>selfDamageScale</c>, and the player's dynamic protection, which this moves on), or for anything else
	/// the def's damage × <paramref name="scale"/>. 0 means the player loses no health, as in the
	/// game, and the caller then deals none.
	/// </summary>
	/// <param name="target">What's hit.</param>
	/// <param name="damage">The damageDef.</param>
	/// <param name="scale">The damage scale the game passes (splash falloff, attackerDamageScale, power, berserk).</param>
	/// <param name="fromWorld">Whether the game's inflictor is the world (then skill doesn't count).</param>
	/// <param name="self">Whether the player hit caused it.</param>
	internal static float Amount( GameObject target, DamageDescription damage, float scale, bool fromWorld, bool self )
	{
		if ( PlayerOf( target ) is not { } player || !Networking.IsHost || Get( player.Scene ) is not { } vitals )
			return damage.Damage * scale;
		int points = PlayerDamage.Points( damage.Points, Skill, fromWorld, scale, self, damage.SelfDamageScale );
		if ( points <= 0 )
			return 0;
		return PlayerDamage.Final( points, vitals.StateOf( player.GameObject ).Protection.Hit( vitals.Now, Skill ) );
	}

	/// <summary>
	/// Whether a monster's blow is made to miss because it would kill (base 0x100b930c..0x100b937f): below Veteran, all of
	/// them for a second, once in 5 s.
	/// </summary>
	internal bool IsSaved( PlayerController player, DamageDescription damage )
	{
		if ( Skill >= 2 || player.Components.GetInDescendantsOrSelf<IDamageable>() is not { } vitals )
			return false;
		// Armour is Sandbox's, which takes all it can.
		int points = PlayerDamage.Points( damage.Points, Skill, false, 1, false, damage.SelfDamageScale );
		if ( vitals.Health > points - vitals.Armour )
			return false;
		int now = Now;
		var state = StateOf( player.GameObject );
		// A clock that went back is a new map's.
		int since = state.SavedAt is { } saved && saved <= now ? now - saved : int.MaxValue;
		if ( since <= 5000 )
			return since < 1000;
		state.SavedAt = now;
		return true;
	}

	/// <summary>
	/// On the host, when a level change's next map has started (idPlayer::Spawn runs again there): below Veteran a living
	/// player's health is raised to 25 (dhewm3, doom3-player-state: Marine, 13 arrived as 25; Veteran, 10 as 10), the
	/// damage scale is 1 again, the last hit counts as now and Nightmare's drain is 5 s away (Spawn, from 0x10086f88).
	/// </summary>
	internal void LevelStarted()
	{
		if ( !Networking.IsHost )
			return;
		int now = Now;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			var go = player.GameObject;
			if ( go.Components.GetInDescendantsOrSelf<IDamageable>() is { MaxHealth: > 0 } vitals && Skill < 2 && vitals.Health >= 1 && vitals.Health < StartHealthFloor )
				vitals.Health = StartHealthFloor;
			var state = StateOf( go );
			state.Protection.Reset( now );
			state.NextHealthTake = now + HealthTakeMs;
		}
	}

	/// <summary>
	/// Nightmare's drain, on the host while a Doom 3 map runs (base 0x10070978..0x100709f0): once the game time is past the
	/// next take, a player with more than 25 health loses 5, held to 25, and the next take is 5 s from now (0x100709dc). At 25
	/// or less nothing happens and the due time stands still (0x100709af), so a player healed after it takes one at once.
	/// dhewm3: 95 at 5.000 s, 90 at 10.017 s, 85 at 15.034 s. Its sound (<c>snd_healthtake</c> with the HUD's pulse) isn't
	/// played, and it doesn't wait out cinematics (the game's does), which the mount hasn't got.
	/// </summary>
	void Drain()
	{
		if ( Skill != 3 || !Networking.IsHost || Doom3ScriptSystem.Get( Scene ) is not { HasWorld: true, IsHeld: false } scripts )
			return;
		using var _ = ScopeDrain.Start();
		int now = scripts.GameTime;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			var state = StateOf( player.GameObject );
			// A player that came in at Nightmare or is still on the way, or a clock that went back (another map, a load): 5 s from now.
			if ( state.NextHealthTake < 0 || state.NextHealthTake > now + HealthTakeMs || Doom3LevelChange.IsComing( player ) )
				state.NextHealthTake = now + HealthTakeMs;
			if ( now <= state.NextHealthTake || player.GameObject.Components.GetInDescendantsOrSelf<IDamageable>() is not { MaxHealth: > 0 } vitals
				|| vitals.Health <= HealthTakeLimit )
				continue;
			vitals.Health = MathF.Max( vitals.Health - HealthTakeAmount, HealthTakeLimit );
			state.NextHealthTake = now + HealthTakeMs;
		}
	}
}
