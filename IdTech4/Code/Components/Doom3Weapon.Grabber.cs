namespace IdTech4;

/// <summary>
/// Resurrection of Evil's grabber (idGrabber, d3xp gamex86.dll: constructor 0x1004BDA0, StartDrag 0x1004C8C0, StopDrag
/// 0x1004BF70, Update 0x1004D1E0) on s&amp;box props and Doom 3 movables. The game, as found:
/// <list type="bullet">
/// <item>Update traces a box 6 units across from the eye along the view, out to the grab distance (idGrabber +0x3C0, 384
/// unless the script's <c>grabberGrabDistance</c> says otherwise), and takes what it hits if its bounds' radius is under
/// 96 (0x1004D54E) and it moves slower than 1500 (speed squared against 2250000, 0x1004D58A). It answers 0 for nothing, 1
/// for something to grab (the weapon's <c>snd_cangrab</c> the first time), 2 while holding, 3 the frame it lets go.</item>
/// <item>StartDrag holds the object 72 units along the view from the eye (0x1004CE15) for <c>g_grabberHoldSeconds</c>
/// (×1000, 0x1004CED3); dhewm3 -game d3xp drops it 3.0 s after the grab.</item>
/// <item>The attack button let go: StopDrag throws it along the view at 1000 (0x1004C1AB) with <c>grabber_release</c>
/// when it's within 64 of the hold point (0x1004C118), else drops it. Time up (or reload): it's dropped, still, with
/// <c>grabber_maindrop</c>.</item>
/// </list>
/// Measured in dhewm3 -game d3xp against moveable_cartonbox1 150 units ahead (scratch 2d3\r2\grab): pulled in within
/// about 14 tics (peak 1295 units/s), held with its centre near the hold point, thrown at about 1020 along the view,
/// dropped at 181 tics (3.02 s). The mount's run of the same input (scratch 2d3\r2\grab_mount.jsonl): script states,
/// release and drop on the same tics (±1), held 76 from the eye, thrown at 1006. The pull here is a velocity toward the hold point, 15 per second times how far it is (a
/// fit to that curve, not the game's idForce_Grab), with the spin damped; the game's random motion and shake while holding
/// (<c>g_grabberRandomMotion</c>, <c>g_grabberEnableShake</c>) aren't made. Monsters and projectiles (caught and turned
/// back) wait for Phase 5: they aren't grabbed.
/// <para>
/// Multiplayer: the holder's machine runs the script and decides (grab, throw, drop, as the game's Update does on the
/// player's frame); the host moves the object, which is the host's.
/// </para>
/// </summary>
public sealed partial class Doom3Weapon
{
	/// <summary>What the host holds for this weapon's holder.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject GrabbedObject { get; set; }

