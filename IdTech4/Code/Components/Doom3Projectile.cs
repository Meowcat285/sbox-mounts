using IdTech4.Formats;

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
/// the game. Its particles, debris and decals aren't made.
/// </remarks>
[Title( "Doom 3 Projectile" ), Category( "Doom 3" ), Icon( "rocket" )]
public sealed class Doom3Projectile : Component
{
	/// <summary>What the game multiplies every light by (<c>r_lightScale</c>).</summary>
	const float LightScale = 2;

	/// <summary>What a direct hit's push is multiplied by, as an impulse. Not taken from the game.</summary>
	const float DirectPushScale = 0.1f;

	[Property, Sync( SyncFlags.FromHost )] public string Mount { get; set; } = "doom3";

	/// <summary>Its entityDef, such as <c>projectile_rocket</c>.</summary>
	[Property, Sync( SyncFlags.FromHost )] public string Definition { get; set; }

	/// <summary>Who launched it, who's credited with its damage.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Attacker { get; set; }

	/// <summary>The weapon that launched it.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Weapon { get; set; }

	public Vector3 Velocity { get; set; }

	/// <summary>What its damage is multiplied by, such as by how long the BFG was charged.</summary>
	public float DamagePower { get; set; } = 1;

	TimeUntil fuse;
	bool exploded;
	SoundHandle fly;
	PointLight light;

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

