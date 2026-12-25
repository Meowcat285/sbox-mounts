using IdTech4.Scripting;
using Sandbox.Diagnostics;
using Sandbox.Npcs;

namespace IdTech4;

/// <summary>A trigger that monsters touch as they move, by its box in the world, on the host.</summary>
interface IDoom3TouchedByActors
{
	BBox TouchedIn { get; }
	bool Touches( BBox box ) => TouchedIn.Overlaps( box );
	void TouchedBy( Doom3Actor actor );
}

/// <summary>
/// An NPC of the engine as an actor's scripts see it: whom it fights, with what they ask of an enemy. A save of the map can't
/// name it.
/// </summary>
sealed class Doom3NpcScript : IScriptEventHandler
{
	readonly BaseNpc npc;

	public ScriptEntity Script { get; }
	public GameObject GameObject => npc.IsValid() ? npc.GameObject : null;
	public string Kind => "npc";

	public Doom3NpcScript( BaseNpc npc )
	{
		this.npc = npc;
		Script = new ScriptEntity( npc.GameObject.Name, this );
	}

	public bool TryCall( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			case "getHealth":
				c.Return( npc.IsValid() ? npc.Health : 0 );
				return true;
			case "getOrigin" or "getWorldOrigin":
				c.Return( npc.IsValid() ? npc.WorldPosition : Vector3.Zero );
				return true;
			case "getLinearVelocity":
				c.Return( npc.IsValid() ? BaseNpc.GetVelocity( npc.GameObject ) : Vector3.Zero );
				return true;
			case "getAngles":
				c.Return( new Vector3( 0, npc.IsValid() ? npc.WorldRotation.Yaw() : 0, 0 ) );
				return true;
			case "getKey":
				c.Return( "" );
				return true;
			case "getFloatKey" or "getIntKey":
				c.Return( 0f );
				return true;
		}
		return false;
	}
}

/// <summary>
/// The scene's <see cref="Doom3Actor"/>s: has them think in the game's frames, knows which of them nobody could see or come
/// to, and puts what's on their joints where those are drawn. Does nothing while there are none.
/// </summary>
/// <remarks>
/// <para>
/// Who's dormant is by the areas of the map (CheckDormant, base gamex86.dll 0x1001c520, over the two sets that 0x10036e20
/// gathers from every player's area). One whose area isn't joined to a player's, a portal counting as shut while a door
/// shuts it, is dormant 3 seconds after it was last joined. One that's joined and has never been awake yet stays dormant
/// until it's also where a player's area could see with every door open; from then on it's only the first rule.
/// </para>
/// <para>
/// The second set is the game's list of what each area may see (idPVS), which it works out from the map as it loads; here
/// it's worked out from the portals, more roughly (<see cref="Doom3Areas.AddMaybeSeen"/>), so one or another may wake
/// sooner than in the game.
/// </para>
/// </remarks>
public sealed class Doom3Actors : GameObjectSystem<Doom3Actors>
{
	/// <summary>How long after it was last joined to a player's area one stays awake (0x1001c55d).</summary>
	const int AwakeMs = 3000;

	static readonly ProfileScope ScopeThink = new( "Doom3Actors.Think" );
	static readonly ProfileScope ScopeAreas = new( "Doom3Actors.Areas" );
	static readonly ProfileScope ScopePlace = new( "Doom3Actors.PlaceOnJoints" );

	readonly List<Doom3Actor> actors = [], thinking = [], withHeads = [];
	readonly List<Doom3JointFollower> followers = [];

	public Doom3Actors( Scene scene ) : base( scene )
	{
		// The engine poses the bodies in this stage at 0, before anything is drawn.
		Listen( Stage.UpdateBones, 1, PlaceOnJoints, "Doom3Actors.PlaceOnJoints" );
	}

	internal int Count => actors.Count;
	internal IReadOnlyList<Doom3Actor> All => actors;

