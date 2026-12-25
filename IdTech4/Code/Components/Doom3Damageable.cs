using IdTech4.Formats;
using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// A map entity that takes damage as the game's moveables do: <c>idMoveable</c>, <c>idBarrel</c> and
/// <c>idExplodingBarrel</c>. Its rules run on the host; clients get what they see from it (<see cref="Phase"/> through
/// <see cref="Doom3EntitySync"/>, the explosion through <see cref="BroadcastExploded"/>, hiding, models and removal
/// through the entity's own records).
/// </summary>
/// <remarks>
/// <para>
/// From base gamex86.dll (read), with a dhewm3 run of each rule (barrels and moveables traces):
/// </para>
/// <list type="bullet">
/// <item>Damage (idEntity::Damage 0x1001ec40, idMoveable's and idBarrel's): only with takedamage, which every moveable
/// starts with (idMoveable::Spawn 0x100595d0); the def's <c>damage</c> as atoi, the scale ignored (dhewm3: 14 at scale
/// 0.01); health goes down by it, and at 0 or below (clamped at -999) it's killed. Health is <c>health</c>, 0 by default,
/// so the first hit kills a moveable that hasn't any (dhewm3: a carton box at 0, -14).</item>
/// <item>idMoveable::Killed (0x10057e80): unbound with <c>unbindondeath</c>, given its <c>broken</c> model, removed a
/// second later with <c>explode</c> and no broken model (dhewm3: 1000 ms), its first GUI let go, its targets activated
/// with itself as the activator (dhewm3), takedamage off (dhewm3: a second hit did nothing).</item>
/// <item>idExplodingBarrel::Damage (0x10057710): a def with a <c>radius</c> key, while it's solid and bound to nothing,
/// sets it off 400 ms later (<c>&lt;explode&gt;</c>) and takes no health; else as above. dhewm3: a barrel 47 units from
/// another's explosion went off 400 ms after it.</item>
/// <item>idExplodingBarrel::Killed (0x10058d20): nothing while it's hidden, burning or exploding. With <c>burn</c> and
/// unburnt it burns: <c>snd_burn</c>, <c>model_burn</c>'s particles, and <c>&lt;explode&gt;</c> after <c>burn</c> seconds
/// (dhewm3: killed at 4.0 s, exploded at 6.5 s, hits while burning only took health). Else it explodes: hidden, its splash
/// (<c>def_splash_damage</c>, "damage_explosion" without the key) from its origin with it left out, <see cref="Explode"/>'s
/// effects, a piece of debris for each <c>def_debris*</c>, removed 5 s later (dhewm3: 5000 ms), and its targets activated
/// only with <c>triggerTargets</c> (dhewm3: with itself as activator).</item>
/// <item><c>&lt;explode&gt;</c> (0x100577c0) kills it with no attacker if it's unburnt or burning; activating it
/// (0x100577f0) kills it with the activator as attacker.</item>
/// <item>idMoveable::Collide (0x10057a60), every class's: with <c>def_damage</c> and its damage on (<c>damageWhenActive</c>
/// turns it off at spawn, script <c>enableDamage</c> sets it), what it hits faster than <c>minDamageVelocity</c> along the
/// contact normal (100, RoE 300) takes that def at a scale of sqrt((v - min) / (max - min)), 1 past
/// <c>maxDamageVelocity</c> (200, RoE 700), at most once a second. Here
/// the speed is the contact's, how fast the two meet, not the moveable's own.</item>
/// </list>
/// </remarks>
public sealed class Doom3Damageable : Component, Component.IDamageable, Component.ICollisionListener, IDoom3Saved
{
	/// <summary>The game's barrel states (idExplodingBarrel +0x584); a moveable that's been killed is <see cref="Exploding"/> too.</summary>
	public enum Phase : byte { Normal, Burning, BurnExpired, Exploding }

	/// <summary>Whether it's an <c>idExplodingBarrel</c>.</summary>
	[Property] public bool Explodes { get; set; }

	/// <summary>Health at spawn.</summary>
	[Property] public int SpawnHealth { get; set; }

	/// <summary>Whether it damages what it hits at spawn (no <c>damageWhenActive</c>).</summary>
	[Property] public bool SpawnCanDamage { get; set; } = true;

	/// <summary>
	/// Whether nothing that runs into it moves it (<c>noimpact</c> or <c>notPushable</c>, 0x10059c50), so it stays as the map
	/// has it, in the air too, until it's activated or a script gives it a velocity.
	/// </summary>
	[Property] public bool StartsStill { get; set; }

