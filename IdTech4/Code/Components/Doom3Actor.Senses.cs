using IdTech4.Actors;
using IdTech4.Scripting;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;

namespace IdTech4;

// Whom an actor sees and hears, whom it takes for an enemy, and what it knows of where that one is.
public sealed partial class Doom3Actor
{
	/// <summary>Which bits idAI's ReactionTo gives (0x100b22b0): it fights it, and it goes looking for a fight.</summary>
	const int Fights = 2, Attacks = 4;

	/// <summary>How far away it hears who's fighting, and knows where an enemy is by that (0x100c0050, 0x100b2cd6).</summary>
	const float HearingRange = 2048;

	/// <summary>How far under somebody a floor may be for them to count as standing there (0x1001e7b0).</summary>
	const float FloorReach = 64;

	/// <summary>What sight goes past: only the world and its things stop it.</summary>
	static readonly string[] seesPast = ["trigger", "npc", "player", "playercontroller", "ragdoll", "playerclip", MapBuilder.ActorClipTag, "debris"];

	/// <summary>The cosine of half its <c>fov</c>, and how high its eyes are (0x1000f380).</summary>
	float fieldOfView = 0.7071f, eyeHeight = 64;

	/// <summary>Where the enemy's eyes were from its origin when it was last known (+0x1410).</summary>
	Vector3 enemyEyes;

	/// <summary>Where the enemy could last be reached, and where it was last known and could be (+0x1428, +0x141c).</summary>
	Vector3 enemyReachableAt, enemyGoal;

	/// <summary>Whether a flashlight on it wakes it (+0x1434).</summary>
	bool wakesByLight;

	/// <summary>Whom a noise gave away to it, until when; the game has one for everybody (0x100388b0).</summary>
	ScriptEntity heard;
	int heardUntil = -1;

	/// <summary>Hears the engine's stimuli, which other games' weapons make.</summary>
	SensesLayer ears;
	Stimulus? lastHeard;

	internal Vector3 EyePosition => WorldPosition + Vector3.Up * eyeHeight;
	internal bool WakesByLight => wakesByLight && !IsDead && !IsDormant;

	void SetUpSenses()
	{
		fieldOfView = MathF.Cos( (Number( "fov", 90 ) * 0.5f).DegreeToRadian() );
		// Else where its left eye is as it stands, or 6 below its top.
		eyeHeight = Key( "eye_height" ) is { Length: > 0 } ? Number( "eye_height" ) : EyeOf() ?? Box.Maxs.z - 6;
		if ( Monster is { } npc )
			npc.EyeHeight = eyeHeight;
		ears = Components.Get<SensesLayer>( FindMode.EverythingInSelf );
	}

	float? EyeOf()
	{
		if ( Key( "bone_leftEye" ) is not { Length: > 0 } bone )
			return null;
		if ( headModel is null )
			return bodyModel.JointIn( "idle", bone )?.z;
		return headModel.JointIn( "idle", bone ) is { } inHead && bodyModel.JointIn( "idle", headJoint ) is { } neck ? neck.z + inHead.z : null;
	}

	/// <summary>
	/// What it makes of somebody (0x100b22b0): nothing of what's hidden, neither an actor nor a player, or a player flying
	/// about; of another team it fights them, and goes for them unless they're not to be targeted; one of its own team is
	/// told about by their ranks, which only its scripts' masters use. An NPC of the engine is judged by the two's factions.
	/// </summary>
	int ReactionTo( ScriptEntity other )
	{
		var go = Doom3EntityEvents.ObjectOf( other );
		if ( !go.IsValid() || go == GameObject )
			return 0;
		if ( go.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is { } actor )
			return actor.Entity.IsHidden || actor.Team == Team ? 0 : Fights | Attacks;
		if ( Doom3Entity.PlayerOf( go ) is { } player )
			return Team == 0 || IsFlyingAbout( player ) || Doom3LevelChange.IsComing( player ) ? 0 : NpcConVars.NoTarget ? Fights : Fights | Attacks;
		return Monster is { } me && go.Components.Get<BaseNpc>() is { } npc && (me.GetDisposition( go ) == Disposition.Hostile || npc.GetDisposition( GameObject ) == Disposition.Hostile)
			? Fights | Attacks : 0;
	}