	internal void Add( Doom3Actor actor )
	{
		if ( !actors.Contains( actor ) )
			actors.Add( actor );
		if ( actor.HasHead && !withHeads.Contains( actor ) )
			withHeads.Add( actor );
	}

	internal void Remove( Doom3Actor actor )
	{
		actors.Remove( actor );
		withHeads.Remove( actor );
	}

	internal void Add( Doom3JointFollower follower )
	{
		if ( !followers.Contains( follower ) )
			followers.Add( follower );
	}

	internal void Remove( Doom3JointFollower follower ) => followers.Remove( follower );

	// ---- Who's there, for them

	readonly List<PlayerController> players = [];
	readonly List<BaseNpc> strangers = [];
	readonly Dictionary<GameObject, ScriptEntity> npcEntities = [];
	int strangersKnown = int.MinValue / 2;

	/// <summary>The players in this frame, and the engine's NPCs that aren't Doom 3's as of a quarter of a second ago at most.</summary>
	internal IReadOnlyList<PlayerController> Players => players;
	internal IReadOnlyList<BaseNpc> Strangers => strangers;

	void FindOthers( int now )
	{
		players.Clear();
		players.AddRange( Scene.GetAllComponents<PlayerController>() );
		if ( now - strangersKnown is >= 0 and < 250 )
			return;
		strangersKnown = now;
		strangers.Clear();
		foreach ( var npc in Scene.GetAllComponents<BaseNpc>() )
			if ( npc is not Doom3Monster )
				strangers.Add( npc );
		if ( npcEntities.Count == 0 )
			return;
		foreach ( var (go, entity) in npcEntities )
			if ( !go.IsValid() )
			{
				entity.IsRemoved = true;
				npcEntities.Remove( go );
			}
	}

	/// <summary>What scripts know somebody by: an actor or anything else of a map, a player, or an NPC of the engine; null for whatever else.</summary>
	internal ScriptEntity EntityOf( GameObject go )
	{
		if ( !go.IsValid() )
			return null;
		if ( Doom3Entity.PlayerOf( go ) is not null )
			return Doom3ScriptSystem.Get( Scene )?.Players.EntityOf( go );
		if ( go.Components.GetInAncestorsOrSelf<Doom3Entity>() is { Number: >= 0 } mapped )
			return mapped.Script;
		if ( go.Components.GetInAncestorsOrSelf<BaseNpc>() is not { } npc || npc is Doom3Monster )
			return null;
		if ( !npcEntities.TryGetValue( npc.GameObject, out var entity ) )
			npcEntities[npc.GameObject] = entity = new Doom3NpcScript( npc ).Script;
		return entity;
	}

	/// <summary>Whether a player could see into an area, or come there: what the game asks of its areas before anybody looks or listens (0x10036100).</summary>
	internal bool MayBeSeen( int area ) => !areasKnown || (uint)area >= (uint)seen.Length || joined[area] && seen[area];

	/// <summary>Ways that aren't urgent are looked for by so many a frame, whoever asks first.</summary>
	const int SearchesPerFrame = 2;
	int searches;

	internal bool MaySearch() => searches++ < SearchesPerFrame;

	/// <summary>
	/// Somebody gave themselves away to everyone by a noise, on the host (see <see cref="Doom3Actor.Alert"/>): in the game a
	/// weapon that isn't silent, what a projectile blows up in, and hurting or killing a monster.
	/// </summary>
	internal void Alert( ScriptEntity to )
	{
		if ( to is null || actors.Count == 0 || Doom3ScriptSystem.Get( Scene ) is not { } system )
			return;
		foreach ( var actor in actors )
			if ( actor.IsValid() && !actor.IsDead )
				actor.Alert( to, system.EventTime );
	}

