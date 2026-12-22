namespace IdTech4;

/// <summary>
/// Resurrection of Evil's grabber (idGrabber, d3xp gamex86.dll: constructor 0x1004BDA0, StartDrag 0x1004C8C0, StopDrag
/// 0x1004BF70, Update 0x1004D1E0) on s&amp;box props and Doom 3 movables.
/// </summary>
/// <remarks>
/// The game, as found:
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
/// <item>While it holds (Update 0x1004D6D8..0x1004DCF2, each game tic): dropped when the holder's feet (a box 8 around the
/// origin and 1 below it) touch the object's bounds (player standing on it), or when the pull is more than 64 from the
/// hold point for 500 ms (0x1004DCA9). The shake (0x1004C5E0, <c>g_grabberEnableShake</c> 1, not in multiplayer) from 80%
/// of the hold time: an impulse straight up or down by turns, mass × 450 × the fraction of the hold time gone (120 for
/// ragdolls), at the origin + (0, 1, 0). Then the pull (idForce_Grab::Evaluate 0x1010D640, below), then
/// <c>g_grabberHardStop</c> (1): moving toward the holder faster than 64 with its centre more than 0.1 nearer than the hold
/// point stops it dead, and its spin is held to 12 per second.</item>
/// <item>The pull, from the centre of its bounds, moved each tic by <c>g_grabberRandomMotion</c> (1, not in multiplayer):
/// s = random × sin(time × 0.01515), c = crandom, the point + (3.5s + 1.2c, −3.5s + 1.4c, 2.4s + 1.6c). A force toward the
/// hold point from that point, mass × (500 × d + 1000) with d the distance (32 when it's between 12 and 32), at most mass ×
/// 120000, applied at that point (so it turns it). Within 196 of the hold point its velocity is halved each tic
/// (<c>g_grabberDamping</c> 0.5), within 16 its spin × 0.99999 when over 8 per second.</item>
/// <item>StartDrag (0x1004CB60..) turns its gravity off (vfuncs 0x9C/0x98, restored at the end), its contents to none and
/// its clip mask to 0x101.</item>
/// </list>
/// Measured in dhewm3 -game d3xp against moveable_cartonbox1 150 units ahead (doom3-physics-trace, scratch
/// p2close5\grab): gravity 0 while held; the force records match the law above (d 88: mass × 45035); pulled in within
/// about 14 tics (peak 1269 units/s); with random motion it wanders 1-6 units round the hold point and turns slowly
/// (1-3 rad/s); the shake's impulses ±360..450 from 2.4 s; dropped with its velocity zeroed and its spin kept; thrown by
/// an impulse of 1000 × mass along the view at its origin (the carton's bottom), which adds to its velocity and sets it
/// spinning (10-19 rad/s). Monsters and projectiles (caught and turned back) wait for Phase 5: they aren't grabbed.
/// <para>
/// Here the same on s&amp;box physics, at its fixed step (50 Hz) rather than the game's 60: the halving and the shake's
/// impulses are per step, the halving scaled to the step's length.
/// </para>
/// <para>
/// The contents change, on every machine from the synced <see cref="GrabbedObject"/> (see <see cref="UpdateHeldContents"/>):
/// traces don't see a held object (shots, projectiles, the holder's footing), and a physics filter keeps it and its holder
/// from colliding. Inferred: clip mask 0x101 read as solid + body, so the game's held object still runs into the world,
/// other objects and other players; physics here is two-way, so only the holder is filtered and other players are still
/// pushed by it and block it.
/// </para>
/// <para>
/// Multiplayer: the holder's machine runs the script and decides (grab, throw, drop, as the game's Update does on the
/// player's frame); the host moves the object, which is the host's.
/// </para>
/// </remarks>
public sealed partial class Doom3Weapon
{
	/// <summary>What the host holds for this weapon's holder.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject GrabbedObject { get; set; }

	const float GrabHoldDistance = 72, GrabMaxRadius = 96, GrabMaxSpeed = 1500, GrabThrowSpeed = 1000, GrabThrowNear = 64;
	const float GrabMaxAccel = 120000, GrabDampRadius = 196, GrabDamping = 0.5f, GrabMaxSpin = 12, GrabWanderRate = 0.0151515f;
	const float GrabShake = 450, GrabShakeFrom = 0.8f, GrabStuckDistance = 64;
	const int GrabHoldMs = 3000, GrabStuckMs = 500;

	/// <summary>
	/// After it lets go, a second when it answers 3 and takes nothing: StopDrag (0x1004BF70) keeps the time at +0x3B4
	/// (0x1004C3D6), and Update's first test (0x1004D1D9) returns 3 while the time is under that + 1000 (the float at
	/// 0x101CD49C, read from the dll). Update's own let-go when its first argument is set (0x1004DD04; the grabber turned
	/// off, inferred) sets it to the time − 1000 when its second is too, so no wait follows that. dhewm3 -game d3xp
	/// (playtest2 dh\spinrel_out): the crosshair from the tic the button was let go, with the thrown box still under it.
	/// </summary>
	const int GrabCooldownMs = 1000;

