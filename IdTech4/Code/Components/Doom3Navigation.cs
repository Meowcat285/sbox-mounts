using IdTech4.Actors;
using IdTech4.Formats;
using Sandbox.Diagnostics;
using Sandbox.Navigation;
using Sandbox.Physics;
using Sandbox.Volumes;

namespace IdTech4;

/// <summary>
/// Finds actors their ways, on the host: over the scene's navmesh, where the game has areas that were compiled with the map
/// (<c>.aas</c>). On a Doom 3 map the mesh is made for its monsters (<see cref="Doom3MapNavigation"/>); on any other it's
/// taken as it is. Does nothing until an actor asks.
/// </summary>
/// <remarks>
/// The game has areas for six sizes of monster, the mesh one. Nearly every class uses those of 48 units across and 82 high.
/// The few that are larger (pinky, hell knight, mancubus, guardian, sabaoth, cyberdemon, vagary) go by the game's own areas
/// on the maps that have some for them (<see cref="MonsterAreas"/>): those of the campaign with such a monster. A scene has
/// one mesh, and by one that's made for a zombie a mancubus was sent where it doesn't fit. Anywhere else they do go by it:
/// they're stopped there as by anything else in their way, and try another direction.
/// </remarks>
public sealed class Doom3Navigation : GameObjectSystem<Doom3Navigation>
{
	/// <summary>The engine's tag for what the navmesh leaves out.</summary>
	internal const string LeftOutTag = "nonav";

	/// <summary>How far from the mesh a place may be to count as on it, sideways and up or down.</summary>
	const float OffMeshAcross = 48, OffMeshUp = 80;

	static readonly ProfileScope ScopeFind = new( "Doom3Navigation.Find" );
	static readonly ProfileScope ScopeSearch = new( "Doom3Navigation.Search" );

	/// <summary>What came of looking for a way.</summary>
	internal enum Answer
	{
		/// <summary>There's no mesh, or not here.</summary>
		NoMesh,
		NoWay,
		Way,
	}

	public Doom3Navigation( Scene scene ) : base( scene )
	{
		// The engine makes the mesh's changed tiles between these two, and nothing else runs there.
		Listen( Stage.PhysicsStep, int.MaxValue, () => ShowClip( true ), "Doom3Navigation.ShowClip" );
		Listen( Stage.FinishFixedUpdate, int.MinValue, () => ShowClip( false ), "Doom3Navigation.HideClip" );
	}

	void ShowClip( bool isMaking )
	{
		if ( Map.IsValid() )
			Map.IsClipSeen = isMaking || !Map.IsReady;
	}

	/// <summary>Whose links ways go by: only where it drops down, never one that takes a jump.</summary>
	NavMeshAgent walker;