	/// <summary>
	/// A noise of a Doom 3 weapon or what it launched, on the host: for Doom 3's actors, and if it's
	/// <paramref name="loud"/>, as the engine's own weapons tell its NPCs of theirs.
	/// </summary>
	internal static void Alert( Scene scene, GameObject by, Vector3 at, bool loud )
	{
		if ( !by.IsValid() || !Doom3EntitySync.IsAuthority || Get( scene ) is not { } system )
			return;
		if ( system.actors.Count > 0 )
			system.Alert( system.EntityOf( by ) );
		if ( loud )
			scene.GetSystem<NpcSystem>()?.EmitStimulus( StimulusKinds.Gunshot, at, by, 3000, 1.5f );
	}

	// ---- What they touch

	readonly List<IDoom3TouchedByActors> touched = [], touchedNow = [];

	internal void Add( IDoom3TouchedByActors volume ) => touched.Add( volume );
	internal void Remove( IDoom3TouchedByActors volume ) => touched.Remove( volume );

	/// <summary>An actor has moved: it touches the triggers that its box is in (TouchTriggers, 0x1001f1e0).</summary>
	internal void TouchedBy( Doom3Actor actor )
	{
		var box = actor.Bounds;
		touchedNow.Clear();
		foreach ( var volume in touched )
			if ( volume.Touches( box ) )
				touchedNow.Add( volume );
		// Those first, as touching one may add or remove others.
		foreach ( var volume in touchedNow )
			if ( volume is Component { IsValid: true, Active: true } && actor.IsValid() )
				volume.TouchedBy( actor );
		touchedNow.Clear();
	}

	// ---- Flashlights

