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
	/// <summary>When the smoke system was last asked to let go (see <see cref="Formats.ParticleSmoke.Emit"/>).</summary>
	int smokePreviousMs;
	bool smokeStarted;

	/// <summary>Starts the muzzle smoke now (the end of launchProjectiles, 0x100a74c1; continuous smoke at GetWeaponDef).</summary>
	void StartSmoke()
	{
		smokeStartMs = Doom3ParticleSystem.SmokeNow;
		smokePreviousMs = Doom3ParticleSystem.StartSmoke( smokeStartMs );
	}

	void UpdateSmoke()
	{
		if ( Application.IsDedicatedServer || Weapon is not { SmokeMuzzle: { } smoke } weapon || Game is not { } game )
			return;
		if ( !smokeStarted )
		{
			// GetWeaponDef (0x100a3e79): continuous smoke starts with the weapon
			smokeStarted = true;
			if ( weapon.ContinuousSmoke )
				StartSmoke();
		}
		// A frame that lets nothing go moves the last call on, so the next one doesn't let go what came due meanwhile all at
		// once (the game only ever looks back one tic, 0x10095835)
		if ( smokeStartMs == 0 || !IsHeld || Doom3ParticleSystem.Get( Scene ) is not { } system || !Muzzle( out var origin, out var axis ) )
		{
			smokePreviousMs = Doom3ParticleSystem.SmokeNow;
			return;
		}
		// The game's diversity is a new random number each frame (0x100a6667); it seeds the particles let go in that frame.
		float diversity = System.Random.Shared.Float( 0, 1 );
		// Done: cleared, or continuous smoke started again at the current time (whose particle 0 isn't let go, as in the game)
		if ( !system.EmitSmoke( game, smoke, smokeStartMs, ref smokePreviousMs, diversity, origin, axis ) )
			smokeStartMs = weapon.ContinuousSmoke ? Doom3ParticleSystem.SmokeNow : 0;
	}

	/// <summary>When the strike smoke started, in <see cref="Doom3ParticleSystem.SmokeNow"/>'s milliseconds; 0 for none.</summary>
	int strikeStartMs;
	int strikePreviousMs;
	Vector3 strikeOrigin;

	/// <summary>
	/// A melee hit's smoke (<c>smoke_strike</c>, the chainsaw's), for everyone. The game's melee (gamex86.dll, the branch at
	/// 0x100a5941 for what doesn't bleed, after the <c>snd_&lt;type&gt;</c> sound, only with <c>impact_damage_effect</c>) keeps
	/// the time (+0xb40, 0x100a5a77), the trace's contact point (+0xb44, 0x100a5a8a..0x100a5ab7) and its end axis negated
	/// (+0xb50, 0x100a5a4f..0x100a5b02) on every hit, so each hit starts the system again; PresentWeapon (0x100a66c5) lets
	/// go what's due every frame with a new random diversity (0x100a66d9) until EmitSmoke says it's done (0x100a672c). The
	/// melee trace is a point's, whose end axis is the identity: dhewm3's strikes on a wall straight ahead let go along
	/// x (-1, 0, 0), y (0, -1, 0), z (0, 0, -1), at 0.25 units out from the wall (-855.75 for a wall at -856), restarted every
	/// 100 ms while the saw cut (20 particles for the first start, 13 each after).
	/// </summary>
	[Rpc.Broadcast]
	void BroadcastStrike( Vector3 origin )
	{
		if ( Application.IsDedicatedServer )
			return;
		strikeOrigin = origin;
		strikeStartMs = Doom3ParticleSystem.SmokeNow;
		strikePreviousMs = Doom3ParticleSystem.StartSmoke( strikeStartMs );
	}

	static readonly Sandbox.Diagnostics.ProfileScope ScopeStrike = new( "Doom3Weapon.Strike" );

	void UpdateStrike()
	{
		if ( strikeStartMs == 0 || Application.IsDedicatedServer || Weapon is not { SmokeStrike: { } smoke } || Game is not { } game
			|| Doom3ParticleSystem.Get( Scene ) is not { } system )
			return;
		using ( ScopeStrike.Start() )
		{
			if ( !system.EmitSmoke( game, smoke, strikeStartMs, ref strikePreviousMs, System.Random.Shared.Float( 0, 1 ), strikeOrigin, Vector3.Backward, Vector3.Right, Vector3.Down ) )
				strikeStartMs = 0;
		}
	}

	/// <summary>
	/// Where the smoke comes from: the <c>barrel</c> joint (else <c>flash</c>) of the view model in first person, else of the
	/// world model, else the eye.
	/// </summary>
	bool Muzzle( out Vector3 origin, out Rotation axis )
	{
		bool firstPerson = !IsProxy && Holder is PlayerController { ThirdPerson: false };
		var model = firstPerson && ViewModel.IsValid() ? ViewModel : WorldModel;
		// Resurrection of Evil's def key smoke_joint (d3xp 0x100BD800) puts it at that joint when the model has it (0x100B9EA6)
		var smokeJoint = Weapon?.SmokeJoint;
		if ( model.IsValid() && model.GetComponent<SkinnedModelRenderer>( true ) is { } renderer
			&& ((smokeJoint is not null && renderer.TryGetBoneTransform( smokeJoint, out var bone ))
				|| renderer.TryGetBoneTransform( "barrel", out bone ) || renderer.TryGetBoneTransform( "flash", out bone )) )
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