	NavMeshAgent Walker
	{
		get
		{
			if ( walker.IsValid() )
				return walker;
			var go = new GameObject( false, "Doom 3 ways" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
			walker = go.AddComponent<NavMeshAgent>( false );
			walker.AllowAllLinkTypes = false;
			walker.AllowedLinkTypes = [Sandbox.Engine.Resources.NavMeshLinkType.Drop];
			return walker;
		}
	}

	/// <summary>The map whose navigation this is, if there's one with actors.</summary>
	internal Doom3MapNavigation Map { get; set; }

	/// <summary>Whether there's a mesh to find ways on now.</summary>
	internal bool HasMesh => Scene.NavMesh is { IsEnabled: true, IsGenerating: false } && (!Map.IsValid() || Map.IsReady);

	/// <summary>The corners of the way from one place on a floor to another, without where it starts.</summary>
	internal Answer Find( Vector3 from, Vector3 to, List<Vector3> corners )
	{
		corners.Clear();
		if ( !HasMesh )
			return Answer.NoMesh;
		using var profile = ScopeFind.Start();
		var path = Scene.NavMesh.CalculatePath( new CalculatePathRequest { Start = from, Target = to, Agent = Walker } );
		if ( path.Status == NavMeshPathStatus.StartNotFound || path.IsValid && !IsAt( path.Points[0].Position, from ) )
			return Answer.NoMesh;
		if ( path.Status != NavMeshPathStatus.Complete || path.Points.Count == 0 || !IsAt( path.Points[^1].Position, to ) )
			return Answer.NoWay;
		for ( int i = 1; i < path.Points.Count; i++ )
			corners.Add( path.Points[i].Position );
		if ( corners.Count == 0 )
			corners.Add( to );
		return Answer.Way;
	}

	/// <summary>The map's own areas of one size, or null if it has none or they're what the mesh is made after.</summary>
	internal MonsterAreas AreasOf( string name ) => Map.IsValid() ? Map.AreasOf( name ) : null;

	/// <summary>The map's own areas of any size, or null if it has none: the mesh is only over floors, which who flies doesn't keep to.</summary>
	internal MonsterAreas AllAreasOf( string name ) => Map.IsValid() ? Map.AllAreasOf( name ) : null;

	/// <summary>Whether those areas allow a straight move, by ledges above all; always on a map without them.</summary>
	internal bool Allows( string areas, Vector3 from, Vector3 by ) => !Map.IsValid() || Map.AllAreasOf( areas )?.Allows( from, by ) != false;

	readonly List<BBox> blocks = [];

	/// <summary>The same through a map's own areas, for one that's so wide to either side of its middle, and may fly.</summary>
	internal Answer Find( MonsterAreas areas, float halfWidth, Vector3 from, Vector3 to, List<Vector3> corners, bool flies = false )
	{
		using var profile = ScopeFind.Start();
		blocks.Clear();
		foreach ( var area in Scene.GetAll<NavMeshArea>() )
			if ( area is { Active: true, IsBlocker: true } && area.SceneVolume.Type == SceneVolume.VolumeTypes.Box )
			{
				// Down to the lowest floor that an area is looked for at: a lift's shaft goes on under its door.
				var box = area.SceneVolume.Box.Transform( area.WorldTransform );
				blocks.Add( new BBox( box.Mins - Vector3.Up * MonsterAreas.Below, box.Maxs ) );
			}
		return areas.Find( from, to, MathF.Max( halfWidth, OffMeshAcross ), blocks, halfWidth, corners, flies ) switch { null => Answer.NoMesh, true => Answer.Way, _ => Answer.NoWay };
	}

	/// <summary>
	/// Moves a way's turns off what they go round, where there's room for that: the mesh keeps a round agent clear of it, and
	/// a square box of half that width catches on it with a corner.
	/// </summary>
	internal void MakeRoom( Vector3 from, List<Vector3> corners, float halfWidth )
	{
		float farther = halfWidth * 1.45f - Doom3MapNavigation.Radius;
		if ( farther <= 0 )
			return;
		var before = from;
		for ( int i = 0; i < corners.Count - 1; i++ )
		{
			var corner = corners[i];
			var outward = (corner - before).WithZ( 0 ).Normal - (corners[i + 1] - corner).WithZ( 0 ).Normal;
			before = corner;
			if ( outward.LengthSquared > 0.02f && Scene.NavMesh.GetClosestPoint( BBox.FromPositionAndSize( corner + outward.Normal * farther, new Vector3( 4, 4, 48 ) ) ) is { } place )
				corners[i] = place;
		}
	}

	static bool IsAt( Vector3 place, Vector3 wanted ) => place.WithZ( 0 ).Distance( wanted.WithZ( 0 ) ) <= OffMeshAcross && MathF.Abs( place.z - wanted.z ) <= OffMeshUp;

	readonly List<Vector3> places = [], tried = [];

	/// <summary>
	/// The nearest place around a point that suits, by how far away it is up to a reach, and that there's a way to: the game
	/// goes through its areas outward from where the monster is, and takes the very spot if that one's suits (0x100ac330).
	/// Who goes there looks for the way (<paramref name="find"/>), as only some fit through every one.
	/// </summary>
	internal bool FindPlace( Vector3 from, float reach, Predicate<Vector3> suits, Func<Vector3, List<Vector3>, Answer> find, out Vector3 found )
	{
		found = from;
		if ( !HasMesh )
			return false;
		using var profile = ScopeSearch.Start();
		if ( suits( from ) )
			return true;
		const int Directions = 12, Ways = 8;
		int ways = 0;
		for ( float distance = 96; distance <= reach; distance *= 1.4f )
		{
			places.Clear();
			for ( int i = 0; i < Directions; i++ )
			{
				var at = from + Rotation.FromYaw( i * 360f / Directions ).Forward * distance;
				if ( Scene.NavMesh.GetClosestPoint( BBox.FromPositionAndSize( at, new Vector3( 64, 64, 256 ) ) ) is { } place && suits( place ) )
					places.Add( place );
			}
			foreach ( var place in places )
			{
				if ( find( place, tried ) == Answer.Way )
				{
					found = place;
					return true;
				}
				if ( ++ways == Ways )
					return false;
			}
		}
		return false;
	}

	/// <summary>What stands still there has gone or come, so the mesh around it is made again. On the host.</summary>
	internal void Changed( GameObject go )
	{
		if ( !Map.IsValid() || !Map.IsReady || go.Tags.Has( LeftOutTag ) )
			return;
		foreach ( var collider in go.Components.GetAll<Collider>( FindMode.EverythingInSelfAndDescendants ) )
			if ( collider.Static && !collider.IsTrigger )
				Scene.NavMesh.RequestTilesGeneration( collider.GetWorldBounds().Grow( Doom3MapNavigation.Radius + 16 ) );
	}
}

/// <summary>
/// What a Doom 3 map's monsters find their way by: has the scene's navmesh made for their size, once and while the map
/// loads if the engine makes one then anyway, and holds the monster clip that they're stopped by.
/// </summary>
[Title( "Doom 3 Map Navigation" ), Category( "Doom 3" ), Icon( "route" )]
public sealed class Doom3MapNavigation : Component
{
	/// <summary>
	/// The mesh's agent, after the game's areas for most monsters (<c>aas48</c>, whose settings its file has: 48 across, 82
	/// high, steps of 18, slopes as steep as a floor may be, falls of up to 64). It's narrower than those, as the mesh keeps
	/// a round agent's distance and the game a square one's: with 24, parts of Mars City 2 that those areas connect are cut
	/// off (measured against its <c>aas48</c>). With 20 none are, there or on Alpha Labs 1 and 4.
	/// </summary>
	internal const float Radius = 20, Height = 82, StepHeight = 18, MaxSlope = 45.6f, MaxDrop = 64;

