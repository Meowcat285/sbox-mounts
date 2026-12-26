using IdTech4.Scripting;
using Sandbox.Diagnostics;
using Sandbox.Npcs;

namespace IdTech4;

// What only the scripts of the bosses ask for, on the host: where their joints are, who stands in a box, whose they are,
// and the things that a Vagary throws (idAI and idAI_Vagary in base gamex86.dll).
public sealed partial class Doom3Actor
{
	static readonly ProfileScope ScopeChoose = new( "Doom3Actor.ChooseObjectToThrow" );

	/// <summary>Whose it is (<c>setOwner</c>, 0x1001f5d0): the two don't stop each other, as the guardian and what respawns its seekers.</summary>
	ScriptEntity owner;

	/// <summary>Until when it keeps the player it's after, as somebody has just told it where they are.</summary>
	int toldUntil;

	/// <summary>
	/// A seeker tells the guardian, which goes only by what they see, and the other seekers where the player it sees is
	/// (<c>sightEnemy</c>). The game has one player; here it may see another than they're after, and they go for that one
	/// if nobody sees theirs.
	/// </summary>
	void HearOfEnemy( Doom3Actor teller )
	{
		int now = Scripts.EventTime;
		if ( teller.enemy != enemy )
		{
			if ( now < toldUntil || SeesEnemy || Doom3Entity.PlayerOf( EnemyObject ) is null || Doom3Entity.PlayerOf( teller.EnemyObject ) is null )
				return;
			SetEnemy( teller.enemy );
		}
		toldUntil = now + 1000;
	}

	/// <summary>
	/// Whether it's so big that nobody runs into its box, nor it into anybody (<c>big_monster</c>, 0x100bdb19): one can stand
	/// between its legs, which are hit and push all the same.
	/// </summary>
	bool IsBig { get; set; }

	/// <summary>Whether what it's animated into goes out of its way (<c>af_push_moveables</c>).</summary>
	bool pushesWithBody;

	/// <summary>
	/// Whatever loose thing or player a part of its body touches is sent away from that part (PushWithAF, 0x100b36c0): the
	/// parts are its hitboxes here.
	/// </summary>
	void PushWithBody()
	{
		if ( !pushesWithBody )
			return;
		const float Speed = 100;
		pushed.Clear();
		foreach ( var go in Scene.FindInPhysics( Bounds ) )
			if ( LooseOf( go ) is { } loose && loose != GameObject && loose.Components.Get<BaseNpc>() is null )
				pushed.Add( loose );
		foreach ( var loose in pushed )
		{
			var box = BoundsOf( loose );
			var touch = Scene.Trace.Box( box.Size, box.Center, box.Center ).UseHitboxes().WithAnyTags( Tag ).Run();
			if ( !touch.Hit || !IsPartOf( touch.GameObject, GameObject ) || touch.Hitbox?.Bone?.Name is not { } part || !TryGetJoint( part, out var joint ) )
				continue;
			var away = (box.Center - joint.Position).Normal * Speed;
			if ( Doom3Entity.PlayerOf( loose ) is { } player )
				Doom3Projectile.Push( player, away );
			else if ( loose.Components.Get<Rigidbody>() is { IsProxy: false } body )
				body.Velocity = away;
		}
	}

	readonly HashSet<GameObject> pushed = [];