	/// <summary>Whether a player goes through walls, by the tag that Sandbox gives their body then.</summary>
	static bool IsFlyingAbout( PlayerController player ) => player.Body.IsValid() && player.Body.Tags.Has( "noclip" );

	/// <summary>Whether it takes someone for an enemy.</summary>
	bool IsHostileTo( ScriptEntity other ) => (ReactionTo( other ) & Fights) != 0;

	/// <summary>
	/// 0x1000fc30, for whoever it is. A player's are worked out from where they are now: their EyePosition is a frame behind,
	/// and one that has just been teleported would be seen where they were and be known where they are.
	/// </summary>
	static Vector3 EyesOf( GameObject go )
	{
		if ( go.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is { } actor )
			return actor.EyePosition;
		if ( Doom3Entity.PlayerOf( go ) is { } player )
			return player.WorldPosition + Vector3.Up * ((player.CurrentHeight - player.EyeDistanceFromTop) * player.WorldScale.z);
		return go.Components.Get<BaseNpc>() is { } npc ? npc.EyePosition : go.WorldPosition;
	}

	/// <summary>CheckFOV (0x1000fd40): level, as seen from its eyes; a <c>fov</c> of 0 sees all round.</summary>
	bool IsInView( Vector3 point )
	{
		if ( fieldOfView >= 1 )
			return true;
		return Vector3.Dot( Rotation.FromYaw( yaw ).Forward, (point - WorldPosition).WithZ( 0 ).Normal ) >= fieldOfView;
	}

	/// <summary>CanSee (0x10012ef0): nothing that's hidden, by a line between the two's eyes that nothing opaque is in.</summary>
	bool CanSee( GameObject go, bool inView )
	{
		if ( !go.IsValid() || go.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is { IsHidden: true } )
			return false;
		var eyes = EyesOf( go );
		return (!inView || IsInView( eyes )) && IsClear( EyePosition, eyes, go );
	}

	/// <summary>
	/// Whether there's nothing opaque between two points. Glass isn't; the game goes by the material's coverage, which a
	/// collider doesn't have, so a grate or fence that isn't glass is taken for opaque.
	/// </summary>
	bool IsClear( Vector3 from, Vector3 to, GameObject except = null )
	{
		// Through panes: a window may have two, each with two sides.
		for ( int panes = 0; panes < 8; panes++ )
		{
			var trace = Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( seesPast );
			if ( except.IsValid() )
				trace = trace.IgnoreGameObjectHierarchy( except );
			var hit = trace.Run();
			if ( !hit.Hit )
				return true;
			if ( hit.StartedSolid || Doom3Surfaces.TypeOf( hit ) != "glass" )
				return false;
			from = hit.EndPosition + hit.Direction;
			if ( Vector3.Dot( to - from, hit.Direction ) <= 0 )
				return true;
		}
		return false;
	}

	// ---- Looking for somebody

	/// <summary>
	/// The nearest player that it sees and would go for, where a player could see it (findEnemy, 0x100bfc20). The game takes
	/// the first by their numbers, of which its campaign has one. With no player, the nearest hostile NPC of the engine's.
	/// </summary>
	ScriptEntity FindEnemy( bool inView )
	{
		if ( Doom3Actors.Get( Scene ) is not { } system || !system.MayBeSeen( Area() ) )
			return null;
		GameObject best = null;
		float nearest = float.MaxValue;
		foreach ( var player in system.Players )
			if ( player.IsValid() && BaseNpc.IsLiveTarget( player.GameObject ) )
				Try( player.GameObject, ref best, ref nearest );
		if ( best is null )
			foreach ( var npc in system.Strangers )
				if ( npc.IsValid() && npc.Active && npc.Health > 0 )
					Try( npc.GameObject, ref best, ref nearest );
		return best is null ? null : system.EntityOf( best );

		void Try( GameObject go, ref GameObject best, ref float nearest )
		{
			float distance = go.WorldPosition.DistanceSquared( WorldPosition );
			if ( distance < nearest && (!inView || IsInView( EyesOf( go ) )) && (ReactionTo( system.EntityOf( go ) ) & Attacks) != 0 && CanSee( go, false ) )
				(best, nearest) = (go, distance);
		}
	}

