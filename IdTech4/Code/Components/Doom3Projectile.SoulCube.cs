using IdTech4.Formats;
using Sandbox.Npcs;

namespace IdTech4;

/// <summary>
/// The soul cube's projectile, <c>projectile_soulblast</c>, an idSoulCubeMissile (an idGuidedProjectile), flown on the host
/// as base gamex86.dll flies it; everyone else sees it where the host has it (its synced transform).
/// </summary>
/// <remarks>
/// <para>Launch (0x1008E8C0): it starts <c>launchDist</c> on along the shot plus <c>launchOffset</c> (default "0 0 -4"); the
/// guided launch (0x1008E390) finds its enemy; with an enemy that's an actor it seeks that, else the point 256 units on from
/// the muzzle; its speed is |<c>startingVelocity</c>| (default "15 0 0") along the shot. dhewm3's trace of a shot with
/// nothing to seek: it starts eye + 32 along the view, 2 down, goes 256 on, turns (16.67° a tic), comes back to the eye,
/// plays <c>snd_return</c>, hides and is removed 2 s later. It goes through the floor (shot 30° down: z −41), so it collides
/// with nothing here either.</para>
/// <para>Each tic (Think 0x1008BBD0, the guided Think 0x1008B3F0): unless it has killed, its speed is
/// |start + (end + start) · pct| with pct the time since launch over <c>accelTime</c> (the dll adds, so 250 + 950 · pct for the
/// cube: dhewm3 +316.7 units/s each second); it steers toward what it seeks: the angles to it from its nose (10 units along
/// its axis' x, which is the flight's down, so it climbs ~3° to a point level with its start), each turned at most
/// <c>turn_max</c>/60 a tic, plus a random wobble (<c>random</c>, 0 for the cube) every 200 ms scaled by distance over
/// <c>clamp_dist</c>; then it moves. Within 32 of what it seeks: on its way back, <c>snd_return</c>, hidden, removed 2 s on;
/// else KillTarget (0x1008B940).</para>
/// <para>KillTarget: speed × 0.65, on its way back from then; with an actor as its enemy, the smoke of the kill
/// (<c>smoke_kill</c>) for 1.5 s at its centre, the enemy's health given to the owner's health pool (unless the enemy is a
/// <c>boss</c>; see <see cref="Doom3SoulCube"/>), <c>def_damage</c> to the enemy and <c>snd_explode</c>.</para>
/// <para>Actors are Doom 3's monsters, of the other side by their team, and the engine's other NPCs, which are taken for enemies
/// by whether they're hostile (<see cref="IsActor"/>, <see cref="IsEnemyOf"/>, <see cref="EnemyWithMostHealth"/>).</para>
/// </remarks>
public sealed partial class Doom3Projectile
{
	/// <summary>Its guided flight, on the host only.</summary>
	sealed class SoulFlight
	{
		public GameObject Enemy;
		public Vector3? Destination;
		public Angles Angles;
		public float Speed;
		public Vector3 StartVelocity, EndVelocity;
		public float AccelTime, TurnMax, ClampDistance;
		public Vector3 RandomScale;
		public Angles RandomAngles;
		public double TimeMs, NextRandomMs;
		public double Accumulated;
		public bool KillPhase, ReturnPhase, Done;
	}

	SoulFlight soul;

	const float Tic = 1f / 60;

	internal static bool IsSoulCube( ProjectileDescription description ) => description?.SpawnClass == "idSoulCubeMissile";

	/// <summary>
	/// Whether <paramref name="owner"/>'s soul cube is out: launched and not yet back. The game's player keeps a handle to it,
	/// set at the launch (gamex86.dll 0x1008EC3C) and cleared when it gets back and hides (0x1008BF0D, with its removal 2 s
	/// later), and refuses the soul cube as its next weapon while it's set (idPlayer::UpdateWeapon 0x10079DAD). Seen the same on
	/// every machine: the projectile is networked and its return is broadcast.
	/// </summary>
	internal static bool SoulCubeOut( Scene scene, GameObject owner ) =>
		owner.IsValid() && scene.GetAllComponents<Doom3Projectile>().Any( x => x.Attacker == owner && !x.exploded && !x.Gone && IsSoulCube( x.Description ) );