	/// <summary>Seconds after a pending explosion is posted (Damage's PostEventMS 400).</summary>
	internal const double SplashDelay = 0.4;

	/// <summary>Seconds after the explosion that the barrel's removed (PostEventMS EV_Remove 5000).</summary>
	internal const double RemoveDelay = 5;

	/// <summary>Seconds after a moveable with <c>explode</c> is killed that it's removed (PostEventMS EV_Remove 1000).</summary>
	internal const double ExplodeRemoveDelay = 1;

	/// <summary>Seconds the explosion light stays (Think: freed 250 ms after it was made).</summary>
	internal const float LightTime = 0.25f;

	int health;
	bool takesDamage = true;
	bool canDamage = true;
	Phase phase;
	double nextDamageTime;

	/// <summary>The fire while it burns, on this machine.</summary>
	GameObject fire;

	Doom3Entity entity;
	Doom3Entity Entity => entity.IsValid() ? entity : entity = Components.Get<Doom3Entity>( FindMode.EverythingInSelf );

	public Phase State => phase;

	public float Health { get => health; set => health = (int)value; }
	public float MaxHealth => SpawnHealth;

	/// <summary>Whether damage counts (fl.takedamage); <c>setHealth</c> turns it on.</summary>
	public bool TakesDamage { get => takesDamage; set => takesDamage = value; }

	/// <summary>Whether it damages what it hits (<c>enableDamage</c>).</summary>
	public bool CanDamage { get => canDamage; set => canDamage = value; }

	/// <summary>Whether it has moved since (see <see cref="StartsStill"/>).</summary>
	bool letGo;

	internal bool IsStill => StartsStill && !letGo;

	/// <summary>Has its body move, if this machine moves it.</summary>
	internal void LetMove( Rigidbody body )
	{
		if ( !IsStill )
			return;
		letGo = true;
		if ( Entity is { SimulatesHere: true, IsHidden: false } )
			body.MotionEnabled = true;
	}

	string IDoom3Saved.StateName => "damage";

	protected override void OnAwake()
	{
		health = SpawnHealth;
		canDamage = SpawnCanDamage;
	}

	protected override void OnDestroy()
	{
		if ( fire.IsValid() )
			fire.Destroy();
	}

	string Key( string key ) => Entity is { } e ? Doom3EntityEvents.Value( e, key ) : null;

	static int Atoi( string text ) => (int)Doom3EntityEvents.LeadingNumber( text, true );
	static float Atof( string text ) => Doom3EntityEvents.LeadingNumber( text, false );

	// ---- Damage, on the host

	bool Component.IDamageable.OnTraceAttack( in DamageInfo hit )
	{
		// The engine then calls OnDamage itself
		return false;
	}

	/// <summary>
	/// Damage from anything. A Doom 3 damageDef (<see cref="Doom3Damage.Of"/>) is taken as the game takes it; Sandbox's own
	/// damage takes its amount rounded up, an <c>explosion</c> being splash (a barrel goes off), and the engine's physics
	/// impacts not at all: the game's moveables take none from what they run into (their Collide deals damage, it doesn't
	/// take it).
	/// </summary>
	public void OnDamage( in DamageInfo info )
	{
		if ( !Doom3EntitySync.IsAuthority || Scene.IsEditor )
			return;
		if ( Doom3Damage.Of( info ) is { } def )
		{
			Damage( def.EntityPoints, def.HasRadius, info.Attacker );
			return;
		}
		if ( info.Tags.Has( "impact" ) )
			return;
		Damage( (int)MathF.Ceiling( MathF.Max( 0, info.Damage ) ), info.Tags.Has( "explosion" ), info.Attacker );
	}

	/// <summary>The game's Damage on this entity: <paramref name="points"/> of health, or a pending explosion for <paramref name="splash"/>.</summary>
	internal void Damage( int points, bool splash, GameObject attacker )
	{
		if ( !takesDamage || Entity is not { } e )
			return;
		if ( Explodes && splash && !e.IsHidden && !e.IsBound )
		{
			Doom3ScriptSystem.Get( Scene )?.Post( this, SplashDelay, Doom3PostedEvents.Explode );
			return;
		}
		if ( points == 0 )
			return;
		health -= points;
		if ( health <= 0 )
		{
			if ( health < -999 )
				health = -999;
			Killed( attacker );
		}
	}

	/// <summary>Killed by <paramref name="attacker"/> (or nothing).</summary>
	internal void Killed( GameObject attacker )
	{
		if ( Entity is not { } e )
			return;
		if ( Explodes )
			KilledBarrel( e, attacker );
		else
			KilledMoveable( e );
	}

