namespace IdTech4;

/// <summary>
/// Brass: the casing a shot throws out (<c>def_ejectBrass</c>; the base game's machinegun, chaingun and pistol throw
/// <c>debris_brass</c> 10 ms after a shot, the shotgun <c>debris_shotgunbrass</c> after 650 ms, with the pump).
/// </summary>
/// <remarks>
/// <para>
/// The game: the end of launchProjectiles (gamex86.dll 0x100a7482) posts the <c>ejectBrass</c> event (0x104db630)
/// <c>ejectBrassDelay</c> ms on, after every launch that fired (not when it was out of ammo); the event runs EjectBrass
/// (0x100a3140), which the script call <c>ejectBrass</c> runs too (no base-game script makes it). EjectBrass makes nothing
/// unless <c>g_showBrass</c> is on (default 1), the owner's <c>ui_showGun</c> is (idPlayer +0x17b1), the view model has an
/// <c>eject</c> joint (+0xb14, found at 0x100a40b9) and the def names a debris; and nothing on a client (byte 0x1043f422,
/// taken to be "is a client" as in PLAN's 2a notes). It's thrown from the view model's joint (GetGlobalJointTransform with
/// the view flag set, 0x100a31a6), turned as the joint is. The world model's <c>eject</c> joint is looked up (+0xb28,
/// 0x100a0d3b) but never used. So in the game's own multiplayer only the server makes brass, for everyone's weapon, at
/// each one's view model; debris isn't synced, so clients see none.
/// </para>
/// <para>
/// Here every machine makes its own brass for every player's shots, as it does the muzzle smoke, when the shot's broadcast
/// (<see cref="BroadcastShotParms"/>) reaches it: for its own player from the view model's <c>eject</c> joint where the
/// game has it (at the eye, not where the squashed view model is drawn: see <see cref="GameBarrel"/>), for others' from
/// the world model's <c>eject</c> joint, else the eye. That other players' brass is seen at all, and from the world model,
/// is the mount's choice (a decision for the user). The delay is on the scene's clock, which runs on every machine.
/// </para>
/// </remarks>
public sealed partial class Doom3Weapon
{
	/// <summary>Ejects to come, as scene times; the game can have several posted (the chaingun's shots are 7 tics apart).</summary>
	readonly double[] brassDue = new double[8];
	int brassPending;

	/// <summary>
	/// A shot on this machine's copy of the weapon: brass after <c>ejectBrassDelay</c>. A negative delay posts nothing (d3xp
	/// gamex86.dll 0x100BB81A: the post only when the delay is 0 or more): RoE's double-barrel (-1) throws its casings only from
	/// its reload's <c>EjectBrass</c> frame call.
	/// </summary>
	void QueueBrass()
	{
		if ( Application.IsDedicatedServer || Weapon is not { Brass: not null, BrassDelayMs: >= 0 } weapon || brassPending >= brassDue.Length )
			return;
		brassDue[brassPending++] = Time.NowDouble + weapon.BrassDelayMs * 0.001;
	}

	/// <summary>The script's <c>ejectBrass</c>: now, on every machine.</summary>
	void Weapons.IWeaponWorld.EjectBrass() => BroadcastEjectBrass();

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void BroadcastEjectBrass()
	{
		if ( !Application.IsDedicatedServer )
			EjectBrass();
	}

	void UpdateBrass()
	{
		if ( brassPending == 0 )
			return;
		double now = Time.NowDouble;
		for ( int i = 0; i < brassPending; )
		{
			if ( brassDue[i] > now )
			{
				i++;
				continue;
			}
			brassDue[i] = brassDue[--brassPending];
			EjectBrass();
		}
	}

	void EjectBrass()
	{
		if ( !IsHeld || Weapon is not { Brass: { } debris } || Game is not { } game || Doom3BrassSystem.Get( Scene ) is not { } system )
			return;
		if ( !EjectJoint( out var origin, out var axis ) )
			return;
		system.Eject( game, Mount, debris, origin, axis, EyeTransform.Rotation );
	}

	/// <summary>
	/// Where a casing starts: the view model's <c>eject</c> joint placed as the game has its view weapon (the holder's eye
	/// plus the model's offset, unsquashed; see <see cref="GameBarrel"/>), on the machine whose player holds it; else the
	/// world model's <c>eject</c> joint (only the chaingun's is off the model's origin), else the eye.
	/// </summary>
	bool EjectJoint( out Vector3 origin, out Rotation axis )
	{
		var eye = EyeTransform;
		if ( !IsProxy && ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { Renderer: { } renderer } view
			&& renderer.TryGetBoneTransform( "eject", out var bone ) )
		{
			var local = renderer.WorldTransform;
			origin = eye.Position + eye.Rotation * (view.Offset + local.PointToLocal( bone.Position ));
			axis = eye.Rotation * (local.Rotation.Inverse * bone.Rotation);
			return true;
		}
		if ( WorldModel.IsValid() && WorldModel.GetComponent<SkinnedModelRenderer>( true ) is { } world
			&& world.TryGetBoneTransform( "eject", out var worldBone ) )
		{
			origin = worldBone.Position;
			axis = worldBone.Rotation;
			return true;
		}
		origin = eye.Position;
		axis = eye.Rotation;
		return Holder is not null;
	}
}