		bool seen = description.Model is not null || description.LightRadius > 0 || description.Sounds.ContainsKey( "snd_fly" );
		var go = new GameObject( true, definition ) { NetworkMode = seen ? NetworkMode.Object : NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldTransform = new Transform( origin, rotation );
		if ( description.Model is not null && Model.Load( $"mount://{mount.Ident}/{description.Model}.vmdl" ) is { IsError: false } model )
		{
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		var projectile = go.AddComponent<Doom3Projectile>();
		projectile.Mount = mount.Ident;
		projectile.Definition = definition;
		projectile.Attacker = attacker;
		projectile.Weapon = weapon;
		projectile.Velocity = rotation * description.Velocity * launchPower + pushVelocity;
		projectile.DamagePower = damagePower;
		projectile.fuse = MathF.Max( description.Fuse - fuseOffset, 0 );
		if ( seen )
			go.NetworkSpawn();
		return projectile;
	}

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer || Description is not { } description )
			return;
		if ( Game.FindSound( description.Sounds.GetValueOrDefault( "snd_fly" ) ) is { } sound )
			fly = GameObject.PlaySound( sound );
		if ( description.LightRadius > 0 )
		{
			light = AddComponent<PointLight>();
			light.Radius = description.LightRadius;
			light.LightColor = description.LightColor * LightScale;
			light.Shadows = false;
		}
	}

	protected override void OnDestroy()
	{
		if ( fly.IsValid() )
			fly.Stop();
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || exploded || Description is not { } description )
			return;

		if ( fuse )
		{
			if ( description.DetonateOnFuse )
				Explode( WorldPosition, Vector3.Up, null, null );
			else
				GameObject.Destroy();
			return;
		}

		float delta = Time.Delta;
		var velocity = Velocity;
		velocity += Vector3.Down * description.Gravity * delta;
		if ( description.LinearFriction > 0 )
			velocity *= MathF.Max( 0, 1 - description.LinearFriction * delta );
		var start = WorldPosition;
		var end = start + velocity * delta;

		var trace = Scene.Trace.Ray( start, end ).Radius( MathF.Min( description.Radius, 4 ) )
			.WithoutTags( "trigger", "playerclip", "ragdoll" )
			.IgnoreGameObjectHierarchy( GameObject );
		if ( Attacker.IsValid() )
			trace = trace.IgnoreGameObjectHierarchy( Attacker );
		var tr = trace.Run();

		if ( !tr.Hit )
		{
			Velocity = velocity;
			WorldPosition = end;
			if ( description.Gravity > 0 && velocity.Length > 1 && description.Bounce <= 0 )
				WorldRotation = Rotation.LookAt( velocity );
			return;
		}

		bool isActor = tr.GameObject?.GetComponentInParent<IDamageable>() is not null;
		bool detonates = isActor ? description.DetonateOnActor : description.DetonateOnWorld;
		if ( detonates || description.Bounce <= 0 )
		{
			Explode( tr.HitPosition + tr.Normal, tr.Normal, tr, isActor ? tr.GameObject : null );
			return;
		}

		// Off it, losing so much speed.
		WorldPosition = tr.EndPosition + tr.Normal * 0.1f;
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

	/// <summary>Detonate, on the host: direct damage to what it hit, splash damage around it, and its sound and light for everyone.</summary>
	void Explode( Vector3 position, Vector3 normal, SceneTraceResult? hit, GameObject direct )
	{
		if ( exploded || Description is not { } description )
			return;
		exploded = true;

		if ( hit is { } tr && description.Damage is { } damage )
		{
			var push = (description.Push > 0 ? description.Push : damage.Push) * DirectPushScale;
			BaseCombatWeapon.ShootBullet( tr, damage.Damage * DamagePower, push, Attacker, Weapon, ["projectile"] );
		}
		if ( description.Splash is { } splash )
			RadiusDamage( Scene, position, splash, DamagePower, Attacker, Weapon, direct );

		var type = hit is { } h ? Doom3Surfaces.TypeOf( h.Surface, h.GameObject ) : null;
		// The damage's flesh sound is played on whoever's hit; the projectile's on everything else.
		var sound = description.Sounds.GetValueOrDefault( "snd_explode" )
			?? (type == "flesh" ? description.Damage?.Sounds.GetValueOrDefault( "snd_flesh" ) : null)
			?? ImpactSound( description, type );
		if ( !GameObject.Network.Active )
		{
			// Only the host has it: everyone hears it through the weapon's mount.
			BroadcastImpactSound( Mount, sound, position );
			GameObject.Destroy();
			return;
		}
		BroadcastExplode( position, sound );

		// Long enough for everyone to see its light fade.
		GameObject.Enabled = true;
		Invoke( MathF.Max( description.ExplodeLightFadeTime, 0.1f ) + 0.1f, GameObject.Destroy );
	}

	[Rpc.Broadcast]
	void BroadcastExplode( Vector3 position, string sound )
	{
		exploded = true;
		WorldPosition = position;
		if ( fly.IsValid() )
			fly.Stop();
		if ( GetComponent<ModelRenderer>() is { } renderer )
			renderer.Enabled = false;
		if ( Application.IsDedicatedServer || Description is not { } description )
			return;
		if ( Game.FindSound( sound ) is { } shader )
			Sound.Play( shader, position );
		if ( description.ExplodeLightRadius > 0 )
		{
			light ??= AddComponent<PointLight>();
			light.Radius = description.ExplodeLightRadius;
			light.LightColor = description.ExplodeLightColor * LightScale;
			light.Shadows = false;
			fadeStart = Time.Now;
			fadeColor = light.LightColor;
		}
		else if ( light.IsValid() )
		{
			light.Enabled = false;
		}
	}

	float fadeStart = -1;
	Color fadeColor;

	protected override void OnUpdate()
	{
		if ( fadeStart < 0 || !light.IsValid() || Description is not { } description )
			return;
		float t = description.ExplodeLightFadeTime > 0 ? (Time.Now - fadeStart) / description.ExplodeLightFadeTime : 1;
		light.LightColor = fadeColor * MathF.Max( 0, 1 - t );
		light.Enabled = t < 1;
	}

	[Rpc.Broadcast]
	void BroadcastSound( string shader, Vector3 position )
	{
		if ( !Application.IsDedicatedServer && Game?.FindSound( shader ) is { } sound )
			Sound.Play( sound, position );
	}

	/// <summary>A sound where a projectile that only the host has hit something, for everyone.</summary>
	[Rpc.Broadcast]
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
	internal static void RadiusDamage( Scene scene, Vector3 origin, DamageDescription splash, float power, GameObject attacker, GameObject weapon, GameObject skip = null )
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
			var sight = scene.Trace.Ray( origin, center ).WithoutTags( "trigger", "playerclip", "player", "npc", "ragdoll" ).IgnoreGameObjectHierarchy( component.GameObject ).Run();
			if ( sight.Hit && sight.Fraction < 0.99f )
				continue;

			float amount = splash.Damage * power * (1 - distance / splash.Radius);
			bool isAttacker = IsAttacker( component.GameObject, attacker );
			if ( isAttacker )
				amount *= splash.AttackerDamageScale;
			if ( amount <= 0 )
				continue;
			// The game aims it at a point a little above the middle.
			var direction = (center + Vector3.Up * 24 - origin).Normal;
			var info = new DamageInfo( amount, attacker, weapon )
			{
				Origin = origin,
				Position = closest,
				Normal = -direction,
				Impulse = ((center - origin).Normal + Vector3.Up) * splash.SplashPush * power * (isAttacker ? splash.AttackerPushScale : 1),
			};
			info.Tags.Add( "explosion" );
			target.OnDamage( info );
		}

		foreach ( var body in inReach.Select( x => x.GetComponentInParent<Rigidbody>() ).Where( x => x.IsValid() ).Distinct() )
		{
			// What was damaged was pushed by its damage.
			if ( body.GameObject.GetComponentInParent<IDamageable>() is { } damaged && done.Contains( damaged ) && damaged != skipped )
				continue;
			float scale = IsAttacker( body.GameObject, attacker ) ? splash.AttackerPushScale : 1;
			if ( scale > 0 )
				body.ApplyImpulse( ((body.WorldPosition - origin).Normal + Vector3.Up) * splash.SplashPush * power * scale );
		}
	}
}