	static readonly Sandbox.Diagnostics.ProfileScope ScopeSoul = new( "Doom3Projectile.SoulCube" );

	/// <summary>Where it starts for a launch from <paramref name="origin"/> along <paramref name="direction"/> (0x1008E8CB..0x1008E946).</summary>
	internal static Vector3 SoulCubeStart( ProjectileDescription description, Vector3 origin, Vector3 direction ) =>
		origin + direction * description.ArgFloat( "launchDist", 0 ) + description.ArgVector( "launchOffset", "0 0 -4" );

	/// <summary>The soul cube's launch, on the host (see the remarks).</summary>
	void LaunchSoulCube( ProjectileDescription description, Vector3 origin, Vector3 direction )
	{
		WorldPosition = SoulCubeStart( description, origin, direction );
		LaunchOrigin = WorldPosition;
		var flight = new SoulFlight
		{
			RandomScale = description.ArgVector( "random", "15 15 0" ),
			TurnMax = description.ArgFloat( "turn_max", 180 ) / 60,
			ClampDistance = description.ArgFloat( "clamp_dist", 256 ),
			StartVelocity = description.ArgVector( "startingVelocity", "15 0 0" ),
			EndVelocity = description.ArgVector( "endingVelocity", "1500 0 0" ),
			AccelTime = description.ArgFloat( "accelTime", 0 ),
		};
		flight.Enemy = FindEnemy( origin, direction );
		// 0x1008E9F5..0x1008EA48: an actor to seek, else the point 256 on from where it was launched
		if ( !IsActor( flight.Enemy ) )
			flight.Destination = origin + direction * 256;
		var forward = (Velocity.Length > 0.0001f ? Velocity : direction).Normal;
		flight.Angles = Rotation.LookAt( forward ).Angles();
		flight.Speed = flight.StartVelocity.Length;
		Velocity = forward * flight.Speed;
		LaunchVelocity = Velocity;
		WorldRotation = Rotation.From( flight.Angles );
		soul = flight;
	}

