using IdTech4.Formats;
using Sandbox.Diagnostics;
using Sandbox.Npcs;

namespace IdTech4;

// Projectiles that steer (idGuidedProjectile in base gamex86.dll: the revenant's rocket) and those that can be shot down
// (any with health), on the host.
public sealed partial class Doom3Projectile
{
	/// <summary>What a guided projectile steers by, a tic at a time (Think, 0x1008b3f0).</summary>
	class Guidance
	{
		public GameObject Enemy;
		public Angles Angles;
		public float Speed;
		public float TurnMax, ClampDistance;
		public Vector3 RandomScale;
		public Angles RandomAngles;
		public double TimeMs, NextRandomMs;
		public double Accumulated;

		/// <summary>How near to what it seeks it stops steering and flies on faster (<c>burstMode</c>), or 0.</summary>
		public float BurstDistance;
		public float BurstVelocity;

		/// <summary>Whether it has: from then on it flies straight.</summary>
		public bool Burst;

		/// <summary>0x1008e746..0x1008e87f</summary>
		public Guidance( ProjectileDescription description )
		{
			RandomScale = description.ArgVector( "random", "15 15 0" );
			TurnMax = description.ArgFloat( "turn_max", 180 ) / 60;
			ClampDistance = description.ArgFloat( "clamp_dist", 256 );
			if ( description.ArgFloat( "burstMode", 0 ) != 0 )
				BurstDistance = description.ArgFloat( "burstDist", 64 );
			BurstVelocity = description.ArgFloat( "burstVelocity", 1.25f );
		}
	}

	Guidance guided;

	static readonly ProfileScope ScopeGuided = new( "Doom3Projectile.Guided" );

	/// <summary>The tag of what others can shoot down, on its hitbox alone.</summary>
	const string ShotTag = "doom3missile";

	/// <summary>Those that can be shot down and are in the air, on this machine.</summary>
	static readonly List<Doom3Projectile> shootable = [];

	/// <summary>What it's hit by, on every machine: a client's own shot is traced there.</summary>
	ManualHitbox hitbox;

	static bool IsGuided( ProjectileDescription description ) => description?.SpawnClass == "idGuidedProjectile";

	/// <summary>
	/// The launch (0x1008e390): it goes for whom the monster that launched it has as its enemy then, or for a player's what
	/// they look at (<see cref="FindEnemy"/>).
	/// </summary>
	void LaunchGuided( ProjectileDescription description, Vector3 origin, Vector3 direction )
	{
		guided = new Guidance( description )
		{
			Enemy = Attacker?.Components.Get<Doom3Actor>() is { } monster ? Doom3EntityEvents.ObjectOf( monster.Enemy ) : FindEnemy( origin, direction ),
			Angles = Rotation.LookAt( Velocity.Length > 0.0001f ? Velocity : direction ).Angles(),
			Speed = Velocity.Length,
		};
	}

	/// <summary>Its tics since the last fixed update: it steers, moves and hits something in each, as the game's.</summary>
	void FlyGuided( ProjectileDescription description )
	{
		using var _ = ScopeGuided.Start();
		guided.Accumulated += Time.Delta;
		while ( guided.Accumulated >= Tic && !exploded )
		{
			guided.Accumulated -= Tic;
			if ( !guided.Burst )
			{
				// GetSeekPos (0x1008b2d0): with nobody to seek, on from where it is
				float distance = Steer( guided, guided.Enemy.IsValid() ? SeekPoint( guided.Enemy ) : WorldPosition + Velocity * 2 );
				WorldRotation = Rotation.From( guided.Angles );
				Velocity = WorldRotation.Forward * guided.Speed;
				if ( guided.Burst = distance < guided.BurstDistance )
					Velocity *= guided.BurstVelocity;
			}
			guided.TimeMs += 1000.0 / 60;
			Move( description, Velocity, WorldPosition + Velocity * Tic );
		}
	}