	/// <summary>The tag of the map's monster clip as the navmesh sees it, which nothing collides with.</summary>
	internal const string ClipTag = "doom3_monsterclip";

	/// <summary>
	/// Whether traces can hit the clip, on the host. A mesh is only made of what they can, so it's so while one is made and
	/// at no other time.
	/// </summary>
	internal bool IsClipSeen
	{
		set
		{
			foreach ( var collider in seen )
				if ( collider.IsValid() )
					collider.ColliderFlags = value ? default : ColliderFlags.IgnoreTraces;
		}
	}

	readonly List<ModelCollider> seen = [];

	/// <summary>The mount and map whose monster clip it is.</summary>
	[Property] public string Mount { get; set; }
	[Property] public string MapName { get; set; }

	(float Radius, float Height, float Step, float Slope, bool Links, float Drop, float Jump, float Up, bool Enabled)? before;
	bool made;
	BrushSweep clips;

	/// <summary>What stops monsters and nobody else.</summary>
	internal BrushSweep Clips => clips ??= new BrushSweep( (Sandbox.Mounting.Directory.Get( Mount ?? "" ) as IdTech4Mount)?.CollisionOf( MapName )?.MonsterClips ?? [] );

	/// <summary>The areas that most monsters use, which the mesh is made after.</summary>
	const string MostAreas = "aas48";

	readonly Dictionary<string, MonsterAreas> areas = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The areas of a size that the mesh isn't made after, to find ways by, or null for none.</summary>
	internal MonsterAreas AreasOf( string name ) => MostAreas.Equals( name, StringComparison.OrdinalIgnoreCase ) ? null : AllAreasOf( name );

	/// <summary>
	/// The areas of any size, which also know where the ledges are: null for none. Those that most monsters use are read as
	/// the map loads, being megabytes of text, others once a monster asks for them.
	/// </summary>
	internal MonsterAreas AllAreasOf( string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return null;
		if ( areas.TryGetValue( name, out var known ) )
			return known;
		MonsterAreas read = null;
		var path = $"maps/{MapName}.{name}".ToLowerInvariant();
		if ( (Sandbox.Mounting.Directory.Get( Mount ?? "" ) as IdTech4Mount)?.Files is { } files && files.Has( path ) )
		{
			using var profile = ScopeAreas.Start();
			try
			{
				read = new MonsterAreas( files.ReadText( path ) );
			}
			catch ( Exception ex ) when ( ex is InvalidDataException or FormatException or ArgumentOutOfRangeException or IndexOutOfRangeException )
			{
				Log.Warning( $"Can't load {path}: {ex.Message}" );
			}
		}
		return areas[name] = read;
	}

	static readonly ProfileScope ScopeAreas = new( "Doom3MapNavigation.ReadAreas" );

