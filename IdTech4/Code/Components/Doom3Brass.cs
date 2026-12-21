using IdTech4.Formats;
using Sandbox.Diagnostics;
using Sandbox.Physics;

namespace IdTech4;

/// <summary>
/// A casing thrown out by a weapon (an idDebris such as <c>debris_brass</c>), made by each machine for itself and never
/// networked. Each machine keeps at most <see cref="MaxLive"/> (<c>doom3_brass_max</c>), the oldest going first.
/// </summary>
/// <remarks>
/// <para>
/// In the game it's cosmetic (idDebris never asks to be synced, unlike projectiles, whose constructor sets networkSync at
/// 0x1008cea6). It moves with the engine's physics, set up from the def as idDebris::Launch (gamex86.dll 0x1008ee40) sets
/// up its rigid body; its first touch plays <c>snd_bounce</c>, once (idDebris::Collide 0x10089680: the sound is forgotten
/// after it's played); at <c>fuse</c> it's gone at once, with no fade (Explode 0x1008cc20: hidden, then removed). The game
/// sets no limit on how many there are.
/// </para>
/// <para>
/// What it collides with: the game gives it no contents (nothing hits it) and a clip mask of solid and moveable clip, so it
/// passes through players, monsters and player clip. Here traces never see it (<see cref="ColliderFlags.IgnoreTraces"/>:
/// shots, player movement and light placing go past), it has no weight against what it hits
/// (<see cref="ColliderFlags.IgnoreMass"/>), and filter joints keep it off every player's body (it starts inside the
/// shooter's) and the maps' player clip. The project's collision rules aren't touched: they belong to the game the mount
/// runs in.
/// </para>
/// <para>
/// dhewm3 (entity trace of the four weapons on the test map): it falls at <c>gravity</c> (666 units/s², the speed's z
/// dropping 11.1 a tic), its speed shrinks by <c>linear_friction</c> a second (x0.99 a tic), it's removed 180 tics after it
/// appeared, and the bounce sound comes with its first touch of the floor.
/// </para>
/// </remarks>
public sealed class Doom3Brass : Component, Component.ICollisionListener
{
	/// <summary>
	/// How many casings this machine keeps at once; the oldest goes first when a new one would pass it. The game has no
	/// limit, but every machine makes every player's casings here. 64 is two players' sustained automatic fire (machinegun
	/// 10 a second, chaingun one every 7 tics, each lives 3 s: ~30 per gun); 40 in the air cost ~0.16 ms of frame and
	/// ~0.17 ms of physics step (package P3), resting ones less. 0: none are made. Declared on a component so the mount
	/// registers it.
	/// </summary>
	[ConVar( "doom3_brass_max", ConVarFlags.Saved, Min = 0, Max = 1000, Help = "How many Doom 3 shell casings this machine keeps at once (the oldest goes first); 0 makes none" )]
	public static int MaxLive { get; set; } = 64;

	/// <summary>The sound of its first touch, null once played.</summary>
	internal SoundEvent BounceSound;

	/// <summary>When it's removed, on the scene's clock.</summary>
	internal double RemoveAt;

	/// <summary>
	/// Its filter joints, removed with it (<see cref="Doom3BrassSystem"/>): the engine keeps filter joints out of a body's
	/// joint list (PhysicsBodyInternal.AddJoint), so whether removing the body takes them along isn't visible from here.
	/// </summary>
	internal readonly List<PhysicsJoint> Filters = [];

	/// <summary>Remove its filter joints (before its body goes).</summary>
	internal void RemoveFilters()
	{
		foreach ( var joint in Filters )
		{
			if ( joint.IsValid() )
				joint.Remove();
		}
		Filters.Clear();
	}

	protected override void OnDestroy() => RemoveFilters();

	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( BounceSound is not { } sound )
			return;
		BounceSound = null;
		Sound.Play( sound, WorldPosition );
	}
}

/// <summary>
/// The casings of a scene (see <see cref="Doom3Brass"/>): made by <see cref="Eject"/>, removed when their fuse is out.
/// </summary>
public sealed class Doom3BrassSystem : GameObjectSystem<Doom3BrassSystem>
{
	readonly List<Doom3Brass> live = [];

	/// <summary>Bodies casings mustn't touch: players' and the maps' player clip, found again now and then.</summary>
	readonly List<PhysicsBody> passed = [];
	double passedFoundAt = double.MinValue;

	static readonly ProfileScope ScopeUpdate = new( "Doom3Brass.Update" );
	static readonly ProfileScope ScopeEject = new( "Doom3Brass.Eject" );