	/// <summary>
	/// The guided launch's enemy (0x1008E390): what the owner looks at within 1000 units if it's an actor of another side,
	/// else the actor with the most health among those after the owner (EnemyWithMostHealth 0x100104F0).
	/// </summary>
	GameObject FindEnemy( Vector3 origin, Vector3 direction )
	{
		var eye = Attacker?.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants ) is { } player ? player.EyePosition : origin;
		var trace = Scene.Trace.Ray( eye, eye + direction * 1000 ).IgnoreGameObjectHierarchy( GameObject );
		if ( Attacker.IsValid() )
			trace = trace.IgnoreGameObjectHierarchy( Attacker );
		var tr = Hit( Scene, trace );
		var looked = tr.Hit ? tr.GameObject?.Components.GetInAncestorsOrSelf<BaseNpc>()?.GameObject : null;
		if ( IsActor( looked ) && IsEnemyOf( looked, Attacker ) )
			return looked;
		return EnemyWithMostHealth( Scene, Attacker );
	}

	/// <summary>Whether something is an actor (idActor) that's alive and there: a monster of a map may be hidden.</summary>
	static bool IsActor( GameObject go ) => go.IsValid() && go.Components.Get<BaseNpc>() is { Health: > 0 } && go.Components.Get<Doom3Entity>() is not { IsHidden: true };

	/// <summary>Whether an actor is on another side than the player who owns the cube: by the game's team, or for the engine's NPCs by their being hostile.</summary>
	static bool IsEnemyOf( GameObject actor, GameObject owner ) =>
		actor.Components.Get<Doom3Actor>() is { } monster ? monster.Team != 0
		: actor.Components.Get<BaseNpc>() is { } npc && owner.IsValid() && npc.GetDisposition( owner ) == Disposition.Hostile;

	/// <summary>
	/// EnemyWithMostHealth (0x100104F0): of the actors whose enemy the owner is (its enemy list), the one with the most health.
	/// The engine's NPCs have no such list: those hostile to the owner that see it.
	/// </summary>
	static GameObject EnemyWithMostHealth( Scene scene, GameObject owner )
	{
		if ( !owner.IsValid() )
			return null;
		GameObject best = null;
		float most = 0;
		foreach ( var npc in scene.GetAllComponents<BaseNpc>() )
		{
			if ( npc.Health <= most || !IsActor( npc.GameObject ) || !IsEnemyOf( npc.GameObject, owner ) )
				continue;
			if ( npc.Components.Get<Doom3Actor>() is { } monster )
			{
				if ( !IsAttacker( Doom3EntityEvents.ObjectOf( monster.Enemy ), owner ) )
					continue;
			}
			else if ( npc.Senses is { } senses && !senses.VisibleHostiles.Any( x => x == owner || x.IsDescendant( owner ) || owner.IsDescendant( x ) ) )
				continue;
			best = npc.GameObject;
			most = npc.Health;
		}
		return best;
	}

	/// <summary>
	/// The guided GetSeekPos (0x1008B2D0) for an enemy: an actor's eye 12 units down; anything else its origin.
	/// </summary>
	static Vector3 SeekPoint( GameObject enemy ) =>
		enemy.Components.Get<BaseNpc>() is { } npc ? npc.EyePosition + Vector3.Down * 12 : enemy.WorldPosition;

	/// <summary>
	/// GetSeekPos (0x1008BF50): on the way back, the owner's eye; else the point it was sent to; else the enemy; with none,
	/// twice its velocity on from where it is (so it flies on until its fuse).
	/// </summary>
	Vector3 SoulSeekPosition( SoulFlight flight )
	{
		if ( flight.ReturnPhase && Attacker.IsValid() )
			return Attacker.Components.Get<PlayerController>( FindMode.EverythingInSelfAndDescendants ) is { } player ? player.EyePosition : Attacker.WorldPosition;
		if ( flight.Destination is { } destination )
			return destination;
		if ( flight.Enemy.IsValid() )
			return SeekPoint( flight.Enemy );
		return WorldPosition + Velocity * 2;
	}

	/// <summary>Its game frames since the last fixed update, each a tic as the game's Think.</summary>
	void FlySoulCube( ProjectileDescription description )
	{
		var flight = soul;
		if ( flight.Done )
			return;
		using var _ = ScopeSoul.Start();
		flight.Accumulated += Time.Delta;
		while ( flight.Accumulated >= Tic && !flight.Done )
		{
			flight.Accumulated -= Tic;
			flight.TimeMs += 1000.0 / 60;
			SoulTic( description, flight );
		}
	}

	void SoulTic( ProjectileDescription description, SoulFlight flight )
	{
		// Think 0x1008BC78..: the speed ramp, unless it has killed
		if ( !flight.KillPhase && flight.AccelTime != 0 && flight.TimeMs < flight.AccelTime * 1000 )
		{
			float pct = (float)(flight.TimeMs / (flight.AccelTime * 1000));
			flight.Speed = (flight.StartVelocity + (flight.EndVelocity + flight.StartVelocity) * pct).Length;
		}

		// The guided Think: steer toward what it seeks from its nose, at most turn_max a tic
		var seek = SoulSeekPosition( flight );
		if ( flight.TimeMs >= flight.NextRandomMs )
		{
			flight.NextRandomMs = flight.TimeMs + 200;
			flight.RandomAngles = new Angles( System.Random.Shared.Float( -1, 1 ) * flight.RandomScale.x, System.Random.Shared.Float( -1, 1 ) * flight.RandomScale.y, System.Random.Shared.Float( -1, 1 ) * flight.RandomScale.z );
		}
		// Its axis' x is the flight's down (the projectile axis, see ClipAxes)
		var down = Rotation.From( flight.Angles ) * Rotation.FromPitch( 90 );
		var nose = WorldPosition + down.Forward * 10;
		var toSeek = seek - nose;
		float distance = toSeek.Length;
		var wanted = Rotation.LookAt( toSeek.Length > 0.0001f ? toSeek : down.Forward ).Angles();
		float frac = flight.ClampDistance > 0 ? MathF.Min( distance / flight.ClampDistance, 1 ) : 1;
		float Turn( float target, float current, float random ) =>
			Math.Clamp( Normalize180( target - current + random * frac ), -flight.TurnMax, flight.TurnMax );
		var a = flight.Angles;
		flight.Angles = new Angles( a.pitch + Turn( wanted.pitch, a.pitch, flight.RandomAngles.pitch ), a.yaw + Turn( wanted.yaw, a.yaw, flight.RandomAngles.yaw ), a.roll + Turn( 0, a.roll, flight.RandomAngles.roll ) );
		var rotation = Rotation.From( flight.Angles );
		Velocity = rotation.Forward * flight.Speed;
		WorldRotation = rotation;
		WorldPosition += Velocity * Tic;

		// Think, after the move: within 32 of what it seeks
		if ( (SoulSeekPosition( flight ) - WorldPosition).Length >= 32 )
			return;
		if ( flight.ReturnPhase )
		{
			flight.Done = true;
			BroadcastSoulReturn( description.Sounds.GetValueOrDefault( "snd_return" ), WorldPosition );
			Invoke( 2, GameObject.Destroy );
		}
		else if ( !flight.KillPhase )
		{
			KillTarget( description, flight );
		}
	}

	/// <summary>A sound where something is, for everyone (the soul cube's ready sound on its owner).</summary>
	internal static void PlayAt( string mount, string shader, Vector3 position ) => BroadcastImpactSound( mount, shader, position );

	/// <summary>idAngles::Normalize180: into (−180, 180], 180 staying 180.</summary>
	static float Normalize180( float angle )
	{
		angle %= 360;
		if ( angle < 0 )
			angle += 360;
		return angle > 180 ? angle - 360 : angle;
	}

	/// <summary>KillTarget (0x1008B940), on the host.</summary>
	void KillTarget( ProjectileDescription description, SoulFlight flight )
	{
		flight.Speed *= 0.65f;
		flight.KillPhase = false;
		flight.ReturnPhase = true;
		var enemy = flight.Enemy;
		if ( !IsActor( enemy ) )
			return;
		flight.KillPhase = true;
		var center = enemy.GetBounds().Center;
		if ( description.Effects.GetValueOrDefault( "smoke_kill" ) is { } smoke )
			BroadcastDetonation( Mount, smoke, center, Rotation.Identity, System.Random.Shared.Float( -1, 1 ), 1.5f );
		var target = enemy.Components.Get<IDamageable>();
		float health = target?.Health ?? 0;
		bool boss = enemy.Components.Get<Doom3Entity>() is { } entity && Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "boss" ), false ) != 0;
		if ( health > 0 && !boss )
			Doom3SoulCube.GiveHealthPool( Attacker, health, Mount );
		if ( target is not null && description.Damage is { } damage )
		{
			var direction = Velocity.Length > 0.0001f ? Velocity.Normal : WorldRotation.Forward;
			var info = new DamageInfo( damage.Damage * DamagePower, Attacker, Weapon )
			{
				Origin = WorldPosition,
				Position = center,
				Normal = -direction,
				Impulse = direction * damage.Push * DirectPushScale,
			};
			info.Tags.Add( "projectile" );
			info.Tags.Add( Doom3SoulCube.DamageTag );
			target.OnDamage( info );
		}
		if ( description.Sounds.GetValueOrDefault( "snd_explode" ) is { } explode )
			BroadcastSound( explode, WorldPosition );
	}

	/// <summary>Back at the owner: its flying sound stops, <c>snd_return</c> is played and it's hidden (0x1008BE0F..), everywhere.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void BroadcastSoulReturn( string sound, Vector3 position )
	{
		exploded = true;
		if ( !IsProxy )
			Gone = true;
		if ( fly.IsValid() )
			fly.Stop();
		if ( model.IsValid() )
			model.GameObject.Enabled = false;
		if ( light.IsValid() )
			light.Enabled = false;
		if ( !Application.IsDedicatedServer && Game?.FindSound( sound ) is { } shader )
			Sound.Play( shader, position );
	}
}