	/// <summary>
	/// The guided Think (0x1008b3f0): steer toward a place from its nose, at most <c>turn_max</c> a tic about each angle, with
	/// a random way off it that changes every 200 ms and is less the nearer it is.
	/// </summary>
	/// <returns>How far its nose is from there.</returns>
	float Steer( Guidance flight, Vector3 seek )
	{
		if ( flight.TimeMs >= flight.NextRandomMs )
		{
			flight.NextRandomMs = flight.TimeMs + 200;
			var random = System.Random.Shared;
			flight.RandomAngles = new Angles( random.Float( -1, 1 ) * flight.RandomScale.x, random.Float( -1, 1 ) * flight.RandomScale.y, random.Float( -1, 1 ) * flight.RandomScale.z );
		}
		// Its axis' x is the flight's down (the projectile axis, see ClipAxes)
		var down = Rotation.From( flight.Angles ) * Rotation.FromPitch( 90 );
		var toSeek = seek - (WorldPosition + down.Forward * 10);
		float distance = toSeek.Length;
		var wanted = Rotation.LookAt( distance > 0.0001f ? toSeek : down.Forward ).Angles();
		float frac = flight.ClampDistance > 0 ? MathF.Min( distance / flight.ClampDistance, 1 ) : 1;
		float Turn( float target, float current, float random ) =>
			Math.Clamp( Normalize180( target - current + random * frac ), -flight.TurnMax, flight.TurnMax );
		var a = flight.Angles;
		flight.Angles = new Angles( a.pitch + Turn( wanted.pitch, a.pitch, flight.RandomAngles.pitch ), a.yaw + Turn( wanted.yaw, a.yaw, flight.RandomAngles.yaw ), a.roll + Turn( 0, a.roll, flight.RandomAngles.roll ) );
		return distance;
	}

	/// <summary>
	/// One with <c>health</c> takes damage (idProjectile::Launch, 0x10089ef5; <see cref="Doom3ProjectileHealth"/>) and is in
	/// the way of shots, bullets being projectiles as well (contents 0x200, which is in what they're clipped against, 0xa01).
	/// Here that's a hitbox, which only what looks for those meets: Sandbox's weapons and the game's own projectiles in flight.
	/// </summary>
	void MakeShootable( ProjectileDescription description )
	{
		if ( Components.Get<Doom3ProjectileHealth>() is null )
			return;
		var go = new GameObject( GameObject, false, "hitbox" ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.LocalRotation = Rotation.FromPitch( 90 );
		go.Tags.Add( ShotTag );
		hitbox = go.AddComponent<ManualHitbox>();
		hitbox.Shape = ManualHitbox.HitboxShape.Box;
		hitbox.CenterA = description.Clip.Center;
		hitbox.CenterB = description.Clip.Size;
		hitbox.Target = GameObject;
		go.Enabled = true;
		shootable.Add( this );
	}

	void RemoveShootable()
	{
		if ( !shootable.Remove( this ) || !hitbox.IsValid() )
			return;
		hitbox.GameObject.Destroy();
	}

	/// <summary>
	/// Shot down (Killed, 0x1008f8c0): it goes off where it is with <c>detonate_on_death</c>, which hurts whoever's near, else
	/// it's gone.
	/// </summary>
	internal void ShotDown()
	{
		if ( IsProxy || exploded || Description is not { } description )
			return;
		if ( description.ArgFloat( "detonate_on_death", 0 ) != 0 )
			Explode( WorldPosition, Vector3.Up, null, null );
		else
			GameObject.Destroy();
	}

	/// <summary>A sweep that goes past others by whoever launched this: a volley doesn't meet itself.</summary>
	SceneTrace PastOwn( SceneTrace sweep )
	{
		foreach ( var other in shootable )
		{
			if ( other != this && other.IsValid() && other.Attacker == Attacker )
				sweep = sweep.IgnoreGameObjectHierarchy( other.GameObject );
		}
		return sweep;
	}

	/// <summary>Splash damage to those in the air that can be shot down, as to anything else that takes damage.</summary>
	static void DamageShootable( Scene scene, Vector3 origin, DamageDescription splash, float power, GameObject attacker, GameObject weapon )
	{
		for ( int i = shootable.Count - 1; i >= 0; i-- )
		{
			// One that goes off takes others with it
			if ( i >= shootable.Count || shootable[i] is not { } other || other.Scene != scene || other.exploded || other.IsCaught )
				continue;
			var at = other.WorldPosition;
			float distance = at.Distance( origin );
			if ( distance >= splash.Radius || scene.Trace.Ray( origin, at ).WithoutTags( sightPasses ).Run().Hit )
				continue;
			other.Components.Get<Doom3ProjectileHealth>()?.OnDamage( new DamageInfo( splash.Damage * power * (1 - distance / splash.Radius), attacker, weapon ) { Position = at, Origin = origin } );
		}
	}
}

/// <summary>
/// The <c>health</c> of a <see cref="Doom3Projectile"/> that can be shot down. A component of its own, on every machine, so that
/// one without health isn't taken for something that can be hurt.
/// </summary>
[Title( "Doom 3 Projectile Health" ), Category( "Doom 3" ), Icon( "favorite" )]
public sealed class Doom3ProjectileHealth : Component, Component.IDamageable
{
	/// <summary>What's left of it.</summary>
	[Sync( SyncFlags.FromHost )] public float Health { get; set; }

	public void OnDamage( in DamageInfo damage )
	{
		if ( IsProxy )
			return;
		Health -= damage.Damage;
		if ( Health <= 0 )
			Components.Get<Doom3Projectile>()?.ShotDown();
	}
}