	/// <summary>The game's tic in seconds, which a casing flies with its def's <c>velocity</c> (see <see cref="Eject"/>).</summary>
	const float LaunchTic = 0.016f;

	public Doom3BrassSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 0, Update, "Doom3Brass" );
	}

	public static new Doom3BrassSystem Get( Scene scene ) => scene?.GetSystem<Doom3BrassSystem>();

	/// <summary>How many casings there are now (for tests).</summary>
	internal int Count => live.Count;

	void Update()
	{
		if ( live.Count == 0 )
			return;
		using ( ScopeUpdate.Start() )
		{
			double now = Time.NowDouble;
			for ( int i = live.Count - 1; i >= 0; i-- )
			{
				var brass = live[i];
				if ( brass.IsValid() && now < brass.RemoveAt )
					continue;
				RemoveAt( i );
			}
			// A lowered limit takes effect at once
			Trim( 0 );
		}
	}

	/// <summary>Take the casing at <paramref name="index"/> out of the list and away: its filter joints first, then its object.</summary>
	void RemoveAt( int index )
	{
		var brass = live[index];
		live.RemoveAt( index );
		if ( brass.IsValid() )
		{
			brass.RemoveFilters();
			brass.GameObject.Destroy();
		}
	}

	/// <summary>Make room for <paramref name="adding"/> more under <see cref="Doom3Brass.MaxLive"/>, oldest first (the list is in the order they were made).</summary>
	void Trim( int adding )
	{
		int max = Math.Max( 0, Doom3Brass.MaxLive );
		while ( live.Count > 0 && live.Count + adding > max )
			RemoveAt( 0 );
	}

	/// <summary>
	/// Throw out a casing (EjectBrass, gamex86.dll 0x100a3140): the debris made at the joint, turned as it is, with the
	/// speed and spin the game gives it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Its speed is set to 40 along the view's forward, left and up summed (0x100a324d..0x100a32c9: the player's view axes,
	/// idPlayer +0x14d4, copied to the weapon at 0x100a62f5) and its spin to one random number in [-10, 10) on all three
	/// axes (0x100a32dd..0x100a3308), both replacing what the def's <c>velocity</c> and <c>angular_velocity</c> gave it.
	/// dhewm3: (-40, 40, 40) for a view looking along +y.
	/// </para>
	/// <para>
	/// Where it starts: dhewm3 (doom3-weapon-capture, view joint <c>eject</c> beside <c>record physics type:idDebris</c>) has
	/// every casing's first origin at the joint of that tic plus the joint's axes times the def's <c>velocity</c> times the
	/// tic: <c>debris_brass</c> (0, -100, 120) put it (0, -1.7, 2.04) off on a 17 ms tic, pistol and machinegun alike, and
	/// <c>debris_shotgunbrass</c> (60, 30, 10) put it (0.96, 0.48, 0.16) off on a 16 ms one, all to the hundredth. So the
	/// launch tic's move is made with the def's speed, and EjectBrass's own speed counts from the next tic. Here that tic is
	/// the game's steady 16 ms (Doom3.exe). Why the def's speed still moves it isn't read from the dll (inferred from the
	/// numbers).
	/// </para>
	/// </remarks>
	internal void Eject( IdTech4Mount game, string mount, DebrisDescription debris, Vector3 origin, Rotation axis, Rotation view )
	{
		if ( Application.IsDedicatedServer || debris is null || game is null || Doom3Brass.MaxLive <= 0 )
			return;
		using var _ = ScopeEject.Start();
		if ( Make( game, mount, debris, new Transform( origin + axis * debris.Velocity * LaunchTic, axis ) ) is not { } made )
			return;
		var body = made.Item2;
		if ( body.PhysicsBody is not null )
		{
			body.Velocity = (view.Forward + view.Left + view.Up) * 40;
			float spin = System.Random.Shared.Float( -10, 10 );
			body.AngularVelocity = new Vector3( spin, spin, spin );
		}
	}

	/// <summary>
	/// Throw out a piece of an exploding barrel (idExplodingBarrel's Killed, base gamex86.dll 0x10058d20: the debris def
	/// made at the barrel's origin, turned to <paramref name="axis"/>, then launched). idDebris::Launch (0x1008ee40) gives
	/// it its def's <c>velocity</c> in those axes, each part times a random 0.5 to 1.5 with <c>random_velocity</c>
	/// (0x1008f033..0x1008f0b7), and its <c>angular_velocity</c>. dhewm3 (scratch 4c\ref\barrels): debris_barreltop2 rose at
	/// 473 u/s in its first tic, the pieces only fell, and all four went 5 s later with the barrel.
	/// </summary>
	internal void Launch( IdTech4Mount game, string mount, DebrisDescription debris, Vector3 origin, Rotation axis )
	{
		if ( Application.IsDedicatedServer || debris is null || game is null || Doom3Brass.MaxLive <= 0 )
			return;
		using var _ = ScopeEject.Start();
		if ( Make( game, mount, debris, new Transform( origin, axis ) ) is not { } made )
			return;
		var body = made.Item2;
		if ( body.PhysicsBody is null )
			return;
		var velocity = debris.Velocity;
		if ( debris.RandomVelocity )
		{
			var random = System.Random.Shared;
			velocity = new Vector3( velocity.x * random.Float( 0.5f, 1.5f ), velocity.y * random.Float( 0.5f, 1.5f ), velocity.z * random.Float( 0.5f, 1.5f ) );
		}
		body.Velocity = axis * velocity;
		// Taken as degrees a second (not read: rad/s would spin the barrel top at 30 turns a second)
		body.AngularVelocity = axis * (debris.AngularVelocity * (MathF.PI / 180));
	}

	/// <summary>A piece of debris, enabled and in the list, or null without its model.</summary>
	(GameObject, Rigidbody, Doom3Brass)? Make( IdTech4Mount game, string mount, DebrisDescription debris, Transform at )
	{
		Trim( 1 );
		var model = debris.Model is null ? null : Model.Load( $"mount://{mount}/{debris.Model}.vmdl" );
		if ( model is null || model.IsError )
			return null;

		var go = new GameObject( false, $"brass {debris.Name}" ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.WorldTransform = at;

		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		if ( debris.Skin is { Length: > 0 } skin )
			renderer.MaterialGroup = skin.StartsWith( "skins/" ) ? skin["skins/".Length..] : skin;

		// idDebris::Launch (0x1008f210..0x1008f2c1) makes its clip model from a trace model of <c>clipmodel</c>, else of
		// <c>model</c>, and only if that fails from the def's box: here the model's bounds as a box, else the def's box
		var collider = go.AddComponent<BoxCollider>();
		var bounds = model.Bounds;
		bool fromModel = bounds.Size.x > 0 && bounds.Size.y > 0 && bounds.Size.z > 0;
		collider.Scale = fromModel ? bounds.Size : debris.Maxs - debris.Mins;
		collider.Center = fromModel ? bounds.Center : (debris.Mins + debris.Maxs) * 0.5f;
		collider.Friction = debris.ContactFriction;
		collider.Elasticity = debris.Bounce;
		collider.ColliderFlags = ColliderFlags.IgnoreTraces | ColliderFlags.IgnoreMass;

		var body = go.AddComponent<Rigidbody>();
		body.RigidbodyFlags = RigidbodyFlags.DisableCollisionSounds;
		body.EnableImpactDamage = false;
		body.MassOverride = debris.Mass > 0 ? debris.Mass : 1;
		body.LinearDamping = debris.LinearFriction;
		body.AngularDamping = debris.AngularFriction;
		// Along the world's gravity at the def's strength (0x1008f0ca..0x1008f36c)
		float world = Scene.PhysicsWorld.Gravity.Length;
		body.GravityScale = world > 0 ? debris.Gravity / world : 0;

		var brass = go.AddComponent<Doom3Brass>();
		brass.BounceSound = debris.BounceSound is null ? null : game.FindSound( debris.BounceSound );
		brass.RemoveAt = Time.NowDouble + debris.Fuse;

		go.Enabled = true;
		if ( body.PhysicsBody is { } physics )
			KeepOff( physics, brass.Filters );
		live.Add( brass );
		return (go, body, brass);
	}

	/// <summary>Filter joints between a casing and every body it mustn't touch, kept in <paramref name="filters"/> to be removed with it.</summary>
	void KeepOff( PhysicsBody body, List<PhysicsJoint> filters )
	{
		double now = Time.NowDouble;
		if ( now - passedFoundAt > 2 || passed.Exists( x => !x.IsValid() ) )
		{
			passedFoundAt = now;
			passed.Clear();
			foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			{
				if ( player.Body?.PhysicsBody is { } playerBody )
					passed.Add( playerBody );
			}
			foreach ( var clip in Scene.FindAllWithTag( MapBuilder.PlayerClipTag ) )
			{
				foreach ( var collider in clip.Components.GetAll<Collider>() )
				{
					if ( collider.KeyframeBody is { } clipBody )
						passed.Add( clipBody );
				}
			}
		}
		foreach ( var other in passed )
		{
			if ( other.IsValid() && other != body && other.World == body.World )
				filters.Add( PhysicsJoint.CreateFilter( body, other ) );
		}
	}
}