	const float GrabHoldDistance = 72, GrabMaxRadius = 96, GrabMaxSpeed = 1500, GrabThrowSpeed = 1000, GrabThrowNear = 64;
	const float GrabPull = 15;
	const int GrabHoldMs = 3000;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeGrabber = new( "Doom3Weapon.UpdateGrabber" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeGrabberHold = new( "Doom3Weapon.HoldGrabbed" );

	int grabberState = -1;
	float grabDistance = 384;
	bool grabbing, grabNeedsRelease;
	int grabEndMs;
	GameObject grabTarget, lastAimed;

	int Weapons.IWeaponWorld.GrabberState => grabberState;

	void Weapons.IWeaponWorld.Grabber( bool on )
	{
		if ( !on && grabbing )
			EndGrab( false );
		grabberState = on ? 0 : -1;
	}

	void Weapons.IWeaponWorld.GrabberDistance( float distance ) => grabDistance = distance;

	/// <summary>The holder's frame of the grabber (d3xp idGrabber::Update), before its script's.</summary>
	void UpdateGrabber( int timeMs, bool attack, bool reload )
	{
		if ( grabberState < 0 )
			return;
		using var _ = ScopeGrabber.Start();
		if ( grabbing )
		{
			if ( !grabTarget.IsValid() )
			{
				grabbing = false;
				grabberState = 0;
				return;
			}
			if ( !attack || reload || timeMs >= grabEndMs )
			{
				EndGrab( attack == false && !reload && timeMs < grabEndMs );
				grabberState = 3;
				return;
			}
			grabberState = 2;
			return;
		}

		// After a drop the button has to be let go first (the game compares it with the buttons saved at +0x3A8): dhewm3
		// held attack on through a 3 s drop and didn't take the box again.
		if ( !attack )
			grabNeedsRelease = false;
		var target = GrabbableAhead();
		if ( target is not null && attack && !grabNeedsRelease )
		{
			grabbing = true;
			grabTarget = target;
			grabEndMs = timeMs + GrabHoldMs;
			HostGrab( target );
			grabberState = 2;
			return;
		}
		if ( target is not null && target != lastAimed )
			PlaySound( SoundShader( "snd_cangrab" ), Weapons.SoundChannel.Item );
		lastAimed = target;
		grabberState = target is null ? 0 : 1;
	}

	/// <summary>
	/// Let go: thrown (when the attack button was let go) or dropped. The game throws only what's near the hold point; the
	/// host checks that, as it has the object where it is.
	/// </summary>
	void EndGrab( bool throwIt )
	{
		grabbing = false;
		grabNeedsRelease = true;
		var eye = EyeTransform;
		bool thrown = throwIt && grabTarget.IsValid() && CenterOf( grabTarget ).Distance( eye.Position + eye.Rotation.Forward * GrabHoldDistance ) <= GrabThrowNear;
		// On the holder (entity player1 in the game), on its weapon channel.
		PlaySound( thrown ? "grabber_release" : "grabber_maindrop", Weapons.SoundChannel.Weapon );
		HostReleaseGrab( thrown, eye.Rotation.Forward );
		grabTarget = null;
	}

	/// <summary>What the view is on within the grab distance, if the grabber takes it.</summary>
	GameObject GrabbableAhead()
	{
		var eye = Eye;
		var trace = Scene.Trace.Ray( eye.Position, eye.Position + eye.Forward * grabDistance ).Size( 6 ).WithoutTags( LightPassesTags );
		if ( Holder is PlayerController player )
			trace = trace.IgnoreGameObjectHierarchy( player.GameObject );
		var tr = trace.Run();
		if ( !tr.Hit || tr.GameObject is not { } hit )
			return null;
		var body = hit.Components.GetInAncestorsOrSelf<Rigidbody>();
		if ( body is null )
			return null;
		var root = body.GameObject;
		// Monsters, players and projectiles wait for Phase 5; carried items aren't loose.
		if ( root.Components.GetInAncestorsOrSelf<PlayerController>() is not null || root.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is not null
			|| root.Components.Get<Doom3Projectile>() is not null || root.Components.Get<BaseInventoryItem>() is { Inventory: not null } )
			return null;
		if ( root.GetBounds().Size.Length * 0.5f >= GrabMaxRadius || body.Velocity.Length >= GrabMaxSpeed )
			return null;
		return root;
	}

	static Vector3 CenterOf( GameObject go ) =>
		go.Components.Get<Rigidbody>() is { } body && body.PhysicsBody.IsValid() ? body.PhysicsBody.MassCenter : go.GetBounds().Center;

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostGrab( GameObject target )
	{
		if ( !target.IsValid() || target.Components.Get<Rigidbody>() is not { } body )
			return;
		body.MotionEnabled = true;
		GrabbedObject = target;
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostReleaseGrab( bool thrown, Vector3 forward )
	{
		if ( GrabbedObject.IsValid() && GrabbedObject.Components.Get<Rigidbody>() is { } body )
		{
			body.Velocity = thrown ? forward.Normal * GrabThrowSpeed : Vector3.Zero;
			body.AngularVelocity = thrown ? body.AngularVelocity : Vector3.Zero;
		}
		GrabbedObject = null;
	}

	/// <summary>On the host, each physics step: the held object pulled to the hold point along the holder's view.</summary>
	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();
		if ( !Networking.IsHost || !GrabbedObject.IsValid() )
			return;
		using var _ = ScopeGrabberHold.Start();
		if ( GrabbedObject.Components.Get<Rigidbody>() is not { } body || Holder is not PlayerController )
		{
			GrabbedObject = null;
			return;
		}
		var eye = EyeTransform;
		var goal = eye.Position + eye.Rotation.Forward * GrabHoldDistance;
		body.Velocity = (goal - CenterOf( GrabbedObject )) * GrabPull;
		body.AngularVelocity *= 0.5f;
	}
}
