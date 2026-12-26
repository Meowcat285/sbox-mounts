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
/// Measured in dhewm3 -game d3xp against moveable_cartonbox1 150 units ahead (doom3-physics-trace):
/// gravity 0 while held; the force records match the law above (d 88: mass × 45035); pulled in within
/// about 14 tics (peak 1269 units/s); with random motion it wanders 1-6 units round the hold point and turns slowly
/// (1-3 rad/s); the shake's impulses ±360..450 from 2.4 s; dropped with its velocity zeroed and its spin kept; thrown by
/// an impulse of 1000 × mass along the view at its origin (the carton's bottom), which adds to its velocity and sets it
/// spinning (10-19 rad/s).
/// <para>
/// What it takes (0x1004D4BD..0x1004D5F5): moveables, items, projectiles (<see cref="Doom3Projectile.Catch"/>) and, of the
/// monsters, the living ones of a few classes (<see cref="Doom3Actor.CanBeGrabbed"/>), each unless it has the <c>noGrab</c>
/// key. Other monsters' bodies aren't taken (dhewm3: the beam on a dead imp and a dead zombie). Such a monster becomes a
/// ragdoll as it's taken (0x10015030) and gets <c>damage_suicide</c> from the holder when it's let go (0x1004C081). Here it
/// dies as it's taken, because the engine's NPC is over once its body is a ragdoll; what its script does about its death waits
/// until it's let go. All of a ragdoll's parts are moved alike, where the game pulls one that the others hang on. Lost
/// souls have no ragdoll: in the game one hangs in the air until the grabber gives up after half a second, and dies then.
/// </para>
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

	/// <summary>How far grabbers reach as the map's script has it (<see cref="Doom3ScriptSystem.GrabDistance"/>), from the host.</summary>
	[Sync( SyncFlags.FromHost )] internal float MapGrabDistance { get; set; }

	internal const float GrabDefaultDistance = 384, GrabThrowSpeed = 1000;
	const float GrabHoldDistance = 72, GrabMaxRadius = 96, GrabMaxSpeed = 1500, GrabThrowNear = 64, GrabBeamSize = 6;
	const float GrabMaxAccel = 120000, GrabDampRadius = 196, GrabDamping = 0.5f, GrabMaxSpin = 12, GrabWanderRate = 0.0151515f;
	const float GrabShake = 450, GrabShakeRagdoll = 120, GrabShakeFrom = 0.8f, GrabStuckDistance = 64;
	const int GrabHoldMs = 3000, GrabStuckMs = 500;

	/// <summary>
	/// After it lets go, a second when it answers 3 and takes nothing: StopDrag (0x1004BF70) keeps the time at +0x3B4
	/// (0x1004C3D6), and Update's first test (0x1004D1D9) returns 3 while the time is under that + 1000 (the float at
	/// 0x101CD49C, read from the dll). Update's own let-go when its first argument is set (0x1004DD04; the grabber turned
	/// off, inferred) sets it to the time − 1000 when its second is too, so no wait follows that. dhewm3 -game d3xp:
	/// the crosshair from the tic the button was let go, with the thrown box still under it.
	/// </summary>
	const int GrabCooldownMs = 1000;

	/// <summary>
	/// The farthest the host lets a holder grab from: the most the game's scripts ask for (map_erebus2.script calls
	/// grabberGrabDistance with 512 for its fight), with room for the holder's view having moved on since.
	/// </summary>
	const float GrabHostReach = 512 + 64;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeGrabber = new( "Doom3Weapon.UpdateGrabber" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeGrabberHold = new( "Doom3Weapon.HoldGrabbed" );

	/// <summary>The game's <c>g_grabberRandomMotion</c> (1); a test hook to compare the pull with the game's run without it.</summary>
	internal static bool GrabberRandomMotion = true;

	int grabberState = -1;
	float grabDistance = GrabDefaultDistance;
	bool grabbing, grabNeedsRelease;
	int grabEndMs, grabNearMs, grabReleasedMs = int.MinValue / 2;
	GameObject grabTarget, lastAimed;
	// The host's side of a hold.
	bool grabHadGravity = true, grabHadMotion = true, grabShakeUp;
	float grabHeldSince, grabStep;
	/// <summary>What it holds of a ragdoll, the first of which stands for all of it; empty for anything else.</summary>
	readonly List<Rigidbody> grabParts = [];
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
			// One that went off in its grip is let go as well (0x1004D2D1).
			bool gone = grabTarget.Components.Get<Doom3Projectile>() is { CanBeHeld: false };
			if ( !attack || reload || timeMs >= grabEndMs || gone )
			{
				EndGrab( !attack && !reload && !gone && timeMs < grabEndMs );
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
		float reach = MathF.Max( grabDistance, MapGrabDistance );
		var trace = Scene.Trace.Ray( eye.Position, eye.Position + eye.Forward * reach ).Size( GrabBeamSize ).WithoutTags( LightPassesTags );
		if ( Holder is PlayerController player )
			trace = trace.IgnoreGameObjectHierarchy( player.GameObject );
		var tr = trace.Run();
		if ( ProjectileAhead( eye, tr.Hit ? tr.Distance : reach ) is { } missile )
			return missile.GameObject;
		if ( !tr.Hit || tr.GameObject is not { } hit )
			return null;
		if ( hit.Components.GetInAncestorsOrSelf<Doom3Actor>() is { } actor )
			return actor.CanBeGrabbed ? actor.GameObject : null;
		return hit.Components.GetInAncestorsOrSelf<Rigidbody>() is { } body && Grabbable( body ) ? body.GameObject : null;
	}

	/// <summary>
	/// The nearest projectile that the beam touches before <paramref name="reach"/>, where this machine sees it: traces don't
	/// meet those. The holder's own are taken too, as in the game.
	/// </summary>
	Doom3Projectile ProjectileAhead( Ray eye, float reach )
	{
		Doom3Projectile nearest = null;
		foreach ( var projectile in Scene.GetAllComponents<Doom3Projectile>() )
		{
			var to = projectile.SeenAt - eye.Position;
			float along = Vector3.Dot( to, eye.Forward );
			if ( along < 0 || along > reach || !projectile.CanBeCaught
				|| (to - eye.Forward * along).Length > projectile.Reach + GrabBeamSize * 0.5f || !Slow( projectile ) )
				continue;
			(nearest, reach) = (projectile, along);
		}
		return nearest;
	}

	/// <summary>Whether a projectile is slow enough to be caught. Only the host knows how fast it is now.</summary>
	static bool Slow( Doom3Projectile projectile ) => (projectile.IsProxy ? projectile.LaunchVelocity : projectile.Velocity).Length < GrabMaxSpeed;

	/// <summary>Whether the grabber takes a body: small and slow enough, and loose.</summary>
	static bool Grabbable( Rigidbody body )
	{
		var root = body.GameObject;
		// Players and the engine's own NPCs aren't grabbed, a projectile is caught instead, and carried items aren't loose.
		if ( root.Components.GetInAncestorsOrSelf<PlayerController>() is not null || root.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is not null
			|| root.Components.GetInAncestorsOrSelf<Doom3Actor>() is not null
			|| root.Components.Get<Doom3Projectile>() is not null || root.Components.Get<BaseInventoryItem>() is { Inventory: not null }
			|| root.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is { } entity && Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "noGrab" ), true ) != 0 )
			return false;
		return root.GetBounds().Size.Length * 0.5f < GrabMaxRadius && body.Velocity.Length < GrabMaxSpeed;
	}

	/// <summary>
	/// The host's check of a holder's grab: the object grabbable, within <see cref="GrabHostReach"/> of the holder's eye and
	/// in sight of it. The holder decides what it grabs (see the type's remarks), but a client's word alone would let it pull
	/// anything from anywhere.
	/// </summary>
	bool HostMayGrab( GameObject target )
	{
		if ( Holder is not PlayerController player )
			return false;
		var bounds = target.GetBounds();
		if ( target.Components.Get<Doom3Projectile>() is { } projectile )
		{
			if ( !projectile.CanBeCaught || !Slow( projectile ) )
				return false;
			bounds = BBox.FromPositionAndSize( projectile.WorldPosition );
		}
		else if ( target.Components.Get<Doom3Actor>() is { } actor )
		{
			if ( !actor.CanBeGrabbed )
				return false;
		}
		else if ( target.Components.Get<Rigidbody>() is not { } body || !Grabbable( body ) )
			return false;
		else if ( body.PhysicsBody.IsValid() )
			bounds = body.PhysicsBody.GetBounds();
		var eye = EyeTransform.Position;
		if ( bounds.ClosestPoint( eye ).Distance( eye ) > GrabHostReach )
			return false;
		var tr = Scene.Trace.Ray( eye, bounds.Center ).WithoutTags( LightPassesTags ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		return !tr.Hit || Doom3Actor.IsPartOf( tr.GameObject, target );
	}

	/// <summary>
	/// The centre of its bounds (the game's GetAbsBounds centre), what the pull and the hold point's distance use: a
	/// ragdoll's is where its first part is, a projectile's where it's seen.
	/// </summary>
	static Vector3 CenterOf( GameObject go )
	{
		if ( go.Components.Get<Doom3Projectile>() is { } projectile )
			return projectile.IsProxy ? projectile.SeenAt : projectile.WorldPosition;
		if ( go.Components.Get<Doom3Actor>() is not null )
			return go.Components.Get<ModelPhysics>() is { Bodies.Count: > 0 } ragdoll && ragdoll.Bodies[0].Component is { IsValid: true } part
				? part.WorldPosition : go.GetBounds().Center;
		return go.Components.Get<Rigidbody>() is { } body && body.PhysicsBody.IsValid() ? body.PhysicsBody.GetBounds().Center : go.GetBounds().Center;
	}

	/// <summary>
	/// The game's "player standing on it" test: the object's bounds touch a box 8 round the holder's origin, 1 below. Not made
	/// of a ragdoll.
	/// </summary>
	bool StandsOn( GameObject go )
	{
		if ( Holder is not PlayerController player || !go.IsValid() || go.Components.Get<Doom3Actor>() is not null )
			return false;
		var feet = player.WorldPosition;
		var box = new BBox( feet - new Vector3( 8, 8, 9 ), feet + new Vector3( 8, 8, 8 ) );
		var bounds = go.Components.Get<Rigidbody>() is { } body && body.PhysicsBody.IsValid() ? body.PhysicsBody.GetBounds() : go.GetBounds();
		return bounds.Overlaps( box );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostGrab( GameObject target )
	{
		if ( !target.IsValid() || !HostMayGrab( target ) || HeldByAnother( target ) )
			return;
		if ( GrabbedObject.IsValid() && GrabbedObject != target )
			LetGoOnHost( false, default );
		if ( target.Components.Get<Doom3Actor>() is { } actor )
		{
			if ( !actor.Grab( Holder.GameObject, GameObject ) || actor.Components.Get<ModelPhysics>() is not { Bodies.Count: > 0 } ragdoll )
			{
				actor.LetGo();
				return;
			}
			grabParts.AddRange( ragdoll.Bodies.Select( x => x.Component ).Where( x => x.IsValid() ) );
			foreach ( var part in grabParts )
				part.Gravity = false;
		}
		else
		{
			target.Components.Get<Doom3Projectile>()?.Catch( this, Holder.GameObject );
			// StartDrag turns its gravity off for the hold (0x1004CDA3..0x1004CDDB); StopDrag puts it back. Motion too, which a
			// body asleep as the map placed it has off, so it's let go as it was. Of the projectiles only grenades have a body.
			if ( target.Components.Get<Rigidbody>() is { } body )
			{
				if ( GrabbedObject != target )
					(grabHadGravity, grabHadMotion) = (body.Gravity, body.MotionEnabled);
				body.MotionEnabled = true;
				body.Gravity = false;
			}
		}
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
	/// A projectile is thrown however it's let go.
	/// </summary>
	void LetGoOnHost( bool thrown, Vector3 forward )
	{
		foreach ( var part in grabParts )
		{
			if ( !part.IsValid() )
				continue;
			part.Gravity = true;
			part.Velocity = thrown ? part.Velocity + grabPull * grabStep + forward.Normal * GrabThrowSpeed : Vector3.Zero;
		}
		grabParts.Clear();
		if ( !GrabbedObject.IsValid() )
		{
			(grabPull, GrabbedObject) = (Vector3.Zero, null);
			return;
		}
		GrabbedObject.Components.Get<Doom3Actor>()?.LetGo();
		if ( GrabbedObject.Components.Get<Doom3Projectile>() is { } projectile )
		{
			if ( forward.IsNearZeroLength || !forward.IsFinite )
				forward = projectile.WorldRotation.Forward;
			thrown = true;
			projectile.Velocity += grabPull * grabStep;
			projectile.Throw( forward.Normal );
		}
		if ( GrabbedObject.Components.Get<Rigidbody>() is { } body )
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
		if ( Holder?.GameObject is not { } holder || held.Components.Get<Rigidbody>() is null )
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
		if ( !Networking.IsHost )
			return;
		MapGrabDistance = Doom3ScriptSystem.Get( Scene )?.GrabDistance ?? GrabDefaultDistance;
		if ( !GrabbedObject.IsValid() )
			return;
		using var _ = ScopeGrabberHold.Start();
		var projectile = GrabbedObject.Components.Get<Doom3Projectile>();
		var body = grabParts.Count > 0 ? grabParts[0] : GrabbedObject.Components.Get<Rigidbody>();
		bool isBody = body.IsValid() && body.PhysicsBody.IsValid();
		if ( !isBody && projectile is null || projectile is { CanBeHeld: false } || Holder is not PlayerController )
		{
			LetGoOnHost( false, default );
			return;
		}
		float dt = Time.Delta, tics = dt * 60;
		grabStep = dt;
		float mass = isBody ? body.PhysicsBody.Mass : 0;
		var eye = EyeTransform;
		var forward = eye.Rotation.Forward;
		var goal = eye.Position + forward * GrabHoldDistance;
		var origin = GrabbedObject.WorldPosition;

		// The game moves the object by its velocity as the tic starts (after the halving) and adds the tic's force to the
		// velocity after the move: dhewm3 moved the carton half its recorded velocity a tic (9.5 at 1122 units/s). So the
		// game's velocity is what moved it last step plus last step's pull, and what moves it this step is that, halved.
		var before = isBody ? body.Velocity : projectile.Velocity;
		var velocity = before + grabPull * dt;

		// The shake, from 80% of the hold time, up and down by turns (game: once a tic), before the pull.
		float gone = (Time.Now - grabHeldSince) / (GrabHoldMs / 1000f);
		if ( gone >= GrabShakeFrom )
		{
			grabShakeUp = !grabShakeUp;
			var shake = new Vector3( 0, 0, (grabShakeUp ? 1 : -1) * (grabParts.Count > 0 ? GrabShakeRagdoll : GrabShake) * gone );
			velocity += shake;
			if ( isBody && grabParts.Count == 0 )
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
		float kept = distance < GrabDampRadius ? MathF.Pow( GrabDamping, tics ) : 1;
		velocity *= kept;

		// Hard stop: flying back past the hold point toward the holder.
		if ( Vector3.Dot( -forward, velocity ) > 64 && Vector3.Dot( forward, CenterOf( GrabbedObject ) - goal ) < -0.1f )
			velocity = Vector3.Zero;
		if ( !isBody )
		{
			projectile.MoveCaught( velocity, dt, eye.Rotation );
			return;
		}
		if ( grabParts.Count > 0 )
		{
			foreach ( var part in grabParts )
				if ( part.IsValid() )
					part.Velocity = velocity + (part.Velocity - before) * kept;
			return;
		}
		Turn( body, from, grabPull * mass * dt );
		if ( distance < 16 && body.AngularVelocity.LengthSquared > 64 )
			body.AngularVelocity *= 0.99999f;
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
