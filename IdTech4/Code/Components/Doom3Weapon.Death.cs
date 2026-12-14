using IDamageable = Sandbox.Component.IDamageable;

namespace IdTech4;

/// <summary>
/// The script functions the game calls on a weapon from outside its states: <c>OwnerDied</c> when its holder dies.
/// </summary>
/// <remarks>
/// <para>The game (base gamex86.dll): OwnerDied (0x100a4ce0) runs the script object's <c>OwnerDied</c> at once on the
/// weapon's thread if it's linked (SetState + Execute), then hides the weapon and its world model. Both of idPlayer's death
/// paths call it (0x1007c11a, 0x100865f5) before anything else is done to the weapon; weapon_base.script says the script is
/// destroyed right after it. Only the hand grenade's does anything (a cooked grenade is let go where it is, with what's
/// left of its fuse: launchProjectiles with power 0); the grabber's (RoE) stops its pull and sounds. dhewm3 (`2d4\d3`):
/// a grenade cooked from tic 120 and the player killed at tic 180 is launched at speed 0 on that tic and goes off at tic 300
/// (3 s fuse); the chaingun firing at death enters OwnerDied and its body and body3 sounds stop, nothing is fired.</para>
/// <para>Here a death is Sandbox's player losing its last health, which force-holsters the active item and destroys the
/// player and its inventory in the same host call. So the script's OwnerDied runs where it runs (the owner) before its
/// script ends: in the forced holster, the disable or the destroy, whichever comes first, when the holder's health is
/// below 1. On the host, a client's weapon (a proxy there) tells its owner when its holder dies, in case the owner's
/// copy learns of the death only from its destruction. A client's launch from OwnerDied goes to the host without the
/// weapon (<see cref="HostLaunchDetached"/>), which the host has destroyed by the time it arrives.</para>
/// <para>Not called, because nothing in the mount has them: <c>EnterCinematic</c>/<c>ExitCinematic</c> (0x100a2510 / 0x100a25d0,
/// called by the player's cinematic paths, 0x1006ff1f, 0x10077440..0x10077748; the mount has no cinematic state yet,
/// Phase 6), <c>WeaponStolen</c> (0x100a4d70: only if a projectile is held, from idPlayer::DropWeapon 0x10079cb9 and the
/// multiplayer steal 0x100833aa; Sandbox's drop force-holsters first, which ends the script and drops a held grenade
/// as the grenade's WeaponStolen would), <c>NetCatchup</c> (0x100a2610, a client catching up another player's weapon;
/// proxies don't run the script here).</para>
/// </remarks>
public sealed partial class Doom3Weapon
{
	/// <summary>OwnerDied has run for this time out.</summary>
	bool ownerDiedRun;

	/// <summary>The script's OwnerDied is running: launches from a client go to the host without the weapon.</summary>
	bool dying;

	/// <summary>Whether whoever holds it has no health left (Sandbox's player is at 0 before it's force-holstered and destroyed).</summary>
	bool HolderDead => Holder?.GameObject is { } holder && holder.IsValid()
		&& holder.Components.Get<IDamageable>( FindMode.EverythingInSelfAndAncestors ) is { } vitals && vitals.Health < 1;

	/// <summary>Before its script ends (put away, disabled, destroyed): OwnerDied first if its holder has died.</summary>
	void CheckOwnerDied()
	{
		if ( RunsScript && HolderDead )
			RunOwnerDied();
		else if ( Networking.IsHost && IsProxy && Holder is PlayerController && Weapon is not null && HolderDead )
		{
			GrantAfterDeath();
			OwnerDiedRpc();
		}
	}

	/// <summary>
	/// On the host, what a client may still ask for from a weapon it held when its holder died, which the host destroys with
	/// the holder before the client's OwnerDied launch (<see cref="HostLaunchDetached"/>) or end-of-frame spawns
	/// (<see cref="HostSpawn"/>) arrive: which weapon (and so which projectile and spawn defs), where the holder's eye was,
	/// and its player, by the client's connection.
	/// </summary>
	sealed class DeathGrant
	{
		public string Mount;
		public string Weapon;
		public Vector3 Eye;
		public GameObject Player;
		public RealTimeSince Since;
		public bool Launched;
	}

	static readonly Dictionary<Guid, DeathGrant> deathGrants = [];

	/// <summary>How long after its holder's death the host takes a client's requests for that weapon.</summary>
	const float DeathGrantSeconds = 3;