	/// <summary>The nearest actor that's awake and alive, that it sees and would go for (findEnemyAI, 0x100bfcc0).</summary>
	ScriptEntity FindEnemyAI( bool inView )
	{
		ScriptEntity best = null;
		float nearest = float.MaxValue;
		foreach ( var other in Doom3Actors.Get( Scene ).All )
		{
			if ( !other.IsValid() || other == this || other.IsDead || other.IsDormant || other.script is null || (ReactionTo( other.Entity.Script ) & Attacks) == 0 )
				continue;
			float distance = other.WorldPosition.DistanceSquared( WorldPosition );
			if ( distance < nearest && CanSee( other.GameObject, inView ) )
				(best, nearest) = (other.Entity.Script, distance);
		}
		return best;
	}

	/// <summary>Whom it would go for in the reach of any of the combat nodes that it targets, seen or not (0x100bfe70).</summary>
	ScriptEntity FindEnemyInCombatNodes()
	{
		if ( Doom3Actors.Get( Scene ) is not { } system || !system.MayBeSeen( Area() ) )
			return null;
		foreach ( var player in system.Players )
		{
			if ( !player.IsValid() || !BaseNpc.IsLiveTarget( player.GameObject ) || (ReactionTo( system.EntityOf( player.GameObject ) ) & Attacks) == 0 )
				continue;
			foreach ( var node in CombatNodes() )
				if ( node.Contains( player.GameObject, player.WorldPosition ) )
					return system.EntityOf( player.GameObject );
		}
		return null;
	}

	/// <summary>The combat nodes that it targets and that are on.</summary>
	IEnumerable<Doom3CombatNode> CombatNodes()
	{
		foreach ( var target in Entity.TargetEntities() )
			if ( target.Components.Get<Doom3CombatNode>() is { IsOff: false } node )
				yield return node;
	}

	/// <summary>
	/// Somebody made a noise that gives them away (AlertAI, 0x100388b0), which a script has to ask for in this frame or the
	/// next. The mount's frames are 16 or 17 ms apart, the game's always 16.
	/// </summary>
	internal void Alert( ScriptEntity to, int now ) => (heard, heardUntil) = (to, now + 17);

	/// <summary>heardSound (0x100bffc0): who gave themselves away, within reach.</summary>
	ScriptEntity HeardSound( bool ignoresFriends )
	{
		if ( heard is null || heardUntil < Scripts.EventTime || Doom3EntityEvents.ObjectOf( heard ) is not { IsValid: true } go
			|| ignoresFriends && (ReactionTo( heard ) & Attacks) == 0 || !Doom3Actors.Get( Scene ).MayBeSeen( Area() )
			|| go.WorldPosition.DistanceSquared( WorldPosition ) >= HearingRange * HearingRange )
			return null;
		return heard;
	}

	/// <summary>
	/// A shot of a weapon that isn't Doom 3's, which reaches it by the engine's stimuli: heard once each, for as long as one
	/// of Doom 3's is.
	/// </summary>
	void Listen( int now )
	{
		if ( !ears.IsValid() || ears.Disturbance is not { Kind: StimulusKinds.Gunshot } noise || noise == lastHeard )
			return;
		lastHeard = noise;
		var source = noise.Source.IsValid() ? (GameObject)Doom3Entity.PlayerOf( noise.Source )?.GameObject ?? noise.Source.Components.GetInAncestorsOrSelf<BaseNpc>()?.GameObject : null;
		if ( source.IsValid() && source != GameObject && Doom3Actors.Get( Scene ).EntityOf( source ) is { } who )
			Alert( who, now );
	}

