namespace IdTech4;

/// <summary>
/// The weapon's smoke, as gamex86.dll's idWeapon lets it go through the smoke system (idSmokeParticles): after each shot
/// the end of launchProjectiles (0x100a74c1) starts <c>smoke_muzzle</c>, and every frame PresentWeapon (0x100a65f7) lets
/// go what's due of it at the barrel joint, along the joint's axes, until the system is done; then it stops, or with
/// <c>continuousSmoke</c> (the chainsaw's) starts again. The game's barrel is the view model's joint for the player whose
/// view it is, and the world model's for everyone else (GetGlobalJointTransform with the view flag); here the view
/// model's in first person and the world model's otherwise and on other machines, each machine letting its own go.
/// </summary>
/// <remarks>
/// The smoke is in the world, drawn with the world: the view model is drawn after it in the overlay layer, through the
/// same camera, so the smoke starts at the barrel on screen and the gun covers what's behind it, as in the game (whose
/// view weapon's depth hack puts it in front of the world, smoke included).
/// </remarks>
public sealed partial class Doom3Weapon
{
	/// <summary>When the muzzle smoke started, in <see cref="Doom3ParticleSystem.SmokeNow"/>'s milliseconds; 0 for none.</summary>
	int smokeStartMs;
	bool smokeStarted;

	void UpdateSmoke()
	{
		if ( Application.IsDedicatedServer || Weapon is not { SmokeMuzzle: { } smoke } weapon || Game is not { } game )
			return;
		if ( !smokeStarted )
		{
			// GetWeaponDef (0x100a3e79): continuous smoke starts with the weapon
			smokeStarted = true;
			if ( weapon.ContinuousSmoke )
				smokeStartMs = Doom3ParticleSystem.SmokeNow;
		}
		if ( smokeStartMs == 0 || !IsHeld || Doom3ParticleSystem.Get( Scene ) is not { } system )
			return;
		if ( !Muzzle( out var origin, out var axis ) )
			return;
		// The game's diversity is a new random number each frame (0x100a6667); it seeds the particles let go in that frame.
		float diversity = System.Random.Shared.Float( 0, 1 );
		if ( !system.EmitSmoke( game, smoke, smokeStartMs, diversity, origin, axis ) )
			smokeStartMs = weapon.ContinuousSmoke ? Doom3ParticleSystem.SmokeNow : 0;
	}

	/// <summary>
	/// Where the smoke comes from: the <c>barrel</c> joint (else <c>flash</c>) of the view model in first person, else of the
	/// world model, else the eye.
	/// </summary>
	bool Muzzle( out Vector3 origin, out Rotation axis )
	{
		bool firstPerson = !IsProxy && Holder is PlayerController { ThirdPerson: false };
		var model = firstPerson && ViewModel.IsValid() ? ViewModel : WorldModel;
		if ( model.IsValid() && model.GetComponent<SkinnedModelRenderer>( true ) is { } renderer
			&& (renderer.TryGetBoneTransform( "barrel", out var bone ) || renderer.TryGetBoneTransform( "flash", out bone )) )
		{
			origin = bone.Position;
			axis = bone.Rotation;
			return true;
		}
		var eye = Eye;
		origin = eye.Position;
		axis = Rotation.LookAt( eye.Forward );
		return Holder is not null;
	}
}