	bool TryCallBoss( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			case "setOwner":
				owner = c.Entity( 0 );
				return true;
			// Joints are numbered as the mesh has them, -1 for none.
			case "getJointHandle":
				c.Return( (float)JointNumber( c.String( 0 ) ) );
				return true;
			// 0x10020220
			case "getJointPos":
			{
				int number = (int)c.Float( 0 );
				var joints = bodyModel.Mesh.Joints;
				if ( number >= 0 && number < joints.Count && TryGetJointNow( joints[number].Name, out var joint ) )
					c.Return( joint.Position );
				else
				{
					Log.Warning( $"Doom 3: Joint # {number} out of range on entity '{Entity.EntityName}'" );
					c.Return( Vector3.Zero );
				}
				return true;
			}
			case "findActorsInBounds":
				c.Return( ActorIn( new BBox( c.Vector( 0 ), c.Vector( 1 ) ) ) );
				return true;
			case "vagary_ChooseObjectToThrow":
				c.Return( ChooseObjectToThrow( new BBox( c.Vector( 0 ), c.Vector( 1 ) ), c.Float( 2 ), c.Float( 3 ), c.Float( 4 ) )?.Script );
				return true;
			case "vagary_ThrowObjectAtEnemy":
				if ( c.Entity( 0 )?.Handler is Doom3Entity thrown && thrown.IsValid() )
					ThrowAtEnemy( thrown, c.Float( 1 ) );
				return true;

			// The box it stands with, wherever that is, not its model's.
			case "getSize":
				c.Return( Box.Size );
				return true;
			case "getMins":
				c.Return( Box.Mins );
				return true;
			case "getMaxs":
				c.Return( Box.Maxs );
				return true;

			// ---- Resurrection of Evil's, by d3xp's gamex86.dll
			// 0x10010e50
			case "setDamageCap":
				damageCap = (int)c.Float( 0 );
				return true;
			case "setDamageGroupScale":
				ScaleZone( c.String( 0 ), c.Float( 1 ) );
				return true;
			case "setDamageGroupScaleAll":
				ScaleZone( null, c.Float( 0 ) );
				return true;
			// 0x10014cc0: the first of its joints', 0 for no such group.
			case "getDamageGroupScale":
			{
				var asked = c.String( 0 );
				c.Return( bodyModel.Mesh.Joints.Select( x => zones.GetValueOrDefault( x.Name ) ).FirstOrDefault( x => asked.Equals( x.Zone, StringComparison.OrdinalIgnoreCase ) ).Scale );
				return true;
			}
			// 0x100d8e90
			case "avoidObstacles":
				ignoresObstacles = c.Float( 0 ) != 1;
				return true;
			case "startEmitter":
				StartEmitter( c.String( 0 ), c.String( 1 ), c.String( 2 ) );
				return true;
			case "stopEmitter":
				StopEmitter( c.String( 0 ) );
				return true;
		}
		return false;
	}

	/// <summary>The particle systems that its script or its animations have going on its joints, by the names that end them again.</summary>
	readonly Dictionary<string, int> emitters = new( StringComparer.Ordinal );

	/// <summary>
	/// A particle system on one of its joints until it's stopped (d3xp 0x100d6e40): as in the game an entity of its own, bound
	/// to the joint and let go from now on. One of the name that's still there goes on as it is.
	/// </summary>
	void StartEmitter( string name, string joint, string particle )
	{
		if ( Doom3Spawner.Get( Scene ) is not { } spawner || emitters.TryGetValue( name, out int known ) && Doom3EntitySync.Get( Scene )?.EntityOf( known ) is { IsValid: true } )
			return;
		if ( !TryGetJointNow( joint, out var at ) )
			at = WorldTransform;
		var keys = Doom3Fx.KeysAt( at );
		keys["classname"] = "func_emitter";
		keys["model"] = particle;
		keys["start_off"] = "1";
		keys["bind"] = Entity.EntityName;
		keys["bindToJoint"] = joint;
		if ( spawner.SpawnKeys( Entity, keys, Entity.Game ) is not { } made )
			return;
		emitters[name] = made.Number;
		made.Activate( GameObject );
	}

	void StopEmitter( string name )
	{
		if ( emitters.Remove( name, out int number ) && Doom3EntitySync.Get( Scene )?.EntityOf( number ) is { IsValid: true } made )
			made.Remove();
	}

	int JointNumber( string name )
	{
		var joints = bodyModel.Mesh.Joints;
		for ( int i = 0; i < joints.Count; i++ )
			if ( joints[i].Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
				return i;
		return -1;
	}

	/// <summary>Somebody else in a box of the world who's alive and not hidden (0x100c26a0), or null.</summary>
	ScriptEntity ActorIn( BBox box )
	{
		if ( Doom3Actors.Get( Scene ) is not { } system )
			return null;
		foreach ( var player in system.Players )
			if ( player.IsValid() && !IsFlyingAbout( player ) && !Doom3LevelChange.IsComing( player ) && Living( player.GameObject ) is { } found )
				return found;
		foreach ( var actor in system.All )
			if ( actor.IsValid() && actor != this && !actor.IsNonSolid && actor.Entity is { IsHidden: false } && Living( actor.GameObject ) is { } found )
				return found;
		foreach ( var npc in system.Strangers )
			if ( npc.IsValid() && Living( npc.GameObject ) is { } found )
				return found;
		return null;

		ScriptEntity Living( GameObject go ) =>
			box.Overlaps( BoundsOf( go ) ) && system.EntityOf( go ) is { } entity && !IsDeadEntity( entity ) ? entity : null;
	}

	// ---- What a Vagary throws

	/// <summary>
	/// One of the moveables about it that would hit its enemy if it were thrown so fast from so much above where it lies
	/// (0x100be980): any of them, as long as it's far enough from the enemy and wouldn't come through the Vagary itself.
	/// </summary>
	Doom3Entity ChooseObjectToThrow( BBox around, float speed, float nearest, float above )
	{
		if ( EnemyObject is not { } go )
			return null;
		using var profile = ScopeChoose.Start();
		var found = new HashSet<Doom3Entity>();
		foreach ( var body in Scene.FindInPhysics( around.Translate( WorldPosition ) ) )
			if ( body.Components.GetInAncestorsOrSelf<Doom3Entity>() is { IsHidden: false, SpawnClass: "idMoveable" or "idBarrel" or "idExplodingBarrel" } moveable )
				found.Add( moveable );
		var all = found.OrderBy( x => x.Number ).ToArray();
		var eyes = enemyAt + enemyEyes;
		float gravity = Scene.PhysicsWorld.Gravity.Length;
		int first = all.Length == 0 ? 0 : Random.Shared.Next( all.Length );
		for ( int i = 0; i < all.Length; i++ )
		{
			var moveable = all[(first + i) % all.Length];
			var from = moveable.WorldPosition;
			var by = eyes - from;
			float far = by.Length;
			if ( far < nearest || moveable.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is not { } body )
				continue;
			float round = body.PhysicsBody.IsValid() ? body.PhysicsBody.GetBounds().Size.Length / 2 : 0;
			if ( MeetsAlong( Bounds.Grow( round ), from, by.Normal ) is { } along && along >= 0 && along <= far )
				continue;
			if ( Flies( from + Vector3.Up * above, eyes, go, moveable.GameObject, speed, gravity, FarAway, out _ ) )
				return moveable;
		}
		return null;
	}

	/// <summary>
	/// Throws something at its enemy, whether or not it gets there; the way it faces without one (0x100bed20). A moveable
	/// hurts whom it hits from then on: after 2.5 seconds the game posts that it does once more, not that it doesn't (0x10057f20).
	/// </summary>
	void ThrowAtEnemy( Doom3Entity thrown, float speed )
	{
		var direction = Rotation.FromYaw( yaw ).Forward;
		if ( EnemyObject is { } go )
			Flies( thrown.WorldPosition, enemyAt + enemyEyes, go, thrown.GameObject, speed, Scene.PhysicsWorld.Gravity.Length, FarAway, out direction );
		thrown.SetLinearVelocity( direction * speed );
		if ( thrown.Components.Get<Doom3Damageable>( FindMode.EverythingInSelf ) is { } moveable )
			moveable.CanDamage = true;
	}
}