	// ---- Its enemy

	/// <summary>Where the floor is under somebody, if they're standing on or just above one (0x1001e7b0).</summary>
	Vector3? FloorUnder( GameObject go )
	{
		var at = go.WorldPosition;
		var hit = Scene.Trace.Ray( at + Vector3.Up, at + Vector3.Down * FloorReach ).IgnoreGameObjectHierarchy( go ).WithoutTags( fallsPast ).Run();
		return hit.Hit ? hit.EndPosition : null;
	}

	static bool IsOnLadder( GameObject go ) => Doom3Entity.PlayerOf( go ) is { IsClimbing: true };

	/// <summary>
	/// Where it would go to be with somebody: the floor under them, or where they are for one that flies; null for nowhere. By
	/// a map's own areas a player is where one of them was last near (0x10074250 remembers it, 0x10074340 answers with it),
	/// so that a big monster still goes to one who has gone where it's too wide to be.
	/// </summary>
	Vector3? StandsAt( GameObject go, bool needsFloor = true )
	{
		if ( moveType == MoveType.Fly )
			return go.WorldPosition;
		if ( IsOnLadder( go ) )
			return null;
		var floor = FloorUnder( go );
		if ( floor is null && needsFloor || Doom3Navigation.Get( Scene )?.AreasOf( areasName ) is not { } areas || Doom3Entity.PlayerOf( go ) is null )
			return floor;
		if ( floor is { } at && areas.IsNear( at, Box.Maxs.x ) )
			(lastNearAreas, lastNearAreasAt) = (go, at);
		return lastNearAreas == go ? lastNearAreasAt : floor;
	}

	GameObject lastNearAreas;
	Vector3 lastNearAreasAt;

	/// <summary>
	/// What it knows of its enemy, each frame before its script runs (UpdateEnemyPosition, 0x100b2bd0): whether it sees it
	/// and has it in view, and with that, or if it's the one that everybody hears and near enough, where it is.
	/// </summary>
	void UpdateEnemy( int now )
	{
		if ( EnemyObject is not { } go )
			return;
		// Whether there's a way there is only asked for while it goes there, and not every frame (WayToEnemy).
		if ( StandsAt( go ) is { } stands && move.Command != MoveCommand.ToEnemy )
			enemyReachableAt = stands;
		bool sees = CanSee( go, false );
		SetFlag( enemyVisibleField, sees );
		SetFlag( enemyInViewField, sees && IsInView( go.WorldPosition ) );
		if ( sees || heard == enemy && heardUntil >= now && go.WorldPosition.DistanceSquared( WorldPosition ) < HearingRange * HearingRange )
			KnowEnemy( go );
	}

	bool SeesEnemy => enemyVisibleField >= 0 && script.Entity.Fields[enemyVisibleField].X != 0;

	/// <summary>
	/// It knows where its enemy is now (SetEnemyPosition, 0x100b2890); if it's on its way there, that's where it goes, or as
	/// near as it last could.
	/// </summary>
	void KnowEnemy( GameObject go )
	{
		enemyAt = go.WorldPosition;
		enemyEyes = EyesOf( go ) - enemyAt;
		enemyGoal = enemyReachableAt;
		bool goes = move.Command == MoveCommand.ToEnemy;
		if ( StandsAt( go ) is not { } stands )
		{
			if ( goes )
				SetFlag( unreachableField, true );
			return;
		}
		if ( goes )
		{
			bool reaches = CanReach( stands );
			if ( reaches )
				enemyGoal = enemyReachableAt = stands;
			SetFlag( unreachableField, !reaches );
			move.Destination = moveType == MoveType.Fly ? OverEnemy( enemyGoal ) : enemyGoal;
		}
		else
			enemyGoal = stands;
	}

	/// <summary>enemyPositionValid (0x100b8260): it sees the enemy, or would if it were still where it was.</summary>
	bool IsEnemyPlaceKnown() => EnemyObject is not null && (SeesEnemy || IsClear( EyePosition, enemyAt + enemyEyes, EnemyObject ));

