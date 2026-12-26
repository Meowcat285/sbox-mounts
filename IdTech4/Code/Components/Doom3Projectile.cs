using IdTech4.Formats;
using IdTech4.Scripting;
using Sandbox.Diagnostics;
using Sandbox.Npcs;
using Sandbox.Physics;

namespace IdTech4;

/// <summary>
/// Something that a Doom 3 weapon launches and that's seen, such as a rocket, a grenade or a plasma bolt, from its
/// entityDef. The host flies it; everyone sees it where the host has it.
/// </summary>
/// <remarks>
/// From the entityDef: speed, gravity, air friction, bounce, fuse and what it detonates on, its direct and splash
/// damage, its light and the light of its explosion, and its sounds. As in the game (gamex86.dll), it passes through
/// whoever launched it, whose speed it starts with, and bullets are projectiles like any other. One that can't be
/// seen or heard in flight, such as a bullet, is flown on the host alone. How hard a direct hit pushes isn't taken from
/// the game. Its models (with the BFG's second one and tracers, see <see cref="BuildVisuals"/>), trail, detonation
/// particles and the smoke of a wound are made (see <see cref="UpdateTrail"/>, <see cref="DetonationEffect"/>), and so are
/// the BFG's beams (Doom3Projectile.Bfg.cs), the soul cube's flight (Doom3Projectile.SoulCube.cs) and that of missiles that
/// steer, being shot down (Doom3Projectile.Guided.cs) and being caught and thrown back (Doom3Projectile.Caught.cs); its
/// debris, decals and angular velocity aren't.
/// </remarks>
[Title( "Doom 3 Projectile" ), Category( "Doom 3" ), Icon( "rocket" )]
public sealed partial class Doom3Projectile : Component, Component.ICollisionListener
{
	/// <summary>What a direct hit's push is multiplied by, as an impulse. Not taken from the game.</summary>
	const float DirectPushScale = 0.1f;

	/// <summary>What <c>g_knockback</c> is in the game (its default; gamex86.dll's cvar at 0x101E50C8).</summary>
	const float KnockbackCvar = 1000;

	/// <summary>How long a proxy's trail waits for its first move at most (see <see cref="WaitsForFirstMove"/>).</summary>
	const int MaxFirstMoveWaitMs = 250;

	/// <summary>What shots pass through, as one array: a <c>params</c> list makes a new one on every trace, every frame.</summary>
	internal static readonly string[] PassedTags = ["trigger", "playerclip", "ragdoll", MapBuilder.ActorClipTag];

	/// <summary>What shots pass through on their way to anything but the mount's monsters, and on their way to those (their boxes).</summary>
	static readonly string[] passedToWorld = [.. PassedTags, Doom3Actor.Tag], passedToActors = [.. PassedTags, "playercontroller"];

	/// <summary>What splash damage and the BFG's beams reach past: whoever else is there, and what shots pass through.</summary>
	static readonly string[] sightPasses = [.. PassedTags, "player", "npc"];

	/// <summary>
	/// What a shot's sweep hits first. The mount's monsters are hit where their bodies are (their hitboxes, whose joint
	/// says which damage zone it is), as the game's shots hit an articulated figure's bodies, not the box they stand with;
	/// anything else as before. With <paramref name="missiles"/>, for a shot in flight, what can be shot down is in its way too.
	/// </summary>
	internal static SceneTraceResult Hit( Scene scene, in SceneTrace sweep, bool missiles = false )
	{
		missiles &= shootable.Count > 0;
		bool actors = Doom3Actors.Get( scene ) is { Count: > 0 };
		if ( !actors && !missiles )
			return sweep.WithoutTags( PassedTags ).Run();
		var world = sweep.WithoutTags( passedToWorld ).Run();
		var body = sweep.UseHitboxes().WithAnyTags( missiles ? shotAt : bodyTags ).WithoutTags( passedToActors ).Run();
		return body.Hit && (!world.Hit || body.Fraction < world.Fraction) ? body : world;
	}

	static readonly string[] bodyTags = [Doom3Actor.Tag], shotAt = [Doom3Actor.Tag, ShotTag];