	/// <summary>
	/// What the beams of Doom 3's flashlights fall on, on the host (0x100a4dc0): it wakes a monster that sleeps until then,
	/// and touches a <c>flashlight_trigger</c>. As the game's, one line straight ahead and one that goes round in the cone.
	/// </summary>
	void Shine( int now )
	{
		bool anyone = false;
		foreach ( var actor in actors )
			anyone |= actor.IsValid() && actor.WakesByLight;
		foreach ( var volume in touched )
			anyone |= volume is Doom3Trigger { TouchFlashlight: true };
		if ( !anyone )
			return;
		foreach ( var player in players )
		{
			if ( !player.IsValid() || player.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants )?.ActiveItem is not Doom3Weapon { FlashlightOn: true, Weapon.FlashIsPointLight: false } weapon )
				continue;
			var (target, up, right) = weapon.FlashlightCone;
			var eye = player.EyeTransform;
			float seconds = now * 0.001f;
			var ahead = eye.Rotation * target;
			FallsOn( player, eye.Position, ahead );
			FallsOn( player, eye.Position, ahead + eye.Rotation * up * MathF.Sin( 31.34f * seconds ) + eye.Rotation * right * MathF.Sin( 12.17f * seconds ) );
		}
	}

	void FallsOn( PlayerController player, Vector3 from, Vector3 by )
	{
		var hit = Scene.Trace.Ray( from, from + by ).IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger", "playerclip", "ragdoll", "debris", MapBuilder.ActorClipTag ).Run();
		float reach = hit.Hit ? hit.Distance : by.Length;
		var ray = new Ray( from, by.Normal );
		foreach ( var volume in touched )
			if ( volume is Doom3Trigger { TouchFlashlight: true, Active: true } trigger && trigger.TouchedIn.Trace( ray, reach, out _ ) )
			{
				trigger.FlashedBy( player.GameObject );
				return;
			}
		if ( hit.GameObject?.Components.GetInAncestorsOrSelf<Doom3Actor>() is { WakesByLight: true } woken )
			woken.Activate( player.GameObject );
	}

	readonly List<(Doom3Actor Actor, PlayerController Player)> pushed = [];

	/// <summary>Who walks into them, on the host: a player whose body is at one's box and who wants to go that way (0x10071480).</summary>
	void Push()
	{
		const float Gap = 2;
		pushed.Clear();
		foreach ( var player in players )
		{
			if ( !player.IsValid() || player.WishVelocity.WithZ( 0 ) is not { LengthSquared: > 1 } wish )
				continue;
			var feet = player.WorldPosition;
			float height = player.BodyHeight, reach = player.BodyRadius + Gap;
			foreach ( var actor in actors )
			{
				if ( !actor.IsValid() || !actor.IsInTheWay )
					continue;
				var box = actor.Bounds;
				if ( feet.z > box.Maxs.z || feet.z + height < box.Mins.z )
					continue;
				var toward = (box.ClosestPoint( feet ) - feet).WithZ( 0 );
				if ( toward.LengthSquared <= reach * reach && Vector3.Dot( wish.Normal, toward.Normal ) > 0.1f )
					pushed.Add( (actor, player) );
			}
		}
		// Those first, as one that wakes may bring others or take them away.
		foreach ( var (actor, player) in pushed )
			if ( actor.IsValid() && player.IsValid() )
				actor.PushedBy( player.GameObject );
		pushed.Clear();
	}

	/// <summary>One game frame on the host.</summary>
	internal void Think( int now, int previous, Action<string, Exception> failed )
	{
		if ( actors.Count == 0 )
			return;
		using var profile = ScopeThink.Start();
		FindOthers( now );
		UpdateAreas();
		searches = 0;
		Shine( now );
		Push();
		// From a copy: one may come or go as another thinks.
		thinking.Clear();
		thinking.AddRange( actors );
		foreach ( var actor in thinking )
		{
			if ( !actor.IsValid() || !actor.Active )
				continue;
			try
			{
				Thinking = actor;
				actor.Think( now, previous, this );
			}
			catch ( Exception ex )
			{
				failed( $"{actor.GameObject?.Name}'s thinking", ex );
			}
		}
		Thinking = null;
		thinking.Clear();
	}

	/// <summary>The one whose turn it is in this frame, whose script may call another's.</summary>
	internal Doom3Actor Thinking { get; private set; }

	/// <summary>Whether anyone has an entity for an enemy (its enemy list, 0x10012090).</summary>
	internal bool HasEnemies( ScriptEntity of )
	{
		foreach ( var actor in actors )
			if ( actor.IsValid() && actor.Enemy == of )
				return true;
		return false;
	}

	/// <summary>The next living one after another, or the first, that has an entity for an enemy (0x100120a0); null after the last.</summary>
	internal ScriptEntity NextEnemy( ScriptEntity of, ScriptEntity after )
	{
		bool isPast = after is null || after == of;
		foreach ( var actor in actors )
		{
			if ( !actor.IsValid() || actor.Enemy != of )
				continue;
			var one = actor.Components.Get<Doom3Entity>()?.Script;
			if ( isPast && actor.Traced.Health > 0 )
				return one;
			isPast |= one == after;
		}
		return null;
	}

	/// <summary>The one nearest to a place of those that have an entity for an enemy and aren't hidden (0x10010440), or null.</summary>
	internal ScriptEntity ClosestEnemy( ScriptEntity of, Vector3 to )
	{
		ScriptEntity closest = null;
		float nearest = float.MaxValue;
		foreach ( var actor in actors )
		{
			if ( !actor.IsValid() || actor.IsDead || actor.Enemy != of || actor.WorldPosition.Distance( to ) is var distance && distance >= nearest
				|| actor.Components.Get<Doom3Entity>() is not { IsHidden: false } one )
				continue;
			(closest, nearest) = (one.Script, distance);
		}
		return closest;
	}

	/// <summary>What's bound to an actor's joints.</summary>
	internal IEnumerable<Doom3JointFollower> FollowersOf( Doom3Entity master ) => followers.Where( x => x.IsValid() && x.MasterNumber == master.Number && master.Number >= 0 );

	void PlaceOnJoints()
	{
		if ( Scene.IsEditor || actors.Count == 0 && followers.Count == 0 )
			return;
		using var profile = ScopePlace.Start();
		int now = Doom3ScriptSystem.Get( Scene )?.GameTime ?? 0;
		// Where it looks turns the joints that all the rest goes on.
		foreach ( var actor in actors )
			if ( actor.IsValid() && actor.Looks )
				actor.PlaceLook( now );
		foreach ( var actor in withHeads )
			if ( actor.IsValid() )
				actor.PlaceHead();
		for ( int i = followers.Count - 1; i >= 0; i-- )
			if ( followers[i].IsValid() )
				followers[i].Place();
		foreach ( var actor in actors )
			if ( actor.IsValid() && actor.ShowsAttack )
				actor.PlaceAttack();
		foreach ( var actor in actors )
			if ( actor.IsValid() && actor.Smokes )
				actor.LetSmokeGo( now );
	}

	// ---- Who's dormant

	/// <summary>The areas joined to a player's, and those that a player's could see, when the players were in these areas and the doors like this.</summary>
	bool[] joined, seen, one;
	readonly List<int> playerAreas = [], playerAreasNow = [];
	bool[] doors = [];
	bool areasKnown;

	void UpdateAreas()
	{
		if ( Doom3Areas.Get( Scene ) is not { } areas || areas.DoorStates() is not { } states )
		{
			areasKnown = false;
			return;
		}
		playerAreasNow.Clear();
		foreach ( var player in players )
			if ( areas.AreaOf( player.WorldPosition + Vector3.Up * 32 ) is >= 0 and var area && !playerAreasNow.Contains( area ) )
				playerAreasNow.Add( area );
		// A player outside every area (noclip) leaves things as they were.
		if ( playerAreasNow.Count == 0 && areasKnown || areasKnown && playerAreasNow.SequenceEqual( playerAreas ) && states.Shut.AsSpan().SequenceEqual( doors ) )
			return;
		using var profile = ScopeAreas.Start();
		playerAreas.Clear();
		playerAreas.AddRange( playerAreasNow );
		if ( doors.Length != states.Shut.Length )
			doors = new bool[states.Shut.Length];
		states.Shut.CopyTo( doors, 0 );
		int count = areas.AreaCount;
		if ( joined?.Length != count )
			(joined, seen) = (new bool[count], new bool[count]);
		Array.Clear( joined );
		Array.Clear( seen );
		foreach ( int area in playerAreas )
		{
			if ( areas.Flood( area, IsShut, ref one ) )
				for ( int i = 0; i < count; i++ )
					joined[i] |= one[i];
			areas.AddMaybeSeen( area, seen );
		}
		areasKnown = playerAreas.Count > 0;
	}

	bool IsShut( int portal ) => (uint)portal < (uint)doors.Length && doors[portal];

	bool[] seenFrom;

	/// <summary>Whether places on the floor are out of sight of an area that somebody stands in, to be asked at once; null where that isn't known.</summary>
	internal Predicate<Vector3> HiddenFrom( Vector3 feet )
	{
		if ( !areasKnown || Doom3Areas.Get( Scene ) is not { } areas || areas.AreaOf( feet + Vector3.Up * 32 ) is not (>= 0 and var from) || !areas.Flood( from, IsShut, ref one ) )
			return null;
		if ( seenFrom?.Length != areas.AreaCount )
			seenFrom = new bool[areas.AreaCount];
		Array.Clear( seenFrom );
		areas.AddMaybeSeen( from, seenFrom );
		return x => areas.AreaOf( x + Vector3.Up * 32 ) is >= 0 and var area && !(one[area] && seenFrom[area]);
	}

	/// <summary>Whether an actor is dormant now (see the remarks).</summary>
	/// <param name="area">The area it's in, or -1 for none, which is taken as anywhere.</param>
	/// <param name="now">The game time.</param>
	/// <param name="unseenSince">When it was first found not to be joined to a player's area, or -1.</param>
	/// <param name="awakened">Whether it has ever been awake.</param>
	internal bool IsDormant( int area, int now, ref int unseenSince, ref bool awakened )
	{
		if ( !areasKnown || (uint)area >= (uint)joined.Length )
			return false;
		if ( !joined[area] )
		{
			if ( unseenSince < 0 )
				unseenSince = now;
			return now - unseenSince >= AwakeMs;
		}
		unseenSince = -1;
		if ( !awakened && !seen[area] )
			return true;
		awakened = true;
		return false;
	}
}