	/// <summary>Where the enemy will be, going on as it does from where it was last known (0x100c2ec0).</summary>
	Vector3 PredictEnemy( float seconds )
	{
		if ( EnemyObject is not { } go )
			return WorldPosition;
		var by = (Doom3Entity.PlayerOf( go )?.Velocity ?? go.Components.Get<Doom3Actor>( FindMode.EverythingInSelf )?.lastVelocity ?? BaseNpc.GetVelocity( go )) * seconds;
		if ( by.IsNearlyZero() )
			return enemyAt;
		var tr = Scene.Trace.Box( Box, enemyAt + Vector3.Up * StepHeight, enemyAt + Vector3.Up * StepHeight + by ).IgnoreGameObjectHierarchy( GameObject )
			.IgnoreGameObjectHierarchy( go ).WithoutTags( fallsPast ).Run();
		return enemyAt + by * tr.Fraction;
	}

	/// <summary>
	/// The combat node to fight from (getCombatNode, 0x100c0660): of those that it targets and whose reach has the enemy's
	/// last place, the nearest, if it's nearer than the enemy.
	/// </summary>
	ScriptEntity FindCombatNode()
	{
		if ( EnemyObject is not { } go || !IsEnemyPlaceKnown() )
			return null;
		ScriptEntity best = null;
		float nearest = WorldPosition.DistanceSquared( enemyAt );
		foreach ( var node in CombatNodes() )
		{
			float distance = node.WorldPosition.DistanceSquared( WorldPosition );
			if ( distance < nearest && node.Contains( go, enemyAt ) )
				(best, nearest) = (node.Components.Get<Doom3Entity>()?.Script, distance);
		}
		return best;
	}

	/// <summary>
	/// The nearest of its targets of a class that the enemy wouldn't see it at (getClosestHiddenTarget, 0x100c1e10), as far as
	/// it is to walk there.
	/// </summary>
	ScriptEntity FindHiddenTarget( string type )
	{
		if ( EnemyObject is null )
			return null;
		ScriptEntity best = null;
		float nearest = float.MaxValue;
		foreach ( var target in Entity.TargetEntities() )
		{
			if ( !type.Equals( target.Key( "classname" ), StringComparison.OrdinalIgnoreCase )
				|| IsClear( enemyAt + enemyEyes, target.WorldPosition + Vector3.Up * eyeHeight, EnemyObject ) || WayLength( target.WorldPosition ) is not { } length || length >= nearest )
				continue;
			(best, nearest) = (target.Script, length);
		}
		return best;
	}

	/// <summary>Of those that have an entity for an enemy, the nearest that it can get to (0x100c2af0).</summary>
	ScriptEntity ReachableEnemyOf( ScriptEntity whom )
	{
		ScriptEntity best = null;
		float nearest = float.MaxValue;
		foreach ( var other in Doom3Actors.Get( Scene ).All )
		{
			if ( !other.IsValid() || other == this || other.IsDead || other.Enemy != whom || whom is null || other.Entity.IsHidden )
				continue;
			float distance = other.WorldPosition.DistanceSquared( WorldPosition );
			if ( distance < nearest && CanReach( other.WorldPosition ) )
				(best, nearest) = (other.Entity.Script, distance);
		}
		return best;
	}