/// <summary>
/// What the engine's surfaces are made of, as Doom 3 names it, for the sounds that it plays for them.
/// </summary>
static class Doom3Surfaces
{
	/// <summary>The game's name for what a surface is made of, or null if it doesn't say (which weapons take to be metal).</summary>
	public static string TypeOf( Surface surface, GameObject hit )
	{
		for ( int depth = 0; surface is not null && depth < 8; depth++, surface = surface.GetBaseSurface() )
		{
			var name = surface.ResourceName?.ToLowerInvariant() ?? "";
			string type = name switch
			{
				_ when name.Contains( "flesh" ) || name.Contains( "player" ) || name.Contains( "meat" ) => "flesh",
				_ when name.Contains( "metal" ) => "metal",
				_ when name.Contains( "wood" ) => "wood",
				_ when name.Contains( "glass" ) => "glass",
				_ when name.Contains( "plastic" ) || name.Contains( "rubber" ) => "plastic",
				_ when name.Contains( "cardboard" ) || name.Contains( "paper" ) => "cardboard",
				_ when name.Contains( "water" ) || name.Contains( "slime" ) => "liquid",
				_ when name is "default" || name.Contains( "concrete" ) || name.Contains( "stone" ) || name.Contains( "rock" ) || name.Contains( "brick" ) || name.Contains( "dirt" ) => "stone",
				_ => null,
			};
			if ( type is not null )
				return type;
		}
		// Characters that don't say are flesh, as they are in the game.
		return Bleeds( hit ) ? "flesh" : null;
	}

	/// <summary>Whether something bleeds (the game's <c>bleed</c>), which characters, things that can be hurt and aren't loose, are taken to do.</summary>
	public static bool Bleeds( GameObject hit ) =>
		hit?.GetComponentInParent<Component.IDamageable>() is not null && hit.GetComponentInParent<Rigidbody>() is null;
}
