using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Which damageDef the damage being dealt now comes from, for what takes damage as the game's entities do
/// (<see cref="Doom3Damageable"/>): they take the def's own <c>damage</c> whatever the scale, and splash sets an exploding
/// barrel off. The mount's damage paths on the host set it around their <c>OnDamage</c> calls (<see cref="Using"/>); the
/// engine's paths deliver it in the same call (BaseCombatWeapon.ShootBullet on the host, the MultiDamage dispatch). A
/// client's melee reaches the host as the engine's shot claim, outside any of this: <see cref="Of"/> finds melee by its
/// weapon. Damage without one is Sandbox's own.
/// </summary>
static class Doom3Damage
{
	[ThreadStatic] static DamageDescription current;

	/// <summary>The entityDef of the projectile that deals the damage being dealt now, which some monsters go by, or null.</summary>
	[field: ThreadStatic] internal static string Projectile { get; private set; }

	internal readonly struct Scope : IDisposable
	{
		readonly DamageDescription previous;
		readonly string previousProjectile;
		internal Scope( DamageDescription previous, string previousProjectile ) => (this.previous, this.previousProjectile) = (previous, previousProjectile);
		public void Dispose() => (current, Projectile) = (previous, previousProjectile);
	}

	/// <summary>Deal what's dealt inside the using block as <paramref name="damage"/>, by a projectile if one is named.</summary>
	internal static Scope Using( DamageDescription damage, string projectile = null )
	{
		var scope = new Scope( current, Projectile );
		(current, Projectile) = (damage, projectile);
		return scope;
	}

	/// <summary>The damageDef of a hit: the one being dealt, else a Doom 3 weapon's melee, ×1.7 with berserk on (see <see cref="Doom3Powers"/>), else null.</summary>
	internal static DamageDescription Of( in DamageInfo info )
	{
		if ( current is not null )
			return current;
		if ( info.Tags.Has( "melee" ) && info.Weapon?.Components.Get<Doom3Weapon>( FindMode.EverythingInSelf ) is { Weapon.Melee: { } melee } )
			return Doom3Powers.Has( info.Attacker, Doom3Powers.Berserk ) ? melee with { EntityPoints = (int)(melee.EntityPoints * Doom3Powers.BerserkSpeed) } : melee;
		return null;
	}
}