	void KilledMoveable( Doom3Entity e )
	{
		if ( Atoi( Key( "unbindondeath" ) ) != 0 && e.IsBound )
			e.Unbind();
		var broken = Key( "broken" );
		if ( !string.IsNullOrEmpty( broken ) )
			Doom3Spawner.Get( Scene )?.SetModel( e, broken );
		else if ( Atoi( Key( "explode" ) ) != 0 )
			Doom3ScriptSystem.Get( Scene )?.Post( e, ExplodeRemoveDelay, Doom3PostedEvents.ImmediateRemove );
		SetPhase( Phase.Exploding );
		e.ActivateTargets( GameObject );
		takesDamage = false;
	}

	void KilledBarrel( Doom3Entity e, GameObject attacker )
	{
		if ( e.IsHidden || phase is Phase.Exploding or Phase.Burning )
			return;
		var scripts = Doom3ScriptSystem.Get( Scene );
		float burn = Atof( Key( "burn" ) );
		if ( burn > 0 && phase == Phase.Normal )
		{
			SetPhase( Phase.Burning );
			scripts?.Post( this, burn, Doom3PostedEvents.Explode );
			if ( Key( "snd_burn" ) is { Length: > 0 } burnSound )
				BroadcastSound( e.Mount, burnSound, WorldPosition );
			return;
		}
		SetPhase( Phase.Exploding );
		var origin = WorldPosition;
		var center = GameObject.GetBounds().Center;
		Doom3EntitySync.Hide( e, true );
		// def_splash_damage, "damage_explosion" without the key, none when it's empty
		var splashName = Key( "def_splash_damage" ) ?? "damage_explosion";
		if ( e.Game is { } game && splashName.Length > 0 && WeaponDecls.ReadDamage( game.Decls, splashName ) is { } splash )
			Doom3Projectile.RadiusDamage( Scene, origin, splash, 1, attacker, GameObject, GameObject );
		Explode( e, origin, center );
		if ( scripts is not null )
		{
			scripts.CancelPosted( this, Doom3PostedEvents.Explode );
			scripts.Post( e, RemoveDelay, Doom3PostedEvents.ImmediateRemove );
		}
		if ( Atoi( Key( "triggerTargets" ) ) != 0 )
			e.ActivateTargets( GameObject );
	}

	/// <summary>The posted <c>&lt;explode&gt;</c>: an unburnt or burning barrel is killed with no attacker.</summary>
	internal void ExplodeEvent()
	{
		if ( phase is not (Phase.Normal or Phase.Burning) )
			return;
		phase = Phase.BurnExpired;
		Killed( null );
	}

	/// <summary>Activated: a barrel is killed by its activator; a moveable's activation is <see cref="Doom3Entity.Activate(GameObject)"/>'s.</summary>
	internal void Activated( GameObject activator ) => Killed( activator );

	/// <summary>Explode (0x10058c30) and the debris, for every machine.</summary>
	void Explode( Doom3Entity e, Vector3 origin, Vector3 center )
	{
		var debris = new List<string>();
		var axes = new List<Rotation>();
		// For each def_debris* key: along the barrel's left, given a random sideways part (crandom * 4 each way), as axes
		// with that as forward (idVec3::ToMat3).
		var random = System.Random.Shared;
		var left = WorldRotation.Left;
		foreach ( var name in DebrisNames( e ) )
		{
			debris.Add( name );
			var dir = new Vector3( left.x + random.Float( -1, 1 ) * 4, left.y + random.Float( -1, 1 ) * 4, left.z ).Normal;
			axes.Add( Rotation.LookAt( dir, Vector3.Up ) );
		}
		BroadcastExploded( e.Mount, Key( "snd_explode" ), Key( "model_detonate" ), Key( "mtr_lightexplode" ), Atof( Key( "light_radius" ) ),
			origin, center, random.Next( 90 ), debris.ToArray(), axes.ToArray() );
		// model_damage: what's left (no def has one)
		if ( Key( "model_damage" ) is { Length: > 0 } damaged )
		{
			Doom3Spawner.Get( Scene )?.SetModel( e, damaged );
			Doom3EntitySync.Hide( e, false );
		}
	}