	protected override void OnEnabled()
	{
		if ( Scene.IsEditor )
			return;
		LeaveClipAlone();
		if ( !Doom3EntitySync.IsAuthority || Doom3Navigation.Get( Scene ) is not { } navigation )
			return;
		navigation.Map = this;
		AllAreasOf( MostAreas );
		seen.Clear();
		seen.AddRange( Components.GetAll<ModelCollider>( FindMode.EverythingInDescendants ) );
		IsClipSeen = true;
		var mesh = Scene.NavMesh;
		before = (mesh.AgentRadius, mesh.AgentHeight, mesh.AgentStepSize, mesh.AgentMaxSlope, mesh.GenerateLinks, mesh.AgentMaxDrop, mesh.AgentMaxJumpDistance, mesh.AgentMaxJumpHeight, mesh.IsEnabled);
		(mesh.AgentRadius, mesh.AgentHeight, mesh.AgentStepSize, mesh.AgentMaxSlope) = (Radius, Height, StepHeight, MaxSlope);
		(mesh.GenerateLinks, mesh.AgentMaxDrop, mesh.AgentMaxJumpDistance, mesh.AgentMaxJumpHeight) = (true, MaxDrop, 0, 0);
		// The engine sets these as it makes a mesh, which tells whether it did since.
		mesh.Bounds = default;
		mesh.IsEnabled = true;
		made = false;
	}

	protected override void OnDisabled()
	{
		if ( before is not { } was || Doom3Navigation.Get( Scene ) is not { } navigation || navigation.Map != this )
			return;
		navigation.Map = null;
		var mesh = Scene.NavMesh;
		(mesh.AgentRadius, mesh.AgentHeight, mesh.AgentStepSize, mesh.AgentMaxSlope) = (was.Radius, was.Height, was.Step, was.Slope);
		(mesh.GenerateLinks, mesh.AgentMaxDrop, mesh.AgentMaxJumpDistance, mesh.AgentMaxJumpHeight) = (was.Links, was.Drop, was.Jump, was.Up);
		if ( !was.Enabled )
			mesh.IsEnabled = false;
		before = null;
	}

	/// <summary>
	/// Whether the mesh is this map's. One that came into a scene that was there already (a level change) has the engine make
	/// none, so it's asked to, once.
	/// </summary>
	internal bool IsReady
	{
		get
		{
			if ( made )
				return true;
			var mesh = Scene.NavMesh;
			if ( mesh.IsGenerating || !Scene.PhysicsWorld.IsValid() )
				return false;
			if ( mesh.Bounds.Size.IsNearlyZero() )
			{
				_ = mesh.Generate( Scene.PhysicsWorld );
				return false;
			}
			return made = true;
		}
	}

	/// <summary>
	/// The scene's rules get one for the clip's tag: it has to be among the physics for the navmesh to see it, and is to
	/// touch nothing there. On every machine, as each has the clip.
	/// </summary>
	void LeaveClipAlone()
	{
		if ( Scene.PhysicsWorld is not { } world )
			return;
		var existing = world.CollisionRules;
		if ( existing?.Defaults.GetValueOrDefault( ClipTag ) == CollisionRules.Result.Ignore )
			return;
		// A scene starts with the project's own rules, which every other scene has too.
		var rules = new CollisionRules();
		if ( existing is not null )
		{
			rules.Defaults = new( existing.Defaults );
			rules.Pairs = new( existing.Pairs );
		}
		rules.Defaults[ClipTag] = CollisionRules.Result.Ignore;
		world.CollisionRules = Json.Deserialize<CollisionRules>( Json.Serialize( rules ) );
	}

	/// <summary>A box that the navmesh has no way through while it's on. Turning it on or off makes the mesh in it again.</summary>
	internal static NavMeshArea Block( GameObject go, BBox box )
	{
		var area = go.AddComponent<NavMeshArea>( false );
		area.IsBlocker = true;
		area.SceneVolume = new SceneVolume { Type = SceneVolume.VolumeTypes.Box, Box = box };
		return area;
	}
}

/// <summary>
/// A <c>func_aas_obstacle</c> (idFuncAASObstacle): where monsters find no way through while it's on, which being activated
/// turns on and off. <c>start_on</c> has it on from the start.
/// </summary>
/// <remarks>What it does is from its entityDef's own description (def/func.def); its code wasn't found in the dll.</remarks>
[Title( "Doom 3 AAS Obstacle" ), Category( "Doom 3" ), Icon( "block" )]
public sealed class Doom3AasObstacle : Component, IDoom3Activatable, IDoom3Saved
{
	[Property] public bool On { get; set; }
	[Property] public NavMeshArea Area { get; set; }

	protected override void OnEnabled() => Apply();

	void Apply()
	{
		if ( Area.IsValid() )
			Area.Enabled = On;
	}

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		On = !On;
		Apply();
	}

	string IDoom3Saved.StateName => "aasObstacle";

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		On = state.Value( "on", On );
		if ( state.IsReading )
			Apply();
	}
}