	/// <summary>
	/// How far from the holder's eye a client's launch or spawn may be, in units. The scripts put the spawns 16 units in front
	/// of the weapon (weapon_bfg.script, weapon_handgrenade.script: <c>getOrigin() + forward * 16</c>) and a launch starts at
	/// the barrel; this leaves room for the player having moved since.
	/// </summary>
	const float RequestReach = 160;

	void GrantAfterDeath()
	{
		if ( Network.Owner is not { } owner || Holder is not PlayerController holder )
			return;
		deathGrants[owner.Id] = new DeathGrant { Mount = Mount, Weapon = Definition, Eye = holder.EyeTransform.Position, Player = holder.GameObject, Since = 0 };
	}

	/// <summary>The caller's grant from a death, if it's recent and for this mount.</summary>
	static DeathGrant GrantFor( Connection caller, string mount )
	{
		if ( caller is null || !deathGrants.TryGetValue( caller.Id, out var grant ) )
			return null;
		if ( grant.Since > DeathGrantSeconds )
		{
			deathGrants.Remove( caller.Id );
			return null;
		}
		return string.Equals( grant.Mount, mount, StringComparison.OrdinalIgnoreCase ) ? grant : null;
	}

	/// <summary>The script's <c>OwnerDied</c>, once, while the script still runs here.</summary>
	void RunOwnerDied()
	{
		if ( ownerDiedRun || !RunsScript || script is not { IsLinked: true } )
			return;
		ownerDiedRun = true;
		dying = true;
		try
		{
			script.CallScript( "OwnerDied" );
			SendSpawns( Doom3ScriptSystem.Get( Scene )?.WeaponTimeMs ?? 0 );
		}
		finally
		{
			dying = false;
		}
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	void OwnerDiedRpc() => RunOwnerDied();

	/// <summary>
	/// A launch from a client's weapon whose holder is dying: the host has destroyed the weapon (and the holder) by the time it
	/// arrives, so it comes without them. A static RPC takes any caller, so it's taken only from a client the host saw die
	/// holding a weapon in the last few seconds (<see cref="GrantAfterDeath"/>), once, for that weapon's own projectile,
	/// near where its holder's eye was, with powers no more than a script gives (the only OwnerDied that launches,
	/// weapon_handgrenade.script's, passes launch power 0 and damage power 1). The attacker is the caller's own player as the
	/// host had it, not what the client sends.
	/// </summary>
	[Rpc.Host]
	static void HostLaunchDetached( string mount, string projectile, Vector3 origin, Rotation aim, int count, float spread, float spreadB, float fuseOffset, float launchPower, float damagePower, Vector3 velocity, GameObject attacker )
	{
		if ( Sandbox.Mounting.Directory.Get( mount ?? "" ) is not IdTech4Mount game || Sandbox.Game.ActiveScene is not { } scene )
			return;
		var caller = Rpc.Caller;
		GameObject from = attacker;
		if ( caller is not null && !caller.IsHost )
		{
			var grant = GrantFor( caller, mount );
			if ( grant is null || grant.Launched
				|| !string.Equals( game.FindWeapon( grant.Weapon )?.Projectile?.Name, projectile, StringComparison.OrdinalIgnoreCase )
				|| origin.IsNaN || origin.IsInfinity || origin.Distance( grant.Eye ) > RequestReach )
			{
				Log.Warning( $"Doom 3: refused a launch of {projectile} from {caller.DisplayName}: no weapon of theirs that died with them launches it there" );
				return;
			}
			grant.Launched = true;
			from = grant.Player;
			launchPower = Math.Clamp( launchPower, 0, 1 );
			damagePower = Math.Clamp( damagePower, 0, 1 );
			spread = Math.Max( spread, 0 );
			// HANDGRENADE_NUMPROJECTILES (1, weapon_handgrenade.script); no other OwnerDied, Doom 3's or RoE's, launches.
			count = 1;
			// The holder's velocity, which the projectile inherits: kept to well above anything a player moves at.
			if ( velocity.Length > 2000 )
				velocity = velocity.Normal * 2000;
		}
		LaunchOnHost( scene, game, projectile, origin, aim, Math.Clamp( count, 1, 4 ), spread, spreadB, fuseOffset, launchPower, damagePower, velocity,
			from.IsValid() ? from : null, null );
	}
}
