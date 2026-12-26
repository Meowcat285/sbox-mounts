using IdTech4.Formats;
using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// A <c>func_shockwave</c> (Resurrection of Evil's idShockwave, d3xp gamex86.dll 0x1005e7b0 and 0x1005e890): a sphere, or with
/// a <c>height</c> a flat ring, that grows for a while once it's activated. Loose things and bodies are thrown away from its
/// middle as it gets to them, and players whom its edge passes are hurt once. Nothing of it is seen: what is, is the fx's.
/// </summary>
/// <remarks>
/// On the host, which has the loose things and deals the damage. The game goes by where the things stand, not by their
/// nearest point, as this does. What thinks for itself and is alive isn't thrown (assumed: the game gives those it finds an
/// impulse too, which its monsters' own movement takes no notice of).
/// </remarks>
[Title( "Doom 3 Shockwave" ), Category( "Doom 3" ), Icon( "wifi_tethering" )]
public sealed class Doom3Shockwave : Component, IDoom3Activatable, IDoom3Physics, IDoom3Saved
{
	/// <summary>In milliseconds.</summary>
	[Property] public int Duration { get; set; } = 1000;
	[Property] public float StartSize { get; set; } = 8;
	[Property] public float EndSize { get; set; } = 512;

	/// <summary>How fast it throws things.</summary>
	[Property] public float Magnitude { get; set; } = 100;

	/// <summary>How high the ring is altogether; 0 for a sphere.</summary>
	[Property] public float Height { get; set; }

	/// <summary>How far in from its edge players are hurt.</summary>
	[Property] public float DamageSize { get; set; } = 20;
	[Property] public string DamageDef { get; set; }

	/// <summary>Whether it starts by itself.</summary>
	[Property] public bool StartsOn { get; set; }

	static readonly ProfileScope Scope = new( "Doom3Shockwave.Grow" );

	/// <summary>The game time it was activated at, or -1 while it isn't growing.</summary>
	int started = -1;
	float reached;

	/// <summary>Whom it has hurt since then.</summary>
	readonly HashSet<GameObject> hurt = [];
	readonly HashSet<Rigidbody> thrown = [];

	Doom3ScriptSystem Scripts => Doom3ScriptSystem.Get( Scene );
	Doom3Entity Entity => Components.Get<Doom3Entity>();

	protected override void OnEnabled() => Scripts?.AddPhysics( this );

	protected override void OnDisabled() => Scripts?.RemovePhysics( this );

	bool IDoom3Physics.RunsEverywhere => false;

	(Vector3 Position, Rotation Rotation)? IDoom3Physics.LocalAt( float time ) => null;

	string IDoom3Saved.StateName => "shockwave";

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		StartsOn = !state.Value( "started", !StartsOn );
		started = state.Value( "since", started + 1 ) - 1;
		reached = state.Value( "reached", reached );
	}

	public void Activate( GameObject activator )
	{
		if ( Doom3EntitySync.IsAuthority )
			Start( Scripts?.EventTime ?? 0 );
	}

	void Start( int time )
	{
		(started, reached) = (time, StartSize);
		hurt.Clear();
	}

	void IDoom3Physics.RunPhysics( int time )
	{
		if ( StartsOn )
		{
			StartsOn = false;
			Start( time );
		}
		if ( started < 0 || time <= started || Scripts is { IsHeld: true } )
			return;
		if ( time >= started + Duration )
		{
			started = -1;
			// The one of an fx is nobody's any more.
			if ( Entity is { IsSpawned: true } made )
				made.Remove();
			return;
		}
		using var _ = Scope.Start();
		float radius = MathX.Lerp( StartSize, EndSize, (time - started) / (float)Duration );
		var center = WorldPosition;
		var box = new BBox( center - radius, center + radius );
		if ( Height > 0 )
			box = new BBox( box.Mins.WithZ( center.z - Height / 2 ), box.Maxs.WithZ( center.z + Height / 2 ) );
		HurtPlayers( center, box, radius );
		Throw( center, box, radius );
		reached = radius;
	}

	void HurtPlayers( Vector3 center, BBox box, float radius )
	{
		if ( string.IsNullOrEmpty( DamageDef ) || Doom3Actors.Get( Scene ) is not { } actors || Entity?.Game is not { } game )
			return;
		foreach ( var player in actors.Players )
		{
			if ( !player.IsValid() || hurt.Contains( player.GameObject ) || !Doom3Actor.BoundsOf( player.GameObject ).Overlaps( box ) )
				continue;
			var away = player.WorldPosition - center;
			if ( away.Length > radius || away.Length <= radius - DamageSize || WeaponDecls.ReadDamage( game.Decls, DamageDef ) is not { } damage )
				continue;
			hurt.Add( player.GameObject );
			Doom3Projectile.Knockback( player, away.Normal, damage, false );
			float amount = Doom3Vitals.Amount( player.GameObject, damage, 1, true, false );
			if ( amount > 0 && player.GameObject.Components.Get<IDamageable>( FindMode.EverythingInSelfAndDescendants ) is { } damageable )
			{
				using ( Doom3Damage.Using( damage ) )
					damageable.OnDamage( new DamageInfo( amount, null, null ) { Origin = center, Position = player.WorldPosition } );
			}
			Doom3ViewKick.Hurt( player, null, damage, away.Normal );
		}
	}

	void Throw( Vector3 center, BBox box, float radius )
	{
		if ( Magnitude == 0 )
			return;
		thrown.Clear();
		foreach ( var go in Scene.FindInPhysics( box ) )
		{
			if ( go.Components.GetInAncestorsOrSelf<Rigidbody>() is not { IsProxy: false, MotionEnabled: true } body || !thrown.Add( body ) )
				continue;
			var away = body.WorldPosition - center;
			if ( away.Length > radius || away.Length <= reached || Doom3Entity.PlayerOf( body.GameObject ) is not null
				|| body.GameObject.Components.GetInAncestorsOrSelf<Sandbox.Npcs.BaseNpc>() is not null || !body.PhysicsBody.IsValid() )
				continue;
			// 0x1005eb50: a little up, from any point of it, and a body with a hundredth of the force.
			float speed = body.Components.GetInAncestorsOrSelf<ModelPhysics>() is null ? Magnitude : Magnitude * 0.01f;
			body.ApplyImpulseAt( body.PhysicsBody.GetBounds().RandomPointInside, away.WithZ( away.z + 4 ).Normal * speed * body.PhysicsBody.Mass );
		}
	}
}