/// <summary>
/// Kept on a joint of an actor, where it was put: something bound to a monster by <c>bindToJoint</c> (a zombie's flashlight),
/// or part of one (<c>def_attach</c>). Every machine puts its own copy there, as each poses the monster itself. Without a
/// joint it's kept by the monster's origin; one that's an actor itself is kept so by whatever it's bound to, on the host.
/// </summary>
/// <remarks>
/// It isn't made a child of the monster: a network object's children go to the clients with it, and they have their own.
/// </remarks>
[Title( "Doom 3 Joint Follower" ), Category( "Doom 3" ), Icon( "link" )]
public sealed class Doom3JointFollower : Component
{
	/// <summary>The number of the map entity that it's bound to, or -1 for the actor it's a part of.</summary>
	[Property] public int MasterNumber { get; set; } = -1;
	[Property] public string Joint { get; set; }

	/// <summary>Where it is from the joint, or from the master without one.</summary>
	[Property] public Transform Offset { get; set; }

	/// <summary>Whether it goes when the actor dies (<c>remove</c>).</summary>
	[Property] public bool GoesAtDeath { get; set; }

	Doom3Entity master;
	Doom3Actor actor;

	/// <summary>Whether something bound to a master is kept so rather than put under it: either of them is an actor.</summary>
	internal static bool IsFor( Doom3Entity bound, Doom3Entity master ) =>
		master.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is not null || bound.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is not null;

