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
		// A tic at a time, as the game's weapon update runs once a tic on its steady 16 ms clock: each call lets go what came
		// due in the 16 ms before it (see Doom3ParticleSystem.MaxSmokeCatchUpMs). The game's diversity is a new random number each frame (0x100a6667); it
		// seeds the particles let go in that frame. Done: cleared, or continuous smoke started again at that tic (whose
		// particle 0 isn't let go, as in the game).
		int now = Doom3ParticleSystem.SmokeNow;
		// Away longer than a long frame (put away and taken out again): one call for now, as before the tics
		if ( now - smokePreviousMs > Doom3ParticleSystem.MaxSmokeCatchUpMs )
			smokePreviousMs = now - Formats.ParticleSmoke.TicMs;
		while ( smokeStartMs != 0 && smokePreviousMs + Formats.ParticleSmoke.TicMs <= now )
		{
			int at = smokePreviousMs + Formats.ParticleSmoke.TicMs;
			if ( !system.EmitSmoke( game, smoke, smokeStartMs, ref smokePreviousMs, System.Random.Shared.Float( 0, 1 ), origin, axis, at ) )
				smokeStartMs = weapon.ContinuousSmoke ? at : 0;
			smokePreviousMs = at;
		}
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
			// A tic at a time, as the muzzle smoke
			int now = Doom3ParticleSystem.SmokeNow;
			if ( now - strikePreviousMs > Doom3ParticleSystem.MaxSmokeCatchUpMs )
				strikePreviousMs = now - Formats.ParticleSmoke.TicMs;
			while ( strikeStartMs != 0 && strikePreviousMs + Formats.ParticleSmoke.TicMs <= now )
			{
				int at = strikePreviousMs + Formats.ParticleSmoke.TicMs;
				if ( !system.EmitSmoke( game, smoke, strikeStartMs, ref strikePreviousMs, System.Random.Shared.Float( 0, 1 ), strikeOrigin, Vector3.Backward, Vector3.Right, Vector3.Down, at ) )
					strikeStartMs = 0;
				strikePreviousMs = at;
			}
		}
	}

	/// <summary>
	/// Where the smoke comes from: the <c>barrel</c> joint (else <c>flash</c>) of the view model for the player holding it,
	/// else of the world model, else the eye. In first person the view model's joint where it's drawn, so the smoke starts at
	/// the barrel on screen; in the holder's own third person where the game has the view model (at the eye plus the model's
	/// offset, unsquashed, as <see cref="GameBarrel"/>): dhewm3 lets the chainsaw's smoke go at the same place in third person
	/// as in first, (10.1, -7.0, 54.5) from the feet (doom3-particle-trace <c>smoke_emit</c>, round 7), not at the world model,
	/// whose model has no <c>barrel</c> or <c>flash</c> joint (here it came from the eye, over the head).
	/// </summary>
	bool Muzzle( out Vector3 origin, out Rotation axis )
	{
		bool own = !IsProxy && Holder is PlayerController;
		bool firstPerson = own && Holder is PlayerController { ThirdPerson: false };
		// Resurrection of Evil's def key smoke_joint (d3xp 0x100BD800) puts it at that joint when the model has it (0x100B9EA6)
		var smokeJoint = Weapon?.SmokeJoint;
		if ( own && !firstPerson && ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { Renderer: { } view } placed
			&& ((smokeJoint is not null && view.TryGetBoneTransform( smokeJoint, out var viewBone ))
				|| view.TryGetBoneTransform( "barrel", out viewBone ) || view.TryGetBoneTransform( "flash", out viewBone )) )
		{
			var eyeAt = EyeTransform;
			var local = view.WorldTransform;
			origin = eyeAt.Position + eyeAt.Rotation * (placed.Offset + local.PointToLocal( viewBone.Position ));
			axis = eyeAt.Rotation * (local.Rotation.Inverse * viewBone.Rotation);
			return true;
		}
		var model = firstPerson && ViewModel.IsValid() ? ViewModel : WorldModel;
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