	/// <summary>
	/// The farthest the host lets a holder grab from: the most the game's grabber script asks for (weapon_grabber.script
	/// calls grabberGrabDistance with 384 and 512), with room for the holder's view having moved on since.
	/// </summary>
	const float GrabHostReach = 512 + 64;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeGrabber = new( "Doom3Weapon.UpdateGrabber" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeGrabberHold = new( "Doom3Weapon.HoldGrabbed" );

	/// <summary>The game's <c>g_grabberRandomMotion</c> (1); a test hook to compare the pull with the game's run without it.</summary>
	internal static bool GrabberRandomMotion = true;

	int grabberState = -1;
	float grabDistance = 384;
	bool grabbing, grabNeedsRelease;
	int grabEndMs, grabNearMs, grabReleasedMs = int.MinValue / 2;
	GameObject grabTarget, lastAimed;
	// The host's side of a hold.
	bool grabHadGravity = true, grabHadMotion = true, grabShakeUp;
	float grabHeldSince, grabStep;
	// The last physics step's pull (an acceleration) and that step's length: the game adds it to the velocity after the move.
	Vector3 grabPull;
	// This machine's side of the contents change: the object it's made on, the filter and the colliders' flags before.
	GameObject heldContents, heldFilter;
	readonly List<(Collider Collider, ColliderFlags Flags)> heldFlags = new();

	int Weapons.IWeaponWorld.GrabberState => grabberState;

	/// <summary>Whether the crosshair is the grabber's spinner: something grabbable in its beam (1) or held (2), as RoE's DrawHUD has it (Doom3Crosshair).</summary>
	internal bool GrabberShowsCursor => grabberState is 1 or 2;

	void Weapons.IWeaponWorld.Grabber( bool on )
	{
		if ( !on && grabbing )
			EndGrab( false );
		// Put away: no wait after it (0x1004DD18 sets the release time a second back)
		if ( !on )
			grabReleasedMs = int.MinValue / 2;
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
				grabReleasedMs = timeMs;
				grabberState = 3;
				return;
			}
			// Dropped when the holder stands on it, or when it has been kept away from the hold point for half a second.
			var eye = EyeTransform;
			bool away = CenterOf( grabTarget ).Distance( eye.Position + eye.Rotation.Forward * GrabHoldDistance ) > GrabStuckDistance;
			if ( !away )
				grabNearMs = timeMs;
			if ( StandsOn( grabTarget ) || (away && timeMs - GrabStuckMs > grabNearMs) )
			{
				EndGrab( false );
				grabReleasedMs = timeMs;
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
		if ( timeMs < grabReleasedMs + GrabCooldownMs )
		{
			grabberState = 3;
			return;
		}
		var target = GrabbableAhead();
		if ( target is not null && attack && !grabNeedsRelease )
		{
			grabbing = true;
			grabTarget = target;
			grabEndMs = timeMs + GrabHoldMs;
			grabNearMs = timeMs;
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
		return Grabbable( body ) ? body.GameObject : null;
	}

	/// <summary>Whether the grabber takes a body: small and slow enough, and loose.</summary>
	static bool Grabbable( Rigidbody body )
	{
		var root = body.GameObject;
		// Monsters, players and projectiles wait for Phase 5; carried items aren't loose.
		if ( root.Components.GetInAncestorsOrSelf<PlayerController>() is not null || root.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is not null
			|| root.Components.Get<Doom3Projectile>() is not null || root.Components.Get<BaseInventoryItem>() is { Inventory: not null } )
			return false;
		return root.GetBounds().Size.Length * 0.5f < GrabMaxRadius && body.Velocity.Length < GrabMaxSpeed;
	}

	/// <summary>
	/// The host's check of a holder's grab: the object grabbable, within <see cref="GrabHostReach"/> of the holder's eye and
	/// in sight of it. The holder decides what it grabs (see the type's remarks), but a client's word alone would let it pull
	/// anything from anywhere.
	/// </summary>
	bool HostMayGrab( GameObject target, Rigidbody body )
	{
		if ( Holder is not PlayerController player || !Grabbable( body ) )
			return false;
		var eye = EyeTransform.Position;
		var bounds = body.PhysicsBody.IsValid() ? body.PhysicsBody.GetBounds() : target.GetBounds();
		if ( bounds.ClosestPoint( eye ).Distance( eye ) > GrabHostReach )
			return false;
		var tr = Scene.Trace.Ray( eye, bounds.Center ).WithoutTags( LightPassesTags ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		return !tr.Hit || tr.GameObject is { } hit && (hit == target || hit.IsDescendant( target ));
	}

	/// <summary>The centre of its bounds (the game's GetAbsBounds centre), what the pull and the hold point's distance use.</summary>
	static Vector3 CenterOf( GameObject go ) =>
		go.Components.Get<Rigidbody>() is { } body && body.PhysicsBody.IsValid() ? body.PhysicsBody.GetBounds().Center : go.GetBounds().Center;

	/// <summary>The game's "player standing on it" test: the object's bounds touch a box 8 round the holder's origin, 1 below.</summary>
	bool StandsOn( GameObject go )
	{
		if ( Holder is not PlayerController player || !go.IsValid() )
			return false;
		var feet = player.WorldPosition;
		var box = new BBox( feet - new Vector3( 8, 8, 9 ), feet + new Vector3( 8, 8, 8 ) );
		var bounds = go.Components.Get<Rigidbody>() is { } body && body.PhysicsBody.IsValid() ? body.PhysicsBody.GetBounds() : go.GetBounds();
		return bounds.Overlaps( box );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostGrab( GameObject target )
	{
		if ( !target.IsValid() || target.Components.Get<Rigidbody>() is not { } body || !HostMayGrab( target, body ) || HeldByAnother( target ) )
			return;
		if ( GrabbedObject.IsValid() && GrabbedObject != target )
			LetGoOnHost( false, default );
		// StartDrag turns its gravity off for the hold (0x1004CDA3..0x1004CDDB); StopDrag puts it back. Motion too, which a
		// body asleep as the map placed it has off, so it's let go as it was.
		if ( GrabbedObject != target )
			(grabHadGravity, grabHadMotion) = (body.Gravity, body.MotionEnabled);
		body.MotionEnabled = true;
		body.Gravity = false;
		grabHeldSince = Time.Now;
		grabShakeUp = false;
		grabPull = Vector3.Zero;
		GrabbedObject = target;
	}

	/// <summary>
	/// Whether another grabber holds it, or has its contents still changed (let go this frame, put back on its next update).
	/// The game's StartDrag sets a held object's contents to none, so no other player's grabber trace can find it; here
	/// a client's trace that raced the change would otherwise have a second grab take the first one's gravity off and
	/// IgnoreTraces as how it was, and put those back on letting go: the object would float for good. Inferred from the
	/// contents change; two grabbers on one object weren't tried in dhewm3.
	/// </summary>
	bool HeldByAnother( GameObject target )
	{
		foreach ( var weapon in Scene.GetAllComponents<Doom3Weapon>() )
			if ( weapon != this && (weapon.GrabbedObject == target || weapon.heldContents == target) )
				return true;
		return false;
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostReleaseGrab( bool thrown, Vector3 forward ) => LetGoOnHost( thrown && forward.IsFinite, forward );

	/// <summary>
	/// The host lets go: gravity back on; thrown, an impulse of 1000 × mass along the view at its origin (so it spins, the
	/// carton end over end) on top of its velocity; dropped, its velocity zeroed and its spin kept (dhewm3 release records).
	/// </summary>
	void LetGoOnHost( bool thrown, Vector3 forward )
	{
		if ( GrabbedObject.IsValid() && GrabbedObject.Components.Get<Rigidbody>() is { } body )
		{
			body.Gravity = grabHadGravity;
			if ( thrown && body.PhysicsBody.IsValid() )
			{
				// The game's velocity (see OnFixedUpdate) gets the impulse.
				body.Velocity += grabPull * grabStep;
				body.ApplyImpulseAt( GrabbedObject.WorldPosition, forward.Normal * GrabThrowSpeed * body.PhysicsBody.Mass );
			}
			else if ( !thrown )
				body.Velocity = Vector3.Zero;
			// A body whose motion was off (a pickup riding the entity it's bound to) goes back to that; a loose one had it on.
			body.MotionEnabled = grabHadMotion;
		}
		grabPull = Vector3.Zero;
		GrabbedObject = null;
	}

	/// <summary>
	/// Each frame, on every machine: the held object's contents to none while <see cref="GrabbedObject"/> names it (the
	/// game's StartDrag), back as they were once it doesn't (StopDrag, a throw or a drop, the weapon put away or gone).
	/// </summary>
	void UpdateHeldContents()
	{
		var held = GrabbedObject.IsValid() && IsActive ? GrabbedObject : null;
		if ( held == heldContents )
			return;
		RestoreHeldContents();
		if ( held is null )
			return;
		heldContents = held;
		// A joiner gets a networked object's colliders as they are on the host when it joins, held ones with IgnoreTraces
		// already set (seen in a late joiner): off a host, a networked object's flag isn't trusted and comes back clear.
		bool trusted = Networking.IsHost || !held.Network.Active;
		foreach ( var collider in held.Components.GetAll<Collider>( FindMode.EverythingInSelfAndDescendants ) )
		{
			var before = collider.ColliderFlags;
			heldFlags.Add( (collider, trusted ? before : before & ~ColliderFlags.IgnoreTraces) );
			collider.ColliderFlags |= ColliderFlags.IgnoreTraces;
		}
		if ( Holder?.GameObject is not { } holder )
			return;
		heldFilter = new GameObject( false, "doom3 grabber filter" ) { NetworkMode = NetworkMode.Never };
		heldFilter.Flags |= GameObjectFlags.NotSaved;
		var filter = heldFilter.AddComponent<PhysicsFilter>();
		filter.AnchorBody = held;
		filter.Body = holder;
		heldFilter.Enabled = true;
	}

	/// <summary>The held object's colliders as they were and the filter gone.</summary>
	void RestoreHeldContents()
	{
		foreach ( var (collider, flags) in heldFlags )
			if ( collider.IsValid() )
				collider.ColliderFlags = flags;
		heldFlags.Clear();
		if ( heldFilter.IsValid() )
			heldFilter.Destroy();
		heldFilter = null;
		heldContents = null;
	}

	/// <summary>
	/// On the host, each physics step: the game's tic of the hold (see the type's remarks) for the step's length: the shake,
	/// the pull from a point that wanders, the halving near the hold point, the hard stop and the spin limit.
	/// </summary>
	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();
		if ( !Networking.IsHost || !GrabbedObject.IsValid() )
			return;
		using var _ = ScopeGrabberHold.Start();
		if ( GrabbedObject.Components.Get<Rigidbody>() is not { } body || !body.PhysicsBody.IsValid() || Holder is not PlayerController )
		{
			LetGoOnHost( false, default );
			return;
		}
		float dt = Time.Delta, tics = dt * 60;
		grabStep = dt;
		float mass = body.PhysicsBody.Mass;
		var eye = EyeTransform;
		var forward = eye.Rotation.Forward;
		var goal = eye.Position + forward * GrabHoldDistance;
		var origin = GrabbedObject.WorldPosition;

		// The game moves the object by its velocity as the tic starts (after the halving) and adds the tic's force to the
		// velocity after the move: dhewm3 moved the carton half its recorded velocity a tic (9.5 at 1122 units/s). So the
		// game's velocity is what moved it last step plus last step's pull, and what moves it this step is that, halved.
		var velocity = body.Velocity + grabPull * dt;

		// The shake, from 80% of the hold time, up and down by turns (game: once a tic), before the pull.
		float gone = (Time.Now - grabHeldSince) / (GrabHoldMs / 1000f);
		if ( gone >= GrabShakeFrom )
		{
			grabShakeUp = !grabShakeUp;
			var shake = new Vector3( 0, 0, (grabShakeUp ? 1 : -1) * GrabShake * gone );
			velocity += shake;
			Turn( body, origin + new Vector3( 0, 1, 0 ), shake * mass );
		}

		// The pull, from the centre moved by the random motion, at that point (so it turns it).
		var from = CenterOf( GrabbedObject );
		float s = Random.Shared.Float( 0, 1 ) * MathF.Sin( Time.Now * 1000 * GrabWanderRate ), c = Random.Shared.Float( -1, 1 );
		if ( GrabberRandomMotion )
			from += new Vector3( 3.5f * s + 1.2f * c, -3.5f * s + 1.4f * c, 2.4f * s + 1.6f * c );
		var toGoal = goal - from;
		float distance = toGoal.Length;
		float pullDistance = distance > 12 && distance < 32 ? 32 : distance;
		grabPull = distance > 0.0001f ? toGoal / distance * MathF.Min( 500 * pullDistance + 1000, GrabMaxAccel ) : Vector3.Zero;
		Turn( body, from, grabPull * mass * dt );
		if ( distance < GrabDampRadius )
			velocity *= MathF.Pow( GrabDamping, tics );
		if ( distance < 16 && body.AngularVelocity.LengthSquared > 64 )
			body.AngularVelocity *= 0.99999f;

		// Hard stop: flying back past the hold point toward the holder.
		if ( Vector3.Dot( -forward, velocity ) > 64 && Vector3.Dot( forward, CenterOf( GrabbedObject ) - goal ) < -0.1f )
			velocity = Vector3.Zero;
		body.Velocity = velocity;
		if ( body.AngularVelocity.Length > GrabMaxSpin )
			body.AngularVelocity = body.AngularVelocity.Normal * GrabMaxSpin;
	}

	/// <summary>Only the turn an impulse at a point gives (its push along is the velocity's business above).</summary>
	static void Turn( Rigidbody body, Vector3 point, Vector3 impulse )
	{
		body.ApplyImpulseAt( point, impulse );
		body.ApplyImpulse( -impulse );
	}
}