	/// <summary>The debris defs, in key order: the map's keys, then the entityDef's.</summary>
	static IEnumerable<string> DebrisNames( Doom3Entity e )
	{
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (key, value) in e.Keys ?? [] )
			if ( key.StartsWith( "def_debris", StringComparison.OrdinalIgnoreCase ) && seen.Add( key ) && value is { Length: > 0 } )
				yield return value;
		var decls = e.Game?.Decls;
		if ( decls is null || e.Key( "classname" ) is not { } classname || decls.Entities.GetValueOrDefault( classname.ToLowerInvariant() ) is not { } def )
			yield break;
		foreach ( var key in decls.KeysOf( def ) )
			if ( key.StartsWith( "def_debris", StringComparison.OrdinalIgnoreCase ) && seen.Add( key ) && decls.ValueOf( def, key ) is { Length: > 0 } value )
				yield return value;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastSound( string mount, string shader, Vector3 position )
	{
		if ( !Application.IsDedicatedServer && (Sandbox.Mounting.Directory.Get( mount ) as IdTech4Mount)?.FindSound( shader ) is { } sound )
			Sound.Play( sound, position );
	}

	/// <summary>
	/// What every machine sees of an explosion (Explode, 0x10058c30, and Killed's debris): <c>snd_explode</c>;
	/// <c>model_detonate</c>'s particles at the middle of the barrel, unturned, parm 5 a random 0..89, until the barrel goes
	/// (5 s); a light of <c>mtr_lightexplode</c> and <c>light_radius</c> 128 above its origin, parms 0 to 3 at 2, for
	/// <see cref="LightTime"/> (AddLight 0x10058ad0, Think 0x100586c0); and the debris. <c>mtr_burnmark</c>'s decal isn't
	/// made: the mount has no decals yet.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastExploded( string mount, string sound, string particle, string light, float lightRadius, Vector3 origin, Vector3 center,
		int diversity, string[] debris, Rotation[] axes )
	{
		var scene = Sandbox.Game.ActiveScene;
		if ( Application.IsDedicatedServer || scene is null || Sandbox.Mounting.Directory.Get( mount ) is not IdTech4Mount game )
			return;
		if ( !string.IsNullOrEmpty( sound ) && game.FindSound( sound ) is { } played )
			Sound.Play( played, origin );
		if ( !string.IsNullOrEmpty( particle ) )
			Doom3Projectile.ShowDetonation( scene, mount, particle, center, Rotation.Identity, diversity, (float)RemoveDelay );
		if ( !string.IsNullOrEmpty( light ) && lightRadius > 0 )
		{
			var go = new GameObject( true, "barrel explosion light" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.WorldPosition = origin + Vector3.Up * 128;
			go.AddComponent<Doom3BarrelEffect>().Light( game, light, lightRadius );
		}
		var brass = Doom3BrassSystem.Get( scene );
		for ( int i = 0; i < (debris?.Length ?? 0) && i < (axes?.Length ?? 0); i++ )
			brass?.Launch( game, mount, WeaponDecls.ReadDebris( game.Decls, debris[i] ), origin, axes[i] );
	}

	// ---- Collide, on the host

	void Component.ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( !canDamage || !Doom3EntitySync.IsAuthority || Scene.IsEditor || Entity is not { } e || e.Game is not { } game )
			return;
		double now = Time.NowDouble;
		if ( now <= nextDamageTime || Key( "def_damage" ) is not { Length: > 0 } defName )
			return;
		var other = collision.Other.GameObject;
		var target = other?.GetComponentInParent<Component.IDamageable>();
		if ( target is null || target == this )
			return;
		bool roe = e.Mount == "d3xp";
		float min = Atof( Key( "minDamageVelocity" ) ?? (roe ? "300" : "100") );
		float max = Atof( Key( "maxDamageVelocity" ) ?? (roe ? "700" : "200") );
		float v = MathF.Abs( collision.Contact.NormalSpeed );
		if ( v <= min || WeaponDecls.ReadDamage( game.Decls, defName ) is not { } def )
			return;
		float scale = v > max ? 1 : MathF.Sqrt( (v - min) / (max - min) );
		var velocity = collision.Self.Body?.Velocity ?? Vector3.Zero;
		Hit( target, def, scale, velocity.Normal, collision.Contact.Point );
		nextDamageTime = now + 1;
	}

	/// <summary>Collide's damage to what it hit: from the world (no attacker), along its own velocity.</summary>
	void Hit( Component.IDamageable target, DamageDescription def, float scale, Vector3 direction, Vector3 point )
	{
		var hit = (target as Component)?.GameObject;
		if ( target is Doom3Damageable other )
		{
			other.Damage( def.EntityPoints, def.HasRadius, null );
			return;
		}
		var player = Doom3Vitals.PlayerOf( hit );
		if ( player.IsValid() )
			Doom3Projectile.Knockback( player, direction, def, false );
		float amount = Doom3Vitals.Amount( hit, def, scale, true, false );
		if ( amount <= 0 )
			return;
		var info = new DamageInfo( amount, null, GameObject ) { Position = point, Normal = -direction };
		using ( Doom3Damage.Using( def ) )
			target.OnDamage( info );
	}

	// ---- What every machine sees

	/// <summary>Sets the phase on the host and has clients follow it.</summary>
	void SetPhase( Phase value )
	{
		phase = value;
		ApplyPhase( value );
		if ( Entity is { } e )
			Doom3EntitySync.Get( Scene )?.DamageChanged( e, (byte)value );
	}

	/// <summary>
	/// What a phase looks like, on every machine: a burning barrel has its fire (<c>model_burn</c>'s particles, parm 5 at 1,
	/// following the middle of the barrel: AddParticles 0x10058930, Think); a killed moveable has let go of its first GUI
	/// (renderEntity.gui[0] = NULL).
	/// </summary>
	internal void ApplyPhase( Phase value )
	{
		phase = value;
		if ( value != Phase.Burning && fire.IsValid() )
		{
			fire.Destroy();
			fire = null;
		}
		if ( Application.IsDedicatedServer || Entity is not { } e )
			return;
		if ( Explodes )
		{
			if ( value == Phase.Burning && !fire.IsValid() && Key( "model_burn" ) is { Length: > 0 } burn )
			{
				fire = new GameObject( true, $"barrel fire {burn}" ) { NetworkMode = NetworkMode.Never };
				fire.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				fire.WorldPosition = GameObject.GetBounds().Center;
				var particles = fire.AddComponent<Doom3Particles>();
				particles.Mount = e.Mount;
				particles.Particle = burn;
				particles.TimeOffset = -(float)Time.NowDouble;
				particles.Diversity = 1;
				fire.AddComponent<Doom3BarrelEffect>().Follow( GameObject );
			}
			return;
		}
		if ( value == Phase.Exploding )
			foreach ( var gui in GameObject.Components.GetAll<Doom3Gui>( FindMode.EverythingInDescendants ) )
				if ( gui.Slot == 1 && gui.GameObject.Parent?.Components.GetInAncestorsOrSelf<Doom3Entity>() == e )
					gui.GameObject.Enabled = false;
	}

	// ---- Saves

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		// As the difference from its spawn
		int lost = state.Value( "lost", SpawnHealth - health );
		bool off = state.Value( "off", !takesDamage );
		bool damageOff = state.Value( "damageOff", canDamage != SpawnCanDamage );
		int saved = state.Value( "phase", (int)phase );
		bool moved = state.Value( "letGo", letGo );
		if ( !state.IsReading )
			return;
		if ( moved && Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is { } body )
			LetMove( body );
		health = SpawnHealth - lost;
		takesDamage = !off;
		canDamage = damageOff ? !SpawnCanDamage : SpawnCanDamage;
		SetPhase( (Phase)saved );
	}
}