	internal Doom3Entity Master => master.IsValid() ? master : master = MasterNumber < 0
		? Components.Get<Doom3Entity>( FindMode.InAncestors ) : Doom3EntitySync.Get( Scene )?.EntityOf( MasterNumber );

	protected override void OnEnabled()
	{
		Doom3Actors.Get( Scene )?.Add( this );
		// A light is told before it first moves (see Doom3Light.Follow).
		if ( MasterNumber >= 0 && !Scene.IsEditor )
			Doom3Light.Of( Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) )?.Follow();
	}

	protected override void OnDisabled() => Doom3Actors.Get( Scene )?.Remove( this );

	/// <summary>Bound to an entity now, where it is, on the host.</summary>
	internal void Bind( Doom3Entity to, string joint )
	{
		(master, actor, MasterNumber, Joint) = (to, null, to.Number, joint);
		StayHere();
	}

	/// <summary>Kept from now on where it is.</summary>
	internal void StayHere()
	{
		if ( Space() is { } space )
			Offset = space.ToLocal( WorldTransform );
	}

	/// <summary>Kept from now on at another place from the joint or its master, and put there.</summary>
	internal void Put( Transform offset )
	{
		Offset = offset;
		Place();
	}

	/// <summary>What <see cref="Offset"/> is in, or null once its master has been destroyed, until it goes too (see <see cref="Doom3ScriptSystem.Lost"/>).</summary>
	Transform? Space()
	{
		if ( Master is not { } to || !to.IsValid() )
			return null;
		if ( !actor.IsValid() )
			actor = to.Components.Get<Doom3Actor>( FindMode.EverythingInSelf );
		return !string.IsNullOrEmpty( Joint ) && actor.IsValid() && actor.TryGetJoint( Joint, out var joint ) ? joint : to.WorldTransform;
	}

	internal void Place()
	{
		if ( MasterNumber >= 0 && IsProxy || actor.IsValid() && actor.IsAtRest || Space() is not { } space )
			return;
		var at = space.ToWorld( Offset );
		if ( Components.Get<Doom3BindPosition>() is { } kept )
			at.Rotation = kept.Turn;
		if ( WorldPosition != at.Position || WorldRotation != at.Rotation )
			WorldTransform = at.WithScale( WorldScale );
	}
}
