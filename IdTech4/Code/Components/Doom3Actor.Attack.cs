using IdTech4.Formats;
using IdTech4.Scripting;
using Sandbox.Diagnostics;

namespace IdTech4;

// How an actor fights, on the host: with its hands, by running or leaping into somebody, and with what it throws or fires
// (idAI in base gamex86.dll). Its scripts choose what it does and its animations' frames say when it hits or lets go.
public sealed partial class Doom3Actor
{
	static readonly ProfileScope ScopeAim = new( "Doom3Actor.Aim" );

	/// <summary>The channel that hits and misses sound on (0x100b93c4).</summary>
	const int MeleeChannel = 13;

	/// <summary>How far on past its enemy's eyes it looks for whom it would hit (0x100c2fb0).</summary>
	const float FarAway = 262144;

	/// <summary>How far a hand reaches, or 0 for one that doesn't fight with them (<c>melee_range</c>).</summary>
	float meleeRange;

	/// <summary>What it throws or fires (<c>def_projectile</c>), or null.</summary>
	ProjectileDescription missile;
	int missileCount = 1;

	/// <summary>How far a shot goes astray, in which cone from ahead it may go, and how wide several spread (degrees).</summary>
	float attackAccuracy = 7, attackCone = 70, missileSpread;

	/// <summary>How high it may throw, as a share of how far (<c>projectile_height_to_distance_ratio</c>).</summary>
	float throwHeight = 1;

	/// <summary>What touching its enemy does while it leaps or charges (+0x1214), or null.</summary>
	string touchAttack;

	/// <summary>Whether its enemy could be hit from its eyes, and in which frame that was asked (+0x11C4).</summary>
	bool couldHit;
	int couldHitAt = -1;

	void SetUpAttack()
	{
		meleeRange = Number( "melee_range" );
		missile = Entity.Game.FindProjectile( Key( "def_projectile" ) );
		missileCount = Whole( "num_projectiles", 1 );
		attackAccuracy = Number( "attack_accuracy", 7 );
		attackCone = Number( "attack_cone", 70 );
		missileSpread = Number( "projectile_spread" );
		throwHeight = Number( "projectile_height_to_distance_ratio", 1 );
	}

	/// <summary>What scripts ask of its attacks.</summary>
	bool TryCallAttack( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// ---- By hand
			case "testMeleeAttack":
				c.Return( CanReachByHand() );
				return true;
			case "attackMelee":
				c.Return( AttackByHand( c.String( 0 ) ) );
				return true;
			// 0x100bf040
			case "directDamage":
				if ( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } hurt )
					DamageDirectly( c.String( 1 ), hurt );
				return true;
			case "meleeAttackToJoint":
				c.Return( AttackToJoint( c.String( 0 ), c.String( 1 ) ) );
				return true;
			// 0x100c0350
			case "radiusDamageFromJoint":
				if ( FindDamage( c.String( 1 ) ) is { } splash )
				{
					var center = c.String( 0 ) is { Length: > 0 } around && TryGetJoint( around, out var burst ) ? burst.Position : WorldPosition;
					Doom3Projectile.RadiusDamage( Scene, center, splash, 1, GameObject, null, GameObject );
				}
				return true;
			case "attackBegin":
				BeginTouchAttack( c.String( 0 ) );
				return true;
			case "attackEnd":
				EndTouchAttack();
				return true;

			// ---- With a missile
			case "createMissile":
				HoldMissile( c.String( 0 ) );
				return true;
			case "attackMissile":
				c.Return( FireAt( c.String( 0 ), enemy, true )?.Script );
				return true;
			// 0x100befd0: at whatever has the name, its cone regardless.
			case "fireMissileAtTarget":
				c.Return( FireAt( c.String( 0 ), Scripts.Find( c.String( 1 ), GameObject )?.Script, false )?.Script );
				return true;
			// 0x100c3e50: from a place, and in a direction, that the script gives.
			case "launchMissile":
			{
				var way = c.Vector( 1 );
				c.Return( Fire( c.Vector( 0 ), Rotation.From( new Angles( way.x, way.y, way.z ) ).Forward )?.Script );
				return true;
			}