/// <summary>A barrel's explosion light or its fire, on one machine (see <see cref="Doom3Damageable"/>).</summary>
public sealed class Doom3BarrelEffect : Component
{
	static readonly ProfileScope ScopeUpdate = new( "Doom3BarrelEffect.Update" );

	GameObject follow;
	PointLight light;
	Doom3LightRecord record;
	MaterialStage stage;
	readonly List<Resource> images = [];
	readonly float[] parms = new float[Expression.ParmCount];
	double endsAt;

	/// <summary>Stay at the middle of <paramref name="target"/>, unturned, while it's there.</summary>
	internal void Follow( GameObject target ) => follow = target;

	/// <summary>A light of the material for <see cref="Doom3Damageable.LightTime"/>, parms 0 to 3 at 2.</summary>
	internal void Light( IdTech4Mount game, string shader, float radius )
	{
		(light, record, stage) = Doom3Projectile.MaterialLight( game, GameObject, shader, radius, images );
		parms[0] = parms[1] = parms[2] = parms[3] = 2;
		endsAt = Time.NowDouble + Doom3Damageable.LightTime;
		Doom3Projectile.DrawMaterialLight( Scene, light, record, stage, parms );
	}

	protected override void OnUpdate()
	{
		using var _ = ScopeUpdate.Start();
		if ( light.IsValid() )
		{
			if ( Time.NowDouble >= endsAt )
			{
				GameObject.Destroy();
				return;
			}
			Doom3Projectile.DrawMaterialLight( Scene, light, record, stage, parms );
		}
		if ( follow is not null )
		{
			if ( !follow.IsValid() )
			{
				GameObject.Destroy();
				return;
			}
			WorldPosition = follow.GetBounds().Center;
		}
	}
}