	/// <summary>What scripts ask of its senses.</summary>
	bool TryCallSenses( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			case "findEnemy":
				c.Return( FindEnemy( c.Bool( 0 ) ) );
				return true;
			case "findEnemyAI":
				c.Return( FindEnemyAI( c.Bool( 0 ) ) );
				return true;
			case "findEnemyInCombatNodes":
				c.Return( FindEnemyInCombatNodes() );
				return true;
			case "heardSound":
				c.Return( HeardSound( c.Bool( 0 ) ) );
				return true;
			case "closestReachableEnemyOfEntity":
				c.Return( ReachableEnemyOf( c.Entity( 0 ) ) );
				return true;
			// 0x100bfbe0
			case "canSee":
				c.Return( Doom3EntityEvents.ObjectOf( c.Entity( 0 ) ) is { IsValid: true } looked && CanSee( looked, false ) );
				return true;
			case "enemyPositionValid":
				c.Return( IsEnemyPlaceKnown() );
				return true;
			// 0x100c1110
			case "getEnemyEyePos":
				c.Return( enemyAt + enemyEyes );
				return true;
			case "predictEnemyPos":
				c.Return( PredictEnemy( c.Float( 0 ) ) );
				return true;
			case "getCombatNode":
				c.Return( FindCombatNode() );
				return true;
			// 0x100c0850: by where the enemy is, or by where it was last known.
			case "enemyInCombatCone":
				c.Return( EnemyObject is { } fought && Doom3EntityEvents.ObjectOf( c.Entity( 0 ) )?.Components.Get<Doom3CombatNode>() is { } cone
					&& cone.Contains( fought, c.Bool( 1 ) ? fought.WorldPosition : enemyAt ) );
				return true;
			case "getClosestHiddenTarget":
				c.Return( FindHiddenTarget( c.String( 0 ) ) );
				return true;
			// 0x100bf970
			case "wakeOnFlashlight":
				wakesByLight = c.Bool( 0 );
				return true;
		}
		return false;
	}
}

/// <summary>
/// An <c>ai_attackcone</c> or the like of a map (idCombatNode): where a monster fights from, once its enemy is in the
/// node's reach. Being activated turns it off and on.
/// </summary>
[Title( "Doom 3 Combat Node" ), Category( "Doom 3" ), Icon( "track_changes" )]
public sealed class Doom3CombatNode : Component, IDoom3Activatable, IDoom3Saved, IDoom3ScriptEvents
{
	/// <summary>Somebody has attacked from it, after which one with <c>use_once</c> is off (0x100b5ad0).</summary>
	bool IDoom3ScriptEvents.OnScriptEvent( ref ScriptCall c )
	{
		if ( c.Name != "markUsed" )
			return false;
		if ( Doom3EntitySync.IsAuthority && Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is { } entity && Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "use_once" ) ?? "", true ) != 0 )
			IsOff = true;
		return true;
	}

	/// <summary>How far its reach begins and ends, how high it is around <see cref="Offset"/>, and how wide, in degrees (Spawn, 0x100b5730).</summary>
	[Property] public float Near { get; set; }
	[Property] public float Far { get; set; }
	[Property] public float Height { get; set; }
	[Property] public float Angle { get; set; }
	[Property] public Vector3 Offset { get; set; }

	[Property] public bool IsOff { get; set; }

	/// <summary>Whether somebody is in its reach, being at a place (0x100b5950).</summary>
	internal bool Contains( GameObject go, Vector3 at )
	{
		float height = go.Components.Get<Doom3Actor>( FindMode.EverythingInSelf )?.Height ?? Doom3Entity.PlayerOf( go )?.CurrentHeight ?? 72;
		var from = WorldPosition + Offset;
		float lowest = from.z - Height / 2;
		if ( at.z + height < lowest || at.z >= lowest + Height )
			return false;
		var way = at - from;
		float yaw = WorldRotation.Yaw(), along = Vector3.Dot( way, Rotation.FromYaw( yaw ).Forward );
		return along >= Near && along <= Far
			&& Vector3.Dot( way, Rotation.FromYaw( yaw + Angle / 2 - 90 ).Forward ) >= 0
			&& Vector3.Dot( way, Rotation.FromYaw( yaw - Angle / 2 + 90 ).Forward ) >= 0;
	}

	public void Activate( GameObject activator )
	{
		if ( Doom3EntitySync.IsAuthority )
			IsOff = !IsOff;
	}

	string IDoom3Saved.StateName => "combatNode";

	void IDoom3Saved.KeepState( Doom3StateFields state ) => IsOff = state.Value( "off", IsOff );
}
