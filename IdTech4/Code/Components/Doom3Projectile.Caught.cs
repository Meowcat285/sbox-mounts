using IdTech4.Formats;

namespace IdTech4;

// Projectiles that Resurrection of Evil's grabber catches and throws back (d3xp gamex86.dll 0x100a0520, 0x1004c0f1).
public sealed partial class Doom3Projectile
{
	/// <summary>Whether a grabber holds it: nothing hits it, and whoever holds it moves it (Doom3Weapon.Grabber.cs).</summary>
	[Sync( SyncFlags.FromHost ), Change( nameof( CaughtChanged ) )] internal bool IsCaught { get; private set; }

	/// <summary>The grabber that holds it, on the host.</summary>
	Doom3Weapon caughtBy;

	/// <summary>What a direct hit by one that was caught does, if its damageDef has a <c>_catch</c>; else null.</summary>
	DamageDescription caughtDamage;

	/// <summary>
	/// The helltime hunter's killer ball meets nothing at all, not even walls, until somebody has caught it: its contents and
	/// what it's clipped by are 0x20 as it's launched (d3xp 0x1009d4e9..0x1009d505), and a shot's as it's thrown (0x1004cc69).
	/// </summary>
	bool passesAll;

	static bool PassesAll( string definition ) => "projectile_helltime_killer".Equals( definition, StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// How long one that nobody catches lasts, in seconds. Its fuse is 9999: the game keeps them all, long out of the map,
	/// where this one is far below it after so long.
	/// </summary>
	const float BallLifetime = 10;

	/// <summary>Where this machine draws it.</summary>
	internal Vector3 SeenAt { get; private set; }

	/// <summary>How far it reaches from its middle.</summary>
	internal float Reach => Description is { } description ? description.Clip.Size.Length * 0.5f : 0;

	/// <summary>Whether a grabber takes it, as far as this machine knows. One that only the host has can't be named to it.</summary>
	internal bool CanBeCaught => !exploded && !Gone && !isHeld && !IsCaught && GameObject.Network.Active
		&& Description is { } description && !IsSoulCube( description );

	/// <summary>Whether it's still there to be held.</summary>
	internal bool CanBeHeld => !exploded && !Gone;

	/// <summary>
	/// A grabber catches it, on the host (CatchProjectile, d3xp 0x100a0520): it's the catcher's from then on, a guided one
	/// goes for whoever launched it, and it hits as its damageDef's <c>_catch</c> says if there is one.
	/// </summary>
	internal void Catch( Doom3Weapon grabber, GameObject catcher )
	{
		if ( guided is not null )
			guided.Enemy = Attacker;
		(Attacker, Weapon, caughtBy) = (catcher, grabber.GameObject, grabber);
		// They're in the grabber's file, so the base game's projectiles have theirs from the grabber's game too.
		if ( Description?.Damage is { } damage )
			caughtDamage = grabber.Game?.FindDamage( $"{damage.Name}_catch" );
		if ( passesAll )
			(passesAll, Fuse) = (false, Description.Fuse);
		IsCaught = true;
	}

	/// <summary>
	/// The grabber lets it go, on the host: always thrown, by 1000 along the view on top of the speed it has (0x1004c0f1), and
	/// pointing that way. A guided one goes on by itself, as it did while it was held.
	/// </summary>
	internal void Throw( Vector3 direction )
	{
		if ( !IsCaught )
			return;
		if ( guided is null )
		{
			Velocity += direction * Doom3Weapon.GrabThrowSpeed;
			WorldRotation = Rotation.LookAt( direction );
			(LaunchOrigin, LaunchVelocity) = (WorldPosition, Velocity);
		}
		caughtBy = null;
		IsCaught = false;
	}

	/// <summary>Moved by who holds it, on the host, and turned with the view (0x1004dc64). What's in its way still sets it off.</summary>
	internal void MoveCaught( Vector3 velocity, float seconds, Rotation view )
	{
		if ( guided is not null || exploded || Description is not { } description )
			return;
		Move( description, velocity, WorldPosition + velocity * seconds );
		if ( !exploded )
			WorldRotation = view;
	}

	/// <summary>On every machine: shots go past a held one, and one that's let go flies its path from there.</summary>
	void CaughtChanged( bool before, bool now )
	{
		if ( hitbox.IsValid() )
			hitbox.GameObject.Enabled = !now;
		if ( before && !now )
			launchMs = Doom3ParticleSystem.SmokeNow;
	}
}
