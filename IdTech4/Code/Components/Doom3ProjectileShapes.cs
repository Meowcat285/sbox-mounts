using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// The clip models of a scene's projectiles as bodies to sweep (<see cref="Doom3Projectile.Sweep"/>): one convex hull per
/// projectile def of the corners the game's trace model has (<see cref="ProjectileDescription.ClipCorners"/>; a 3-sided
/// cone for every player projectile but the grenade, which no round shape of s&amp;box's traces matches), kept in a physics
/// world of its own so that nothing in the scene touches or traces them. Only the hull's shape is used: the scene's world
/// is what's swept against.
/// </summary>
public sealed class Doom3ProjectileShapes : GameObjectSystem<Doom3ProjectileShapes>
{
	PhysicsWorld world;
	/// <summary>By description (not name), so another mount or a remount never gets a stale hull.</summary>
	readonly Dictionary<ProjectileDescription, PhysicsBody> bodies = new( ReferenceEqualityComparer.Instance );

	public Doom3ProjectileShapes( Scene scene ) : base( scene )
	{
	}

	/// <summary>The body whose hull is this projectile's clip model, made the first time; null for one without bounds.</summary>
	internal PhysicsBody Find( ProjectileDescription description )
	{
		if ( description is null || !description.HasClip )
			return null;
		if ( bodies.TryGetValue( description, out var body ) && body.IsValid() )
			return body;
		world ??= new PhysicsWorld();
		body = new PhysicsBody( world ) { BodyType = PhysicsBodyType.Keyframed, GravityEnabled = false };
		body.AddHullShape( Vector3.Zero, Rotation.Identity, description.ClipCorners() );
		bodies[description] = body;
		return body;
	}

	public override void Dispose()
	{
		foreach ( var body in bodies.Values )
		{
			if ( body.IsValid() )
				body.Remove();
		}
		bodies.Clear();
		world?.Delete();
		world = null;
		base.Dispose();
	}
}