			// ---- Whether it would hit
			case "canHitEnemy":
				c.Return( CanHitEnemy( EyePosition ) );
				return true;
			case "canHitEnemyFromJoint":
				c.Return( CanHitEnemy( TryGetJoint( c.String( 0 ), out var hand ) ? hand.Position : EyePosition ) );
				return true;
			case "canHitEnemyFromAnim":
				c.Return( CanHitEnemyWith( c.String( 0 ) ) );
				return true;
			// 0x100c0b90: by the way there from its eyes.
			case "entityInAttackCone":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } before && MathF.Abs( AngleBetween( YawTo( before.WorldPosition ), yaw ) ) < attackCone );
				return true;

			// ---- Leaping and running into it
			case "getJumpVelocity":
				c.Return( JumpVelocity( c.Vector( 0 ), c.Float( 1 ), c.Float( 2 ) ) );
				return true;
			// 0x1001cac0
			case "setLinearVelocity":
				SetVelocity( c.Vector( 0 ) );
				return true;
			case "getLinearVelocity":
				c.Return( lastVelocity.WithZ( -fallSpeed ) );
				return true;
			case "chargeAttack":
				Charge( c.String( 0 ) );
				return true;
			// 0x100c3bd0: how far its enemy is if it could run there in a second without meeting anything else, else 0.
			case "testChargeAttack":
				if ( moveType == MoveType.Fly )
				{
					// In the air to where it would charge at.
					var over = EnemyObject is { } sought ? EyesOf( sought ) + Vector3.Up * flyOffset : WorldPosition;
					FlightTo( WorldPosition, over - WorldPosition, out var met );
					c.Return( met is null || IsPartOf( met, EnemyObject ) ? WorldPosition.Distance( over ) : 0 );
				}
				else
					c.Return( EnemyObject is { } charged && RunsInto( charged.WorldPosition - WorldPosition, out float far ) ? far : 0 );
				return true;
			// 0x100c1950: whether an attack that carries it ends at its enemy.
			case "testAnimAttack":
				c.Return( MovementOf( c.String( 0 ) ) is { } carried && RunsInto( Rotation.FromYaw( yaw ) * carried, out _, true ) );
				return true;

			// 0x1001ccd0, 0x1001f750
			case "distanceTo":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } other ? WorldPosition.Distance( other.WorldPosition ) : FarAway );
				return true;
			case "touches":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } touched && Bounds.Overlaps( BoundsOf( touched ) ) );
				return true;
		}
		return false;
	}

	DamageDescription FindDamage( string name )
	{
		if ( Entity.Game.FindDamage( name ) is { } damage )
			return damage;
		Log.Warning( $"Doom 3: Unknown damage def '{name}' on '{Entity.EntityName}'" );
		return null;
	}

	/// <summary>The box that somebody stops others with: a player's is as wide and high as their controller.</summary>
	internal static BBox BoundsOf( GameObject go )
	{
		if ( go.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is { } actor )
			return actor.Bounds;
		if ( Doom3Entity.PlayerOf( go ) is { } player )
			return new BBox( new Vector3( -player.BodyRadius, -player.BodyRadius, 0 ), new Vector3( player.BodyRadius, player.BodyRadius, player.CurrentHeight ) ).Translate( player.WorldPosition );
		return go.GetBounds();
	}

	/// <summary>Whether what a trace met is somebody: an actor's collider is on a child of it, where a body gives its own object.</summary>
	internal static bool IsPartOf( GameObject part, GameObject whole ) => part.IsValid() && whole.IsValid() && part.IsAncestor( whole );

	static float AngleBetween( float a, float b ) => new Angles( 0, a - b, 0 ).Normal.yaw;

	/// <summary>What a line meets first of what's solid and of everybody's bodies (the game's mask 0x101).</summary>
	SceneTraceResult Reach( Vector3 from, Vector3 to ) =>
		Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( Doom3Projectile.PassedTags ).Run();

	// ---- By hand

	/// <summary>
	/// Whether its enemy is in reach (TestMelee, 0x100b8fe0): its box, <c>melee_range</c> wide each way and 4 higher and
	/// lower than it is, touches the enemy's, with nothing between the two's eyes.
	/// </summary>
	bool CanReachByHand()
	{
		if ( meleeRange == 0 || EnemyObject is not { } go )
			return false;
		var box = Box;
		var reach = new BBox( new Vector3( -meleeRange, -meleeRange, box.Mins.z - 4 ), new Vector3( meleeRange, meleeRange, box.Maxs.z + 4 ) ).Translate( WorldPosition );
		if ( !reach.Overlaps( BoundsOf( go ) ) )
			return false;
		var between = Reach( EyePosition, EyesOf( go ) );
		return !between.Hit || IsPartOf( between.GameObject, go );
	}

	/// <summary>
	/// A blow at its enemy (AttackMelee, 0x100b9280), which misses once it's out of reach. One that would kill a player
	/// misses too on the two easier skills, for a second in every five (see <see cref="Doom3Vitals.IsSaved"/>).
	/// </summary>
	bool AttackByHand( string name )
	{
		if ( FindDamage( name ) is not { } damage )
			return false;
		if ( EnemyObject is not { } go || Doom3Entity.PlayerOf( go ) is { } player && Doom3Vitals.Get( Scene )?.IsSaved( player, damage ) == true || !CanReachByHand() )
		{
			PlaySoundOf( damage, "snd_miss" );
			return false;
		}
		PlaySoundOf( damage, "snd_hit" );
		Hurt( go, damage );
		lastAttackTime = script.Now;
		return true;
	}

	/// <summary>A blow that lands wherever its victim is (DirectDamage, 0x100b34d0). What a leap or a charge does is done with it.</summary>
	void DamageDirectly( string name, GameObject victim )
	{
		if ( FindDamage( name ) is not { } damage )
			return;
		if ( victim.GetComponentInParent<IDamageable>() is null || victim.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is { takesDamage: false } )
		{
			PlaySoundOf( damage, "snd_miss" );
			return;
		}
		PlaySoundOf( damage, "snd_hit" );
		Hurt( victim, damage );
		touchAttack = null;
	}

	/// <summary>Whether something is between its eyes and one of its joints, such as a tentacle's end, which that hurts (0x100c2c70).</summary>
	bool AttackToJoint( string joint, string name )
	{
		if ( !TryGetJointNow( joint, out var end ) )
			return false;
		var hit = Reach( EyePosition, end.Position );
		if ( !hit.Hit || !Doom3Projectile.HitsActor( hit.GameObject ) || LooseOf( hit.GameObject ) is not { } victim )
			return false;
		DamageDirectly( name, victim );
		return true;
	}

	void PlaySoundOf( DamageDescription damage, string key )
	{
		if ( damage.Sounds.GetValueOrDefault( key ) is { Length: > 0 } shader )
			Doom3SoundEmitter.For( Entity )?.StartShader( shader, MeleeChannel );
	}

	/// <summary>
	/// A blow, for as much as the damageDef says: a player loses what the skill makes of that and is knocked along the
	/// def's <c>kickDir</c> from the way it faces, and has the view kicked if it doesn't kill them.
	/// </summary>
	void Hurt( GameObject victim, DamageDescription damage )
	{
		if ( victim.GetComponentInParent<IDamageable>() is not { } target )
			return;
		var direction = WorldRotation * damage.KickDirection;
		var player = Doom3Entity.PlayerOf( victim );
		float amount = player.IsValid() ? Doom3Vitals.Amount( player.GameObject, damage, 1, false, false ) : damage.EntityPoints;
		if ( player.IsValid() )
			Doom3Projectile.Knockback( player, direction, damage, false );
		if ( amount > 0 )
		{
			var info = new DamageInfo( amount, GameObject, null ) { Position = BoundsOf( victim ).ClosestPoint( EyePosition ), Normal = -direction.Normal };
			info.Tags.Add( "melee" );
			using ( Doom3Damage.Using( damage ) )
				target.OnDamage( info );
		}
		if ( player.IsValid() )
			Doom3ViewKick.Hurt( player, GameObject, damage, direction );
		HasHurt( GameObject, victim );
	}

	/// <summary>Somebody hurt somebody: a monster that hurt its enemy is told so (DamageFeedback, 0x100b3450).</summary>
	internal static void HasHurt( GameObject attacker, GameObject victim )
	{
		if ( attacker.IsValid() && attacker.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is { script: not null, EnemyObject: { } fought } actor && IsPartOf( victim, fought ) )
			actor.SetFlag( actor.hitEnemyField, true );
	}

	/// <summary>Whoever of its enemies it touches from now on is hurt (0x100adc70), until it's over (0x100adca0) or has hurt one.</summary>
	void BeginTouchAttack( string name ) => (touchAttack, lastAttackTime) = (string.IsNullOrEmpty( name ) ? null : name, script.Now);

	void EndTouchAttack() => touchAttack = null;

	/// <summary>Once it has moved (0x100bae1f). Gives whether it came near enough.</summary>
	bool HurtByTouch()
	{
		if ( touchAttack is null || !CanReachByHand() )
			return false;
		DamageDirectly( touchAttack, EnemyObject );
		return true;
	}

	// ---- With a missile

	/// <summary>
	/// The joint that it holds a missile at before it lets go (createMissile, 0x100c0150), or null. Only what's seen of it is
	/// there, which every machine makes for itself; what's launched is made then.
	/// </summary>
	[Sync( SyncFlags.FromHost )] string HeldAt { get; set; }

	void HoldMissile( string joint )
	{
		if ( missile is not null )
			HeldAt = joint ?? "";
		else
			Log.Warning( $"Doom 3: {Entity.EntityName} ({Key( "classname" )}) doesn't have a projectile specified" );
	}

	/// <summary>Where a shot leaves it (GetMuzzle, 0x100b38f0): the joint, else before its chest.</summary>
	Vector3 Muzzle( string joint ) => !string.IsNullOrEmpty( joint ) && TryGetJointNow( joint, out var at ) ? at.Position
		: WorldPosition + Rotation.FromYaw( yaw ).Forward * 14 + Vector3.Up * (Box.Maxs.z * 0.5f);

	/// <summary>One of its attacks with a missile, at somebody or, without one, the way the shot leaves it (0x100c0310). Gives the last that it fired.</summary>
	Doom3Projectile FireAt( string joint, ScriptEntity at, bool withinCone )
	{
		if ( missile is null )
			return null;
		var muzzle = Muzzle( joint );
		FlashMuzzle();
		muzzle = ClearOfWalls( muzzle, Rotation.FromYaw( yaw ).Forward );
		var target = Doom3EntityEvents.ObjectOf( at );
		Aim( muzzle, target, out var direction );
		// Never quite true: it sways, everyone in their own time (0x100b87c4).
		var angles = Rotation.LookAt( direction ).Angles();
		float t = (script.Now + Entity.Number * 497) * 0.001f;
		angles.pitch += MathF.Sin( 5.1f * t ) * attackAccuracy;
		angles.yaw += MathF.Sin( 6.7f * t ) * attackAccuracy;
		if ( withinCone )
			angles.yaw = yaw + Math.Clamp( AngleBetween( angles.yaw, yaw ), -attackCone, attackCone );
		angles.roll = 0;
		return Launch( muzzle, Rotation.From( angles ) );
	}

	/// <summary>One from a place in a direction, neither aimed nor astray.</summary>
	Doom3Projectile Fire( Vector3 muzzle, Vector3 direction ) =>
		missile is null ? null : Launch( ClearOfWalls( muzzle, Rotation.FromYaw( yaw ).Forward ), Rotation.LookAt( direction ) );

	Doom3Projectile Launch( Vector3 muzzle, Rotation aim )
	{
		lastAttackTime = script.Now;
		HeldAt = null;
		var random = Random.Shared;
		Doom3Projectile last = null;
		for ( int i = 0; i < missileCount; i++ )
		{
			float wide = MathF.Sin( (missileSpread * random.NextSingle()).DegreeToRadian() ), round = random.NextSingle() * MathF.Tau;
			var direction = aim.Forward + aim.Up * (wide * MathF.Sin( round )) - aim.Left * (wide * MathF.Cos( round ));
			last = Doom3Projectile.Launch( Scene, Entity.Game, missile.Name, muzzle, Rotation.LookAt( direction ), 0, 1, 1, GameObject, null );
		}
		return last;
	}

	/// <summary>
	/// Where a missile starts so that it isn't in or behind a wall that a hand or a barrel reaches through (0x100b84c0): as
	/// far as it gets toward the muzzle from its own box, the front of it for a missile that's smaller.
	/// </summary>
	Vector3 ClearOfWalls( Vector3 muzzle, Vector3 forward )
	{
		var own = Bounds;
		var clip = missile.Clip;
		var from = own.Center;
		var room = own.Size - clip.Size;
		if ( room.x > 0 && room.y > 0 && room.z > 0 )
		{
			var inner = new BBox( own.Mins - clip.Mins, own.Maxs - clip.Maxs );
			if ( MeetsAlong( inner, muzzle, forward ) is { } along )
				from = muzzle + forward * along;
		}
		var hit = Doom3Projectile.Hit( Scene, Doom3Projectile.Sweep( Scene, missile, Rotation.LookAt( forward ), from, muzzle ).IgnoreGameObjectHierarchy( GameObject ) );
		return hit.StartedSolid ? from : hit.EndPosition;
	}

	/// <summary>Where a level line through a point meets a box nearest to the point, as how far along it; null if it doesn't.</summary>
	static float? MeetsAlong( BBox box, Vector3 point, Vector3 way )
	{
		float first = float.MinValue, last = float.MaxValue;
		for ( int axis = 0; axis < 3; axis++ )
		{
			if ( MathF.Abs( way[axis] ) < 0.0001f )
			{
				if ( point[axis] < box.Mins[axis] || point[axis] > box.Maxs[axis] )
					return null;
				continue;
			}
			float a = (box.Mins[axis] - point[axis]) / way[axis], b = (box.Maxs[axis] - point[axis]) / way[axis];
			first = MathF.Max( first, MathF.Min( a, b ) );
			last = MathF.Min( last, MathF.Max( a, b ) );
		}
		return first > last ? null : Math.Clamp( 0, first, last );
	}

	// ---- Aiming

	/// <summary>
	/// Which way to let go from a place to hit somebody, and whether that would (GetAimDir, 0x100b2f40): at the head, else at
	/// the chest, of an enemy where it was last known. Without anybody it's the way from its middle out to there.
	/// </summary>
	bool Aim( Vector3 from, GameObject at, out Vector3 direction )
	{
		using var profile = ScopeAim.Start();
		if ( !at.IsValid() || missile is null )
		{
			direction = (from - Bounds.Center).Normal;
			return false;
		}
		var place = at == EnemyObject ? enemyAt : at.WorldPosition;
		var bounds = BoundsOf( at );
		Vector3 head, chest;
		if ( Doom3Entity.PlayerOf( at ) is { } player )
		{
			// 0x1006d840: at the player's joints, which are where they stand.
			float eyes = EyesOf( at ).z - player.WorldPosition.z;
			(head, chest) = (place + Vector3.Up * (eyes * PlayerHead), place + Vector3.Up * (eyes * PlayerChest));
		}
		else if ( Doom3Projectile.HitsActor( at ) )
		{
			// 0x1000feb0
			var eyes = EyesOf( at ) - at.WorldPosition;
			(head, chest) = (place + eyes, place + (eyes + bounds.Center - at.WorldPosition) * 0.5f);
		}
		else
			return Flies( from, bounds.Center, at, null, missile.Velocity.Length, missile.Gravity, from.z + from.Distance( bounds.Center ) * throwHeight, out direction );
		return Flies( from, head, at, null, missile.Velocity.Length, missile.Gravity, from.z + from.Distance( head ) * throwHeight, out direction )
			|| Flies( from, chest, at, null, missile.Velocity.Length, missile.Gravity, from.z + from.Distance( chest ) * throwHeight, out direction );
	}

	/// <summary>How high a player's head and chest are, as shares of how high their eyes are: its model stands with those joints at 69 and 60, its eyes being at 68.</summary>
	const float PlayerHead = 1.01f, PlayerChest = 0.88f;

	/// <summary>
	/// Whether something that's let go so fast gets to somebody, and which way for that (PredictTrajectory, 0x100c6bd0):
	/// straight without gravity, else in the lower of the arcs there that's free and no higher than it may be. What flies is
	/// its missile (null), it itself, or something loose that it throws.
	/// </summary>
	bool Flies( Vector3 from, Vector3 to, GameObject target, GameObject flier, float speed, float gravity, float highest, out Vector3 direction )
	{
		var by = to - from;
		direction = by.Normal;
		var box = flier is null ? missile.Clip : flier == GameObject ? Box : flier.GetBounds().Translate( -flier.WorldPosition );
		if ( box.Translate( from ).Overlaps( BoundsOf( target ) ) )
			return true;
		if ( speed <= 0 || gravity <= 0 )
			return Passes( from, to, target, flier ) != Passage.Blocked;

		// 0x100c63f0
		float across = by.WithZ( 0 ).Length, square = speed * speed;
		float root = square * square - gravity * (gravity * across * across + 2 * by.z * square);
		if ( root < 0 || across < 0.001f )
			return false;
		root = MathF.Sqrt( root );
		var level = by.WithZ( 0 ) / across;
		for ( int i = 0; i < 2; i++ )
		{
			float angle = MathF.Atan2( square + (i == 0 ? -root : root), gravity * across );
			float along = MathF.Cos( angle ) * speed, up = MathF.Sin( angle ) * speed;
			var way = (level * along + Vector3.Up * up).Normal;
			if ( i == 0 )
				direction = way;
			if ( !IsArcFree( from, to, target, flier, level * along, up, across / along, gravity, highest ) )
				continue;
			direction = way;
			return true;
		}
		return false;
	}

	/// <summary>An arc by pieces: two up to its top and two from there, or two in all for one that only rises or falls (0x100c66e0).</summary>
	bool IsArcFree( Vector3 from, Vector3 to, GameObject target, GameObject flier, Vector3 across, float up, float seconds, float gravity, float highest )
	{
		float top = up / gravity;
		bool peaks = top > 0 && top < seconds;
		int pieces = peaks ? 4 : 2;
		var at = from;
		for ( int i = 1; i <= pieces; i++ )
		{
			float t = !peaks ? seconds * i / 2 : i switch { 1 => top / 2, 2 => top, 3 => (top + seconds) / 2, _ => seconds };
			var next = i == pieces ? to : from + across * t + Vector3.Up * (up * t - gravity * t * t / 2);
			if ( i < pieces && next.z > highest )
				return false;
			switch ( Passes( at, next, target, flier ) )
			{
				case Passage.Blocked: return false;
				case Passage.Hits: return true;
			}
			at = next;
		}
		return true;
	}

	enum Passage { Free, Hits, Blocked }

	/// <summary>Whether what flies (see <see cref="Flies"/>) gets from one place to another, or to somebody in between.</summary>
	Passage Passes( Vector3 from, Vector3 to, GameObject target, GameObject flier )
	{
		if ( flier == GameObject )
		{
			var contact = Sweep( from, to, walksPast );
			return !contact.Hit ? Passage.Free : IsPartOf( contact.Object, target ) ? Passage.Hits : Passage.Blocked;
		}
		if ( flier is not null )
		{
			if ( flier.Components.Get<Rigidbody>()?.PhysicsBody is not { } body )
				return Passage.Blocked;
			var met = Scene.Trace.Body( body, new Transform( from, flier.WorldRotation ), to ).IgnoreGameObjectHierarchy( flier ).WithoutTags( walksPast ).Run();
			return !met.Hit ? Passage.Free : IsPartOf( met.GameObject, target ) ? Passage.Hits : Passage.Blocked;
		}
		var hit = Doom3Projectile.Hit( Scene, Doom3Projectile.Sweep( Scene, missile, Rotation.LookAt( to - from ), from, to ).IgnoreGameObjectHierarchy( GameObject ) );
		return !hit.Hit ? Passage.Free : IsPartOf( hit.GameObject, target ) ? Passage.Hits : Passage.Blocked;
	}

	/// <summary>
	/// Whether it would hit its enemy by a line from its eyes or a joint (0x100c2fb0, 0x100c3750), once a frame for both: it
	/// sees it, and nothing's in the way but others that it would hurt as gladly.
	/// </summary>
	bool CanHitEnemy( Vector3 from )
	{
		if ( !SeesEnemy || EnemyObject is not { } go )
			return false;
		int now = script.Now;
		if ( couldHitAt == now )
			return couldHit;
		couldHitAt = now;
		var hit = Reach( from, from + (EyesOf( go ) - from).Normal * FarAway );
		return couldHit = !hit.Hit || IsPartOf( hit.GameObject, go )
			|| Doom3Projectile.HitsActor( hit.GameObject ) && hit.GameObject.Components.GetInAncestorsOrSelf<Doom3Actor>()?.Team != Team;
	}

	/// <summary>Whether it would hit its enemy by an attack that an animation makes, from where that lets go (0x100c3200).</summary>
	bool CanHitEnemyWith( string animation )
	{
		if ( !SeesEnemy || EnemyObject is not { } go || bodyAnimator.Find( animation ) is not (> 0 and var clip) )
			return false;
		if ( Bounds.Grow( 16 ).Overlaps( BoundsOf( go ) ) )
			return CanHitEnemy( EyePosition );
		if ( missile is null )
			return false;
		var toward = Rotation.FromYaw( YawTo( enemyAt ) );
		var muzzle = WorldPosition + toward * bodyModel.LaunchOffset( clip );
		return Aim( ClearOfWalls( muzzle, toward.Forward ), go, out _ );
	}

	// ---- Leaping and charging

	/// <summary>
	/// How to leap so fast to a place, no higher than so much above it, or nothing if it wouldn't get there (0x100c0930):
	/// 16 short of the place, so that it comes down before its enemy.
	/// </summary>
	Vector3 JumpVelocity( Vector3 to, float speed, float height )
	{
		if ( EnemyObject is not { } go || speed <= 0 )
			return Vector3.Zero;
		var by = to - WorldPosition;
		float far = by.Length;
		if ( far > 16 )
			to -= by / far * 16;
		return Flies( WorldPosition, to, go, GameObject, speed, Gravity, WorldPosition.z + height, out var direction ) ? direction * speed : Vector3.Zero;
	}

	/// <summary>How fast it goes from now on, off the floor if that's up.</summary>
	void SetVelocity( Vector3 velocity )
	{
		lastVelocity = velocity.WithZ( 0 );
		fallSpeed = -velocity.z;
		if ( velocity.z > 0 )
			onGround = false;
	}

	/// <summary>Straight at its enemy, whom it hurts by running into (0x100c1160).</summary>
	void Charge( string name )
	{
		StopMove( MoveStatus.DestinationNotFound );
		if ( EnemyObject is not { } go )
			return;
		BeginTouchAttack( name );
		var to = moveType == MoveType.Fly ? EyesOf( go ) + Vector3.Up * flyOffset : go.WorldPosition;
		MoveDirectly( to );
		TurnToward( to );
	}

	/// <summary>
	/// Whether it would come to its enemy on a way (PredictPath, 0x100c77a0), over steps and not over an edge; or, unless it
	/// has to, just as far as the way goes.
	/// </summary>
	bool RunsInto( Vector3 by, out float far, bool mustMeet = false )
	{
		const float Piece = 32;
		far = 0;
		by = by.WithZ( 0 );
		float length = by.Length;
		var at = WorldPosition;
		for ( float gone = 0; gone < length; gone += Piece )
		{
			var step = by / length * MathF.Min( Piece, length - gone );
			var next = Step( at, step, out var stopper );
			far = next.WithZ( 0 ).Distance( WorldPosition.WithZ( 0 ) );
			if ( stopper.IsValid() && IsPartOf( stopper, EnemyObject ) )
				return true;
			if ( (next - at).WithZ( 0 ).LengthSquared < step.LengthSquared * 0.8f )
				return false;
			at = next;
			if ( moveType == MoveType.Fly || !hasGravity )
				continue;
			var below = Sweep( at, at + Vector3.Down * MaxDrop, fallsPast );
			if ( !below.Hit )
				return false;
			at = below.At;
		}
		return !mustMeet;
	}

	// ---- What's seen of it, on every machine

	/// <summary>What it holds, and the light of its last shot.</summary>
	Doom3Projectile held;
	string heldHere;
	MuzzleLight muzzleLight;

	/// <summary>Whether <see cref="PlaceAttack"/> has anything to place.</summary>
	internal bool ShowsAttack => HeldAt is not null || heldHere is not null || muzzleLight is { IsLit: true };

	/// <summary>What it holds goes where the hand is and its shot's light where the barrel is, once its joints are where they're drawn.</summary>
	internal void PlaceAttack()
	{
		if ( Application.IsDedicatedServer )
			return;
		var joint = IsShown && !IsDead ? HeldAt : null;
		if ( joint != heldHere )
		{
			if ( held.IsValid() )
				held.GameObject.Destroy();
			held = null;
			heldHere = joint;
		}
		if ( joint is not null )
		{
			var at = new Transform( TryGetJoint( joint, out var hand ) ? hand.Position : WorldPosition, WorldRotation );
			if ( held.IsValid() )
				held.WorldTransform = at;
			else
				held = Doom3Projectile.MakeHeld( Scene, Entity.Game, Key( "def_projectile" ), at );
		}
		if ( muzzleLight is { IsLit: true } )
			muzzleLight.Draw( TryGetJoint( "flash", out var barrel ) ? barrel : WorldTransform );
	}

	/// <summary>
	/// A shot is seen (TriggerWeaponEffects, 0x100b3a90): its model's parms 4 and 5 start its muzzle flash over, and there's
	/// light at its <c>flash</c> joint for as long as its def says.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void FlashMuzzle()
	{
		if ( Application.IsDedicatedServer || Entity is not { } e || Scripts is not { } system )
			return;
		Doom3ShaderParms.For( e )?.SetFlash( -system.GameTime * 0.001f, Random.Shared.Float( -1, 1 ) );
		if ( Number( "flashRadius" ) is not (> 0 and var radius) )
			return;
		muzzleLight ??= new MuzzleLight( this, radius );
		muzzleLight.Light( Number( "flashTime", 0.25f ) );
	}

	/// <summary>What only shows its attacks goes with it.</summary>
	void EndAttack()
	{
		if ( held.IsValid() )
			held.GameObject.Destroy();
		muzzleLight?.Remove();
		(held, heldHere, muzzleLight) = (null, null, null);
	}

	/// <summary>The light of a monster's shots: its def's <c>flashColor</c> and <c>mtr_flashShader</c>, whose material fades it.</summary>
	sealed class MuzzleLight
	{
		readonly Doom3Actor owner;
		readonly GameObject go;
		readonly PointLight light;
		readonly Doom3LightRecord record;
		readonly MaterialStage stage;
		readonly List<Resource> images = [];
		readonly float[] parms = new float[Expression.ParmCount];
		double until;

		public MuzzleLight( Doom3Actor owner, float radius )
		{
			this.owner = owner;
			using var _ = owner.Scene.Push();
			go = new GameObject( true, "muzzle flash" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var shader = owner.Key( "mtr_flashShader" ) is { Length: > 0 } named ? named : "muzzleflash";
			(light, record, stage) = Doom3Projectile.MaterialLight( owner.Entity.Game, go, shader, radius, images );
			var color = Doom3EntityEvents.Vector( owner.Key( "flashColor" ) );
			(parms[0], parms[1], parms[2], parms[3]) = (color.x, color.y, color.z, 1);
		}

		public bool IsLit { get; private set; }

		public void Light( float seconds )
		{
			IsLit = true;
			parms[4] = -Time.Now;
			until = Time.NowDouble + seconds;
		}

		public void Draw( Transform at )
		{
			if ( !go.IsValid() )
			{
				IsLit = false;
				return;
			}
			IsLit = Time.NowDouble < until && owner.IsShown;
			go.WorldTransform = at.WithScale( 1 );
			if ( IsLit )
				Doom3Projectile.DrawMaterialLight( owner.Scene, light, record, stage, parms );
			else
				light.Enabled = false;
		}

		public void Remove() => go?.Destroy();
	}
}
