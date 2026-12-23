using IdTech4.Scripting;
using Sandbox.Diagnostics;

namespace IdTech4;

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

	/// <summary>One game frame on the host.</summary>
	internal void Think( int now, int previous, Action<string, Exception> failed )
	{
		if ( actors.Count == 0 )
			return;
		using var profile = ScopeThink.Start();
		UpdateAreas();
		// From a copy: one may come or go as another thinks.
		thinking.Clear();
		thinking.AddRange( actors );
		foreach ( var actor in thinking )
		{
			if ( !actor.IsValid() || !actor.Active )
				continue;
			try
			{
				actor.Think( now, previous, this );
			}
			catch ( Exception ex )
			{
				failed( $"{actor.GameObject?.Name}'s thinking", ex );
			}
		}
		thinking.Clear();
	}

	/// <summary>Whether anyone has an entity for an enemy (its enemy list, 0x10012090).</summary>
	internal bool HasEnemies( ScriptEntity of )
	{
		foreach ( var actor in actors )
			if ( actor.IsValid() && actor.Enemy == of )
				return true;
		return false;
	}

	/// <summary>What's bound to an actor's joints.</summary>
	internal IEnumerable<Doom3JointFollower> FollowersOf( Doom3Entity master ) => followers.Where( x => x.IsValid() && x.MasterNumber == master.Number && master.Number >= 0 );

	void PlaceOnJoints()
	{
		if ( Scene.IsEditor || withHeads.Count == 0 && followers.Count == 0 )
			return;
		using var profile = ScopePlace.Start();
		foreach ( var actor in withHeads )
			if ( actor.IsValid() )
				actor.PlaceHead();
		for ( int i = followers.Count - 1; i >= 0; i-- )
			if ( followers[i].IsValid() )
				followers[i].Place();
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
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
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
		if ( MasterNumber >= 0 && IsProxy || actor.IsValid() && actor.IsDormant || Space() is not { } space )
			return;
		var at = space.ToWorld( Offset );
		if ( Components.Get<Doom3BindPosition>() is { } kept )
			at.Rotation = kept.Turn;
		if ( WorldPosition != at.Position || WorldRotation != at.Rotation )
			WorldTransform = at.WithScale( WorldScale );
	}
}
