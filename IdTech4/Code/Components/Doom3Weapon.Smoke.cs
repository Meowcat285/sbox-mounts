using IdTech4.Formats;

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

	/// <summary>When the strike smoke started, in <see cref="Doom3ParticleSystem.SmokeNow"/>'s milliseconds; 0 for none.</summary>
	int strikeStartMs;
	int strikePreviousMs;
	Vector3 strikeOrigin;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeStrike = new( "Doom3Weapon.Strike" );

	/// <summary>Each view model's smoke joint in its idle pose from the eye (see <see cref="ViewJointAtIdle"/>), by mount, model and joint.</summary>
	static readonly Dictionary<(string Mount, string Model, string Joint), Transform?> idleViewJoints = [];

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
		// due in the 16 ms before it (see Doom3ParticleSystem.MaxSmokeCatchUpMs). The game's diversity is a new random number
		// each frame (0x100a6667); it seeds the particles let go in that frame. When the system is done, the smoke is cleared,
		// or continuous smoke starts again at that tic (whose particle 0 isn't let go, as in the game).
		int now = Doom3ParticleSystem.SmokeNow;
		// Away longer than a long frame (put away and taken out again): one call for now, not one for every tic missed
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
	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void BroadcastStrike( Vector3 origin )
	{
		if ( Application.IsDedicatedServer || !origin.IsFinite )
			return;
		strikeOrigin = origin;
		strikeStartMs = Doom3ParticleSystem.SmokeNow;
		strikePreviousMs = Doom3ParticleSystem.StartSmoke( strikeStartMs );
	}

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
	/// Where the holder's view model would have its smoke joint (<paramref name="smokeJoint"/>, else <c>barrel</c>, else
	/// <c>flash</c>) in the first frame of its <c>idle</c> animation, from the holder's eye in the eye's space: the model's
	/// <c>offset</c> plus the joint, unsquashed, as <see cref="GameBarrel"/> places the view model. For players whose view
	/// model isn't made on this machine (other players). Null if the model has none of those joints.
	/// </summary>
	Transform? ViewJointAtIdle( string smokeJoint )
	{
		if ( Weapon is not { } weapon || Game is not { } game || game.Decls.Models.GetValueOrDefault( weapon.ViewModel ?? "" ) is not { } decl )
			return null;
		var key = (Mount, weapon.ViewModel, smokeJoint);
		if ( idleViewJoints.TryGetValue( key, out var known ) )
			return known;
		Transform? found = null;
		var resolved = game.Decls.Resolve( decl );
		var idle = resolved.Animations.FirstOrDefault( x => x.Name.Equals( "idle", StringComparison.OrdinalIgnoreCase ) ).Paths;
		try
		{
			if ( idle is { Count: > 0 } && game.Files.Has( idle[0] ) && new Md5Anim( game.Files.ReadText( idle[0] ) ) is { FrameCount: > 0 } animation )
			{
				var frame = animation.ReadFrame( 0 );
				// As the model loader poses it (see HandTurn): the origin stays where it is
				frame[0] = frame[0].WithPosition( Vector3.Zero );
				var pose = Md5Anim.ToModel( frame, x => animation.Joints[x].Parent );
				foreach ( var name in new[] { smokeJoint, "barrel", "flash" } )
				{
					int index = name is null ? -1 : IndexOfJoint( animation, name );
					if ( index < 0 )
						continue;
					found = new Transform( resolved.Offset + pose[index].Position, pose[index].Rotation );
					break;
				}
			}
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
		{
			Log.Warning( $"Doom 3: can't read {idle?[0]}: {ex.Message}" );
		}
		idleViewJoints[key] = found;
		return found;

		static int IndexOfJoint( Md5Anim animation, string name )
		{
			for ( int i = 0; i < animation.Joints.Count; i++ )
			{
				if ( animation.Joints[i].Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
					return i;
			}
			return -1;
		}
	}

	/// <summary>
	/// Where the smoke comes from: the <c>barrel</c> joint (else <c>flash</c>) of the holder's view model, for every player,
	/// else of the world model, else the eye.
	/// </summary>
	/// <remarks>
	/// In first person the view model's joint where it's drawn, so the smoke starts at the barrel on screen; in the holder's
	/// own third person where the game has the view model (at the eye plus the model's offset, unsquashed, as
	/// <see cref="GameBarrel"/>): dhewm3 lets the chainsaw's smoke go at the same place in third person as in first,
	/// (10.1, -7.0, 54.5) from the feet (doom3-particle-trace <c>smoke_emit</c>, round 7), not at the world model, whose model
	/// has no <c>barrel</c> or <c>flash</c> joint (so at the world model it would come from the eye, over the head).
	/// Other players' too: dhewm3's listen server (doom3-mp-run, <c>record smoke</c>) lets a client's chainsaw smoke go at
	/// (10.2, -6.7, 54.4) from that player's feet, as its own, and a client's plasma gun smoke exactly at that player's view
	/// model's <c>barrel</c> joint, 3 to 6 units from the world model's <c>barrel</c> and <c>flash</c>. A view model isn't made
	/// for other players here, so theirs is where their view model has the joint in its idle pose
	/// (<see cref="ViewJointAtIdle"/>); the game's follows the firing animation (a few units). Without the idle
	/// pose, another player's chainsaw smoke would come from the eye, over the head ((0, 0, 64) from the feet on a client,
	/// every particle).
	/// </remarks>
	bool Muzzle( out Vector3 origin, out Rotation axis )
	{
		bool own = !IsProxy && Holder is PlayerController;
		bool firstPerson = own && Holder is PlayerController { ThirdPerson: false };
		// Resurrection of Evil's def key smoke_joint (d3xp 0x100BD800) puts it at that joint when the model has it (0x100B9EA6)
		var smokeJoint = Weapon?.SmokeJoint;
		// An animation the script has just played, which the bones haven't been posed with yet (see TryPendingViewJoint)
		if ( own && ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { Renderer: { } drawn } pendingView
			&& ((smokeJoint is not null && TryPendingViewJoint( smokeJoint, out var joint )) || TryPendingViewJoint( "barrel", out joint ) || TryPendingViewJoint( "flash", out joint )) )
		{
			if ( firstPerson )
			{
				origin = drawn.WorldTransform.PointToWorld( joint.Position );
				axis = drawn.WorldRotation * joint.Rotation;
			}
			else
			{
				var eyeAt = EyeTransform;
				origin = eyeAt.Position + eyeAt.Rotation * (pendingView.Offset + joint.Position);
				axis = eyeAt.Rotation * joint.Rotation;
			}
			return true;
		}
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
		// Another player's: where that player's view model has the joint in its idle pose, from its eye (see ViewJointAtIdle)
		if ( !own && Holder is PlayerController && ViewJointAtIdle( smokeJoint ) is { } idle )
		{
			var eyeAt = EyeTransform;
			origin = eyeAt.Position + eyeAt.Rotation * idle.Position;
			axis = eyeAt.Rotation * idle.Rotation;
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