	static readonly ProfileScope ScopePath = new( "Doom3Projectile.Path" );
	static readonly ProfileScope ScopeTrail = new( "Doom3Projectile.Trail" );
	static readonly ProfileScope ScopeSweep = new( "Doom3Projectile.Sweep" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeFlightLight = new( "Doom3Projectile.FlightLight" );

	/// <summary>Profiler scope for the explosion light's colour, per frame while it's lit.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeExplodeLight = new( "Doom3Projectile.ExplodeLight" );

	[Property, Sync( SyncFlags.FromHost )] public string Mount { get; set; } = "doom3";

	/// <summary>Its entityDef, such as <c>projectile_rocket</c>.</summary>
	[Property, Sync( SyncFlags.FromHost )] public string Definition { get; set; }

	/// <summary>Who launched it, who's credited with its damage.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Attacker { get; set; }

	/// <summary>The weapon that launched it.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Weapon { get; set; }

	public Vector3 Velocity { get; set; }

	/// <summary>
	/// Where it was launched and how fast, for its trail's first particle on every machine (see <see cref="UpdateTrail"/>):
	/// a proxy first sees it wherever it has got to by then, and doesn't know its velocity.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public Vector3 LaunchOrigin { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector3 LaunchVelocity { get; set; }

	/// <summary>What its damage is multiplied by, such as by how long the BFG was charged.</summary>
	public float DamagePower { get; set; } = 1;

	/// <summary>Whether it's a tracer, drawn with <c>model_tracer</c> (see <see cref="Launch"/>).</summary>
	[Sync( SyncFlags.FromHost )] public bool Tracer { get; set; }

	/// <summary>Its model's parm 5 (<c>random_shader_spin</c>), 0 if it hasn't one.</summary>
	[Sync( SyncFlags.FromHost )] public float ShaderSpin { get; set; }

	/// <summary>What's drawn of it on this machine: its model and the BFG's second one, each on an object of its own.</summary>
	ModelRenderer model, modelTwo;
	Doom3ModelParms modelParms;
	float[] spinParms;

	/// <summary>Its model when that's a particle system.</summary>
	Doom3Particles particles;

	/// <summary>
	/// Whether it's only what's seen of one that a monster holds before it throws it (idAI's createMissile, 0x100c0150),
	/// which each machine makes for itself: it neither flies nor sounds.
	/// </summary>
	bool isHeld;

	/// <summary>What's seen of a projectile that's held, on this machine, for whoever holds it to move.</summary>
	internal static Doom3Projectile MakeHeld( Scene scene, IdTech4Mount mount, string definition, Transform at )
	{
		if ( mount?.FindProjectile( definition ) is not { } description )
			return null;
		using var _ = scene.Push();
		var go = new GameObject( false, $"held {definition}" ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.WorldTransform = at;
		var held = go.AddComponent<Doom3Projectile>();
		(held.isHeld, held.Mount, held.Definition) = (true, mount.Ident, description.Name);
		go.Enabled = true;
		return held;
	}

	/// <summary>When it goes off or goes. Synced for a new host, which goes on with it; no other client reads it.</summary>
	[Sync( SyncFlags.FromHost )] TimeUntil Fuse { get; set; }
	bool exploded;

	/// <summary>
	/// Whether it has gone off (or the soul cube is back), as the host has it: for a late joiner, which gets a projectile in
	/// its last moments (an explosion's light fading, the soul cube hidden for 2 s before it's removed) without the broadcast
	/// that marked it on the others. Without it, a joiner draws it flying there, and takes its owner's soul cube for still out.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public bool Gone { get; set; }

	/// <summary>What the scripts of whoever launched it know it by, on the host. A save of the map can't name it.</summary>
	internal ScriptEntity Script => script ??= new ScriptEntity( Definition, new ScriptEvents { Projectile = this } );
	ScriptEntity script;

	/// <summary>One that a script has spawned to launch itself, on the host: nothing is there before it does.</summary>
	internal static ScriptEntity Unlaunched( Scene scene, IdTech4Mount mount, string definition ) =>
		new( definition, new ScriptEvents { Launch = ( from, direction, push, owner ) =>
			Launch( scene, mount, definition, from, Rotation.LookAt( direction ), 0, 1, 1, owner, null, push ) } );

	sealed class ScriptEvents : IScriptEventHandler
	{
		public Doom3Projectile Projectile;

		/// <summary>Launches one that isn't yet.</summary>
		public Func<Vector3, Vector3, Vector3, GameObject, Doom3Projectile> Launch;
		GameObject owner;
		Vector3 at;

		public string Kind => "idProjectile";

		public bool TryCall( ref ScriptCall c )
		{
			switch ( c.Name )
			{
				// 0x10089350: doom_defs.script's PROJECTILE_LAUNCHED and PROJECTILE_EXPLODED (and _CREATED).
				case "getProjectileState":
					c.Return( Launch is not null ? 1f : Projectile.exploded ? 4f : 2f );
					return true;
				case "getOrigin" or "getWorldOrigin":
					c.Return( Projectile.IsValid() ? Projectile.WorldPosition : at );
					return true;
				// Resurrection of Evil's: Create (d3xp 0x100a0710), whose direction only turns it until it's launched.
				case "projectileCreateProjectile":
					(owner, at) = (Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ), c.Vector( 1 ));
					return true;
				// 0x1009c710: Launch with nothing of its fuse gone, at its own speed and power
				case "projectileLaunchProjectile":
					if ( Launch is null || Launch( c.Vector( 0 ), c.Vector( 1 ), c.Vector( 2 ), owner ) is not { } launched )
						return true;
					(Projectile, Launch) = (launched, null);
					launched.script = c.Target;
					return true;
				// 0x1009e550: whom a guided one goes for
				case "setEnemy":
					if ( Projectile?.guided is { } guided )
						guided.Enemy = Doom3EntityEvents.ObjectOf( c.Entity( 0 ) );
					return true;
				case "remove":
					Launch = null;
					if ( Projectile.IsValid() )
						Projectile.GameObject.Destroy();
					return true;
			}
			return false;
		}
	}

	SoundHandle fly;
	PointLight light;

	/// <summary>The light's record (its material's images and texture matrix for the mount's shader) and its material's light stage.</summary>
	Doom3LightRecord lightRecord;
	MaterialStage lightStage;
	/// <summary>The light's parms: in flight its colour, 1 and 0 (dhewm3's light dump of the BFG ball: parms 1 1 1 1 0).</summary>
	readonly float[] lightParms = new float[Expression.ParmCount];
	/// <summary>The light images its lights use, held while it's there.</summary>
	readonly List<Resource> lightImages = [];

	float fadeStart = -1, fadeTime;
	readonly float[] explodeParms = new float[Expression.ParmCount];

	/// <summary>When its trail (<c>smoke_fly</c>) started, in <see cref="Doom3ParticleSystem.SmokeNow"/>'s milliseconds; 0 once it's done.</summary>
	int trailStartMs;
	/// <summary>When the smoke system was last asked to let go of its trail (see <see cref="Formats.ParticleSmoke.Emit"/>).</summary>
	int trailPreviousMs;
	/// <summary>Whether its trail hasn't let go of anything yet.</summary>
	bool firstTrail;
	/// <summary>Where a trail that doesn't fly straight was last frame, and when (its tics in between are placed on the line).</summary>
	Vector3 trailLastPosition;
	int trailLastMs;
	/// <summary>When it arrived on this machine, in <see cref="Doom3ParticleSystem.SmokeNow"/>'s milliseconds.</summary>
	int launchMs;

	IdTech4Mount Game => Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount;
	ProjectileDescription Description => Game?.FindProjectile( Definition );

	/// <summary>Launch one, on the host.</summary>
	/// <param name="fuseOffset">How much of its fuse has burnt already, such as while a grenade was held.</param>
	/// <param name="launchPower">What its speed is multiplied by.</param>
	/// <param name="pushVelocity">The speed of whoever launched it, which it starts with.</param>
	internal static Doom3Projectile Launch( Scene scene, IdTech4Mount mount, string definition, Vector3 origin, Rotation rotation,
		float fuseOffset, float launchPower, float damagePower, GameObject attacker, GameObject weapon, Vector3 pushVelocity = default )
	{
		if ( mount?.FindProjectile( definition ) is not { } description )
			return null;

		// idProjectile::Launch (gamex86.dll 0x1008a09a..0x1008a125): with "tracers" set and the game's random number
		// (0..1, its shared generator) above 0.5, the projectile takes model_tracer as its model and is marked a tracer, which
		// then plays snd_tracer instead of snd_fly (0x1008a439..0x1008a456). A bullet that's a tracer is seen in flight.
		bool tracer = description.Tracers && description.TracerModel is not null && System.Random.Shared.Float( 0, 1 ) > 0.5f;
		bool seen = description.Model is not null || description.ModelParticle is not null || tracer || description.LightShader is not null && description.LightRadius > 0 || description.Sounds.ContainsKey( "snd_fly" );
		var go = new GameObject( true, definition ) { NetworkMode = seen ? NetworkMode.Object : NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldTransform = new Transform( origin, rotation );
		var projectile = go.AddComponent<Doom3Projectile>();
		projectile.Mount = mount.Ident;
		projectile.Definition = definition;
		projectile.Tracer = tracer;
		// random_shader_spin: parm 5 a random 0..0.5 (0x1008a4b6..0x1008a4e9)
		projectile.ShaderSpin = description.RandomShaderSpin ? System.Random.Shared.Float( 0, 1 ) * 0.5f : 0;
		projectile.Attacker = attacker;
		projectile.Weapon = weapon;
		// Straight ahead, as fast as velocity is long (0x10089b77..0x10089c0e, 0x1008a1ff..0x1008a255): an imp's fireball has
		// "475 0 -150" and isn't thrown down by that.
		projectile.Velocity = rotation.Forward * (description.Velocity.Length * launchPower) + pushVelocity;
		projectile.LaunchOrigin = origin;
		projectile.LaunchVelocity = projectile.Velocity;
		projectile.DamagePower = damagePower;
		projectile.passesAll = PassesAll( definition );
		projectile.Fuse = projectile.passesAll ? BallLifetime : MathF.Max( description.Fuse - fuseOffset, 0 );
		if ( IsSoulCube( description ) )
			projectile.LaunchSoulCube( description, origin, rotation.Forward );
		else if ( IsGuided( description ) )
			projectile.LaunchGuided( description, origin, rotation.Forward );
		if ( description.HasClip && description.ArgFloat( "health", 0 ) is > 0 and var health && description.ArgFloat( "no_contents", 0 ) == 0 )
			go.AddComponent<Doom3ProjectileHealth>().Health = health;
		if ( seen )
			go.NetworkSpawn();
		return projectile;
	}

	/// <summary>
	/// Its trail, as idProjectile::Think lets it go (gamex86.dll 0x1008a5ab): <c>smoke_fly</c> is started at launch
	/// (Launch 0x1008a46d..0x1008a4ac), and each frame, unless the projectile is hidden, what's due is let go from where it
	/// is along axes made from the way it flies backward (minus its velocity, ToMat3, 0x1008a5d6..0x1008a6cb); once the
	/// system is done it starts again (0x1008a700), so the trail lasts as long as the flight. Explode clears it
	/// (0x1008ac7c). What was let go lives its life out wherever it was let go. Each machine lets its own go.
	/// </summary>
	void UpdateTrail( in StraightPath path )
	{
		if ( trailStartMs == 0 || exploded || Description?.Effects.GetValueOrDefault( "smoke_fly" ) is not { } smoke || Doom3ParticleSystem.Get( Scene ) is not { } system )
			return;
		if ( !path.Valid && WaitsForFirstMove() )
			return;
		var velocity = Velocity.Length > 0.01f ? Velocity : LaunchVelocity;
		// A proxy isn't told its velocity (the host's rigid body has it): it's taken from how its drawn place moved since last
		// frame. Otherwise a client's grenade trail keeps the throw's direction through every bounce (axis z (-0.38, 0, 0.92)
		// all the way, where the host's turns with the flight), so its smoke drifts the wrong way after the first bounce.
		if ( IsProxy && !path.Valid && !firstTrail && trailLastMs != int.MinValue && Doom3ParticleSystem.SmokeNow > trailLastMs )
			velocity = (WorldPosition - trailLastPosition) / ((Doom3ParticleSystem.SmokeNow - trailLastMs) / 1000f);
		if ( IsProxy && !path.Valid && velocity.Length <= 0.01f )
			velocity = LaunchVelocity;
		var back = velocity.Length > 0.01f ? -velocity.Normal : WorldRotation.Backward;
		// The game's Think moves the projectile before it lets go (physics, then 0x1008a5ab), already on the tic it's
		// launched: dhewm3's trace has it 11.2 units on from its launch record on that tic (plasma bolt, 700 u/s), so the
		// trail's particle 0 starts one tic of flight out.
		float tic = Formats.ParticleSmoke.TicMs / 1000f;
		if ( path.Valid )
		{
			// One that flies straight (no gravity or friction, and it detonates on what it hits rather than bouncing) is let
			// go along its launch path, from when it arrived, on every machine, a tic at a time as the game's Think does: from
			// this system's last call up to now, each tic where the path is then (the start's tic a tic of flight out). A
			// proxy's position trails the host's by the network's interpolation (on a client that fired, the plasma bolt sat
			// at its launch point for about 0.1 s), and the host's moves only in fixed steps; and a frame isn't a tic: let go
			// per frame, one long frame lets go of everything due at one place, past the floor (a rocket let 8 go where dhewm3
			// lets 4 go, the last under the floor). Once the path has met something, nothing is let go from the tic it gets
			// there: the game's projectile hits it and explodes in its move, before letting go.
			using ( ScopeTrail.Start() )
			{
				int until = path.Blocked ? path.HitMs - 1 : Doom3ParticleSystem.SmokeNow;
				var axis = Rotation.LookAt( back );
				while ( trailPreviousMs < until )
				{
					int at = Math.Min( trailPreviousMs + Formats.ParticleSmoke.TicMs, until );
					var origin = LaunchOrigin + LaunchVelocity * ((at - launchMs) / 1000f + tic);
					// A new random diversity each tic (random 0..1, 0x1008a69a)
					if ( !system.EmitSmoke( Game, smoke, trailStartMs, ref trailPreviousMs, System.Random.Shared.Float( 0, 1 ), origin, axis, at ) )
						trailStartMs = at;
					// On even when nothing was let go (no such decl), so the loop always ends
					trailPreviousMs = at;
				}
			}
			firstTrail = false;
			return;
		}
		// Here the first frame's move is however long that frame was (1.1 units in one logged run), so particle 0 is put a
		// tic out from the launch point the host synced.
		var here = WorldPosition;
		if ( firstTrail && LaunchVelocity.Length > 0.01f )
			here = LaunchOrigin + LaunchVelocity * tic;
		int now = Doom3ParticleSystem.SmokeNow;
		if ( now - trailPreviousMs > Doom3ParticleSystem.MaxSmokeCatchUpMs )
			trailPreviousMs = now - Formats.ParticleSmoke.TicMs;
		if ( firstTrail )
			trailLastMs = int.MinValue;
		firstTrail = false;
		// A tic at a time, as the straight ones (let go a frame at a time, a bouncing grenade's trail had 20/19/18 particles in
		// its three cycles against dhewm3's 20/19/19/1), each tic's particles where the projectile was then, on the line
		// from last frame's place to this one's. A new random diversity each tic (random 0..1, 0x1008a69a).
		var along = Rotation.LookAt( back );
		while ( trailPreviousMs + Formats.ParticleSmoke.TicMs <= now )
		{
			int at = trailPreviousMs + Formats.ParticleSmoke.TicMs;
			var origin = trailLastMs == int.MinValue || now <= trailLastMs ? here
				: Vector3.Lerp( trailLastPosition, here, Math.Clamp( (at - trailLastMs) / (float)(now - trailLastMs), 0, 1 ) );
			if ( !system.EmitSmoke( Game, smoke, trailStartMs, ref trailPreviousMs, System.Random.Shared.Float( 0, 1 ), origin, along, at ) )
				trailStartMs = at;
			trailPreviousMs = at;
		}
		trailLastPosition = here;
		trailLastMs = now;
	}

	/// <summary>
	/// Whether a proxy of one that doesn't fly straight is still where it was launched, waiting for the host's first moves
	/// to come through the network's interpolation: then its trail starts later, from when it moves. A client's grenade sits
	/// at its launch point for about 100 ms (9 frames) and then flies as the host's did, that much later; started at once,
	/// its trail let go its first 6 particles there, bunched at the hand, where the host's spread over 60 units (particle 4
	/// at 335 against 377). Waiting, its trail runs on the same delayed clock as its place, as everything else of it does on
	/// that machine. At most <see cref="MaxFirstMoveWaitMs"/>, for one that never moves.
	/// </summary>
	bool WaitsForFirstMove()
	{
		if ( !IsProxy || !firstTrail || LaunchVelocity.Length <= 0.01f )
			return false;
		int now = Doom3ParticleSystem.SmokeNow;
		if ( (WorldPosition - LaunchOrigin).Length > 0.01f || now - launchMs > MaxFirstMoveWaitMs )
			return false;
		trailStartMs = now;
		trailPreviousMs = Doom3ParticleSystem.StartSmoke( now );
		return true;
	}

	/// <summary>
	/// What's drawn where a projectile detonates (idProjectile::Explode, gamex86.dll 0x1008fb9e): <c>model_detonate</c>, else
	/// by the type of what it hit (the hit material's surface type, its flags at +0x64 and 15, 0x1008fbc0; metal if it hit
	/// nothing with a material): none, metal or stone (0, 1, 2) <c>model_smokespark</c>, ricochet (9) <c>model_ricochet</c>,
	/// anything else <c>model_smoke</c>, with no chance or angle to it. The projectile takes it as its model with colour 1,
	/// parm 4 minus the time and parm 5 a random -1..1 (0x1008fc66..0x1008fce0), and is removed after <c>remove_time</c> but
	/// not before 3 seconds (0x1008fcef). The type comes from <see cref="Doom3Surfaces.TypeOf(in SceneTraceResult)"/>.
	/// </summary>
	internal static string DetonationEffect( ProjectileDescription description, string surfaceType )
	{
		if ( description.Effects.GetValueOrDefault( "model_detonate" ) is { Length: > 0 } detonate )
			return detonate;
		string key = surfaceType switch
		{
			null or "metal" or "stone" => "model_smokespark",
			"ricochet" => "model_ricochet",
			_ => "model_smoke",
		};
		return description.Effects.GetValueOrDefault( key );
	}

	/// <summary>A detonation's particles where it happened, for <paramref name="seconds"/>, on this machine.</summary>
	internal static void ShowDetonation( Scene scene, string mount, string particle, Vector3 position, Rotation axis, float diversity, float seconds )
	{
		if ( Application.IsDedicatedServer || string.IsNullOrEmpty( particle ) || scene is null )
			return;
		var go = new GameObject( true, $"detonation {particle}" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.NetworkMode = NetworkMode.Never;
		go.WorldTransform = new Transform( position, axis );
		var particles = go.AddComponent<Doom3Particles>();
		particles.Mount = mount;
		particles.Particle = particle;
		// The scene's clock is the one it's drawn by (no map entity): parm 4 is minus now
		particles.TimeOffset = -(float)Time.NowDouble;
		particles.Diversity = diversity;
		particles.DestroyAt = Time.NowDouble + seconds;
	}

	/// <summary>The detonation of a projectile that only the host has (a bullet), for everyone.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastDetonation( string mount, string particle, Vector3 position, Rotation axis, float diversity, float seconds )
	{
		ShowDetonation( Sandbox.Game.ActiveScene, mount, particle, position, axis, diversity, seconds );
	}

	/// <summary>
	/// How it's turned where it detonates (0x1008faa8): <c>detonation_axis</c> made into axes if given, else as it flew. The
	/// game's idVec3::ToMat3 (0x1014a610) makes x the vector, y (−y, x, 0) normalised, or (1, 0, 0) for a vector straight up
	/// or down, and z x × y: a rotation looking along it with the world's up gives the same, and for the hand grenade's
	/// <c>0 0 1</c> (its only user) z comes out (0, 1, 0) on both.
	/// "As it flew" is the game's projectile axis, whose z is along the flight and x the flight's down (dhewm3 particle
	/// trace on the test map: plasmaimpact's axis for a shot 20° down is x (-0.342, 0, -0.94), y (0, 1, 0), z (0.94, 0,
	/// -0.342); straight down z (0.018, 0, -1)), not this object's own rotation, which looks along the flight: pitched 90°
	/// under it, as the projectile's model is. So a stage with <c>orientation z</c> (plasmaimpact's ring) faces back along
	/// the shot, and cones (<c>direction cone</c>, along z) open along it.
	/// </summary>
	static Rotation DetonationAxis( ProjectileDescription description, Rotation flying ) =>
		description.DetonationAxis is { } axis && axis.Length > 0 ? Rotation.LookAt( axis.Normal ) : flying * Rotation.FromPitch( 90 );

	protected override void OnStart()
	{
		if ( !IsProxy && !isHeld && Description is { } flown && Tumbles( flown ) )
			MakeBody( flown );
		if ( !IsProxy && !isHeld && IsBfg( Description ) )
			LaunchBeams( Description );
		// A late joiner's copy of one that's gone off already (see Gone): nothing of its flight is made.
		if ( IsProxy && Gone )
		{
			exploded = true;
			return;
		}
		if ( Description is not { } description )
			return;
		if ( !isHeld )
			MakeShootable( description );
		if ( Application.IsDedicatedServer )
			return;
		if ( IsBfg( description ) && !isHeld )
			StartBeams( description );
		launchMs = Doom3ParticleSystem.SmokeNow;
		if ( !isHeld )
		{
			trailStartMs = launchMs;
			trailPreviousMs = Doom3ParticleSystem.StartSmoke( trailStartMs );
			firstTrail = true;
		}
		BuildVisuals( description );
		if ( !isHeld && Game.FindSound( description.Sounds.GetValueOrDefault( Tracer ? "snd_tracer" : "snd_fly" ) ) is { } sound )
			fly = GameObject.PlaySound( sound );
		if ( description.LightShader is { } flightShader && description.LightRadius > 0 && Game is { } game )
		{
			var lightObject = new GameObject( GameObject, true, "flight light" ) { NetworkMode = NetworkMode.Never };
			lightObject.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Absolute;
			(light, lightRecord, lightStage) = MakeMaterialLight( game, lightObject, flightShader, description.LightRadius );
			var c = description.LightColor;
			(lightParms[0], lightParms[1], lightParms[2], lightParms[3], lightParms[4]) = (c.r, c.g, c.b, 1, 0);
			UpdateFlightLight( description, PathNow() );
		}
	}

	/// <summary>
	/// A light with a Doom 3 light material on <paramref name="go"/>, lit as the mount lights fx and weapon lights: a point
	/// light of <paramref name="radius"/> every way (the engine's radius reaching the box's corners), shadows on (the game
	/// sets no noShadows for either of a projectile's lights; dhewm3's dumps: no_shadows false for the BFG ball's and the
	/// rocket's explosion light), and a record with the material's projected and falloff images, coloured by
	/// <see cref="DrawMaterialLight(float[])"/>.
	/// </summary>
	(PointLight, Doom3LightRecord, MaterialStage) MakeMaterialLight( IdTech4Mount mount, GameObject go, string shader, float radius ) =>
		MaterialLight( mount, go, shader, radius, lightImages );

	/// <summary><see cref="MakeMaterialLight"/> for anything: <paramref name="images"/> keeps its images loaded for as long as it lives.</summary>
	internal static (PointLight, Doom3LightRecord, MaterialStage) MaterialLight( IdTech4Mount mount, GameObject go, string shader, float radius, List<Resource> images )
	{
		var made = go.AddComponent<PointLight>();
		made.Radius = new Vector3( radius ).Length;
		made.Shadows = true;
		var material = mount.Decls.FindDeclaredMaterial( shader );
		var stage = Doom3Light.LightStage( material );
		var record = go.AddComponent<Doom3LightRecord>( false );
		var (image, falloff) = MapBuilder.RecordImages( mount, mount.Decls.FindMaterial( shader ), false, images );
		record.Image = image?.Index ?? -1;
		record.FalloffImage = falloff?.Index ?? -1;
		record.Repeat = Doom3LightRecord.RepeatOf( stage, material );
		var planes = LightPlanes.Point( new Vector3( MathF.Max( radius, 0.001f ) ) );
		(record.S, record.T, record.Q, record.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
		record.Enabled = true;
		return (made, record, stage);
	}

	/// <summary>The light's colour from its stage and parms at the scene's time now, and its image's texture matrix when the stage turns it.</summary>
	void DrawMaterialLight( float[] parms ) => DrawMaterialLight( Scene, light, lightRecord, lightStage, parms );

	/// <summary><see cref="DrawMaterialLight(float[])"/> for a light made by <see cref="MaterialLight"/>.</summary>
	internal static void DrawMaterialLight( Scene scene, PointLight light, Doom3LightRecord lightRecord, MaterialStage lightStage, float[] parms )
	{
		var globals = Doom3ScriptSystem.Get( scene )?.GlobalParms;
		var color = Doom3Light.StageColor( lightStage, Time.Now, parms, globals );
		light.LightColor = new Color( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
		light.Enabled = color.x > 0 || color.y > 0 || color.z > 0;
		if ( lightRecord.IsValid() )
		{
			if ( lightStage is { Matrix.IsIdentity: false } )
			{
				var (s, t) = Doom3LightRecord.MatrixOf( lightStage, Time.Now, parms, globals );
				lightRecord.SetMatrix( s, t );
			}
			lightRecord.Rewrite();
		}
	}

	/// <summary>
	/// The light in flight, every frame on every machine (idProjectile's think, gamex86.dll 0x1008a70b..0x1008a8e5): while its
	/// radius isn't 0, at the physics origin plus <c>light_offset</c> in the physics axes, turned as those axes, with the
	/// parms it was made with. Here at the drawn position (a proxy's lags the host's) in <see cref="ClipAxes"/>, which for the
	/// BFG are its spin's: dhewm3's dump at game 1716 has the ball's light 13.97 above the ball (offset 0 0 -16 along an
	/// axis whose z is (0.426, 0.238, -0.873)).
	/// </summary>
	void UpdateFlightLight( ProjectileDescription description, in StraightPath path )
	{
		if ( !light.IsValid() || fadeStart >= 0 )
			return;
		using var _ = ScopeFlightLight.Start();
		var axes = ClipAxes( description, WorldRotation );
		var position = path.Valid ? path.Position : WorldPosition;
		light.WorldTransform = new Transform( position + axes * description.LightOffset, axes );
		DrawMaterialLight( lightParms );
	}

	protected override void OnDestroy()
	{
		if ( script is not null )
			script.IsRemoved = true;
		StopBeams();
		RemoveShootable();
		RemoveBodyFilters();
		if ( fly.IsValid() )
			fly.Stop();
		modelParms?.Release();
		modelParms = null;
	}

	/// <summary>
	/// Its models, made on every machine from what the host synced: <c>model</c> (or <c>model_tracer</c> for a tracer), and
	/// the BFG's <c>model_two</c>. Each is on a child object of its own, so that it can be turned as the game turns it
	/// without turning the projectile (whose rotation its trail and detonation go by).
	/// </summary>
	/// <remarks>
	/// <para>
	/// The game's axis for a projectile has its Z along the way it flies: dhewm3's entity trace gives angles (90, 0, 0) for
	/// a plasma bolt fired along +X, and (89.51, −1.66, 0) for a chaingun bullet whose direction is pitched −0.49° and yawed
	/// −1.66°, that is the direction's angles with 90° more pitch. The models are made that way: the tracer's quad is 67 units
	/// long along its Z, the rocket's and grenade's long axes are Z too. Here the projectile looks along its direction, so its
	/// models are pitched a further 90°.
	/// </para>
	/// <para>
	/// The model's parms are a new render entity's (0 to 3 are 1, the rest 0) with <see cref="ShaderSpin"/> as parm 5;
	/// <c>model_two</c>'s are 0 to 3 at 1 and the rest 0 (idBFGProjectile::Launch 0x10090dd4..0x10090de7 on a zeroed
	/// render entity).
	/// </para>
	/// </remarks>
	void BuildVisuals( ProjectileDescription description )
	{
		model = AddVisual( Tracer ? description.TracerModel : description.Model, "model" );
		modelTwo = description.SpawnClass == "idBFGProjectile" ? AddVisual( description.ModelTwo, "model_two" ) : null;
		if ( description.ModelParticle is { } particle && !Tracer )
		{
			var go = new GameObject( GameObject, true, "model" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.LocalRotation = Rotation.FromPitch( 90 );
			particles = go.AddComponent<Doom3Particles>();
			particles.Mount = Mount;
			particles.Particle = particle;
			particles.TimeOffset = -(float)Time.NowDouble;
			particles.EntityColor = Color.White;
		}
		if ( model.IsValid() && ShaderSpin != 0 )
		{
			// Its parms never change after this: shared materials with the parms on the renderer, unless one of its materials
			// can't be shared (then a material of its own)
			var parms = spinParms ??= new float[Expression.ParmCount];
			for ( int i = 0; i < parms.Length; i++ )
				parms[i] = Expression.DefaultParm( i );
			parms[5] = ShaderSpin;
			if ( !Doom3ModelParms.ShareFixed( model, Game, parms ) )
			{
				modelParms = new Doom3ModelParms();
				modelParms.Bind( model );
				modelParms.Set( 5, ShaderSpin );
			}
		}
		UpdateVisuals( PathNow() );
	}

	ModelRenderer AddVisual( string path, string name )
	{
		if ( path is null || Model.Load( $"mount://{Mount}/{path}.vmdl" ) is not { IsError: false } loaded )
			return null;
		var go = new GameObject( GameObject, true, name ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.LocalRotation = Rotation.FromPitch( 90 );
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = loaded;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		return renderer;
	}

	/// <summary>
	/// Each frame on every machine: the models' parms, the BFG's spin, and where a proxy draws them.
	/// </summary>
	void UpdateVisuals( in StraightPath path )
	{
		if ( exploded )
			return;
		SeenAt = path.Valid ? path.Position : WorldPosition;
		modelParms?.Apply( Game );

		// idBFGProjectile::Think (gamex86.dll 0x1008c2d0), while it flies: the ball's angles are (a, a, 0) with
		// a = -(time & 4095) * 0.087890625 (0x1008c7e1..0x1008c812, SetAngles 0x10022d10), a turn every 4.096 s about pitch and
		// yaw together, and model_two's axis is (b, b, 0) with b = -(time & 2047) * 0.17578125 (0x1008c817..0x1008c899), twice
		// as fast; model_two is kept where the projectile is (0x1008c79c..0x1008c7de). Time is the game's in milliseconds,
		// here this machine's scene clock. dhewm3's entity trace: -10.5469, -12.041, -13.5352 ... a tic apart.
		// A trace for one that flies straight: only when there's a model to place (most bullets have none)
		if ( !model.IsValid() && !modelTwo.IsValid() && !particles.IsValid() )
			return;
		var position = path.Valid ? path.Position : WorldPosition;
		// A client's shot is at what's seen there
		if ( IsProxy && hitbox.IsValid() )
			hitbox.WorldPosition = position;
		if ( particles.IsValid() )
			particles.WorldPosition = position;
		if ( model.IsValid() )
		{
			model.WorldPosition = position;
			if ( modelTwo is not null )
				model.WorldRotation = SpinRotation( 4095, -0.087890625f );
		}
		if ( modelTwo.IsValid() )
		{
			modelTwo.WorldPosition = position;
			modelTwo.WorldRotation = SpinRotation( 2047, -0.17578125f );
		}
	}

	static Rotation SpinRotation( int mask, float degrees )
	{
		float angle = ((int)(Time.NowDouble * 1000) & mask) * degrees;
		return Rotation.From( new Angles( angle, angle, 0 ) );
	}

	/// <summary>
	/// Where one that flies straight is along its launch path this frame (<see cref="PathNow"/>); if the path has met
	/// something (<c>Blocked</c>), when it got there (<c>HitMs</c>, in <see cref="Doom3ParticleSystem.SmokeNow"/>'s milliseconds).
	/// </summary>
	readonly record struct StraightPath( bool Valid, Vector3 Position, bool Blocked, int HitMs );

	/// <summary>
	/// The trail's last tics, before it's marked exploded: the host's fixed step (or the detonation's message, on another
	/// machine) can find the hit in a frame before the trail has let go what came due up to it, which the game, letting go
	/// every tic, had let go (a rocket into the floor let go of 2 where dhewm3 lets go of 3).
	/// </summary>
	void FinishTrail()
	{
		if ( !exploded && !Application.IsDedicatedServer )
			UpdateTrail( PathNow() );
	}

	/// <summary>
	/// The axes of its clip model for a projectile turned as <paramref name="rotation"/> (forward along its flight): the
	/// game's projectile axis has its z along the flight and its x pitched 90 degrees down from it (dhewm3: a shot along +x
	/// has angles (90, 0, 0), one 30 degrees down (60, 180, 180), i.e. (120, 0, 0)), which is why the rocket's long side
	/// (<c>mins</c>/<c>maxs</c> z ±6) is its z. The BFG's are its spin's: idBFGProjectile::Think's SetAngles (see
	/// <see cref="UpdateVisuals"/>) turns its physics axis, and with it the clip cone, ~1.465° a tic (dhewm3: (50.62, 50.62, 0)
	/// then (49.15, 49.15, 0)). A tumbling projectile (<see cref="Tumbles"/>) turns with its rigid body instead.
	/// </summary>
	static Rotation ClipAxes( ProjectileDescription description, Rotation rotation )
	{
		if ( description.SpawnClass == "idBFGProjectile" )
			return SpinRotation( 4095, -0.087890625f );
		var angles = rotation.Angles();
		return Rotation.From( new Angles( angles.pitch + 90, angles.yaw, 0 ) );
	}

	/// <summary>
	/// Whether it's flown as a rigid body here: one that bounces off the world instead of detonating (the grenade). The game
	/// flies every projectile as a rigid body (idPhysics_RigidBody at +0x3a8); only these bounce, so only for these does the
	/// tumble it gets from its contacts change where it goes (dhewm3's grenade lies every way after its first bounce, 4.0-4.5
	/// over the floor where its 0..11 cylinder, kept along the throw, rode 6.7).
	/// </summary>
	static bool Tumbles( ProjectileDescription description ) =>
		description.HasClip && description.Bounce > 0 && !description.DetonateOnWorld;

	/// <summary>Its rigid body (<see cref="Tumbles"/>), on the host only; others see it through its synced transform.</summary>
	Rigidbody body;
	readonly List<PhysicsJoint> bodyFilters = [];

	/// <summary>
	/// The rigid body of one that tumbles, as idProjectile::Launch sets its physics up (gamex86.dll 0x10089b60..0x1008a30d):
	/// its clip model (the hull of <see cref="ProjectileDescription.ClipCorners"/>, in <see cref="ClipAxes"/>, which is its own
	/// rotation pitched 90°), mass, <c>linear_friction</c> and <c>angular_friction</c> as damping, <c>contact_friction</c>,
	/// <c>bounce</c>, <c>gravity</c> along the world's, its speed, and its spin: the def's <c>angular_velocity</c> angles made a
	/// rotation (0x1014ac80), its axis times its angle in radians (0x1014b3a0), in the launch axes (0x1008a25b..0x1008a2d3),
	/// about 0.3 rad/s for the grenade's (10, -10, 10); the tumble comes from its contacts, so the hull must count towards its
	/// mass (with <see cref="ColliderFlags.IgnoreMass"/> the body has no inertia and never turns). It passes whoever threw it
	/// (the game's pass entity) and the maps' player clip (filter joints, removed with it); traces don't see it.
	/// </summary>
	/// <remarks>
	/// Contact friction 0 and elasticity 1 instead of the def's 0.1 and 0.9: s&amp;box blends a contact's values with the
	/// surface's (Alpha Labs 1's floor is metal, friction 0.7, elasticity 0.1), where the game uses the body's own. With the
	/// def's values the grenade stopped dead at y 868 by 1.6 s; with these it goes as dhewm3's does, off the door, back to the
	/// wall behind (~1.8 s, dhewm3 1.5 s) and out again (y 684-699 at the fuse, dhewm3 730). An assumption fitted to that one
	/// throw, not a rule from the game.
	/// </remarks>
	void MakeBody( ProjectileDescription description )
	{
		var collider = AddComponent<HullCollider>();
		collider.Type = HullCollider.PrimitiveType.Points;
		var toBody = Rotation.FromPitch( 90 );
		collider.Points = description.ClipCorners().Select( x => toBody * x ).ToList();
		collider.Friction = 0;
		collider.Elasticity = 1;
		collider.ColliderFlags = ColliderFlags.IgnoreTraces;
		body = AddComponent<Rigidbody>();
		body.RigidbodyFlags = RigidbodyFlags.DisableCollisionSounds;
		body.EnableImpactDamage = false;
		body.MassOverride = description.Mass > 0 ? description.Mass : 1;
		body.LinearDamping = description.LinearFriction;
		body.AngularDamping = description.AngularFriction;
		float world = Scene.PhysicsWorld.Gravity.Length;
		body.GravityScale = world > 0 ? description.Gravity / world : 0;
		body.Velocity = Velocity;
		var spin = Rotation.From( new Angles( description.AngularVelocity.x, description.AngularVelocity.y, description.AngularVelocity.z ) );
		float half = MathF.Acos( Math.Clamp( spin.w, -1, 1 ) );
		var axis = MathF.Sin( half ) > 1e-5f ? new Vector3( spin.x, spin.y, spin.z ) / MathF.Sin( half ) : Vector3.Zero;
		body.AngularVelocity = ClipAxes( description, WorldRotation ) * (axis * half * 2);
		if ( body.PhysicsBody is not { } physics )
			return;
		foreach ( var other in PassedBodies() )
		{
			if ( other.IsValid() && other != physics && other.World == physics.World )
				bodyFilters.Add( PhysicsJoint.CreateFilter( physics, other ) );
		}
	}

	IEnumerable<PhysicsBody> PassedBodies()
	{
		if ( Attacker.IsValid() )
		{
			foreach ( var rb in Attacker.Components.GetAll<Rigidbody>( FindMode.EverythingInSelfAndDescendants ) )
				if ( rb.PhysicsBody is { } p ) yield return p;
			if ( Attacker.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants ) is { Body.PhysicsBody: { } player } )
				yield return player;
		}
		foreach ( var other in Scene.PhysicsWorld.Bodies )
			if ( other.Component is Collider clip && MapBuilder.IsClip( clip.GameObject ) ) yield return other;
	}

	void RemoveBodyFilters()
	{
		foreach ( var joint in bodyFilters )
		{
			if ( joint.IsValid() )
				joint.Remove();
		}
		bodyFilters.Clear();
	}

	/// <summary>
	/// A tumbling one's contact (host): an actor it detonates on (<c>detonate_on_actor</c>) sets it off, at its origin plus
	/// twice the contact's normal as Explode places it; off anything else it bounces (the body does), with <c>snd_bounce</c>
	/// above 20 units a second, as for a bounce in <see cref="OnFixedUpdate"/>.
	/// </summary>
	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( !body.IsValid() || exploded || IsProxy || Description is not { } description )
			return;
		var other = collision.Other.GameObject;
		bool isActor = HitsActor( other );
		if ( isActor && description.DetonateOnActor )
		{
			var normal = (WorldPosition - collision.Contact.Point).Normal;
			var tr = Scene.Trace.Ray( WorldPosition, collision.Contact.Point - normal * 4 ).IgnoreGameObjectHierarchy( GameObject ).Run();
			Explode( WorldPosition + normal * 2, normal, tr.Hit ? tr : null, other );
			return;
		}
		if ( body.Velocity.Length > 20 && description.Sounds.GetValueOrDefault( "snd_bounce" ) is { } bounce )
		{
			if ( GameObject.Network.Active )
				BroadcastSound( bounce, WorldPosition );
			else
				BroadcastImpactSound( Mount, bounce, WorldPosition );
		}
	}

	/// <summary>
	/// A sweep of its clip model from <paramref name="start"/> to <paramref name="end"/> (its origin's path), as the game
	/// sweeps the clip model it copied from its def (idProjectile Spawn, gamex86.dll 0x1008928d..0x100892de): the hull of
	/// its trace model's corners (<see cref="Doom3ProjectileShapes"/>) in <see cref="ClipAxes"/>; a ray when the def gives
	/// no bounds. The result's end position is the origin's where it touches. dhewm3 stops ~0.25 short of what the hull
	/// touches (straight down onto a floor: 4.25 and 6.25 for the plasma's and rocket's 4 and 6); that gap isn't added.
	/// </summary>
	internal static SceneTrace Sweep( Scene scene, ProjectileDescription description, Rotation rotation, Vector3 start, Vector3 end )
	{
		if ( Doom3ProjectileShapes.Get( scene )?.Find( description ) is not { } body )
			return scene.Trace.Ray( start, end );
		return scene.Trace.Body( body, new Transform( start, ClipAxes( description, rotation ) ), end );
	}

	/// <summary>
	/// Where its models are drawn and its trail let go this frame. A proxy's position trails the host's by the network's
	/// interpolation (measured: about 0.1 s at the launch point, which is 200 units for a chaingun bullet), and the
	/// host's moves in fixed steps: one that flies straight is placed along its launch path from when it arrived here, so the
	/// models stay at the head of the trail, stopped short of what's in the way until its detonation (<c>Blocked</c>: the
	/// path reached it). One trace a frame, only for one with a model or a trail; none for the rest (most bullets).
	/// </summary>
	StraightPath PathNow()
	{
		if ( exploded || !FliesStraight || (!model.IsValid() && !modelTwo.IsValid() && !particles.IsValid() && Description?.Effects.GetValueOrDefault( "smoke_fly" ) is not { Length: > 0 }) )
			return default;
		using ( ScopePath.Start() )
		{
			CatchUp();
			var along = LaunchOrigin + LaunchVelocity * ((Doom3ParticleSystem.SmokeNow - launchMs) / 1000f + Formats.ParticleSmoke.TicMs / 1000f);
			// The host's sweep (OnFixedUpdate): its clip model, so the models stop where it touches
			var trace = (Description is { } description ? Sweep( Scene, description, Rotation.LookAt( LaunchVelocity ), LaunchOrigin, along ) : Scene.Trace.Ray( LaunchOrigin, along ))
				.IgnoreGameObjectHierarchy( GameObject );
			if ( Attacker.IsValid() )
				trace = trace.IgnoreGameObjectHierarchy( Attacker );
			var tr = Hit( Scene, PastOwn( trace ), true );
			if ( !tr.Hit )
				return new StraightPath( true, along, false, 0 );
			var touch = tr.EndPosition;
			// along = launch + velocity * (time since it arrived + a tic)
			float flown = (touch - LaunchOrigin).Length / LaunchVelocity.Length - Formats.ParticleSmoke.TicMs / 1000f;
			return new StraightPath( true, touch, true, launchMs + (int)MathF.Ceiling( flown * 1000 ) );
		}
	}

	/// <summary>
	/// On a machine that didn't launch it: one that this machine first sees partway along its flight (a late joiner) was
	/// launched that long before it arrived, which the host's synced position shows once it's here. Checked every frame,
	/// since at <see cref="OnStart"/> a late joiner's copy doesn't yet show it (a rocket 142 units out was drawn and let its
	/// trail go from 25 units, as if launched on arrival); the launch time only ever moves earlier, so a proxy that sees a
	/// projectile from its launch (whose synced position trails the path by the network's interpolation) keeps its own.
	/// </summary>
	void CatchUp()
	{
		if ( !IsProxy || LaunchVelocity.Length <= 0.01f )
			return;
		float speed = LaunchVelocity.Length;
		float flown = Vector3.Dot( WorldPosition - LaunchOrigin, LaunchVelocity / speed );
		int launched = Doom3ParticleSystem.SmokeNow - (int)(flown / speed * 1000);
		if ( flown > 0 && launched < launchMs )
			launchMs = launched;
	}

	/// <summary>Whether it flies straight on: no gravity or friction, and it detonates on what it hits rather than bouncing.</summary>
	bool FliesStraight => !IsCaught && LaunchVelocity.Length > 0.01f && Description is { Gravity: <= 0, LinearFriction: <= 0 } straight
		&& (straight.Bounce <= 0 || straight.DetonateOnWorld && straight.DetonateOnActor) && !IsSoulCube( straight ) && !IsGuided( straight );

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || exploded || isHeld || Description is not { } description )
			return;

		// idProjectile::Launch (gamex86.dll 0x1008F4FA..0x1008F56B, on the server): a fuse above 0 posts the detonation (with
		// detonate_on_fuse) or the fizzle that many seconds on; a fuse of 0 or less posts "<immediateremove>" at 0 ms
		// (0x1008F512, the event built at 0x101A5A04), so it goes at once, before it moves, without going off.
		if ( Fuse )
		{
			if ( description.DetonateOnFuse && description.Fuse > 0 )
				Explode( WorldPosition, Vector3.Up, null, null );
			else
				GameObject.Destroy();
			return;
		}

		if ( IsCaught )
		{
			// Its grabber moves it, if that still has it
			if ( !caughtBy.IsValid() || caughtBy.GrabbedObject != GameObject )
				Throw( WorldRotation.Forward );
			else if ( guided is null )
				return;
		}

		// The soul cube steers itself and passes through everything (see Doom3Projectile.SoulCube.cs)
		if ( soul is not null )
		{
			FlySoulCube( description );
			return;
		}
		if ( guided is not null )
		{
			FlyGuided( description );
			return;
		}

		// The BFG's beams damage the first of their targets every 333 ms (Doom3Projectile.Bfg.cs)
		DamageBeams( description );

		// A tumbling one is flown by its rigid body (MakeBody)
		if ( body.IsValid() )
		{
			Velocity = body.Velocity;
			return;
		}

		float delta = Time.Delta;
		var velocity = Velocity;
		velocity += Vector3.Down * description.Gravity * delta;
		if ( description.LinearFriction > 0 )
			velocity *= MathF.Max( 0, 1 - description.LinearFriction * delta );
		Move( description, velocity, WorldPosition + velocity * delta );
	}

	/// <summary>On to a place, or as far as what's in the way, which it goes off on or bounces from.</summary>
	void Move( ProjectileDescription description, Vector3 velocity, Vector3 end )
	{
		SceneTraceResult tr = default;
		if ( !passesAll )
		{
			using var _ = ScopeSweep.Start();
			var trace = Sweep( Scene, description, WorldRotation, WorldPosition, end )
				.IgnoreGameObjectHierarchy( GameObject );
			if ( Attacker.IsValid() )
				trace = trace.IgnoreGameObjectHierarchy( Attacker );
			tr = Hit( Scene, PastOwn( trace ), !IsCaught );
		}
		// Where its origin is when its clip model touches (the game's collision endpos)
		var touch = tr.EndPosition;

		if ( !tr.Hit )
		{
			Velocity = velocity;
			WorldPosition = end;
			if ( description.Gravity > 0 && velocity.Length > 1 && description.Bounce <= 0 )
				WorldRotation = Rotation.LookAt( velocity );
			return;
		}

		bool isActor = HitsActor( tr.GameObject );
		bool detonates = isActor ? description.DetonateOnActor : description.DetonateOnWorld;
		if ( detonates || description.Bounce <= 0 )
		{
			// idProjectile::Explode moves it to the collision's endpos plus twice its normal (gamex86.dll 0x1008faea..0x1008fb53)
			var damaged = tr.GameObject?.GetComponentInParent<IDamageable>() is not null ? tr.GameObject : null;
			Explode( touch + tr.Normal * 2, tr.Normal, tr, damaged );
			return;
		}

		// Off it, losing so much speed.
		WorldPosition = touch + tr.Normal * 0.1f;
		Velocity = Vector3.Reflect( velocity, tr.Normal ) * description.Bounce;
		if ( Velocity.Length > 20 && description.Sounds.GetValueOrDefault( "snd_bounce" ) is { } bounce )
		{
			if ( GameObject.Network.Active )
				BroadcastSound( bounce, WorldPosition );
			else
				BroadcastImpactSound( Mount, bounce, WorldPosition );
		}
	}

	/// <summary>The sound of a projectile's impact on what's made of so much (<c>snd_&lt;type&gt;</c>, else <c>snd_metal</c>, else <c>snd_impact</c>).</summary>
	internal static string ImpactSound( ProjectileDescription projectile, string type ) =>
		(type is null ? null : projectile.Sounds.GetValueOrDefault( $"snd_{type}" ))
		?? projectile.Sounds.GetValueOrDefault( "snd_metal" )
		?? projectile.Sounds.GetValueOrDefault( "snd_impact" );

	/// <summary>
	/// Whether it's part of an actor (the game's idActor): Sandbox's NPCs and players, as for the BFG's beams
	/// (<see cref="ActorsTouching"/>). Props aren't, whatever damage they take: a grenade bounces off a moveable or a barrel
	/// (dhewm3) and off Sandbox's.
	/// </summary>
	internal static bool HitsActor( GameObject go ) =>
		go?.GetComponentInParent<BaseNpc>() is not null || go?.GetComponentInParent<PlayerController>() is not null;

	/// <summary>
	/// Berserk's ×2 on a direct hit (idProjectile 0x100A01F8) and on the BFG's beam damage (0x100A474D): when a player fired it
	/// and what it hits is an actor (<see cref="HitsActor"/>; dhewm3 -game d3xp: 2 on a zombie, 1 on a barrel). Not on splash.
	/// </summary>
	float BerserkScale( GameObject target )
	{
		if ( Attacker is not { } attacker || attacker.Components.Get<PlayerController>() is null
			|| !HitsActor( target ) )
			return 1;
		return Doom3Powers.Has( attacker, Doom3Powers.Berserk ) ? Doom3Powers.BerserkProjectileDamage : 1;
	}

	/// <summary>Detonate, on the host: direct damage to what it hit, splash damage around it, and its sound and light for everyone.</summary>
	void Explode( Vector3 position, Vector3 normal, SceneTraceResult? hit, GameObject direct )
	{
		if ( exploded || Description is not { } description )
			return;
		FinishTrail();
		exploded = true;
		Gone = true;
		RemoveShootable();
		// A tumbling one stops where it went off; its filter joints go before its body does
		RemoveBodyFilters();
		if ( body.IsValid() )
			body.MotionEnabled = false;
		ExplodeBeams( description );
		// 0x1008fefb: whatever it is, it gives away who launched it; the engine's NPCs only hear what blows up.
		Doom3Actors.Alert( Scene, Attacker, position, description.Splash is not null );

		if ( hit is { } tr && (caughtDamage ?? description.Damage) is { } damage )
		{
			// The game's Damage knocks a player back along the projectile's flight (dhewm3 doom3-mp-run, the server's
			// knockback records of a client's bullets, pellets, plasma, rocket and BFG ball: dir = the shot's direction), and
			// that's all a player gets: the def's push isn't added (the rocket's direct hit, push 1000, gave exactly the
			// knockback's 100 u/s), so Sandbox's bullet impulse on the player's body is left out.
			var player = tr.GameObject?.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors );
			var push = player.IsValid() ? 0 : (description.Push > 0 ? description.Push : damage.Push) * DirectPushScale;
			// A player takes the game's whole amount at the skill, and no hitgroup doubling: the player's only location scale
			// is head 1 (def/player.def), where Sandbox's player doubles a "head" hit.
			float scale = DamagePower * BerserkScale( tr.GameObject );
			float amount = player.IsValid() ? Doom3Vitals.Amount( tr.GameObject, damage, scale, false, IsAttacker( player.GameObject, Attacker ) ) : damage.Damage * scale;
			if ( !player.IsValid() || amount > 0 )
			{
				// What takes damage as the game's entities do reads the def (Doom3Damageable)
				using var _ = Doom3Damage.Using( damage, description.Name );
				BaseCombatWeapon.ShootBullet( tr, amount, push, Attacker, Weapon, ["projectile"], !player.IsValid() );
			}
			if ( player.IsValid() )
			{
				Knockback( player, tr.Direction, damage, IsAttacker( player.GameObject, Attacker ) );
				Doom3ViewKick.Hurt( player, Attacker, damage, tr.Direction );
			}
			Doom3Actor.HasHurt( Attacker, tr.GameObject );
		}
		// The BFG ball splashes only when it hit something it damaged directly (then leaving that out): idBFGProjectile's
		// Explode (gamex86.dll 0x10090AA9..0x10090AB1) sets the "no splash" flag (+0x280 bit 0x10) when it has nothing to
		// leave out, and idProjectile::Explode then skips RadiusDamage, its push included (0x1008FF64). dhewm3: a ball into
		// alphalabs1's floor 31 units from its owner, and one gone off by its 4.5 s fuse 85 units from the player (test
		// corridor), hurt and push nobody; one that hits a player splashes the player beside it, and one that hits a barrel
		// splashes too. What's left out is whatever took the direct damage, a barrel included (dhewm3: a rocket's 170 and no
		// splash damage).
		if ( description.Splash is { } splash && (direct is not null || !IsBfg( description )) )
			RadiusDamage( Scene, position, splash, DamagePower, Attacker, Weapon, direct, description.Name );

		var type = hit is { } h ? Doom3Surfaces.TypeOf( h ) : null;
		// The damage's flesh sound is played on whoever's hit; the projectile's on everything else.
		var sound = description.Sounds.GetValueOrDefault( "snd_explode" )
			?? (type == "flesh" ? description.Damage?.Sounds.GetValueOrDefault( "snd_flesh" ) : null)
			?? ImpactSound( description, type );
		var effect = DetonationEffect( description, type );
		var axis = DetonationAxis( description, WorldRotation );
		float diversity = System.Random.Shared.Float( -1, 1 );
		float seconds = Math.Max( description.RemoveTime, 3000 ) / 1000f;
		// What it wounds bleeds its damage's smoke (smoke_wound_flesh, idEntity::AddDamageEffect, 0x10023523)
		if ( type == "flesh" && hit is { } wound && description.Damage?.Wounds.GetValueOrDefault( "smoke_wound_flesh" ) is { } smoke )
			BroadcastWound( Mount, smoke, wound.GameObject, wound.HitPosition, Rotation.LookAt( wound.Normal ) );
		if ( !GameObject.Network.Active )
		{
			// Only the host has it: everyone hears and sees it through the weapon's mount.
			BroadcastImpactSound( Mount, sound, position );
			if ( effect is not null )
				BroadcastDetonation( Mount, effect, position, axis, diversity, seconds );
			GameObject.Destroy();
			return;
		}
		BroadcastExplode( position, sound, effect, axis, diversity, seconds );

		// Long enough for everyone to see its light fade, and the BFG's beams for their 750 ms.
		GameObject.Enabled = true;
		Invoke( MathF.Max( MathF.Max( description.ExplodeLightFadeTime, 0.1f ) + 0.1f, BeamTargets.Count > 0 ? 0.85f : 0 ), GameObject.Destroy );
	}

	/// <summary>
	/// The smoke of a wound, for everyone: started now and let go over its course on what was hit
	/// (<see cref="Doom3ParticleSystem.AddWound"/>); where that object isn't known on a machine, it stays where it was made.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastWound( string mount, string particle, GameObject target, Vector3 position, Rotation axis )
	{
		if ( Application.IsDedicatedServer || Sandbox.Mounting.Directory.Get( mount ) is not IdTech4Mount game )
			return;
		Doom3ParticleSystem.Get( Sandbox.Game.ActiveScene )?.AddWound( game, particle, target, position, axis );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void BroadcastExplode( Vector3 position, string sound, string effect, Rotation axis, float diversity, float seconds )
	{
		FinishTrail();
		exploded = true;
		RemoveShootable();
		WorldPosition = position;
		ShowDetonation( Scene, Mount, effect, position, axis, diversity, seconds );
		if ( fly.IsValid() )
			fly.Stop();
		// Its models go (the game's Explode gives the projectile its detonation's particles instead, which are drawn apart here)
		if ( model.IsValid() )
			model.GameObject.Enabled = false;
		if ( modelTwo.IsValid() )
			modelTwo.GameObject.Enabled = false;
		if ( particles.IsValid() )
			particles.GameObject.Enabled = false;
		if ( Application.IsDedicatedServer || Description is not { } description )
			return;
		BeamsExploded( description, position );
		if ( Game.FindSound( sound ) is { } shader )
			Sound.Play( shader, position );
		// idProjectile::Explode (gamex86.dll 0x1008fd03..0x1008fe75): a light only with an explode light material; a point
		// light of explode_light_radius, shadows on (noShadows isn't set), parms 0 to 2 explode_light_color, parm 3 1, parm 4
		// minus the time, lit from now until explode_light_fadetime (0.5 by default) later.
		if ( description.ExplodeLightRadius > 0 && description.ExplodeLightShader is { } lightShader && Game is { } mount )
		{
			// On an object of its own placed at the detonation, in the world: on a client the projectile's synced place is
			// still catching up (a host rocket's light was drawn at y 862, 902, 945 and only then 951, the detonation, over
			// its brightest 0.2 s). Its light in flight, if it has one, goes out.
			if ( light.IsValid() )
				light.GameObject.Enabled = false;
			var lightObject = new GameObject( GameObject, true, "explosion light" ) { NetworkMode = NetworkMode.Never };
			lightObject.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Absolute;
			lightObject.WorldPosition = position;
			(light, lightRecord, lightStage) = MakeMaterialLight( mount, lightObject, lightShader, description.ExplodeLightRadius );
			fadeStart = Time.Now;
			fadeTime = description.ExplodeLightFadeTime > 0 ? description.ExplodeLightFadeTime : 0.5f;
			DrawExplodeLight( description );
		}
		else if ( light.IsValid() )
		{
			light.GameObject.Enabled = false;
		}
	}

	/// <summary>
	/// The explosion light now. idProjectile's think (0x1008a851..0x1008a8cf) sets parms 0 to 2 to explode_light_color
	/// lerped to black over the fade time (idVec3::Lerp 0x1014a760), and to black after; its material does the rest
	/// (the rocket's <c>muzzleflash</c>: a flicker table read from <c>(time + parm4) * 4 * parm3</c>, clamped and ending at 0, so
	/// it's dark after 0.25 s even though the fade lasts 0.5 s). On the scene's clock.
	/// </summary>
	void DrawExplodeLight( ProjectileDescription description )
	{
		using var _ = ScopeExplodeLight.Start();
		float age = Time.Now - fadeStart;
		float left = Math.Clamp( 1 - age / fadeTime, 0, 1 );
		var c = description.ExplodeLightColor;
		(explodeParms[0], explodeParms[1], explodeParms[2], explodeParms[3], explodeParms[4]) = (c.r * left, c.g * left, c.b * left, 1, -fadeStart);
		DrawMaterialLight( explodeParms );
		light.Enabled = light.Enabled && age < fadeTime;
	}

	protected override void OnUpdate()
	{
		var path = PathNow();
		UpdateVisuals( path );
		UpdateTrail( path );
		if ( !exploded )
			UpdateBeams( path.Valid ? path.Position : WorldPosition );
		else if ( beamDraw is not null && Time.NowDouble >= beamsEndAt )
			beamDraw.Clear();
		if ( !light.IsValid() || Description is not { } description )
			return;
		if ( fadeStart < 0 )
		{
			if ( !exploded )
				UpdateFlightLight( description, path );
			return;
		}
		DrawExplodeLight( description );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void BroadcastSound( string shader, Vector3 position )
	{
		if ( !Application.IsDedicatedServer && Game?.FindSound( shader ) is { } sound )
			Sound.Play( sound, position );
	}

	/// <summary>A sound where a projectile that only the host has hit something, for everyone.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastImpactSound( string mount, string shader, Vector3 position )
	{
		if ( !Application.IsDedicatedServer && (Sandbox.Mounting.Directory.Get( mount ) as IdTech4Mount)?.FindSound( shader ) is { } sound )
			Sound.Play( sound, position );
	}

	static bool IsAttacker( GameObject go, GameObject attacker ) => attacker.IsValid() && (go == attacker || go.IsDescendant( attacker ));

	/// <summary>
	/// Splash damage, on the host, as the game does it (gamex86.dll). What's within its radius of its center, measured
	/// to the nearest point of its bounds, and in sight of it takes damage that falls off linearly to nothing at the
	/// radius; whoever caused it takes only <c>attackerDamageScale</c> of that. Everything within the radius is then
	/// pushed, whether it's in sight or not and however far it is, away and upward: <c>push</c> along the direction plus
	/// as much straight up; whoever caused it only <c>attackerPushScale</c> of that. The game's impulses are taken as the
	/// engine's, which assumes that things weigh what they do in the game.
	/// </summary>
	/// <param name="skip">What took the direct hit, which isn't hurt again.</param>
	/// <param name="projectile">The entityDef of the projectile that went off, if one did.</param>
	internal static void RadiusDamage( Scene scene, Vector3 origin, DamageDescription splash, float power, GameObject attacker, GameObject weapon, GameObject skip = null, string projectile = null )
	{
		if ( !Networking.IsHost || splash.Radius <= 0 )
			return;
		var inReach = scene.FindInPhysics( new Sphere( origin, splash.Radius ) ).ToArray();
		var done = new HashSet<IDamageable>();
		var skipped = skip?.GetComponentInParent<IDamageable>();
		foreach ( var go in inReach )
		{
			var target = go.GetComponentInParent<IDamageable>();
			if ( target is not Component component || target == skipped || !done.Add( target ) )
				continue;
			var bounds = component.GameObject.GetBounds();
			var center = bounds.Center;
			var closest = bounds.ClosestPoint( origin );
			float distance = closest.Distance( origin );
			if ( distance >= splash.Radius )
				continue;
			var sight = scene.Trace.Ray( origin, center ).WithoutTags( sightPasses ).IgnoreGameObjectHierarchy( component.GameObject ).Run();
			if ( sight.Hit && sight.Fraction < 0.99f )
				continue;

			bool isAttacker = IsAttacker( component.GameObject, attacker );
			float scale = power * (1 - distance / splash.Radius) * (isAttacker ? splash.AttackerDamageScale : 1);
			var player = component.GameObject.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors );
			// A player takes the game's whole amount at the skill (Doom3Vitals; the inflictor is the projectile or barrel,
			// never the world), with selfDamageScale for their own (idPlayer's damage points; dhewm3 weapon capture, a grenade
			// held until it goes off: 570 to the body, 532 to the head, with 20). dhewm3 (doom3-player-state):
			// a barrel's 300 at scale 0.0732, Veteran → 510 → 37; Nightmare → 1050 → 76 (before armor).
			float amount = player.IsValid() ? Doom3Vitals.Amount( component.GameObject, splash, scale, false, isAttacker ) : splash.Damage * scale;
			// The game damages a player whatever the amount, and its Damage knocks the player back: direction from the
			// explosion to the entity's origin (the feet) 24 units up (0x10041070..0x100410B5)
			if ( player.IsValid() )
				Knockback( player, player.WorldPosition + Vector3.Up * 24 - origin, splash, isAttacker );
			if ( amount > 0 )
			{
				// The game aims it at a point a little above the middle.
				var direction = (center + Vector3.Up * 24 - origin).Normal;
				var info = new DamageInfo( amount, attacker, weapon )
				{
					// Sandbox throws a player 300 to 900 u/s for explosion damage that has an origin; the game's own knockback
					// (above) replaces that, so a player's origin is left out
					Origin = player.IsValid() ? Vector3.Zero : origin,
					Position = closest,
					Normal = -direction,
					Impulse = ((center - origin).Normal + Vector3.Up) * splash.SplashPush * power * (isAttacker ? splash.AttackerPushScale : 1),
				};
				info.Tags.Add( "explosion" );
				using ( Doom3Damage.Using( splash, projectile ) )
					target.OnDamage( info );
			}
			Doom3Actor.HasHurt( attacker, component.GameObject );
			if ( player.IsValid() )
				Doom3ViewKick.Hurt( player, attacker, splash, player.WorldPosition + Vector3.Up * 24 - origin );
			if ( player.IsValid() )
				HeadSplash( scene, player, target, origin, splash, power, attacker, weapon, isAttacker );
		}
		DamageShootable( scene, origin, splash, power, attacker, weapon );

		foreach ( var body in inReach.Select( x => x.GetComponentInParent<Rigidbody>() ).Where( x => x.IsValid() ).Distinct() )
		{
			// What was damaged was pushed by its damage; not a map entity that takes damage as the game's do (Doom3Damageable),
			// which leaves its push to this, as the game's RadiusPush pushes everything in reach.
			if ( body.GameObject.GetComponentInParent<IDamageable>() is { } damaged and not Doom3Damageable && done.Contains( damaged ) && damaged != skipped )
				continue;
			// Never a player's: the game moves players by their knockback alone (dhewm3: a rocket's direct hit, whose splash
			// leaves the struck player out, gave exactly its 100 u/s knockback); pushing the body as well throws the struck
			// player ~50 u/s more.
			if ( body.GameObject.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors ) is not null )
				continue;
			float scale = IsAttacker( body.GameObject, attacker ) ? splash.AttackerPushScale : 1;
			if ( scale > 0 )
				body.ApplyImpulse( ((body.WorldPosition - origin).Normal + Vector3.Up) * splash.SplashPush * power * scale );
		}
	}

	/// <summary>
	/// A player's head as the game has it: an entity of its own (<c>player1_head</c>) that splash damage reaches separately
	/// and that passes its damage on to the player, so one explosion damages and knocks back a player twice (dhewm3's
	/// weapon capture: a rocket at the feet gives player1 26 and 80 u/s, then player1_head 19 and 80 u/s more). Its distance
	/// is to a point (dhewm3: the distance equals the one to the head's origin), 58 units above a standing player's feet and
	/// 4.3 ahead (the same trace), here scaled with the eye height so a crouching player's head is lower (inferred).
	/// </summary>
	static void HeadSplash( Scene scene, PlayerController player, IDamageable target, Vector3 origin, DamageDescription splash, float power, GameObject attacker, GameObject weapon, bool isAttacker )
	{
		float eyeHeight = player.EyePosition.z - player.WorldPosition.z;
		var head = player.WorldPosition + Vector3.Up * (eyeHeight * 58f / 68f) + player.EyeAngles.WithPitch( 0 ).Forward * 4.3f;
		float distance = head.Distance( origin );
		if ( distance >= splash.Radius )
			return;
		var sight = scene.Trace.Ray( origin, head ).WithoutTags( sightPasses ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		if ( sight.Hit && sight.Fraction < 0.99f )
			return;
		Knockback( player, head + Vector3.Up * 24 - origin, splash, isAttacker );
		// The head passes its damage on to the player, whose damage points it is (dhewm3: the damage record's target is player1,
		// location 65), at the game's whole amount for the skill.
		float scale = power * (1 - distance / splash.Radius) * (isAttacker ? splash.AttackerDamageScale : 1);
		float amount = Doom3Vitals.Amount( player.GameObject, splash, scale, false, isAttacker );
		if ( amount <= 0 )
			return;
		var direction = (head + Vector3.Up * 24 - origin).Normal;
		var info = new DamageInfo( amount, attacker, weapon ) { Origin = Vector3.Zero, Position = head, Normal = -direction };
		info.Tags.Add( "explosion" );
		target.OnDamage( info );
	}

	/// <summary>
	/// idPlayer's Damage knockback (gamex86.dll 0x10074F7E..0x10075105), on the host: the velocity gains the direction,
	/// normalized, times <c>g_knockback</c> × the damage's <c>knockback</c> × 0.005 × (<c>attackerPushScale</c> if the player
	/// caused it, else 1), and the player's physics gets a knockback time of 2 × <c>knockback</c> ms held to 50..200. Sent
	/// to the player's owner, who moves it. The knockback time is taken as Sandbox's "don't ground" time (inferred).
	/// </summary>
	internal static void Knockback( PlayerController player, Vector3 direction, DamageDescription damage, bool isAttacker )
	{
		if ( !Networking.IsHost || damage.Knockback == 0 || direction.IsNearlyZero() )
			return;
		float scale = isAttacker ? damage.AttackerPushScale : 1;
		if ( scale == 0 )
			return;
		var kick = direction.Normal * (KnockbackCvar * damage.Knockback * scale * 0.005f);
		float seconds = Math.Clamp( damage.Knockback * 2, 50, 200 ) / 1000f;
		var owner = player.Network.Owner ?? Connection.Local;
		using ( Rpc.FilterInclude( owner ) )
			ApplyKnockback( player.GameObject, kick, seconds );
	}

	/// <summary>Sends a player off with at least so fast a velocity, on the host. Nothing is sent for one who already goes so.</summary>
	internal static void Push( PlayerController player, Vector3 velocity )
	{
		float speed = velocity.Length;
		if ( speed <= 0 )
			return;
		var direction = velocity / speed;
		float lacks = speed - player.Velocity.Dot( direction );
		if ( lacks < speed * 0.25f )
			return;
		using ( Rpc.FilterInclude( player.Network.Owner ?? Connection.Local ) )
			ApplyKnockback( player.GameObject, direction * lacks, 0.05f );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void ApplyKnockback( GameObject player, Vector3 kick, float seconds )
	{
		if ( player?.Components.Get<PlayerController>() is not { } controller || controller.IsProxy || !controller.Body.IsValid() )
			return;
		controller.PreventGrounding( seconds );
		controller.Body.Velocity += kick;
	}
}
