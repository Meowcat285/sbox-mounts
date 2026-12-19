using IdTech4.Weapons;
using Sandbox.Npcs;
using IDamageable = Sandbox.Component.IDamageable;

namespace IdTech4;

/// <summary>
/// What the soul cube does on its owner's side, on the host: it charges from kills, and the health its projectile takes
/// is given back over time.
/// </summary>
/// <remarks>
/// <para>Charge, idPlayer::AddAIKill (base gamex86.dll 0x100770B0), called only from idAI::Killed (0x100BCB5A) when the
/// killer is a player and what killed was something (an inflictor) other than a soul cube projectile: if the player has
/// the soul cube, one more <c>ammo_souls</c> up to <c>max_ammo_souls</c> (5); reaching it, the HUD's "soulCubeReady" and the
/// player's <c>snd_soulcube_ready</c>. Players' kills of players don't count, nor the cube's own kills.</para>
/// <para>Stand-in until Phase 5's monsters: a Sandbox NPC's death (<see cref="IDamageable.IEvents.OnDied"/>, raised on the
/// host), with the damage's <c>Weapon</c> as the inflictor and <see cref="DamageTag"/> marking the cube's own damage.</para>
/// <para>Health pool, GiveHealthPool (0x100705E0) and its use in idPlayer's think (0x1007089D..0x1007095A): while alive,
/// what's given is added to the pool, which is capped at what's missing from full health; from the next frame, every 333 ms
/// the pool's whole part up to 5 goes to health (all of it to full health, then the pool empties).</para>
/// </remarks>
public sealed class Doom3SoulCube : GameObjectSystem<Doom3SoulCube>, IDamageable.IEvents
{
	/// <summary>On the soul cube projectile's damage, so that its kills don't charge the cube.</summary>
	public const string DamageTag = "doom3_soulcube";

	sealed class Pool
	{
		public float Amount;
		public double NextAt;
		public string Mount;
	}

	readonly Dictionary<GameObject, Pool> pools = [];

	static readonly Sandbox.Diagnostics.ProfileScope ScopeTick = new( "Doom3SoulCube.Tick" );

	public Doom3SoulCube( Scene scene ) : base( scene )
	{
		Listen( Stage.StartFixedUpdate, 0, Tick, "Doom3SoulCube.HealthPool" );
	}

	/// <summary>GiveHealthPool on the host: the soul cube took this much health from its enemy for its owner.</summary>
	internal static void GiveHealthPool( GameObject owner, float amount, string mount )
	{
		if ( !owner.IsValid() || Get( owner.Scene ) is not { } system || DamageableOf( owner ) is not { } player )
			return;
		if ( player.Health <= 0 )
			return;
		if ( !system.pools.TryGetValue( owner, out var pool ) )
			system.pools[owner] = pool = new Pool();
		pool.Mount = mount;
		pool.Amount = MathF.Min( pool.Amount + amount, MathF.Max( player.MaxHealth - player.Health, 0 ) );
		pool.NextAt = Time.NowDouble;
	}

	/// <summary>On the host: what's left of a player's health pool and the seconds until it next gives, or null without one.</summary>
	internal (float Amount, float Seconds, string Mount)? PoolOf( GameObject owner ) =>
		pools.TryGetValue( owner, out var pool ) && pool.Amount > 0 ? (pool.Amount, (float)Math.Max( pool.NextAt - Time.NowDouble, 0 ), pool.Mount) : null;

	/// <summary>On the host: a player's health pool as a save kept it.</summary>
	internal void SetPool( GameObject owner, float amount, float seconds, string mount ) =>
		pools[owner] = new Pool { Amount = amount, NextAt = Time.NowDouble + seconds, Mount = mount };

	static IDamageable DamageableOf( GameObject go ) => go.Components.Get<IDamageable>( FindMode.EverythingInSelfAndDescendants );

	void Tick()
	{
		if ( pools.Count == 0 || !Networking.IsHost )
			return;
		using var _ = ScopeTick.Start();
		foreach ( var (owner, pool) in pools.ToArray() )
		{
			if ( !owner.IsValid() || DamageableOf( owner ) is not { } player || pool.Amount <= 0 )
			{
				pools.Remove( owner );
				continue;
			}
			if ( Time.NowDouble <= pool.NextAt || player.Health <= 0 )
				continue;
			// The game's health is a whole number, so the cap leaves no part of one; here health and the cap (MaxHealth less
			// Health) can have one, after splash damage or an enemy's fractional health. A last part below 1 is given whole,
			// which reaches full health where the game's would: the whole part alone would give 0 every tick, so the pool would
			// never empty and snd_healthpulse would play every 333 ms for good.
			float amount = pool.Amount >= 1 ? MathF.Floor( MathF.Min( pool.Amount, 5 ) ) : pool.Amount;
			float health = player.Health + amount;
			if ( health > player.MaxHealth )
			{
				player.Health = player.MaxHealth;
				pool.Amount = 0;
			}
			else
			{
				player.Health = health;
				pool.Amount -= amount;
			}
			pool.NextAt = Time.NowDouble + 0.333;
			// The pulse (+0x146C) is shown by the HUD update (0x10078EA6): its "healthPulse" and snd_healthpulse on the item channel
			PlayerSound( pool.Mount, "snd_healthpulse", owner.WorldPosition );
		}
	}

	/// <summary>A sound key of the player's entityDef, played where the player is, for everyone.</summary>
	static void PlayerSound( string mount, string key, Vector3 position )
	{
		if ( Sandbox.Mounting.Directory.Get( mount ?? "" ) is IdTech4Mount game && game.Decls.Entities.GetValueOrDefault( "player_doommarine" ) is { } def
			&& game.Decls.ValueOf( def, key )?.Trim() is { Length: > 0 } sound )
			Doom3Projectile.PlayAt( game.Ident, sound, position );
	}

	void IDamageable.IEvents.OnDied( IDamageable.DeathEvent e )
	{
		// Raised for every death in every game: without a Doom 3 weapon nobody has a cube to charge.
		if ( Doom3EntitySync.Get( Scene ) is not { HasWeapons: true } || !Networking.IsHost || !e.Victim.IsValid() || e.Victim.Components.Get<BaseNpc>() is null )
			return;
		var info = e.DamageInfo;
		if ( info.Weapon is null || info.Tags.Has( DamageTag ) )
			return;
		var killer = (e.Instigator ?? info.Attacker)?.Components.GetInAncestorsOrSelf<PlayerController>();
		if ( killer is null )
			return;
		AddKill( killer.GameObject );
	}

	/// <summary>AddAIKill for a player.</summary>
	static void AddKill( GameObject player )
	{
		var inventory = player.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );
		var cube = inventory?.Items.OfType<Doom3Weapon>().FirstOrDefault( x => string.Equals( x.Definition, WeaponScript.SoulCube, StringComparison.OrdinalIgnoreCase ) );
		if ( cube?.PrimaryAmmoType is not { } souls )
			return;
		if ( inventory.GiveAmmo( souls, 1 ) <= 0 )
			return;
		if ( inventory.GetAmmo( souls ) < souls.MaxReserve )
			return;
		// The HUD's "soulCubeReady" (no Doom 3 HUD here), and the player's snd_soulcube_ready on channel 0
		PlayerSound( cube.Mount, "snd_soulcube_ready", player.WorldPosition );
	}
}
