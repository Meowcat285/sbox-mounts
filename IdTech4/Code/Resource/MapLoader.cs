using IdTech4.Formats;
using Sandbox.Mounting;
using System.Runtime.CompilerServices;

namespace IdTech4;

/// <summary>
/// A map as it's listed and opened: a small scene whose MapInstance loads the map itself, a child of this one
/// (<see cref="MapLoader"/>), as GoldSrc's campaign maps do. The MapInstance is what saves keep the game's state on
/// (<see cref="Doom3SaveState"/>), what a level change gives the next map to, and what clients follow the host's map with.
/// </summary>
/// <remarks>
/// Loaded by a MapInstance itself, as in scenes made for a map and the saves of them, its own MapInstance is left out by
/// the engine, and <see cref="Doom3MapSource"/> brings the map in.
/// </remarks>
/// <param name="name">The map's path without <c>maps/</c> or an extension.</param>
/// <param name="title">What the game calls it, if anything.</param>
sealed class MapSceneLoader( string name, string title ) : SceneLoader<IdTech4Mount>
{
	const string World = "world.scene";

	/// <summary>The path of the scene that holds a map's objects.</summary>
	internal static string WorldPath( string ident, string name ) => $"mount://{ident}/maps/{name}.scene/{World}";

	public override string Title => title;

	protected override Texture GetThumbnail() =>
		Host.CreateTexture( $"{Host.Ident}/maps/{name}/thumbnail", ImageProgram.Of( $"guis/assets/splash/{System.IO.Path.GetFileName( name )}" ) );

	// Not listed by itself, as this scene is what opens it.
	protected override ResourceLoader ResolveChild( string child, out ResourceType type )
	{
		type = ResourceType.Scene;
		return child == World ? new MapLoader( name ) { Flags = ResourceFlags.DeveloperOnly } : null;
	}

	protected override void BuildScene()
	{
		var path = $"{Path}/{World}";
		// Saves find the object and its component by their ids, so they're the same every time.
		var map = new GameObject();
		map.Deserialize( new() { ["__guid"] = $"{Path}#map".ToGuid(), ["Name"] = "Map", ["Enabled"] = true } );
		var instance = map.AddComponent<MapInstance>();
		instance.Deserialize( new() { ["__guid"] = path.ToGuid(), ["__version"] = instance.ComponentVersion } );
		instance.MapName = path;

		var go = new GameObject();
		go.Deserialize( new() { ["__guid"] = $"{Path}#source".ToGuid(), ["Name"] = "Map Source", ["Enabled"] = true } );
		go.NetworkMode = NetworkMode.Never;
		var source = go.AddComponent<Doom3MapSource>();
		source.Deserialize( new() { ["__guid"] = $"{path}#source".ToGuid(), ["__version"] = source.ComponentVersion } );
		source.Path = path;
	}
}

/// <summary>
/// A map as a scene, out of the files that it's compiled to: what's drawn of it, what it collides with, and its
/// entities. Opened through <see cref="MapSceneLoader"/>.
/// </summary>
/// <param name="name">Its path without <c>maps/</c> or an extension.</param>
sealed class MapLoader( string name ) : SceneLoader<IdTech4Mount>
{
	// The scene finds what's made for it by name, so it has to be kept for as long as the scene is.
	readonly List<Resource> kept = [];

	/// <summary>
	/// The records of the map's lights (<see cref="Doom3LightRecord"/>), which no other map uses. Its lights hold only their
	/// bindless indices, so nothing but <see cref="kept"/> keeps them.
	/// </summary>
	List<Texture> lightRecords = [];

	/// <summary>
	/// What's kept for scenes that still had a map when its mount went: their lights go on drawing with its records.
	/// </summary>
	static readonly ConditionalWeakTable<Scene, List<Resource>> outlived = new();

	/// <summary>The maps whose scenes are built, of every game's mount.</summary>
	static readonly List<MapLoader> built = [];

	/// <summary>
	/// Seconds that no scene may have the map for before it's released. A reload of the same map and a client that builds the
	/// map before it has the host's scene take some frames to use it. What's left of the map is no longer drawn by then.
	/// </summary>
	const double UnusedSeconds = 10;

	static double nextCheck;

	/// <summary>
	/// When no scene was first seen to have the map (<see cref="RealTime.NowDouble"/>), or null while one has it.
	/// </summary>
	double? unusedSince;

	protected override void BuildScene()
	{
		using var profile = Sandbox.Diagnostics.ProfileScope.Open( "MapLoader.BuildScene" );
		OnSceneUnloaded();
		var files = Host.Files;
		Proc proc;
		CollisionMap collision;
		MapFile map;
		using ( Sandbox.Diagnostics.ProfileScope.Open( "MapLoader.ReadFiles" ) )
		{
			proc = new Proc( files.Read( $"maps/{name}.proc" ) );
			collision = files.Has( $"maps/{name}.cm" ) ? new CollisionMap( files.Read( $"maps/{name}.cm" ) ) : null;
			map = new MapFile( files.Read( $"maps/{name}.map" ) );
			for ( int i = 0; i < map.Entities.Count; i++ )
				map.Entities[i] = Host.Localize( map.Entities[i] );
		}
		var builder = new MapBuilder( Host, $"{Host.Ident}/maps/{name}", proc, collision, map, kept );
		builder.Build();
		lightRecords = builder.LightRecords;
		// What scripts may make or change at run time needs the brush models, so they're kept rather than read again.
		Host.KeepBrushModels( name, proc, collision );
		built.Add( this );
	}

	protected override void OnSceneUnloaded()
	{
		built.Remove( this );
		unusedSince = null;
		if ( kept.Count > 0 )
		{
			var users = LiveScenes.Where( HasMapAtAll ).ToArray();
			foreach ( var scene in users )
				outlived.GetOrCreateValue( scene ).AddRange( kept );
			if ( users.Length == 0 )
				foreach ( var record in lightRecords )
					record.Dispose();
		}
		lightRecords = [];
		kept.Clear();
		Host.ForgetBrushModels( name );
	}

	/// <summary>
	/// Releases the maps that no scene has any more, editor scenes included. Called each update by
	/// <see cref="Doom3ScriptSystem"/>; checks once a second.
	/// </summary>
	/// <remarks>
	/// The engine keeps a mount's scenes, and their images with them, until the game is loaded again or the mount goes.
	/// Level changes here do neither, and all the campaign's maps together need more than the engine's 65,536 texture slots.
	/// The records go at once. Images, materials and models that only this map used go with the next full garbage
	/// collection, which a mount can't ask for (its code may not call GC.Collect).
	/// </remarks>
	public static void Collect()
	{
		if ( built.Count == 0 )
			return;
		var now = RealTime.NowDouble;
		if ( now < nextCheck )
			return;
		nextCheck = now + 1;
		for ( int i = built.Count - 1; i >= 0; i-- )
		{
			var map = built[i];
			if ( LiveScenes.Any( map.HasMap ) )
				map.unusedSince = null;
			else if ( now - (map.unusedSince ??= now) < UnusedSeconds )
				continue;
			// Going through every object of every scene is slow, so it's left until the map seems unused.
			else if ( LiveScenes.Any( map.HasMapAtAll ) )
				map.unusedSince = null;
			else
				map.Release();
		}
	}

	/// <summary>
	/// Destroys the built scene. It's no longer registered under its path then, so the next load builds it again, whoever
	/// asks for it.
	/// </summary>
	/// <remarks>
	/// This is the engine's own teardown of a scene loader (SceneLoader.Shutdown): it destroys the scene file, which calls
	/// <see cref="OnSceneUnloaded"/>. The loader itself stays in use: only ResourceLoader.ShutdownInternal, which the mount's
	/// end calls, retires it. The engine keeps the destroyed file until the map is loaded again (ResourceLoader's cached
	/// result), and with it the JSON of all the map's objects, about 22 MB a map, so its objects are taken out.
	/// </remarks>
	void Release()
	{
		using var profile = Sandbox.Diagnostics.ProfileScope.Open( "MapLoader.Release" );
		ResourceLibrary.TryGet<SceneFile>( Path, out var file );
		Shutdown();
		if ( file is not null && !file.IsValid )
			file.GameObjects = [];
	}

	/// <summary>Whether a scene has this map and its objects are enabled.</summary>
	bool HasMap( Scene scene ) => scene.GetAllComponents<Doom3Entity>().Any( IsWorldOfMap );

	/// <summary>Whether a scene has this map, enabled or not.</summary>
	bool HasMapAtAll( Scene scene ) => scene.GetComponentsInChildren<Doom3Entity>( true ).Any( IsWorldOfMap );

	bool IsWorldOfMap( Doom3Entity entity ) =>
		entity.IsWorld && entity.Mount == Host.Ident && string.Equals( entity.MapName, name, StringComparison.OrdinalIgnoreCase );
}

/// <summary>
/// Makes the objects of a map's scene.
/// </summary>
/// <param name="prefix">What the names of what's made start with.</param>
/// <param name="kept">Where what's made goes, so that it lasts.</param>
sealed class MapBuilder( IdTech4Mount mount, string prefix, Proc proc, CollisionMap collision, MapFile map, List<Resource> kept )
{
	/// <summary>Those that fall over and roll around.</summary>
	static readonly HashSet<string> physicsClasses = new( StringComparer.OrdinalIgnoreCase ) { "idMoveable", "idBarrel", "idExplodingBarrel", "idMoveableItem", "idMoveablePDAItem" };

	/// <summary>How much more the game's rigid bodies resist turning than s&amp;box's solid bodies of the same shape (see AddModelEntity).</summary>
	internal const float MoveableInertiaScale = 6;

	/// <summary>Those that never move, which are static in the scene.</summary>
	static readonly HashSet<string> staticClasses = new( StringComparer.OrdinalIgnoreCase ) { "func_static", "worldspawn" };

	static readonly HashSet<string> spawnClasses = new( StringComparer.OrdinalIgnoreCase ) { "info_player_start", "info_player_deathmatch" };

	/// <summary>Light that's added up in gamma space is in that space.</summary>
	const float Gamma = 2.2f;

	/// <summary>How far out lights whose images can't be read stay bright, as a fraction of their radius.</summary>
	const float DefaultHalfWay = 0.6f;

	/// <summary>What point lights fade by along their vertical if their material doesn't say.</summary>
	static readonly ImageProgram defaultFalloff = ImageProgram.Of( "lights/squarelight1a" );

	readonly Dictionary<(string, bool), (float Sideways, float Along)> lightShapes = [];

	/// <summary>The game multiplies every light by this (<c>r_lightScale</c>, 2 by default in <c>Doom3.exe</c>).</summary>
	internal const float LightScale = 2;

	int lightCount;

	/// <summary>The records of the lights it has made (see <see cref="AddRecord"/>), which are kept with the rest too.</summary>
	internal List<Texture> LightRecords { get; } = [];

	/// <summary>Whether the map's first info_player_start has been made (see AddEntity).</summary>
	bool startPlaced;

	Decls Decls => mount.Decls;

	MapBatches batches;

	/// <summary>The world's shadow casters and lights, which say what casts from both faces (null while the game runs).</summary>
	ShadowFaces shadowFaces;

	/// <summary>The areas' own models that cast shadows, by their owner in <see cref="shadowFaces"/>.</summary>
	readonly List<(ModelRenderer Renderer, int Caster)> areaCasters = [];

	/// <summary>Light images' pixels for <see cref="shadowFaces"/>, by program, while the map is built.</summary>
	readonly Dictionary<ImageProgram, Image> lightPixels = [];

	/// <summary>The names of the map's entities, so that what's bound to one can be told before it's made.</summary>
	HashSet<string> entityNames;

	/// <summary>
	/// It builds entities that the game makes while it runs (<c>sys.spawn</c>, see <see cref="Doom3Spawner"/>) rather than
	/// a map's: nothing is batched into the world, and an entity without a name is still made, under the name it's given.
	/// </summary>
	bool atRunTime;

	/// <summary>The name of the entity being built at run time, which isn't one of its keys (the game names it apart from them).</summary>
	string runtimeName;

	/// <summary>
	/// A builder for entities made while the game runs, from a map's compiled files (which may be null, for what's made outside
	/// any map: then it can't have the map's brush models).
	/// </summary>
	internal static MapBuilder AtRunTime( IdTech4Mount mount, string prefix, Proc proc, CollisionMap collision, List<Resource> kept )
	{
		var builder = new MapBuilder( mount, prefix, proc, collision, null, kept );
		builder.atRunTime = true;
		builder.batches = new MapBatches( mount, prefix, kept );
		builder.entityNames = new HashSet<string>( StringComparer.Ordinal );
		builder.referencedNames = new HashSet<string>( StringComparer.Ordinal );
		return builder;
	}

	/// <summary>
	/// Build one entity from its keys (with its entityDef's under them) while the game runs, through the same code as a map's,
	/// numbered and named as it's given. Gives what was made, or null.
	/// </summary>
	internal GameObject BuildAtRunTime( MapEntity entity, int number, string name )
	{
		runtimeName = name;
		try
		{
			return AddEntity( entity, number );
		}
		finally
		{
			runtimeName = null;
		}
	}

	/// <summary>
	/// What <c>setModel</c> draws for one of the map's brush models (from its <c>.proc</c>): its surfaces only, as the game's
	/// idEntity::SetModel (base gamex86.dll 0x100241d0) only changes what's drawn, not what's collided with. Null if the map
	/// hasn't got it.
	/// </summary>
	internal Model BrushRenderModel( string key )
	{
		key = key?.ToLowerInvariant();
		if ( key is null || proc?.Models.GetValueOrDefault( key ) is not { Count: > 0 } surfaces )
			return null;
		var name = $"{key}_render";
		if ( !brushModels.TryGetValue( name, out var model ) )
			brushModels[name] = model = BuildModel( $"{prefix}/{name}", surfaces, null );
		return model;
	}

	/// <summary>Whether the map has a brush model of a name (its <c>.proc</c>'s inline models, named by their entities' <c>model</c> keys).</summary>
	internal bool HasBrushModel( string key ) => key is not null && proc?.Models.ContainsKey( key.ToLowerInvariant() ) == true;

	/// <summary>What's made of each entity, by its name, to bind to.</summary>
	readonly Dictionary<string, GameObject> entityObjects = new( StringComparer.Ordinal );

	/// <summary>Names that scripts or other entities could hide, show or remove (see <see cref="ReferencedNames"/>).</summary>
	HashSet<string> referencedNames;

	/// <summary>
	/// The names that something could hide, show or remove: those the game's scripts name (every string constant of the
	/// compiled scripts, <c>$name</c>s among them) and those that the map's entities target. A <c>func_static</c> with
	/// one of them isn't batched into the world, so that it can be. Scripts that make names up as they run
	/// (<c>sys.getEntity( "x" + n )</c>) aren't covered.
	/// </summary>
	HashSet<string> ReferencedNames()
	{
		var names = new HashSet<string>( StringComparer.Ordinal );
		foreach ( var constant in mount.Scripts?.Constants ?? [] )
			if ( constant.Ref is string text && text.Length > 0 )
				names.Add( text );
		foreach ( var entity in map.Entities )
			foreach ( var (key, value) in entity.Values )
				if ( key.StartsWith( "target", StringComparison.OrdinalIgnoreCase ) && !string.IsNullOrEmpty( value ) )
					names.Add( value );
		return names;
	}

	public void Build()
	{
		shadowFaces = new ShadowFaces();
		batches = new MapBatches( mount, prefix, kept ) { Shadows = shadowFaces };
		entityNames = map.Entities.Select( x => x.Name ).Where( x => !string.IsNullOrEmpty( x ) ).ToHashSet( StringComparer.Ordinal );
		referencedNames = ReferencedNames();
		var world = new GameObject( true, "worldspawn" ) { IsStatic = true };
		using ( Sandbox.Diagnostics.ProfileScope.Open( "MapBuilder.AddWorld" ) )
			AddWorld( world );
		// The world starts the map's script.
		int worldNumber = map.Entities.FindIndex( x => x.ClassName.Equals( "worldspawn", StringComparison.OrdinalIgnoreCase ) );
		if ( worldNumber >= 0 )
		{
			var info = AddInfo( map.Entities[worldNumber], world, "world", worldNumber );
			info.IsWorld = true;
			// What entities made while it runs need: its compiled files for brush models, and numbers past its own.
			info.MapName = prefix.StartsWith( $"{mount.Ident}/maps/" ) ? prefix[$"{mount.Ident}/maps/".Length..] : null;
			info.MapEntityCount = map.Entities.Count;
		}
		using ( Sandbox.Diagnostics.ProfileScope.Open( "MapBuilder.AddReflectionsAndSky" ) )
		{
			AddReflections( world );
			AddSky( world );
		}
		// Fog and blend lights, and heat haze after them (it draws nothing on a map without either)
		world.AddComponent<Doom3FogLights>();
		AddTonemapping( world );

		using ( Sandbox.Diagnostics.ProfileScope.Open( "MapBuilder.AddEntities" ) )
			for ( int number = 0; number < map.Entities.Count; number++ )
			{
				var entity = map.Entities[number];
				if ( entity.ClassName.Equals( "worldspawn", StringComparison.OrdinalIgnoreCase ) )
					continue;
				try
				{
					AddEntity( entity, number );
				}
				catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException or ArgumentException )
				{
					Log.Warning( $"{prefix}: can't add {entity}: {ex.Message}" );
				}
			}

		Bind();
		Dictionary<int, int> twoSided;
		using ( Sandbox.Diagnostics.ProfileScope.Open( "MapBuilder.ShadowFaces" ) )
			twoSided = shadowFaces.Find();
		foreach ( var (renderer, caster) in areaCasters )
			renderer.RenderType = ShadowsOf( true, twoSided.ContainsKey( caster ) );
		using ( Sandbox.Diagnostics.ProfileScope.Open( "MapBatches.Build" ) )
		{
			batches.Build( world, twoSided );
			// Last, so that it's drawn after what's as near.
			batches.BuildPostProcess();
		}
		SetNetworkModes( world.Scene );
	}

	/// <summary>
	/// The map's own tone mapping, for every camera: the engine's <see cref="Tonemapping"/> in its <c>Linear</c> mode with no
	/// auto exposure, in a post-process volume that covers everything (which is what makes a game's default tone mapping,
	/// such as Sandbox's <c>DefaultTonemapping</c>, step aside).
	/// </summary>
	/// <remarks>
	/// The game writes its framebuffer's bytes as they're shown, clamped and with no curve. A filmic curve with auto exposure
	/// (Sandbox's default: AgX, exposure 1 to 3) takes the dark rooms and everything unlit in them down to near black: on
	/// Alpha Labs 1 at dhewm3's camera the mount's frames were half as bright as the game's (11 against 33 mean) and the
	/// shotgun's smoke, 15/255 in the game, came out 0 to 2. With this the frames are 20 to 29 against the game's 21 to 33
	/// and the smoke 14.
	/// </remarks>
	static void AddTonemapping( GameObject world )
	{
		var go = new GameObject( world, true, "tone mapping" );
		var volume = go.AddComponent<PostProcessVolume>();
		volume.SceneVolume = new Sandbox.Volumes.SceneVolume { Type = Sandbox.Volumes.SceneVolume.VolumeTypes.Infinite };
		var tonemapping = go.AddComponent<Tonemapping>();
		tonemapping.Mode = Tonemapping.TonemappingMode.Linear;
		tonemapping.AutoExposureEnabled = false;
	}

	/// <summary>Props that roll around, which may become network objects (see <see cref="SetNetworkModes"/>).</summary>
	readonly List<GameObject> physicsProps = [];

	/// <summary>Monsters and characters, with their meshes and how far those are moved from their origins.</summary>
	readonly Dictionary<GameObject, (Md5Mesh Mesh, Vector3 Offset)> actors = [];

	/// <summary>
	/// Every machine builds the map itself, so no object of it goes in the scene snapshot that the host sends to clients
	/// that join: what it names (models and light records made for the map, and their bindless indices) is only on the
	/// machine that made it. What happens to entities reaches clients through <see cref="Doom3EntitySync"/>.
	/// <para>
	/// Three exceptions are network objects: monsters and characters (<see cref="Doom3Actor"/>), the item pickups cloned
	/// from the mount's prefabs that aren't bound to anything, which already are, and a prop that rolls around (a
	/// Rigidbody) that isn't bound to anything and has nothing bound to it, as the engine's MapInstance does for
	/// <c>prop_physics</c>: the host's MapInstance spawns it on the network and clients drop their own copy, so the host's
	/// physics moves it everywhere. Its model is a <c>mount://</c> path, which clients load themselves. A prop that's bound,
	/// or has something bound to it, stays local, and the host moves it on clients through <see cref="Doom3EntitySync"/>
	/// (their copies don't simulate).
	/// </para>
	/// </summary>
	void SetNetworkModes( Scene scene )
	{
		foreach ( var actor in actors.Keys )
			NetworkActor( actor );
		foreach ( var root in scene.Children )
		{
			if ( root.NetworkMode == NetworkMode.Object )
				continue;
			root.NetworkMode = NetworkMode.Never;
			// And what's under it, which is left at the default (Snapshot): what's bound is a child of what it's bound to,
			// and once unbound it's a root object of the map's parent, which as a snapshot object a client's MapInstance
			// keeps when it unloads the map (it only destroys what isn't, sbox-public MapInstance.UnloadMap).
			foreach ( var go in root.GetAllObjects( false ) )
				if ( go.NetworkMode == NetworkMode.Snapshot )
					go.NetworkMode = NetworkMode.Never;
		}
		foreach ( var prop in physicsProps )
		{
			if ( !prop.IsValid() || prop.Parent != scene || prop.Components.GetAll<Doom3Entity>( FindMode.EverythingInDescendants ).Any() )
				continue;
			prop.NetworkMode = NetworkMode.Object;
			// As the engine's map props: anyone can take it over, and it stays when its owner leaves.
			prop.Network.SetOrphanedMode( NetworkOrphaned.ClearOwner );
			prop.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
		}
	}

	/// <summary>Has a monster be the host's network object, which no client can take over.</summary>
	internal static void NetworkActor( GameObject actor )
	{
		actor.NetworkMode = NetworkMode.Object;
		actor.Network.SetOrphanedMode( NetworkOrphaned.Host );
		actor.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
	}

	/// <summary>
	/// The entity that an entity is bound to, which it moves and turns with, or null. From <c>gamex86.dll</c>
	/// (0x100228d0, run by a spawn event once the entities are there): <c>bind</c> names it, <c>worldspawn</c> being the
	/// world, which nothing moves; <c>bindOrientated</c> defaults to 1 (turns with it), and no map sets it.
	/// </summary>
	string MasterOf( MapEntity entity ) =>
		entity.Get( "bind" ) is { Length: > 0 } master && entityNames.Contains( master ) && master != entity.Name ? master : null;

	/// <summary>
	/// Make what's bound a child of what it's bound to, where it is now. <c>bindToJoint</c> and <c>bindToBody</c> are
	/// taken as the whole entity: animated scenery stands idle and the mount's bodies don't carry what's bound to them.
	/// What's bound to a monster or character, or one that's bound to something, is kept there instead
	/// (<see cref="Doom3JointFollower"/>), on the joint if there is one.
	/// </summary>
	void Bind()
	{
		foreach ( var entity in map.Entities )
		{
			if ( entity.Name is not { } name || !entityObjects.TryGetValue( name, out var go ) || MasterOf( entity ) is not { } master
				|| !entityObjects.TryGetValue( master, out var parent ) )
				continue;
			// Not into what's bound to it.
			bool loops = false;
			for ( var at = parent; at is not null && at is not Scene; at = at.Parent )
				loops |= at == go;
			if ( loops )
			{
				Log.Warning( $"{prefix}: {entity} is bound to {master}, which is bound to it" );
				continue;
			}
			if ( !actors.ContainsKey( go ) && !actors.ContainsKey( parent ) )
			{
				go.SetParent( parent, true );
				continue;
			}
			// Every machine keeps its own there, as the monster is posed on each: it isn't a loose prop.
			physicsProps.Remove( go );
			var follower = go.AddComponent<Doom3JointFollower>();
			follower.MasterNumber = parent.Components.Get<Doom3Entity>().Number;
			follower.Joint = entity.Get( "bindToJoint" );
			// Bound before the monster has moved: from the joint as the mesh has it.
			var space = parent.WorldTransform;
			if ( actors.TryGetValue( parent, out var actor ) && actor.Mesh.Joints.FirstOrDefault( x => x.Name.Equals( follower.Joint, StringComparison.OrdinalIgnoreCase ) ) is { } joint )
				space = space.ToWorld( joint.Pose.Add( actor.Offset, false ) );
			follower.Offset = space.ToLocal( go.WorldTransform );
		}
	}

	/// <summary>
	/// What can be batched by material is. The rest of each area is a model of its own, so that the engine can leave
	/// out those that aren't seen.
	/// </summary>
	void AddWorld( GameObject world )
	{
		foreach ( var (area, surfaces) in proc.Areas )
		{
			var rest = batches.Add( surfaces, surfaces, Transform.Zero );
			var model = BuildModel( $"{prefix}/area{area}", rest, null );
			if ( model is null )
				continue;
			var go = new GameObject( world, true, $"area {area}" );
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			// From one face or both, once the lights are known (Build).
			renderer.RenderType = ShadowsOf( mount, renderer, null, false );
			if ( renderer.RenderType == ModelRenderer.ShadowRenderType.Off )
				continue;
			int caster = shadowFaces.AddOwner();
			foreach ( var surface in rest )
			{
				var decl = Decls.FindMaterial( surface.Material );
				shadowFaces.Add( caster, decl is { CastsShadows: true }, surface.Positions, MeshBuilder.FacingIndices( surface, decl ) );
			}
			areaCasters.Add( (renderer, caster) );
		}

		if ( collision?.Models.GetValueOrDefault( CollisionMap.World ) is not { } polygons )
			return;
		if ( BuildModel( $"{prefix}/collision", null, polygons.Where( x => !IsRicochet( x.Material ) && !IsPlayerClipOnly( x.Material ) ).ToList() ) is { } solid )
		{
			var collider = world.AddComponent<ModelCollider>();
			collider.Model = solid;
			collider.Static = true;
		}
		if ( BuildModel( $"{prefix}/collision_ricochet", null, polygons.Where( x => IsRicochet( x.Material ) && !IsPlayerClipOnly( x.Material ) ).ToList() ) is { } ricochet )
			AddRicochet( world, ricochet, true );
		if ( BuildModel( $"{prefix}/collision_playerclip", null, polygons.Where( x => IsPlayerClipOnly( x.Material ) && IsMonsterClip( x.Material ) ).ToList() ) is { } clip )
			AddTaggedCollision( world, clip, true, "player clip collision", PlayerClipTag );
		// What stops players and not monsters isn't in the way of those that find their way by the navmesh.
		if ( BuildModel( $"{prefix}/collision_onlyplayers", null, polygons.Where( x => IsPlayerClipOnly( x.Material ) && !IsMonsterClip( x.Material ) ).ToList() ) is { } onlyPlayers )
			AddTaggedCollision( world, onlyPlayers, true, "only player clip collision", PlayerClipTag ).Tags.Add( Doom3Navigation.LeftOutTag );
		if ( HasActors )
			AddNavigation( world, polygons );
	}

	/// <summary>Whether the map has any monsters or characters.</summary>
	bool HasActors => map.Entities.Any( x => Decls.Entities.GetValueOrDefault( x.ClassName.ToLowerInvariant() ) is { } def && Doom3Actor.IsActorClass( Decls.ValueOf( def, "spawnclass" ) ) );

	/// <summary>
	/// What monsters find their way by apart from what everybody collides with (<see cref="Doom3MapNavigation"/>): the clip that
	/// only stops them, whose tops they may walk on, and what's solid to nothing else (<c>aas_solid</c>).
	/// </summary>
	void AddNavigation( GameObject world, IReadOnlyList<CollisionPolygon> polygons )
	{
		var go = new GameObject( world, true, "navigation" );
		var navigation = go.AddComponent<Doom3MapNavigation>();
		navigation.Mount = mount.Ident;
		navigation.MapName = prefix.StartsWith( $"{mount.Ident}/maps/" ) ? prefix[$"{mount.Ident}/maps/".Length..] : null;
		if ( BuildModel( $"{prefix}/collision_monsterclip", null, polygons.Where( x => !IsSolid( x.Material ) ).ToList(), collides: IsMonsterClip ) is { } clip )
			Add( clip, "monster clip" );
		if ( collision.WaySolids.Count > 0 )
		{
			var builder = Model.Builder.WithName( $"{prefix}/collision_aas_solid" );
			var body = builder.AddBody();
			foreach ( var brush in collision.WaySolids )
				body.AddHull( brush.Corners().ToArray() );
			Add( builder.Create(), "aas solid" );
		}

		void Add( Model model, string name ) =>
			AddTaggedCollision( go, model, true, name, Doom3MapNavigation.ClipTag ).Components.Get<ModelCollider>().ColliderFlags = ColliderFlags.IgnoreTraces;
	}

	/// <summary>Whether a material stops monsters, <c>nonsolid</c> or not (<c>monsterclip</c>).</summary>
	bool IsMonsterClip( string material ) => Decls.FindMaterial( material ) is { IsMonsterClip: true };

	/// <summary>The engine's tag for what only stops players, which shots and projectiles leave out of their traces.</summary>
	internal const string PlayerClipTag = "playerclip";

	/// <summary>An entity that stops players and monsters but neither sight nor shots (made of the material <c>clip</c>).</summary>
	internal const string ActorClipTag = "actorclip";

	/// <summary>Whether something is there for players or monsters only.</summary>
	internal static bool IsClip( GameObject go ) => go.Tags.Has( PlayerClipTag ) || go.Tags.Has( ActorClipTag );

	/// <summary>
	/// Whether a material only stops players: <c>nonsolid</c> with <c>playerclip</c> (<c>textures/common/clip</c>). Shots
	/// and projectiles go through it in the game: on Alpha Labs 1 a pistol shot from (-830, 1200) west passes the clip face at
	/// x -856 and ricochets off the wall at x -899 (dhewm3). The engine's weapon traces leave out the <c>playerclip</c> tag;
	/// players still collide with it (the engine's default rules: playerclip with solid).
	/// </summary>
	bool IsPlayerClipOnly( string material ) => Decls.FindMaterial( material ) is { IsNonSolid: true, IsPlayerClip: true };

	/// <summary>Whether a material is declared <c>ricochet</c> (see <see cref="Doom3Surfaces"/>).</summary>
	bool IsRicochet( string material ) => Decls.FindMaterial( material )?.SurfaceType == "ricochet";

	/// <summary>
	/// What an object collides with that's declared <c>ricochet</c>: a collider on a child of its own, tagged
	/// <see cref="Doom3Surfaces.RicochetTag"/>, which every shape of it takes (the engine gives a collider's shapes its
	/// object's tags, and re-gives them on every tag change, so a tag can't be put on single shapes). Its surface stays
	/// metal, as ricochet materials' does (see <see cref="Doom3Surfaces"/>). The child has no children, since children take
	/// their parents' tags. Every machine builds it.
	/// </summary>
	void AddRicochet( GameObject parent, Model model, bool isStatic ) => AddTaggedCollision( parent, model, isStatic, "ricochet collision", Doom3Surfaces.RicochetTag );

	/// <summary>A collider on a leaf child of its own whose shapes all take <paramref name="tag"/> (see <see cref="AddRicochet"/>).</summary>
	GameObject AddTaggedCollision( GameObject parent, Model model, bool isStatic, string name, string tag )
	{
		var go = new GameObject( parent, true, name );
		go.Tags.Add( tag );
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = isStatic;
		return go;
	}

	readonly Dictionary<string, (Model Others, Model Ricochet)?> ricochetSplits = [];

	/// <summary>
	/// What a brush model collides with apart from what's <c>ricochet</c> (<c>Others</c>, null if nothing), and that part
	/// (<c>Ricochet</c>), as models of their own that only collide; null if none of its polygons is ricochet. Its drawn
	/// model keeps all of them, which its bounds are taken from (doors, movers).
	/// </summary>
	(Model Others, Model Ricochet)? RicochetSplit( string key, IReadOnlyList<CollisionPolygon> polygons )
	{
		if ( polygons is null )
			return null;
		if ( ricochetSplits.TryGetValue( key, out var split ) )
			return split;
		var ricochet = polygons.Where( x => IsRicochet( x.Material ) ).ToList();
		split = ricochet.Count == 0 || BuildModel( $"{prefix}/{key}_ricochet", null, ricochet ) is not { } model ? null
			: (BuildModel( $"{prefix}/{key}_collision", null, polygons.Where( x => !IsRicochet( x.Material ) ).ToList() ), model);
		return ricochetSplits[key] = split;
	}

	/// <summary>
	/// The same for a model without a skeleton (an LWO or ASE file), from its own surfaces, where it isn't a prop (a prop
	/// collides by one hull, which takes the surface of its largest part). The model that the mount gives the engine keeps
	/// all of its collision, since it's used outside maps too.
	/// </summary>
	(Model Others, Model Ricochet)? RicochetSplit( string path )
	{
		if ( ricochetSplits.TryGetValue( path, out var split ) )
			return split;
		split = null;
		if ( mount.Props?.Find( path ) is null && SurfacesOf( path ) is { } surfaces )
		{
			var solid = ModelLoader.Solid( Decls, surfaces );
			var ricochet = solid.Where( x => x.Decl.SurfaceType == "ricochet" ).ToArray();
			if ( ricochet.Length > 0 && CollisionModel( $"{prefix}/{path}_ricochet", ricochet ) is { } model )
				split = (CollisionModel( $"{prefix}/{path}_collision", solid.Where( x => x.Decl.SurfaceType != "ricochet" ) ), model);
		}
		return ricochetSplits[path] = split;
	}

	/// <summary>A model that only collides, with these surfaces of a model file; null if there are none.</summary>
	Model CollisionModel( string name, IEnumerable<(Surface3D Surface, MaterialDecl Decl)> solid )
	{
		var surfaces = solid.Where( x => x.Surface.Indices.Length >= 3 ).ToArray();
		if ( surfaces.Length == 0 )
			return null;
		var builder = Model.Builder.WithName( name );
		ModelLoader.AddMeshBodies( builder, surfaces );
		var model = builder.Create();
		kept.Add( model );
		return model;
	}

	/// <summary>
	/// The priority of the probes in <see cref="AddReflections"/>: the lowest the engine keeps (it clamps to ±10000), which
	/// the surface shader knows them by (its DOOM3_PROBE_PRIORITY_KEY, the engine's packed 10000 + 10000 - priority).
	/// </summary>
	internal const int Doom3ProbePriority = -10000;

	/// <summary>
	/// A reflection probe for each of the map's areas, which are the rooms that its compiler split it into at its
	/// portals. Each one's box is the box around the area's surfaces. It's rendered once, when the map loads, from a
	/// point inside the area. Where boxes overlap, the engine uses the smaller one first. The game has no such probes
	/// (its own reflections are materials' cube map stages), and the mount's surface shader doesn't read them: they're
	/// for what the engine's shaders draw, such as players and their weapons.
	/// </summary>
	void AddReflections( GameObject world )
	{
		GameObject parent = null;
		foreach ( var (area, surfaces) in proc.Areas )
		{
			var positions = surfaces.SelectMany( x => x.Positions ).ToArray();
			if ( positions.Length == 0 )
				continue;
			var bounds = BBox.FromPoints( positions );
			// Too thin to stand in.
			if ( bounds.Size.x < 8 || bounds.Size.y < 8 || bounds.Size.z < 8 )
				continue;

			parent ??= new GameObject( world, true, "reflections" );
			var origin = PointInArea( area, bounds, surfaces );
			var go = new GameObject( parent, true, $"reflection {area}" );
			go.WorldPosition = origin;
			var probe = go.AddComponent<EnvmapProbe>();
			probe.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
			probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.OnEnabled;
			probe.Bounds = bounds.Translate( -origin );
			// What tells the surface shader these are the mount's own and not light the scene gives (its SceneAmbient leaves
			// them out, so Doom 3's maps keep their darkness). The same for all of them, so they sort among themselves by
			// size as they would at 0.
			probe.Priority = Doom3ProbePriority;
			// Far enough to see across its own box from anywhere in it.
			probe.ZFar = MathF.Max( probe.ZFar, bounds.Size.Length );
		}
	}

	/// <summary>
	/// Where a probe of an area goes: the middle of its box if that's in it, else the point nearest the middle out of a
	/// grid over the box, then out of points just off its surfaces. Those that are in walls or other areas would see the
	/// wrong room.
	/// </summary>
	Vector3 PointInArea( int area, BBox bounds, List<Surface3D> surfaces )
	{
		var center = bounds.Center;
		if ( proc.AreaAt( center ) is not { } at || at == area )
			return center;

		const int Steps = 8;
		Vector3? best = null;
		for ( int x = 1; x < Steps; x++ )
			for ( int y = 1; y < Steps; y++ )
				for ( int z = 1; z < Steps; z++ )
					Consider( bounds.Mins + bounds.Size * new Vector3( x, y, z ) / Steps );
		if ( best is { } found )
			return found;

		foreach ( var surface in surfaces )
		{
			if ( surface.Normals is null )
				continue;
			for ( int i = 0; i < surface.Positions.Length; i++ )
				Consider( surface.Positions[i] + surface.Normals[i] * 16 );
		}
		return best ?? center;

		void Consider( Vector3 point )
		{
			if ( proc.AreaAt( point ) == area && (best is not { } b || point.DistanceSquared( center ) < b.DistanceSquared( center )) )
				best = point;
		}
	}

	void AddSky( GameObject world )
	{
		var (decl, sky) = proc.Models.Values.SelectMany( x => x ).Select( x => x.Material ).Distinct()
			.Select( Decls.FindMaterial ).Where( x => x is { IsSky: true } ).Select( x => (x, mount.BuildSky( x )) ).FirstOrDefault( x => x.Item2 is not null );
		if ( sky is null )
			return;

		kept.Add( sky );
		var skybox = world.AddComponent<SkyBox2D>();
		skybox.SkyMaterial = sky;
		// What's lit by it is lit by the map's lights in the game.
		skybox.SkyIndirectLighting = false;
		skybox.Tint = IdTech4Mount.SkyTint( decl );
	}

	/// <summary>
	/// A model of surfaces that are drawn and polygons that are collided with, either of which can be left out. Null
	/// if there's nothing to it.
	/// </summary>
	/// <param name="bounds">What it's culled and sorted by, if that isn't where its surfaces are.</param>
	/// <param name="collides">Which materials' polygons are collided with, if not those that stop players.</param>
	Model BuildModel( string name, IReadOnlyList<Surface3D> surfaces, IReadOnlyList<CollisionPolygon> polygons, BBox? bounds = null, Func<string, bool> collides = null )
	{
		var builder = Model.Builder.WithName( name );
		// What's collided with is in the polygons.
		var meshes = new MeshBuilder( mount, builder, hasTraces: false, bounds, hasGroupsWithoutLast: false );
		if ( surfaces is { Count: > 0 } )
			meshes.Add( surfaces, _ => [] );
		bool hasMeshes = meshes.Materials.Any();
		bool hasBodies = polygons is not null && AddCollision( builder, polygons, collides ?? IsSolid );
		if ( !hasMeshes && !hasBodies )
			return null;

		var model = builder.Create();
		Dependencies.Keep( model, meshes.Materials );
		kept.Add( model );
		return model;
	}

	/// <summary>
	/// How a renderer casts shadows: if any material it's drawn with does, as the engine takes a model whole (the game asks each
	/// surface), and never with a <c>noshadows</c> key (gamex86.dll 0x10020bbc for a model; idLight reads the same key for its
	/// light). What's drawn invisible (a material with neither a declaration nor an image) casts none.
	/// </summary>
	internal static ModelRenderer.ShadowRenderType ShadowsOf( IdTech4Mount mount, ModelRenderer renderer, string noShadows, bool twoSided ) =>
		ShadowsOf( Doom3EntityEvents.LeadingNumber( noShadows, true ) == 0
			&& Doom3ShaderParms.MaterialsOf( renderer ).Any( x => x != mount.Invisible && Doom3ShaderParms.DeclOf( mount, x ) is not { CastsShadows: false } ), twoSided );

	/// <summary>Whether players are stopped by what's made of a material.</summary>
	/// <remarks>
	/// Trigger materials stay solid: the game's polygons take their material's contents, which start solid, and
	/// <c>trigger</c> only adds to them. So the few trigger polygons left in the world (cpu, mc_underground) stop players
	/// in the game too. Trigger entities aren't solid because of what their classes do, not their materials.
	/// </remarks>
	bool IsSolid( string material ) => Decls.FindMaterial( material ) is not { } decl || !decl.IsNonSolid || decl.IsPlayerClip;

	/// <summary>Add bodies for the polygons that are collided with, by what they're made of. Gives whether there were any.</summary>
	bool AddCollision( ModelBuilder builder, IReadOnlyList<CollisionPolygon> polygons, Func<string, bool> collides )
	{
		bool any = false;
		foreach ( var group in polygons.Where( x => x.Points.Length >= 3 && collides( x.Material ) ).GroupBy( x => SurfaceTypes.For( Decls.FindMaterial( x.Material ) ) ) )
		{
			var positions = new List<Vector3>();
			var welded = new Dictionary<Vector3, uint>();
			var indices = new List<uint>();
			foreach ( var polygon in group )
			{
				var corners = polygon.Points.Select( IndexOf ).ToArray();
				for ( int i = 1; i + 1 < corners.Length; i++ )
				{
					indices.Add( corners[0] );
					indices.Add( corners[i] );
					indices.Add( corners[i + 1] );
				}
			}

			uint IndexOf( Vector3 position )
			{
				if ( !welded.TryGetValue( position, out uint index ) )
				{
					welded[position] = index = (uint)positions.Count;
					positions.Add( position );
				}
				return index;
			}

			if ( indices.Count == 0 )
				continue;
			builder.AddBody( 0, Surface.FindByName( group.Key ) ).AddMesh( positions.ToArray(), indices.ToArray(), default );
			any = true;
		}
		return any;
	}

	/// <param name="number">Its place in the map's entities, which every machine numbers it by.</param>
	/// <returns>What was made of it, or null.</returns>
	GameObject AddEntity( MapEntity entity, int number )
	{
		var className = entity.ClassName;
		var def = Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() );
		string Value( string key ) => entity.Get( key ) ?? (def is null ? null : mount.SpawnArgOf( def, key ));
		// Made while the game runs, it has the name it was given; otherwise its own.
		var entityName = runtimeName ?? entity.Name;
		// The skills at which the game doesn't spawn it: kept on what's made of it for the host to take away (Doom3SkillFilter).
		int inhibited = InhibitedSkillsOf( entity );

		if ( spawnClasses.Contains( className ) )
		{
			if ( atRunTime )
				return null;
			var spawn = new GameObject( true, entity.ToString() );
			spawn.WorldPosition = entity.Origin;
			spawn.WorldRotation = Rotation.FromYaw( entity.Float( "angle" ) );
			var point = spawn.AddComponent<SpawnPoint>();
			// The game starts a single player at the map's first info_player_start (base gamex86.dll 0x100393df), so that one
			// comes first for Sandbox's spawns and for a level change's, then the places that Doom3LevelChange adds around it
			// (priority 1), then any other start. The multiplayer maps have one too, besides their info_player_deathmatch:
			// there all stay equal, or Sandbox would use that one spot whenever it's free.
			if ( !startPlaced && !map.Entities.Any( x => string.Equals( x.ClassName, "info_player_deathmatch", StringComparison.OrdinalIgnoreCase ) )
				&& className.Equals( "info_player_start", StringComparison.OrdinalIgnoreCase ) )
			{
				startPlaced = true;
				point.Priority = 2;
				// The game activates that start's targets with the player as the map starts (SelectInitialSpawnPoint posts
				// activateTargets to it, 0x1007878b): it's an entity for that, on its own object so that the spawn point stays
				// what saves from before it knew (a save's "gone" list removes entities by number).
				if ( entity.Values.Keys.Any( x => x.StartsWith( "target", StringComparison.OrdinalIgnoreCase ) ) )
				{
					var start = Place( entity, false );
					start.Name = $"{entity} (targets)";
					AddInfo( entity, start, entityName, number, "", false ).InhibitedSkills = inhibited;
					Remember( start );
				}
			}
			return spawn;
		}

		GameObject light = null;
		if ( className.Equals( "light", StringComparison.OrdinalIgnoreCase ) )
			light = AddLight( entity );
		else if ( Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() ) is { } lightDef && Value( "spawnclass" ) == "idLight" )
			// One of a class of its own, whose texture is the class's: a seeker's, which scripts spawn.
			light = AddLight( new MapEntity( Decls.KeysOf( lightDef ).Concat( entity.Values.Keys ).Distinct( StringComparer.OrdinalIgnoreCase )
				.ToDictionary( x => x, x => Value( x ), StringComparer.OrdinalIgnoreCase ) ) );

		// Those with "hide" are built like the rest and start hidden on every machine (Doom3Entity.StartHidden), so that
		// scripts can show them.
		var spawnClass = Value( "spawnclass" ) ?? "";
		// func_explosion (idExplodable) hides itself when it spawns (its Spawn, gamex86.dll 0x1004fe00, is a call to Hide) and
		// is shown when it's triggered (Doom3Particles.Activate).
		// The objective items hide themselves too (idObjective's Spawn 0x10049d40, idObjectiveComplete's 0x1004b0c0).
		bool hidden = entity.Bool( "hide" ) || spawnClass is "idExplodable" or "idObjective" or "idObjectiveComplete";

		// Weapons and ammo that can be picked up, as the mount's prefabs of them.
		var itemPath = mount.FindItemPrefab( className ) ?? (entity.Bool( "dropped" ) ? mount.FindDroppedWeapon( className ) : null);
		if ( itemPath is not null && PrefabFile.Load( $"mount://{mount.Ident}/{itemPath}" ) is { } prefab )
		{
			var item = GameObject.Clone( prefab, new Transform( entity.Origin, entity.Rotation ), startEnabled: false );
			item.Name = entity.ToString();
			// One bound to another entity is a map entity like the rest, built on every machine and riding its master
			// (Doom3Entity turns its motion off): a network object under the map's objects would reach clients without its
			// parent. Doom3Weapon makes the host's a network object when it's taken; Doom3Item has clients remove theirs.
			// A hidden one is too, so that it's shown by number.
			// One made while the game runs is too: clients build their own from the host's spawn record.
			if ( atRunTime || MasterOf( entity ) is not null || hidden )
				item.NetworkMode = NetworkMode.Never;
			// Whether it can be taken, and what's activated when it is.
			SetUpItem( item.AddComponent<Doom3Item>(), spawnClass, Value );
			AddInfo( entity, item, entityName, number, spawnClass, hidden ).InhibitedSkills = inhibited;
			item.Enabled = true;
			Remember( item );
			return item;
		}

		var model = Value( "model" );
		string key = null;
		GameObject go = null;
		if ( !string.IsNullOrWhiteSpace( model ) )
		{
			key = model.ToLowerInvariant();
			if ( proc?.Models.ContainsKey( key ) == true || collision?.Models.ContainsKey( key ) == true )
				go = AddBrushEntity( entity, key, spawnClass, Value );
			else if ( model.EndsWith( ".prt", StringComparison.OrdinalIgnoreCase ) )
			{
				// A particle system is the entity's model (idRenderModelPrt): func_emitter, func_splat, func_explosion,
				// func_static. Drawn by every machine from its shader parms (Doom3Particles).
				key = null;
				go = Place( entity, false );
				var particles = go.AddComponent<Doom3Particles>();
				particles.Mount = mount.Ident;
				particles.Particle = model;
			}
			else
			{
				key = null;
				go = AddModelEntity( entity, model, Value );
			}
			go = AddGuis( entity, go, key is not null ? proc?.Models.GetValueOrDefault( key ) : GuiSurfacesOf( model ), Value ) ?? go;
		}
		go = AddBehavior( entity, spawnClass, go, key, Value ) ?? go;
		// The game's monsters' areas were compiled without what may move, doors shut or open included: they find their way as if
		// it weren't there, and open or push it once they come to it.
		if ( go is not null && (Moves( spawnClass ) || IsLoose( spawnClass )) )
			go.Tags.Add( Doom3Navigation.LeftOutTag );

		// A light with a model is one entity in the game.
		if ( light is not null && go is not null )
			light.SetParent( go, true );

		// Scripts and triggers find entities by name, so every named one is there, even with nothing to show, and so is every
		// one made while the game runs, which scripts hold.
		var made = go ?? light;
		if ( made is null && (atRunTime || !string.IsNullOrEmpty( entity.Name ) || inhibited != 0) )
			made = Place( entity, false );
		// Every entity with s_shader plays it when it spawns unless it waits for a trigger (idEntity::Spawn, gamex86.dll
		// 0x10023fbd), whatever its class (speakers, lights, func_statics...), so it's there even when its model was batched.
		if ( !string.IsNullOrWhiteSpace( Value( "s_shader" ) ) )
		{
			made ??= Place( entity, false );
			if ( made.Components.Get<Doom3SoundEmitter>() is null )
				made.AddComponent<Doom3SoundEmitter>();
		}
		if ( made is not null )
			AddInfo( entity, made, entityName, number, spawnClass, hidden ).InhibitedSkills = inhibited;
		Remember( made );
		return made;

		void Remember( GameObject made )
		{
			if ( made is not null && !string.IsNullOrEmpty( entity.Name ) )
				entityObjects[entity.Name] = made;
		}
	}

	/// <summary>Those that move, whose colliders follow them.</summary>
	static bool Moves( string spawnClass ) => spawnClass is "idDoor" or "idRotater" or "idMover" or "idBobber" or "idPendulum" or "idElevator";

	/// <summary>Those that are pushed about or picked up.</summary>
	static bool IsLoose( string spawnClass ) => spawnClass is "idMoveable" or "idBarrel" or "idExplodingBarrel" || spawnClass.EndsWith( "Item", StringComparison.Ordinal );

	/// <summary>
	/// Whether an entity is never moved or changed, so that it can be batched into the world: of a class that isn't
	/// moved, not bound to anything (which might move it), not hidden, and not named by scripts or targets (which might
	/// hide, show or remove it).
	/// </summary>
	bool IsStatic( MapEntity entity ) => !atRunTime && staticClasses.Contains( entity.ClassName ) && MasterOf( entity ) is null && !entity.Bool( "hide" )
		&& (string.IsNullOrEmpty( entity.Name ) || !referencedNames.Contains( entity.Name )) && InhibitedSkillsOf( entity ) == 0;

	/// <summary>
	/// The skills at which the game doesn't spawn an entity of the map (bit N for skill N; <see cref="PlayerItems.Inhibited"/>,
	/// from its keys and its entityDef's). None for one made while the game runs, which the game's filter never sees.
	/// </summary>
	int InhibitedSkillsOf( MapEntity entity )
	{
		if ( atRunTime )
			return 0;
		var def = Decls.Entities.GetValueOrDefault( entity.ClassName.ToLowerInvariant() );
		return PlayerItems.InhibitedSkills( key => key.Equals( "classname", StringComparison.OrdinalIgnoreCase ) ? entity.ClassName
			: entity.Get( key ) ?? (def is null ? null : Decls.ValueOf( def, key )), mount is ResurrectionOfEvilMount );
	}

	/// <summary>Whether an entity's collider follows it when it's moved.</summary>
	bool CollidesMoving( MapEntity entity, string spawnClass ) => Moves( spawnClass ) || MasterOf( entity ) is not null;

	/// <summary>
	/// A health, armor, air or ammo item that isn't one of the mount's ammo prefabs (see <see cref="Doom3Item"/>): those with
	/// any of those keys among their <c>inv_*</c> (the entity's over its entityDef's); or an item that's carried
	/// (<c>inv_carry</c>), whatever else it has. Others (Resurrection of Evil's enviro tank) are left as they were. Null if it
	/// isn't one.
	/// </summary>
	Doom3Item AddItem( MapEntity entity, string spawnClass, GameObject go, Func<string, string> value )
	{
		var def = Decls.Entities.GetValueOrDefault( entity.ClassName.ToLowerInvariant() );
		var keys = (def is null ? [] : Decls.KeysOf( def ).Reverse().Select( k => new KeyValuePair<string, string>( k, Decls.ValueOf( def, k ) ) ))
			.Concat( entity.Values );
		var gives = PlayerItems.Attributes( keys );
		bool carried = PlayerItems.Atoi( value( "inv_carry" ) ) != 0;
		if ( !carried && (value( "inv_weapon" ) is not null
			|| !gives.Any( x => PlayerItems.StatOf( x.Key ) is PlayerItems.Stat.Health or PlayerItems.Stat.Armor or PlayerItems.Stat.Air or PlayerItems.Stat.Ammo )) )
			return null;
		var item = go.AddComponent<Doom3Item>();
		SetUpItem( item, spawnClass, value );
		if ( carried )
		{
			item.Shared = Doom3Item.SharedKind.Carried;
			item.InvText = value( "inv_text" );
			item.InvId = value( "inv_id" );
			item.IsPowerCell = PlayerItems.Atoi( value( "inv_powercell" ) ) != 0;
			return item;
		}
		item.Gives = gives.ToDictionary( x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase );
		return item;
	}

	/// <summary>What every idItem has, whatever it gives.</summary>
	void SetUpItem( Doom3Item item, string spawnClass, Func<string, string> value )
	{
		item.Mount = mount.Ident;
		item.Sound = value( "snd_acquire" );
		item.InvName = value( "inv_name" );
		item.InvIcon = value( "inv_icon" );
		item.TriggerFirst = PlayerItems.Atoi( value( "triggerFirst" ) ) != 0;
		item.StartsTouchable = !item.TriggerFirst && PlayerItems.Atoi( value( "no_touch" ) ) == 0;
		var triggerSize = value( "triggersize" );
		if ( spawnClass is "idMoveableItem" or "idMoveablePDAItem" || triggerSize is not null )
		{
			float size = Number( triggerSize, 16 );
			item.Box = new BBox( new Vector3( -size, -size, -size ), new Vector3( size, size, size ) );
		}
		else if ( Vector( value( "mins" ) ) is { } mins && Vector( value( "maxs" ) ) is { } maxs )
			item.Box = new BBox( mins, maxs );
		else if ( Vector( value( "size" ) ) is { } size )
			item.Box = new BBox( new Vector3( -size.x / 2, -size.y / 2, 0 ), new Vector3( size.x / 2, size.y / 2, size.z ) );

		// GetVector: three numbers, or none.
		static Vector3? Vector( string text )
		{
			if ( text is null )
				return null;
			var parts = text.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			if ( parts.Length != 3 || !Lexer.TryParse( parts[0], out float x ) || !Lexer.TryParse( parts[1], out float y ) || !Lexer.TryParse( parts[2], out float z ) )
				return null;
			return new Vector3( x, y, z );
		}
	}

	/// <summary>
	/// What an entity does: doors, triggers and what's activated by them. Others stay as they're placed.
	/// <paramref name="go"/> is what's made of its model, or null; <paramref name="brushModel"/> names its brush
	/// model, if it has one. Gives what it's on, which may have been made for it.
	/// </summary>
	GameObject AddBehavior( MapEntity entity, string spawnClass, GameObject go, string brushModel, Func<string, string> value )
	{
		Component behavior;
		switch ( spawnClass )
		{
			case "idDoor" when go is not null:
				behavior = AddDoor( entity, go, value );
				break;
			case "idMoveable" or "idBarrel" or "idExplodingBarrel" when go is not null:
			{
				// What takes damage (Doom3Damageable). idMoveable::Spawn (0x100595d0): health (atoi, "0"), damageWhenActive;
				// idExplodingBarrel::Spawn (0x10058570) reads health again with "5".
				var damageable = go.AddComponent<Doom3Damageable>();
				damageable.Explodes = spawnClass == "idExplodingBarrel";
				damageable.SpawnHealth = PlayerItems.Atoi( value( "health" ) ?? (damageable.Explodes ? "5" : "0") );
				damageable.SpawnCanDamage = PlayerItems.Atoi( value( "damageWhenActive" ) ) == 0;
				damageable.StartsStill = PlayerItems.Atoi( value( "noimpact" ) ) != 0 || PlayerItems.Atoi( value( "notPushable" ) ) != 0;
				if ( damageable.StartsStill && go.Components.Get<Rigidbody>() is { } still )
					still.MotionEnabled = false;
				behavior = damageable;
				break;
			}
			case "idDamagable" when go is not null:
			{
				var breakable = go.AddComponent<Doom3Breakable>();
				breakable.SpawnHealth = PlayerItems.Atoi( value( "health" ) ?? "5" );
				breakable.Count = PlayerItems.Atoi( value( "count" ) ?? "1" );
				breakable.Pause = Number( value( "wait" ), 0.1f );
				breakable.Cycles = Flag( value( "cycle" ) );
				breakable.States = PlayerItems.Atoi( value( "numstates" ) ?? "1" );
				breakable.ForcedState = Number( value( "forcestate" ), 0 );
				behavior = breakable;
				break;
			}
			case "idRotater" when go is not null:
				behavior = AddRotater( go, value );
				break;
			case "idMover" or "idBobber" or "idPendulum" or "idElevator":
				go ??= Place( entity, false );
				behavior = AddMover( spawnClass, go, value );
				// idElevator is an idMover with floors (see Doom3Elevator), which reads its keys from the entity.
				if ( spawnClass == "idElevator" )
					go.AddComponent<Doom3Elevator>();
				break;
			case "idTrigger_Multi" or "idTrigger_EntityName":
				go ??= Place( entity, false );
				behavior = AddTrigger( go, brushModel, value, spawnClass == "idTrigger_EntityName" );
				break;
			case "idTrigger_Count":
			{
				// Spawn 0x1009cc20: count (1), delay (0); repeat is read when it's reached (0x1009e900).
				go ??= Place( entity, false );
				var counter = go.AddComponent<Doom3CountTrigger>();
				counter.Count = (int)Number( value( "count" ), 1 );
				counter.Repeat = Number( value( "repeat" ), 0 ) != 0;
				counter.Delay = Number( value( "delay" ), 0 );
				behavior = counter;
				break;
			}
			case "idTrigger_Timer":
			{
				// Spawn 0x1009e600: random (1), wait (1), start_on, delay (0), onName, offName.
				go ??= Place( entity, false );
				var timer = go.AddComponent<Doom3TimerTrigger>();
				timer.Random = Number( value( "random" ), 1 );
				timer.Wait = Number( value( "wait" ), 1 );
				timer.StartOn = Flag( value( "start_on" ) );
				timer.Delay = Number( value( "delay" ), 0 );
				timer.OnName = value( "onName" ) ?? "";
				timer.OffName = value( "offName" ) ?? "";
				if ( timer.Random >= timer.Wait && timer.Wait >= 0 )
				{
					timer.Random = timer.Wait - 0.001f;
					Log.Warning( $"idTrigger_Timer '{entity.Name}' at ({entity.Origin}) has random >= wait" );
				}
				behavior = timer;
				break;
			}
			case "idTrigger_Touch":
			{
				go ??= Place( entity, false );
				var touch = go.AddComponent<Doom3TouchTrigger>();
				touch.On = Flag( value( "start_on" ) );
				if ( brushModel is not null && collision?.Models.GetValueOrDefault( brushModel ) is { Count: > 0 } polygons )
					touch.Box = BBox.FromPoints( polygons.SelectMany( x => x.Points ) );
				behavior = touch;
				break;
			}
			case "idTrigger_Hurt":
			{
				// Spawn 0x1009cd30: on (GetBool "1": atoi), delay (1.0); def_damage is read when it hurts (0x1009ea50).
				go ??= Place( entity, false );
				var hurt = go.AddComponent<Doom3HurtTrigger>();
				hurt.On = (int)Number( value( "on" ), 1 ) != 0;
				hurt.Delay = Number( value( "delay" ), 1 );
				hurt.DamageDef = value( "def_damage" ) is { Length: > 0 } def ? def : "damage_painTrigger";
				// Resurrection of Evil's Touch (0x100b3bd0) reads these two; Doom 3's doesn't.
				hurt.PlayerOnly = mount is ResurrectionOfEvilMount && Flag( value( "playerOnly" ) );
				hurt.KickFromCenter = mount is ResurrectionOfEvilMount && Flag( value( "kick_from_center" ) );
				if ( brushModel is null && Number( value( "cylinder" ), 0 ) is >= 3 and var sides )
					AddTriggerCylinder( go, ActorBox( value ), (int)sides );
				else
					AddTriggerBox( go, brushModel );
				behavior = hurt;
				break;
			}
			case "idTrigger_Fade":
				go ??= Place( entity, false );
				behavior = go.AddComponent<Doom3UnfinishedTrigger>();
				((Doom3UnfinishedTrigger)behavior).ClassName = spawnClass;
				break;
			case "idSound":
			{
				// idSound::Spawn (gamex86.dll 0x10096320): wait and random (both 0 by default); the rest is the entity's sound keys.
				go ??= Place( entity, false );
				var speaker = go.AddComponent<Doom3Speaker>();
				speaker.Wait = Number( value( "wait" ), 0 );
				speaker.Random = Number( value( "random" ), 0 );
				if ( speaker.Wait > 0 && speaker.Random >= speaker.Wait )
				{
					speaker.Random = speaker.Wait - 0.001f;
					Log.Warning( $"speaker '{entity.Name}' at ({entity.Origin}) has random >= wait" );
				}
				behavior = speaker;
				break;
			}
			case "idEntityFx" or "idTeleporter":
			{
				// func_fx and func_teleporter (idTeleporter derives from idEntityFx; its teleport isn't done): its fx decl run
				// as the game runs it (Doom3Fx), on every machine from the host's state.
				go ??= Place( entity, false );
				var fx = go.AddComponent<Doom3Fx>();
				fx.Fx = value( "fx" );
				behavior = fx;
				break;
			}
			case "idShockwave":
			{
				go ??= Place( entity, false );
				var wave = go.AddComponent<Doom3Shockwave>();
				wave.Duration = PlayerItems.Atoi( value( "duration" ) ?? "1000" );
				wave.StartSize = Number( value( "startsize" ), 8 );
				wave.EndSize = Number( value( "endsize" ), 512 );
				wave.Magnitude = Number( value( "magnitude" ), 100 );
				wave.Height = Number( value( "height" ), 0 );
				wave.DamageSize = Number( value( "player_damage_size" ), 20 );
				wave.DamageDef = value( "def_player_damage" );
				wave.StartsOn = Flag( value( "start_on" ) );
				behavior = wave;
				break;
			}
			case "idCameraAnim":
			{
				go ??= Place( entity, false );
				var camera = go.AddComponent<Doom3CameraAnim>();
				camera.Length = mount.CameraLength( value( $"anim {value( "anim" )}" ) );
				behavior = camera;
				break;
			}
			// Those with visualFx (delta3's teleporters) go through a teleporter's effect first, which isn't done.
			case "idPlayerStart" when !Flag( value( "visualFx" ) ):
				go ??= Place( entity, false );
				behavior = go.AddComponent<Doom3PlayerTeleport>();
				break;
			case "idActivator":
			{
				// Spawn 0x10051050: stay_on, start_off.
				go ??= Place( entity, false );
				var activator = go.AddComponent<Doom3Activator>();
				activator.StayOn = Flag( value( "stay_on" ) );
				activator.On = !Flag( value( "start_off" ) );
				behavior = activator;
				break;
			}
			case "idTarget" or "idTarget_Remove" or "idTarget_Show" or "idTarget_LockDoor" or "idTarget_SetKeyVal" or "idTarget_CallObjectFunction"
				or "idTarget_EnableLevelWeapons" or "idTarget_RemoveWeapons" or "idTarget_Tip" or "idTarget_GiveEmail" or "idTarget_GiveSecurity"
				or "idTarget_SetPrimaryObjective" or "idTarget_EnableStamina" or "idTarget_LevelTrigger" or "idTarget_EndLevel" or "idObjective" or "idObjectiveComplete" or "idItemRemover"
				or "idTarget_SetShaderParm" or "idTarget_SetShaderTime" or "idTarget_FadeEntity" or "idTarget_LightFadeIn" or "idTarget_LightFadeOut":
				go ??= Place( entity, false );
				behavior = go.AddComponent<Doom3Target>();
				((Doom3Target)behavior).ClassName = spawnClass;
				if ( spawnClass == "idObjective" && !atRunTime )
					AddObjectiveShot( value );
				break;
			case "idPDAItem" or "idMoveablePDAItem" or "idVideoCDItem":
			{
				// Without a model too: it can be given by being activated.
				go ??= Place( entity, false );
				var shared = go.AddComponent<Doom3Item>();
				SetUpItem( shared, spawnClass, value );
				shared.Shared = spawnClass == "idVideoCDItem" ? Doom3Item.SharedKind.Video : Doom3Item.SharedKind.Pda;
				shared.DeclName = value( spawnClass == "idVideoCDItem" ? "video" : "pda_name" );
				behavior = shared;
				break;
			}
			// Something carried without a model too: Resurrection of Evil's files don't have that of the power cell, which its
			// scripts give.
			case "idItem" or "idMoveableItem" when go is not null || PlayerItems.Atoi( value( "inv_carry" ) ) != 0:
				go ??= Place( entity, false );
				behavior = AddItem( entity, spawnClass, go, value );
				break;
			case "idFuncRadioChatter":
				go ??= Place( entity, false );
				behavior = go.AddComponent<Doom3RadioChatter>();
				break;
			case "idVacuumEntity":
				go ??= Place( entity, false );
				behavior = go.AddComponent<Doom3Vacuum>();
				break;
			case "idFuncAASObstacle" when brushModel is not null && collision?.Models.GetValueOrDefault( brushModel ) is { Count: > 0 } sides:
			{
				go ??= Place( entity, false );
				var obstacle = go.AddComponent<Doom3AasObstacle>();
				obstacle.On = PlayerItems.Atoi( value( "start_on" ) ) != 0;
				obstacle.Area = Doom3MapNavigation.Block( go, BBox.FromPoints( sides.SelectMany( x => x.Points ) ) );
				behavior = obstacle;
				break;
			}
			case "idCombatNode":
			{
				go ??= Place( entity, false );
				var node = go.AddComponent<Doom3CombatNode>();
				(node.Near, node.Far, node.Height) = (Number( value( "min" ), 0 ), Number( value( "max" ), 0 ), Number( value( "height" ), 0 ));
				node.Angle = Number( value( "fov" ), 60 );
				node.Offset = new MapEntity( new() { ["offset"] = value( "offset" ) ?? "" } ).Vector( "offset" ) ?? Vector3.Zero;
				node.IsOff = Flag( value( "start_off" ) );
				behavior = node;
				break;
			}
			case "idFuncPortal" or "idVacuumSeparatorEntity":
			{
				go ??= Place( entity, false );
				var blocker = go.AddComponent<Doom3PortalBlocker>();
				blocker.IsSeparator = spawnClass == "idVacuumSeparatorEntity";
				// idVacuumSeparatorEntity::Spawn (0x10053990): origin ±16, state 6 (location and air). idFuncPortal::Spawn
				// (0x100549c0): its bounds grown by 32, state 7 with start_on (atoi) else 0.
				blocker.StartOn = blocker.IsSeparator || PlayerItems.Atoi( value( "start_on" ) ) != 0;
				blocker.Reach = blocker.IsSeparator ? 16 : 32;
				behavior = blocker;
				break;
			}
			default:
				return go;
		}
		return go;
	}

	/// <summary>
	/// An entity's name, keys and targets, for scripts and what activates it, and its number in the map. One that's
	/// <paramref name="hidden"/> (the <c>hide</c> key) starts hidden on whichever machine plays the map.
	/// </summary>
	Doom3Entity AddInfo( MapEntity entity, GameObject go, string name, int number, string spawnClass = null, bool hidden = false )
	{
		var info = go.Components.Get<Doom3Entity>() ?? go.AddComponent<Doom3Entity>();
		info.EntityName = name;
		info.Number = number;
		info.Mount = mount.Ident;
		info.SpawnClass = spawnClass;
		info.Keys = entity.Values.ToDictionary( x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase );
		// The game's targets are the values of the keys that start with "target" (idGameLocal::GetTargets, gamex86.dll
		// 0x1003c8e0, a prefix match ignoring case), in key order; those naming nothing are dropped when it's first asked.
		info.Targets = entity.Values.Where( x => x.Key.StartsWith( "target", StringComparison.OrdinalIgnoreCase ) )
			.Select( x => x.Value ).Where( x => !string.IsNullOrWhiteSpace( x ) ).ToList();
		// Doom3Entity hides it whenever it's enabled, on every machine and every load of the map's scene. That can already
		// happen while the map is built (an object being enabled again as it's bound), so the saved scene may hold its parts
		// turned off; that's harmless, as showing turns them on by rule rather than from anything remembered (checked on
		// mc_underground's file: 156 parts of its 100 hidden entities were saved off, and showing them worked after loading).
		info.StartHidden = hidden;
		return info;
	}

	static float Number( string text, float fallback ) => text is not null && Lexer.TryParse( text.Trim(), out float value ) ? value : fallback;

	static bool Flag( string text ) => Number( text, 0 ) != 0;

	readonly HashSet<string> doorTeams = new( StringComparer.Ordinal );

	/// <summary>
	/// From <c>gamex86.dll</c>: <c>movedir</c> (else <c>angle</c>) is a yaw in the world, or -1 up and -2 down. It
	/// moves as far as its box in the world is across that way, less <c>lip</c>. <c>time</c> overrides
	/// <c>speed</c>. Both start and stop at once (no acceleration).
	/// </summary>
	Doom3Door AddDoor( MapEntity entity, GameObject go, Func<string, string> value )
	{
		var model = go.Components.Get<ModelRenderer>()?.Model ?? go.Components.Get<ModelCollider>()?.Model;
		if ( model is null )
			return null;
		var local = model.Physics is not null ? model.PhysicsBounds : model.Bounds;
		var bounds = local.Transform( go.WorldTransform );

		float angle = Number( value( "movedir" ) ?? value( "angle" ), 0 );
		var direction = angle == -1 ? Vector3.Up : angle == -2 ? Vector3.Down : Rotation.FromYaw( angle ).Forward;
		// idDoor::Spawn (gamex86.dll 0x10061590): the distance is the movement direction's absolute components times the size of
		// the door's absolute bounds (its physics' GetAbsBounds, 0x10118450: the clip model's at +0x58), less lip (default 8).
		// Those bounds are taken to be the model's grown by 1 on every side: that fits the dhewm3 traces of Mars City 1's
		// func_door_1 (52.08 against a 50.08 box with lip 8) and the other doors checked; where the clip model grows them
		// wasn't found.
		var size = bounds.Size + 2;
		float distance = MathF.Abs( direction.x ) * size.x + MathF.Abs( direction.y ) * size.y + MathF.Abs( direction.z ) * size.z - Number( value( "lip" ), 8 );
		var move = direction * distance;

		// How long a move takes, in whole milliseconds rounded up to 16 ms frames (0x100f39b0): with "time" (0x1005bae0),
		// time × 1000 rounded to the nearest (fistp); otherwise (0x1005b8b0) the distance over "speed" (default 400 in the
		// dll, 100 from func_door's def; 0 means 100) × 1000, truncated. 0 or less becomes 1 ms.
		int milliseconds;
		if ( value( "time" ) is { } time )
			milliseconds = (int)Math.Round( Number( time, 1 ) * 1000, MidpointRounding.ToEven );
		else
		{
			float speed = Number( value( "speed" ), 400 );
			milliseconds = (int)(distance / (speed == 0 ? 100 : speed) * 1000);
		}
		milliseconds = (milliseconds + 15) / 16 * 16;
		float duration = (milliseconds <= 0 ? 1 : milliseconds) / 1000f;

		var team = entity.Get( "team" );
		var door = go.AddComponent<Doom3Door>();
		door.Team = team;
		door.IsTeamMaster = string.IsNullOrEmpty( team ) || doorTeams.Add( team );
		door.Move = move;
		door.Duration = MathF.Abs( duration );
		door.Wait = Number( value( "wait" ), 3 );
		door.Toggle = Flag( value( "toggle" ) );
		door.IsToggleKey = door.Toggle;
		door.Crusher = Flag( value( "crusher" ) );
		door.NoTouch = Flag( value( "no_touch" ) );
		// Only d3xp's dll reads it (base's has no "player_only" string), so a map run as base Doom 3 ignores it. Only
		// erebus5 and erebus6 set it.
		door.PlayerOnly = mount is ResurrectionOfEvilMount && Flag( value( "player_only" ) );
		door.StartOpen = Flag( value( "start_open" ) );
		door.ShootToOpen = Number( value( "health" ), 0 ) != 0;
		door.Locked = (int)Number( value( "locked" ), 0 );
		door.Requires = value( "requires" );
		door.RemoveItem = PlayerItems.Atoi( value( "removeItem" ) ) != 0;
		door.TriggerSize = Number( value( "triggersize" ), 60 );
		door.Bounds = bounds;
		return door;
	}

	/// <summary>From <c>gamex86.dll</c>: <c>x_axis</c> turns roll, <c>y_axis</c> pitch, otherwise yaw.</summary>
	Doom3Rotating AddRotater( GameObject go, Func<string, string> value )
	{
		float speed = Number( value( "speed" ), 100 );
		var rotating = go.AddComponent<Doom3Rotating>();
		rotating.Speed = Flag( value( "x_axis" ) ) ? new Angles( 0, 0, speed ) : Flag( value( "y_axis" ) ) ? new Angles( speed, 0, 0 ) : new Angles( 0, speed, 0 );
		rotating.StartOn = Flag( value( "start_on" ) );
		return rotating;
	}

	/// <summary>
	/// A func_mover, func_bobbing or func_pendulum. Keys and defaults from base gamex86.dll: idMover::Spawn (0x1005c200)
	/// reads <c>move_time</c> (1), <c>accel_time</c>, <c>decel_time</c> and <c>move_speed</c> (0); idBobber (0x10060100)
	/// <c>speed</c> (4), <c>height</c> (32), <c>phase</c> and <c>x_axis</c>/<c>y_axis</c> (else up); idPendulum
	/// (0x100603e0) <c>speed</c> (30), <c>phase</c> and <c>freq</c>, which without the key is
	/// sqrt(gravity / (3·length)) / 2π with gravity 1066 (g_gravity's default) and length how far its model reaches
	/// below its origin, at least 8.
	/// </summary>
	Doom3Mover AddMover( string spawnClass, GameObject go, Func<string, string> value )
	{
		var mover = go.AddComponent<Doom3Mover>();
		mover.MoveTime = Number( value( "move_time" ), 1 );
		mover.AccelTime = Number( value( "accel_time" ), 0 );
		mover.DecelTime = Number( value( "decel_time" ), 0 );
		mover.MoveSpeed = Number( value( "move_speed" ), 0 );
		mover.Phase = Number( value( "phase" ), 0 );
		if ( spawnClass == "idBobber" )
		{
			mover.Kind = Doom3Mover.MoverKind.Bobbing;
			mover.BobSpeed = Number( value( "speed" ), 4 );
			float height = Number( value( "height" ), 32 );
			mover.BobHeight = Flag( value( "x_axis" ) ) ? new Vector3( height, 0, 0 ) : Flag( value( "y_axis" ) ) ? new Vector3( 0, height, 0 ) : new Vector3( 0, 0, height );
		}
		else if ( spawnClass == "idPendulum" )
		{
			mover.Kind = Doom3Mover.MoverKind.Pendulum;
			mover.SwingSpeed = Number( value( "speed" ), 30 );
			if ( value( "freq" ) is { } freq )
			{
				mover.SwingFrequency = Number( freq, 0 );
				if ( mover.SwingFrequency <= 0 )
					Log.Warning( $"Invalid frequency on entity '{go.Name}'" );
			}
			else
			{
				var model = go.Components.Get<ModelRenderer>()?.Model ?? go.Components.Get<ModelCollider>()?.Model;
				float length = model is null ? 8 : MathF.Max( MathF.Abs( (model.Physics is not null ? model.PhysicsBounds : model.Bounds).Mins.z ), 8 );
				mover.SwingFrequency = MathF.Sqrt( 1066 / (3 * length) ) / (2 * MathF.PI);
			}
		}
		return mover;
	}

	/// <summary>
	/// A trigger_multiple / once / relay or trigger_entityname, which is touched if it has brushes. They're the box around
	/// its brushes' polygons, not their shape. Keys from idTrigger_Multi::Spawn (base gamex86.dll 0x1009f090) and
	/// idTrigger_EntityName::Spawn (0x1009e000): wait (0.5), random, delay, random_delay (each cut to the other less 1 if
	/// it's not less, with a warning), triggerFirst; Multi also requires and removeItem, toggleTriggerFirst (read when touched,
	/// 0x1009de16), triggerWithSelf, facing and angleLimit (read when it goes off, 0x1009da20), and who may touch it:
	/// players unless <c>noTouch</c> or <c>noClient</c>, others with <c>anyTouch</c> or <c>noClient</c>; a
	/// <c>flashlight_trigger</c> is only touched by a flashlight's beam. EntityName has <c>entityname</c>.
	/// </summary>
	Doom3Trigger AddTrigger( GameObject go, string brushModel, Func<string, string> value, bool isEntityName )
	{
		var trigger = go.AddComponent<Doom3Trigger>();
		trigger.Wait = Number( value( "wait" ), 0.5f );
		trigger.Random = Number( value( "random" ), 0 );
		trigger.Delay = Number( value( "delay" ), 0 );
		trigger.RandomDelay = Number( value( "random_delay" ), 0 );
		var className = isEntityName ? "idTrigger_EntityName" : "idTrigger_Multi";
		// 0x1009f100: only a random that isn't 0.
		if ( trigger.Random != 0 && trigger.Random >= trigger.Wait && trigger.Wait >= 0 )
		{
			trigger.Random = trigger.Wait - 1;
			Log.Warning( $"{className} '{go.Name}' has random >= wait" );
		}
		if ( trigger.RandomDelay != 0 && trigger.RandomDelay >= trigger.Delay && trigger.Delay >= 0 )
		{
			trigger.RandomDelay = trigger.Delay - 1;
			Log.Warning( $"{className} '{go.Name}' has random_delay >= delay" );
		}
		trigger.TriggerFirst = Flag( value( "triggerFirst" ) );
		if ( isEntityName )
		{
			trigger.EntityNameFilter = value( "entityname" ) ?? "";
			if ( trigger.EntityNameFilter.Length == 0 )
				Log.Warning( $"idTrigger_EntityName '{go.Name}' doesn't have 'entityname' key specified" );
		}
		else
		{
			trigger.Requires = value( "requires" );
			trigger.RemoveItem = PlayerItems.Atoi( value( "removeItem" ) ) != 0;
			trigger.ToggleTriggerFirst = Flag( value( "toggleTriggerFirst" ) );
			trigger.TriggerWithSelf = Flag( value( "triggerWithSelf" ) );
			trigger.Facing = Flag( value( "facing" ) );
			trigger.AngleLimit = Number( value( "angleLimit" ), 30 );
			(trigger.TouchClient, trigger.TouchOther) = Flag( value( "anyTouch" ) ) ? (true, true)
				: Flag( value( "noTouch" ) ) ? (false, false)
				: Flag( value( "noClient" ) ) ? (false, true)
				: (true, false);
			trigger.TouchFlashlight = Flag( value( "flashlight_trigger" ) );
		}

		// Without brushes (relays) nothing's ever in it.
		AddTriggerBox( go, brushModel );
		return trigger;
	}

	/// <summary>
	/// A trigger collider for each of a trigger's brushes, if it has any: the game touches it where they are, not between
	/// them (dhewm3: mars_city1's <c>stepontrigger</c> is two squares, and standing between them does nothing).
	/// </summary>
	void AddTriggerBox( GameObject go, string brushModel )
	{
		if ( brushModel is null || collision?.Models.GetValueOrDefault( brushModel ) is not { Count: > 0 } polygons )
			return;
		if ( collision.Pieces.GetValueOrDefault( brushModel ) is not { } brushes )
		{
			AddBox( BBox.FromPoints( polygons.SelectMany( x => x.Points ) ) );
			return;
		}
		foreach ( var brush in brushes )
		{
			if ( brush.Planes.All( x => MathF.Abs( x.Normal.x ) + MathF.Abs( x.Normal.y ) + MathF.Abs( x.Normal.z ) < 1.001f ) )
			{
				AddBox( brush.Bounds );
				continue;
			}
			var hull = go.AddComponent<HullCollider>();
			hull.Type = HullCollider.PrimitiveType.Points;
			hull.Points = brush.Corners();
			hull.IsTrigger = true;
		}

		void AddBox( BBox box )
		{
			var collider = go.AddComponent<BoxCollider>();
			collider.Center = box.Center;
			collider.Scale = box.Size;
			collider.IsTrigger = true;
		}
	}

	/// <summary>One without brushes that has a <c>size</c> and as many sides as its <c>cylinder</c> says, as an archvile's flames.</summary>
	static void AddTriggerCylinder( GameObject go, BBox box, int sides )
	{
		var collider = go.AddComponent<HullCollider>();
		collider.Type = HullCollider.PrimitiveType.Cylinder;
		(collider.Center, collider.Height, collider.Radius, collider.Slices) = (box.Center, box.Size.z, box.Size.x / 2, sides);
		collider.IsTrigger = true;
	}

	GameObject Place( MapEntity entity, bool isStatic )
	{
		var go = new GameObject( true, entity.ToString() ) { IsStatic = isStatic };
		go.WorldPosition = entity.Origin;
		go.WorldRotation = entity.Rotation;
		return go;
	}

	/// <summary>
	/// What takes an objective's picture (0x1004b800) when the game has no image of it, at the camera its <c>camShot</c>
	/// names. A camera with a <c>target</c> that's a target_null looks at that one (idEntity's camera target event,
	/// 0x10022d40), else it's turned as its keys say. One that isn't in the map gives no picture (Delta Labs 2b).
	/// </summary>
	void AddObjectiveShot( Func<string, string> value )
	{
		if ( string.IsNullOrEmpty( value( "screenshot" ) ) || !prefix.StartsWith( $"{mount.Ident}/maps/" ) )
			return;
		var path = Doom3Target.ShotPath( prefix[$"{mount.Ident}/maps/".Length..], value( "screenshot" ) );
		if ( mount.Files.Has( GameFiles.Normalize( path ) ) || map.Entities.FirstOrDefault( x => x.Name == value( "camShot" ) ) is not { } camera )
			return;
		var go = Place( camera, false );
		if ( camera.Get( "target" ) is { } name && map.Entities.FirstOrDefault( x => x.Name == name ) is { ClassName: "target_null" } target )
			go.WorldRotation = Rotation.LookAt( target.Origin - camera.Origin );
		go.AddComponent<Doom3ObjectiveShot>( false ).Path = path;
	}

	readonly Dictionary<string, Model> brushModels = [];

	/// <summary>
	/// Whether an entity's brushes only mark out where something happens to what enters them, so they're walked
	/// through whatever they're made of. In the game, triggers set their contents to just the trigger bit (or the
	/// flashlight one), which players don't collide with; idTrigger_Touch and force fields take their clip model out
	/// of their physics altogether.
	/// </summary>
	static bool IsVolume( string spawnClass ) => spawnClass.StartsWith( "idTrigger", StringComparison.Ordinal ) || spawnClass is "idForceField" or "idFuncAASObstacle";

	/// <summary>
	/// Whether an entity's <c>solid</c> key is read by its class. Lights don't read it: one with a brush model keeps
	/// the clip model every entity gets from it (a breakable one reads <c>nonsolid</c> instead, which no map sets).
	/// </summary>
	static bool ReadsSolidKey( string spawnClass ) => spawnClass != "idLight";

	/// <summary>
	/// An entity's shader parms, which its materials can read: its colour (<c>_color</c>) for the first three, then any of
	/// its <c>shaderParmN</c> keys, and the defaults for the rest.
	/// </summary>
	static float[] ParmsOf( MapEntity entity )
	{
		var parms = Enumerable.Range( 0, Expression.ParmCount ).Select( Expression.DefaultParm ).ToArray();
		if ( entity.Vector( "_color" ) is { } color )
			(parms[0], parms[1], parms[2]) = (color.x, color.y, color.z);
		for ( int i = 0; i < parms.Length; i++ )
		{
			if ( entity.Get( $"shaderParm{i}" ) is { } text && Lexer.TryParse( text.Trim(), out float value ) )
				parms[i] = value;
		}
		return parms;
	}

	/// <summary>
	/// Surfaces with the materials that the entity's parms make of theirs (see <see cref="Decls.WithParms"/>), and a
	/// suffix that tells them apart from other copies' (empty when none of their materials changed).
	/// </summary>
	(IReadOnlyList<Surface3D> Surfaces, string Suffix) WithParms( MapEntity entity, IReadOnlyList<Surface3D> surfaces )
	{
		if ( surfaces is null )
			return (null, "");
		var parms = ParmsOf( entity );
		var renamed = surfaces.Select( x => Decls.WithParms( x.Material, parms ) ).ToArray();
		if ( renamed.Select( ( x, i ) => x == surfaces[i].Material ).All( x => x ) )
			return (surfaces, "");

		var changed = surfaces.Select( ( x, i ) => renamed[i] == x.Material ? x : new Surface3D
		{
			Material = renamed[i], Positions = x.Positions, TexCoords = x.TexCoords, Indices = x.Indices,
			Colors = x.Colors, Normals = x.Normals, Weights = x.Weights
		} ).ToList();
		var suffix = "@" + string.Join( "_", parms.Select( x => (int)MathF.Round( x * 10000 ) ) );
		return (changed, suffix);
	}

	/// <summary>
	/// The parms of a model drawn as it is (one that moves, is skinned or has a skin), which the batched path bakes into a
	/// model of its own instead. If any of its materials (its skin's, index for index) reads parms and the entity's aren't
	/// the defaults, it gets its <see cref="Doom3ShaderParms"/> now, which draws them from its keys when the scene starts,
	/// on every machine.
	/// </summary>
	/// <remarks>
	/// Without it such a model draws with the default parms until something changes them at run time, e.g. a door's lock
	/// light (<c>doorlocklightg</c>, green when parm 7 is 1) red where the game draws it green. Not material
	/// overrides by the parms' names: the scene is saved and loaded again, and finds overrides by name, which the mount only
	/// knows for the declared materials.
	/// </remarks>
	void BakeParms( MapEntity entity, GameObject go, ModelRenderer renderer )
	{
		if ( renderer.Model is null || ParmsOf( entity ).Select( ( x, i ) => x == Expression.DefaultParm( i ) ).All( x => x ) )
			return;
		if ( Doom3ShaderParms.MaterialsOf( renderer ).Any( x => Doom3ShaderParms.DeclOf( mount, x ) is { HasParms: true } ) && go.Components.Get<Doom3ShaderParms>() is null )
			go.AddComponent<Doom3ShaderParms>();
	}

	/// <summary>
	/// A moveable whose model only the map names: a brush model, or a file that no entityDef has for one of its classes.
	/// Every machine makes its physics from the map, so it isn't a network object: <see cref="Doom3EntitySync"/> tells
	/// clients where the host's is, as of any other entity.
	/// </summary>
	/// <remarks>
	/// From idMoveable::Spawn (base gamex86.dll 0x100595d0): it collides as <c>clipmodel</c>, else as its model, each side of
	/// that moved in by a quarter of a unit for each of <c>clipshrink</c> (0x10059733); it weighs its volume times
	/// <c>density</c> (0.5, between 0.001 and 1000), or <c>mass</c>.
	/// </remarks>
	void AddMoveableBody( GameObject go, string name, IReadOnlyList<CollisionPolygon> polygons, Func<string, string> value )
	{
		// Triangles of what it collides with, and which corners each convex part has.
		List<Vector3[]> parts = [];
		var triangles = new List<(Vector3 A, Vector3 B, Vector3 C)>();
		MaterialDecl largest = null;
		if ( value( "clipmodel" ) is { Length: > 0 } clip && FindModel( clip ) is { IsSkinned: false } clipFound )
			(polygons, name) = (null, clipFound.Path);
		if ( polygons is not null )
		{
			foreach ( var polygon in polygons )
				for ( int i = 2; i < polygon.Points.Length; i++ )
					triangles.Add( (polygon.Points[0], polygon.Points[i - 1], polygon.Points[i]) );
			parts.AddRange( (collision.Pieces.GetValueOrDefault( name ) ?? []).Select( x => x.Corners().ToArray() ).Where( x => x.Length >= 4 ) );
			largest = Decls.FindMaterial( polygons.MaxBy( x => x.Points.Length )?.Material );
		}
		else if ( FindModel( name ) is { IsSkinned: false } found && SurfacesOf( found.Path ) is { } surfaces )
		{
			var solid = ModelLoader.Solid( Decls, surfaces );
			foreach ( var (surface, _) in solid )
				for ( int i = 0; i + 2 < surface.Indices.Length; i += 3 )
					triangles.Add( (surface.Positions[surface.Indices[i]], surface.Positions[surface.Indices[i + 1]], surface.Positions[surface.Indices[i + 2]]) );
			largest = solid.OrderByDescending( x => x.Surface.Indices.Length ).FirstOrDefault( x => x.Decl.SurfaceType is not null ).Decl;
		}
		if ( triangles.Count == 0 )
			return;
		if ( parts.Count == 0 )
			parts.Add( triangles.SelectMany( x => new[] { x.A, x.B, x.C } ).Distinct().ToArray() );

		var bounds = BBox.FromPoints( parts.SelectMany( x => x ) );
		float shrink = PlayerItems.Atoi( value( "clipshrink" ) ) * 0.25f;
		var size = bounds.Size.ComponentMax( Vector3.One * 0.01f );
		var scale = ((size - shrink * 2) / size).ComponentMax( Vector3.One * 0.1f );
		// Six times what the triangles close in with a point, from its middle so that far ones don't lose it.
		float volume = MathF.Abs( triangles.Sum( x => (x.A - bounds.Center).Dot( (x.B - bounds.Center).Cross( x.C - bounds.Center ) ) ) ) / 6 * scale.x * scale.y * scale.z;
		float mass = Number( value( "mass" ), 0 );
		if ( mass <= 0 )
			mass = volume * Math.Clamp( Number( value( "density" ), 0.5f ), 0.001f, 1000 );

		var builder = Model.Builder.WithName( $"{prefix}/{go.Name}_body" );
		var body = builder.AddBody( mass, Surface.FindByName( SurfaceTypes.For( largest ) ) );
		foreach ( var part in parts )
			body.AddHull( part.Select( x => bounds.Center + (x - bounds.Center) * scale ).ToArray(), simplify: ModelLoader.SimplifyOf( part.Length ) );
		var model = builder.Create();
		kept.Add( model );
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Elasticity = Math.Clamp( Number( value( "bouncyness" ), 0.6f ), 0, 1 );
		AddMoveablePhysics( go, value ).MassOverride = mass;
	}

	/// <summary>What has a prop roll around as the game's rigid bodies do.</summary>
	static Rigidbody AddMoveablePhysics( GameObject go, Func<string, string> value )
	{
		var body = go.AddComponent<Rigidbody>();
		// Moveables lie still from the start (Doom3FloorDrop). Items with physics fall by it: their Spawn neither drops them
		// nor puts them to rest (0x1004c030 to 0x1004c4c0), whatever "nodrop" says.
		body.StartAsleep = value( "spawnclass" ) is not ("idMoveableItem" or "idMoveablePDAItem");
		// The game's rigid bodies lose 1% of their speed and spin a tic, in the air too: dhewm3 records give the carton box
		// linear_friction and angular_friction 0.6 (no moveable def sets them), and a thrown one went 949 -> 940 -> 930
		// and 19.33 -> 19.13 -> 18.93 rad/s. Inferred for the other rigid-body classes.
		body.LinearDamping = 0.6f;
		body.AngularDamping = 0.6f;
		// The game's rigid bodies turn about six times less than a solid body of their shape: worked back from dhewm3
		// grabber throws (impulse 1000 × mass at the origin, spin change against r × impulse), inertia/mass was 708 for
		// moveable_cartonbox1 (a solid box of its size ~120) and 1362 for moveable_barrel1 (a solid cylinder ~227).
		// The cause in the game's mass properties wasn't found; the factor is inferred from those throws.
		body.InertiaScale = MoveableInertiaScale;
		// The engine's impact damage isn't the game's: a moveable damages what it hits only by its def_damage
		// (Doom3Damageable), and takes nothing from what it runs into.
		body.EnableImpactDamage = false;
		return body;
	}

	GameObject AddBrushEntity( MapEntity entity, string key, string spawnClass, Func<string, string> value )
	{
		bool isSolid = !IsVolume( spawnClass ) && !entity.Bool( "noclipmodel" ) && (!ReadsSolidKey( spawnClass ) || entity.Get( "solid" ) != "0");
		bool isStatic = IsStatic( entity );
		IReadOnlyList<Surface3D> surfaces = WithParms( entity, proc?.Models.GetValueOrDefault( key ) ).Surfaces;
		// Every copy batches the same surfaces, so the rest is the same model.
		List<Surface3D> last = null;
		if ( isStatic )
			surfaces = batches.Add( key, surfaces, new Transform( entity.Origin, entity.Rotation ) );
		else
			(surfaces, last) = batches.SplitPostProcess( surfaces );

		// One that rolls around collides with a hull and not with its polygons, whatever "solid" says: its class doesn't read it (0x100595d0).
		var loose = physicsClasses.Contains( spawnClass ) ? collision?.Models.GetValueOrDefault( key ) : null;
		isSolid &= loose is null;
		var name = (isSolid ? key : $"{key}_nonsolid") + (isStatic ? "_rest" : "");
		if ( !brushModels.TryGetValue( name, out var model ) )
			brushModels[name] = model = BuildModel( $"{prefix}/{name}", surfaces, isSolid ? collision?.Models.GetValueOrDefault( key ) : null );
		var lastName = $"{key}_postprocess";
		Model lastModel = null;
		if ( last is { Count: > 0 } && !brushModels.TryGetValue( lastName, out lastModel ) )
			brushModels[lastName] = lastModel = BuildModel( $"{prefix}/{lastName}", last, null, MapBatches.Everywhere );
		if ( model is null && lastModel is null )
			return null;

		var go = Place( entity, isStatic );
		if ( model?.MeshCount > 0 )
		{
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			// One that moves (a door, a mover, a plat) casts from both faces, as the game's shadows do, since what lights it
			// can't be known when the map is built (ShadowFaces only looks at the map's lights, for what stays put). From one
			// face, a light inside it lights both sides: fx/teleporter's lights/squareblast at func_door_161's origin (Alpha
			// Labs 1; that door is a model, see AddModelEntity) lit the whole room in front of the shut door, which dhewm3
			// leaves dark there.
			renderer.RenderType = ShadowsOf( mount, renderer, entity.Get( "noshadows" ), !isStatic );
		}
		// What's drawn after everything else is sorted by bounds of its own (see MapBatches.BuildPostProcess).
		if ( lastModel is not null )
			AddLastChild( go, lastModel, entity.Get( "noshadows" ), null );
		if ( loose is not null )
			AddMoveableBody( go, key, loose, value );
		else if ( model?.Physics is not null )
		{
			bool isStaticCollider = !CollidesMoving( entity, spawnClass );
			var split = isSolid ? RicochetSplit( key, collision?.Models.GetValueOrDefault( key ) ) : null;
			if ( split is not { Others: null } )
			{
				var collider = go.AddComponent<ModelCollider>();
				collider.Model = split?.Others ?? model;
				collider.Static = isStaticCollider;
			}
			if ( split?.Ricochet is { } ricochet )
				AddRicochet( go, ricochet, isStaticCollider );
			// An unseen barrier for players: as the world's, neither monsters nor shots are stopped by it. Not a mover's, whose
			// tags what's bound to it would take.
			if ( collision?.Models.GetValueOrDefault( key ) is not { Count: > 0 } stops )
				return go;
			if ( spawnClass is "idStaticEntity" && stops.All( x => IsPlayerClipOnly( x.Material ) && !IsMonsterClip( x.Material ) && Decls.FindMaterial( x.Material ) is { IsGui: false } ) )
				go.Tags.Add( PlayerClipTag, Doom3Navigation.LeftOutTag );
			// One that stops monsters too: only sight and shots go past it.
			else if ( spawnClass is "idStaticEntity" && stops.All( x => IsPlayerClipOnly( x.Material ) && Decls.FindMaterial( x.Material ) is { IsGui: false } ) )
				go.Tags.Add( ActorClipTag );
		}
		return go;
	}

	/// <summary>The path of a model that's named by an entity, whether it has a skeleton, and how far it's moved.</summary>
	(string Path, bool IsSkinned, Vector3 Offset)? FindModel( string model )
	{
		var path = GameFiles.Normalize( model );
		if ( GameFiles.IsStaticModel( path ) && mount.Files.Has( path ) )
			return (path, false, default);
		if ( path.EndsWith( ".md5mesh" ) && mount.Files.Has( path ) )
			return (path, true, default);
		if ( Decls.Models.TryGetValue( model.ToLowerInvariant(), out var decl ) && Decls.Resolve( decl ) is { Mesh: { } mesh } resolved && mount.Files.Has( mesh ) )
			return (mesh, true, resolved.Offset);
		// Particles and what isn't there.
		return null;
	}

	/// <summary>The skin that an entity is drawn with: its own, else its modelDef's (0x1002085d).</summary>
	string SkinOf( string skin, string model ) => string.IsNullOrEmpty( skin ) && Decls.Models.TryGetValue( (model ?? "").ToLowerInvariant(), out var decl )
		? Decls.Resolve( decl ).Skin : skin;

	/// <summary>What a skin's materials are called in a model.</summary>
	static string SkinGroup( string skin )
	{
		var group = DeclName.Normalize( skin );
		return group.StartsWith( "skins/" ) ? group["skins/".Length..] : group;
	}

	/// <summary>A model file (or modelDef) that <c>setModel</c> names, and whether it has a skeleton; null if there's none.</summary>
	internal (Model Model, bool IsSkinned)? FileModel( string name )
	{
		if ( FindModel( name ) is not { } found )
			return null;
		var model = Model.Load( $"mount://{mount.Ident}/{found.Path}.vmdl" );
		return model is null || model.IsError ? null : (model, found.IsSkinned);
	}

	readonly Dictionary<string, List<Surface3D>> modelSurfaces = [];

	/// <summary>The surfaces of a model without a skeleton, read once for all of its copies, or null if they can't be.</summary>
	List<Surface3D> SurfacesOf( string path )
	{
		if ( modelSurfaces.TryGetValue( path, out var surfaces ) )
			return surfaces;
		try
		{
			surfaces = ModelLoader.Read( mount.Files, mount.Decls, path );
		}
		catch ( InvalidDataException )
		{
			surfaces = null;
		}
		return modelSurfaces[path] = surfaces;
	}

	readonly Dictionary<string, Md5Mesh> skinnedMeshes = [];

	/// <summary>The mesh of a model with a skeleton, read once for all of its copies, or null if it can't be.</summary>
	Md5Mesh SkinnedMeshOf( string path )
	{
		if ( skinnedMeshes.TryGetValue( path, out var mesh ) )
			return mesh;
		try
		{
			mesh = new Md5Mesh( mount.Files.ReadText( path ) );
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
		{
			mesh = null;
		}
		return skinnedMeshes[path] = mesh;
	}

	/// <summary>
	/// Puts what a model entity draws after everything else (heat haze) into models of their own, as children of what's
	/// made of it, with bounds that are <see cref="MapBatches.Everywhere"/>: the engine copies the screen once, for the
	/// first thing that reads it, so what reads it has to be drawn last (see <see cref="MapBatches.BuildPostProcess"/>).
	/// Without this, haze on something far off (the dropships in Mars City 1) takes the copy before nearer decals are
	/// drawn, and glass in front of them loses them, unless the far thing is out of view.
	/// What's animated is followed bone by bone: every such surface in the game's skinned meshes is moved by one joint.
	/// Gives whether the model's own renderer has to leave those surfaces out (<see cref="MeshBuilder.GroupWithoutLast"/>).
	/// </summary>
	bool AddLast( GameObject go, ModelRenderer renderer, string path, bool isSkinned, string noShadows )
	{
		if ( !isSkinned )
		{
			var last = SurfacesOf( path )?.Where( x => mount.IsDrawnLast( x.Material ) ).ToList();
			if ( last is not { Count: > 0 } )
				return false;
			var name = $"{path}_postprocess";
			if ( !brushModels.TryGetValue( name, out var model ) )
				brushModels[name] = model = BuildModel( $"{prefix}/{name}", last, null, MapBatches.Everywhere );
			if ( model is null )
				return false;
			AddLastChild( go, model, noShadows, null );
			return true;
		}

		if ( SkinnedMeshOf( path ) is not { } mesh || renderer is not SkinnedModelRenderer skinned )
			return false;
		var surfaces = mesh.Surfaces.Where( x => mount.IsDrawnLast( x.Material ) ).ToList();
		// A surface that bends with more than one joint would need a skeleton of its own: there are none in the game.
		int JointOf( Surface3D surface )
		{
			var joints = surface.Weights?.SelectMany( x => x.Where( y => y.Weight > 0 ) ).Select( x => x.Joint ).Distinct().Take( 2 ).ToArray();
			return joints is { Length: 1 } ? joints[0] : -1;
		}
		if ( surfaces.Count == 0 || surfaces.Any( x => JointOf( x ) < 0 ) )
			return false;

		foreach ( var group in surfaces.GroupBy( JointOf ) )
		{
			var joint = mesh.Joints[group.Key];
			var name = $"{path}_{joint.Name}_postprocess";
			if ( !brushModels.TryGetValue( name, out var model ) )
			{
				// Where they are about the joint as it's posed in the mesh, which is in the model's space.
				var local = group.Select( x => new Surface3D
				{
					Material = x.Material,
					Positions = x.Positions.Select( p => joint.Pose.PointToLocal( p ) ).ToArray(),
					TexCoords = x.TexCoords,
					Indices = x.Indices,
					Colors = x.Colors,
					Normals = x.Normals?.Select( n => joint.Pose.NormalToLocal( n ) ).ToArray(),
				} ).ToList();
				brushModels[name] = model = BuildModel( $"{prefix}/{name}", local, null, MapBatches.Everywhere );
			}
			if ( model is null )
				continue;
			var child = AddLastChild( go, model, noShadows, go.WorldTransform.ToWorld( joint.Pose ) );
			var follower = child.AddComponent<Doom3BoneFollower>();
			follower.Source = skinned;
			follower.Bone = joint.Name;
		}
		return true;
	}

	/// <summary>
	/// How the world's models (areas and the batched static models) cast shadows: from both their faces, from those toward the
	/// light, or not at all. The game's shadows come from surfaces that face away from the light as well as those that face it:
	/// Mars City 1's lounge (dhewm3, light_4833 alone, its point 1500 units out behind the window wall, where the map has no
	/// faces that face it) has its walls and the window pillars' room faces dark and its floor lit only through the windows.
	/// The engine's shadow maps draw only the faces that face the light unless told to draw both, which lets that light
	/// through those walls. Both faces cost the engine (see <see cref="ShadowFaces"/>), so only what <see cref="ShadowFaces"/> finds needs them gets them.
	/// </summary>
	internal static ModelRenderer.ShadowRenderType ShadowsOf( bool casts, bool twoSided ) =>
		!casts ? ModelRenderer.ShadowRenderType.Off
		: twoSided ? ModelRenderer.ShadowRenderType.TwoSided
		: ModelRenderer.ShadowRenderType.On;

	/// <summary>An object that draws a model of what's drawn last, under what it's part of.</summary>
	GameObject AddLastChild( GameObject parent, Model model, string noShadows, Transform? world )
	{
		var child = new GameObject( parent, true, "post process" );
		child.Tags.Add( Doom3FogLights.DrawnLastTag );
		if ( world is { } transform )
			child.WorldTransform = transform;
		var renderer = child.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ShadowsOf( mount, renderer, noShadows, false );
		return child;
	}

	/// <summary>The surfaces of a model that GUIs could be drawn on: those of models without a skeleton.</summary>
	List<Surface3D> GuiSurfacesOf( string model ) => FindModel( model ) is { IsSkinned: false } found ? SurfacesOf( found.Path ) : null;

	/// <summary>
	/// Puts a GUI on each of an entity's surfaces whose material has <c>guiSurf</c>: the one its <c>gui</c>,
	/// <c>gui2</c> or <c>gui3</c> key names for <c>guiSurf entity</c>, <c>entity2</c> or <c>entity3</c>, or the file the
	/// material names. Each is an object under the entity's, so it moves with it. Gives the entity's object, which is
	/// made for it if it had none (a brush of nothing but a GUI's surface).
	/// </summary>
	/// <param name="surfaces">The entity's surfaces, where they are about its origin.</param>
	GameObject AddGuis( MapEntity entity, GameObject go, IReadOnlyList<Surface3D> surfaces, Func<string, string> value )
	{
		if ( surfaces is null )
			return go;
		int count = 0;
		foreach ( var surface in surfaces )
		{
			if ( Decls.FindMaterial( surface.Material ) is not { IsGui: true } decl )
				continue;
			if ( GuiOf( decl.GuiSurf, value ) is not { } path || GuiPlacement( surface ) is not { } placement )
				continue;

			go ??= Place( entity, IsStatic( entity ) );
			AddGui( entity, go, ++count, decl.GuiSurf, path, value ).LocalTransform = placement;
		}
		return go;
	}

	/// <summary>
	/// The same for a monster, whose surfaces its joints move: the bruiser's face is a screen, which its skin gives the material
	/// with <c>guiSurf</c>.
	/// </summary>
	void AddActorGuis( MapEntity entity, GameObject go, string mesh, Func<string, string> value )
	{
		if ( GuiOf( "entity", value ) is null && GuiOf( "entity2", value ) is null && GuiOf( "entity3", value ) is null )
			return;
		int count = 0;
		var skin = Decls.Skins.GetValueOrDefault( DeclName.Normalize( SkinOf( value( "skin" ), value( "model" ) ) ?? "" ) );
		foreach ( var surface in mount.GuiScreens( mesh, skin ) )
		{
			if ( GuiOf( surface.GuiSurf, value ) is not { } path )
				continue;
			var child = AddGui( entity, go, ++count, surface.GuiSurf, path, value );
			child.LocalScale = surface.Placement.Scale;
			var follower = child.AddComponent<Doom3JointFollower>();
			follower.Joint = surface.Joint;
			follower.Offset = surface.Placement.WithScale( 1 );
		}
	}

	/// <summary>The file of the GUI that a material's <c>guiSurf</c> shows on an entity, or null if it has none.</summary>
	static string GuiOf( string guiSurf, Func<string, string> value )
	{
		var path = guiSurf switch
		{
			"entity" => value( "gui" ),
			"entity2" => value( "gui2" ),
			"entity3" => value( "gui3" ),
			{ } named when named.EndsWith( ".gui" ) => named,
			_ => null
		};
		return string.IsNullOrWhiteSpace( path ) ? null : path;
	}

	/// <summary>An object under an entity's that a GUI is drawn at, to be put where its surface is.</summary>
	GameObject AddGui( MapEntity entity, GameObject go, int count, string guiSurf, string path, Func<string, string> value )
	{
		var child = new GameObject( go, true, $"gui {count}" );
		var panel = child.AddComponent<WorldPanel>();
		panel.PanelSize = Doom3Gui.PanelSize;
		panel.Lighting = false;
		var gui = child.AddComponent<Doom3Gui>();
		gui.Mount = mount.Ident;
		gui.GuiPath = GameFiles.Normalize( path );
		// Players' views go past the screens of items (a PDA's): GUI focus skips entities with inv_item (0x10071afd).
		gui.Interactive = PlayerItems.Atoi( value( "inv_item" ) ) == 0;
		// Scripts number an entity's GUIs by their key; a GUI its material names isn't one of them.
		gui.Slot = guiSurf switch { "entity" => 1, "entity2" => 2, "entity3" => 3, _ => 0 };
		// All of the keys for GUIs, for what interaction will need; they read only gui_parm keys.
		gui.Parms = entity.Values.Where( x => x.Key.StartsWith( "gui_", StringComparison.OrdinalIgnoreCase ) )
			.ToDictionary( x => x.Key.ToLowerInvariant(), x => x.Value );
		return child;
	}

	/// <summary>How far in front of its surface a GUI is drawn, so that what's on the same plane doesn't show through.</summary>
	const float GuiOffset = 0.05f;

	/// <summary>
	/// Where a GUI is on its surface, from Doom3.exe (0x4c7060 and its caller 0x4c75e0): its 640 by 480 covers one
	/// unit of texture coordinates, from the whole numbers below the middle of the surface's (floor of the midpoint of
	/// their least and greatest). Across is along the direction that s grows in, down along t, both worked out from
	/// the surface's first triangle. Gives the transform of an object whose <see cref="WorldPanel"/> covers that, facing
	/// the side the GUI reads right from, or null if the surface's coordinates don't span it.
	/// </summary>
	internal static Transform? GuiPlacement( Surface3D surface )
	{
		if ( surface.Indices is not { Length: >= 3 } || surface.TexCoords is not { Length: > 0 } texCoords )
			return null;
		var min = texCoords[0];
		var max = texCoords[0];
		foreach ( var st in texCoords )
		{
			min = new Vector2( MathF.Min( min.x, st.x ), MathF.Min( min.y, st.y ) );
			max = new Vector2( MathF.Max( max.x, st.x ), MathF.Max( max.y, st.y ) );
		}
		var corner = new Vector2( MathF.Floor( (min.x + max.x) * 0.5f ), MathF.Floor( (min.y + max.y) * 0.5f ) );

		int a = surface.Indices[0], b = surface.Indices[1], c = surface.Indices[2];
		var p0 = surface.Positions[a];
		Vector3 d1 = surface.Positions[b] - p0, d2 = surface.Positions[c] - p0;
		Vector2 st0 = texCoords[a], t1 = texCoords[b] - st0, t2 = texCoords[c] - st0;
		float area = t1.x * t2.y - t1.y * t2.x;
		if ( MathF.Abs( area ) < 1e-8f )
			return null;
		var across = (d1 * t2.y - d2 * t1.y) / area;
		var down = (d2 * t1.x - d1 * t2.x) / area;
		var front = Vector3.Cross( down, across );
		if ( across.Length < 1e-4f || down.Length < 1e-4f || front.Length < 1e-6f )
			return null;
		front = front.Normal;

		var origin = p0 + across * (corner.x - st0.x) + down * (corner.y - st0.y);
		var middle = origin + across * 0.5f + down * 0.5f + front * GuiOffset;
		var rotation = Rotation.LookAt( front, -down.Normal );
		// A world panel's pixels are ScreenToWorldScale units each.
		float unitsAcross = Doom3Gui.PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale;
		float unitsDown = Doom3Gui.PanelSize.y * Sandbox.UI.WorldPanel.ScreenToWorldScale;
		return new Transform( middle, rotation, new Vector3( 1, across.Length / unitsAcross, down.Length / unitsDown ) );
	}

	/// <summary>
	/// A corpse, gib or lamp that lies or hangs as the map's <c>body</c> keys have it (<see cref="PlacedFigure"/>), with its
	/// head if that's a model of its own (idAFEntity_WithAttachedHead: <c>def_head</c> on <c>head_joint</c>). The game's rest
	/// until something hits them; here they're scenery that stays as it is. Null for one that has no such keys.
	/// </summary>
	GameObject AddPlacedFigure( MapEntity entity, string path, string name, Func<string, string> value )
	{
		if ( value( "articulatedFigure" ) is not { Length: > 0 } figureName || !Decls.Models.TryGetValue( name.ToLowerInvariant(), out var decl )
			|| !Decls.Figures.TryGetValue( System.IO.Path.GetFileNameWithoutExtension( figureName ).ToLowerInvariant(), out var figure )
			|| SkinnedMeshOf( path ) is not { } mesh || PlacedFigure.Joints( mount, entity, mesh, figure, decl ) is not { } joints )
			return null;

		var go = Place( entity, false );
		var space = go.WorldTransform;
		SkinDecl Skin( string skin, string model ) => SkinOf( skin, model ) is { Length: > 0 } worn ? Decls.Skins.GetValueOrDefault( DeclName.Normalize( worn ) ) : null;
		var surfaces = PlacedFigure.Bend( mesh, joints.Select( x => space.ToLocal( x ) ).ToArray(), Skin( value( "skin" ), name ) ).ToList();

		if ( value( "def_head" ) is { Length: > 0 } headModel && FindModel( headModel ) is { IsSkinned: true } headFound && SkinnedMeshOf( headFound.Path ) is { } head
			&& mesh.Joints.ToList().FindIndex( x => x.Name.Equals( value( "head_joint" ), StringComparison.OrdinalIgnoreCase ) ) is >= 0 and var neck )
		{
			// As a living one's is put on it (Doom3Actor.PlaceHead).
			var at = space.ToLocal( new Transform( joints[neck].Position, joints[neck].Rotation * mesh.Joints[neck].Pose.Rotation.Inverse ) );
			surfaces.AddRange( PlacedFigure.Bend( head, head.Joints.Select( x => at.ToWorld( x.Pose ) ).ToArray(), Skin( null, headModel ) ) );
		}

		if ( BuildModel( $"{prefix}/figure_{entity.Name}", surfaces, null ) is not { } model )
			return go;
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		BakeParms( entity, go, renderer );
		renderer.RenderType = ShadowsOf( mount, renderer, value( "noshadows" ), false );
		return go;
	}

	GameObject AddModelEntity( MapEntity entity, string name, Func<string, string> value )
	{
		if ( FindModel( name ) is not { } found )
			return null;
		if ( found.IsSkinned && AddPlacedFigure( entity, found.Path, name, value ) is { } figure )
			return figure;
		var model = Model.Load( $"mount://{mount.Ident}/{found.Path}.vmdl" );
		if ( model is null || model.IsError )
			return null;

		var spawnClass = value( "spawnclass" ) ?? "";
		bool isPhysics = physicsClasses.Contains( spawnClass );
		// The guardian's spawner is one with a model that has no skeleton.
		bool isActor = Doom3Actor.IsActorClass( spawnClass );
		bool isStatic = !isPhysics && !isActor && IsStatic( entity );
		var go = Place( entity, isStatic );
		if ( isActor )
		{
			// Upright, and a little off the floor (0x100bdc0e). Where its model is from its origin is in its animations.
			go.WorldPosition += Vector3.Up * Doom3Actor.FloorGap;
			go.WorldRotation = Rotation.FromYaw( go.WorldRotation.Yaw() );
		}
		else
			go.WorldPosition += go.WorldRotation * found.Offset;

		var skin = SkinOf( value( "skin" ), value( "model" ) );
		ModelRenderer renderer = null;
		if ( isStatic && !found.IsSkinned && string.IsNullOrEmpty( skin ) && SurfacesOf( found.Path ) is { } read )
		{
			// What can't be batched is drawn by a model of its own, which every copy with the same parms shares.
			var (surfaces, suffix) = WithParms( entity, read );
			var rest = batches.Add( found.Path + suffix, surfaces, go.WorldTransform );
			var restName = $"{found.Path}{suffix}_rest";
			if ( !brushModels.TryGetValue( restName, out var restModel ) )
				brushModels[restName] = restModel = BuildModel( $"{prefix}/{restName}", rest, null );
			if ( restModel is not null )
			{
				var drawn = go.AddComponent<ModelRenderer>();
				drawn.Model = restModel;
				drawn.RenderType = ShadowsOf( mount, drawn, value( "noshadows" ), false );
			}
		}
		else if ( found.IsSkinned || isActor )
		{
			var skinned = go.AddComponent<SkinnedModelRenderer>();
			skinned.Model = model;
			skinned.UseAnimGraph = false;
			if ( spawnClass == "idAnimated" )
				go.AddComponent<Doom3Animated>();
			else if ( model.AnimationNames.FirstOrDefault( x => x.Equals( "idle", StringComparison.OrdinalIgnoreCase ) ) is { } idle )
				skinned.Sequence.Name = idle;
			renderer = skinned;
		}
		else
		{
			renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
		}

		if ( renderer is not null && !string.IsNullOrEmpty( skin ) )
			renderer.MaterialGroup = SkinGroup( skin );
		// A monster is a network object, whose clients couldn't load models made for this map.
		if ( renderer is not null && !isActor && AddLast( go, renderer, found.Path, found.IsSkinned, value( "noshadows" ) ) )
			renderer.MaterialGroup = MeshBuilder.GroupWithoutLast( renderer.MaterialGroup );
		if ( renderer is not null )
			BakeParms( entity, go, renderer );
		// A model that moves casts from both faces, as a moving brush entity does (see AddBrushEntity): func_door_161 is
		// models/mapobjects/doors/jumbodoor/jumbodoortop.lwo, and fx/teleporter's light at its origin lit the room in front.
		// Not props that roll around, nor characters.
		if ( renderer is not null )
			renderer.RenderType = ShadowsOf( mount, renderer, value( "noshadows" ), !isStatic && !isPhysics && !found.IsSkinned );

		if ( isActor && (found.IsSkinned ? SkinnedMeshOf( found.Path ) : ActorModel.NoSkeleton) is { } actorMesh )
		{
			AddActor( entity, go, (SkinnedModelRenderer)renderer, actorMesh, value );
			if ( found.IsSkinned )
				AddActorGuis( entity, go, found.Path, value );
			actors[go] = (actorMesh, found.Offset + (new MapEntity( new() { ["offset"] = value( "offsetModel" ) ?? "" } ).Vector( "offset" ) ?? Vector3.Zero));
			return go;
		}

		// Other characters and items don't collide with players in a way that the engine's models could.
		if ( found.IsSkinned || model.Physics is null || entity.Bool( "noclipmodel" ) || value( "solid" ) == "0" || spawnClass.StartsWith( "idItem" ) || spawnClass is "idPDAItem" or "idVideoCDItem" )
			return go;

		if ( isPhysics )
		{
			if ( mount.Props?.Find( found.Path ) is null )
			{
				AddMoveableBody( go, name, null, value );
				return go;
			}
			go.AddComponent<ModelCollider>().Model = model;
			AddMoveablePhysics( go, value );
			physicsProps.Add( go );
			return go;
		}
		bool isStaticCollider = !CollidesMoving( entity, spawnClass );
		var split = RicochetSplit( found.Path );
		if ( split is not { Others: null } )
		{
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = split?.Others ?? model;
			collider.Static = isStaticCollider;
		}
		if ( split?.Ricochet is { } ricochet )
			AddRicochet( go, ricochet, isStaticCollider );
		return go;
	}

	/// <summary>
	/// What makes a monster or character of its model: the box it stands and stops others with (<c>size</c>, else
	/// <c>mins</c> and <c>maxs</c>), what's hit of it, its head if that's a model of its own (<c>def_head</c>), and what it
	/// carries (<c>def_attach*</c>, base gamex86.dll 0x10014800).
	/// </summary>
	void AddActor( MapEntity entity, GameObject go, SkinnedModelRenderer renderer, Md5Mesh mesh, Func<string, string> value )
	{
		go.Tags.Add( "npc", Doom3Actor.Tag );
		// Its actor has it animated, once it's there.
		renderer.Sequence.Name = null;
		var hitboxes = go.AddComponent<ModelHitboxes>();
		hitboxes.Renderer = renderer;
		hitboxes.Target = go;

		var hull = new GameObject( go, true, "collider" );
		// They go round each other as they come to it: a navmesh would keep holes where they stood when it was made.
		hull.Tags.Add( Doom3Navigation.LeftOutTag );
		// Shots go past it to the hitboxes, as past a player's; with no hitboxes it's the box that they hit.
		if ( renderer.Model.HitboxSet is { All.Count: > 0 } )
			hull.Tags.Add( "playercontroller" );

		var actor = go.AddComponent<Doom3Actor>();
		actor.Renderer = renderer;
		actor.Hull = AddHull( hull, value );
		if ( value( "def_head" ) is { Length: > 0 } headModel && AddPart( "head", headModel, null ) is SkinnedModelRenderer head )
			actor.HeadRenderer = head;

		Transform[] attachPose = null;
		var def = Decls.Entities.GetValueOrDefault( entity.ClassName.ToLowerInvariant() );
		foreach ( var key in (def is null ? [] : Decls.KeysOf( def )).Concat( entity.Values.Keys ).Distinct( StringComparer.OrdinalIgnoreCase )
			.Where( x => x.StartsWith( "def_attach", StringComparison.OrdinalIgnoreCase ) ).ToArray() )
		{
			if ( Decls.Entities.GetValueOrDefault( (value( key ) ?? "").Trim().ToLowerInvariant() ) is not { } part || Decls.ValueOf( part, "model" ) is not { Length: > 0 } partModel
				|| AddPart( key, partModel, Decls.ValueOf( part, "skin" ) ) is not { } drawn )
				continue;
			var place = new MapEntity( new() { ["origin"] = Decls.ValueOf( part, "origin" ) ?? "", ["angles"] = Decls.ValueOf( part, "angles" ) ?? "" } );
			var angles = place.Vector( "angles" ) ?? Vector3.Zero;
			var follower = drawn.GameObject.AddComponent<Doom3JointFollower>();
			follower.Joint = Decls.ValueOf( part, "joint" );
			// "origin" is along the actor's axes, not the joint's (0x10014b02), from where the joint is as it's attached: in
			// AttachPose's first frame, which the game has just put it in (0x100154d5). From then on it's kept so on the joint
			// (0x10021ba0).
			attachPose ??= PoseOf( mesh, value( "model" ), AttachPose );
			int joint = mesh.Joints.TakeWhile( x => !x.Name.Equals( follower.Joint, StringComparison.OrdinalIgnoreCase ) ).Count();
			var turn = joint < attachPose.Length ? attachPose[joint].Rotation : Rotation.Identity;
			follower.Offset = new Transform( turn.Inverse * place.Origin, Rotation.From( angles.x, angles.y, angles.z ) );
			follower.GoesAtDeath = Flag( Decls.ValueOf( part, "remove" ) );
		}

		AddNpc( renderer, entity.ClassName, value );

		ModelRenderer AddPart( string partName, string name, string skin )
		{
			if ( FindModel( name ) is not { } found )
				return null;
			var model = Model.Load( $"mount://{mount.Ident}/{found.Path}.vmdl" );
			if ( model is null || model.IsError )
				return null;
			var child = new GameObject( go, true, partName );
			var drawn = found.IsSkinned ? child.AddComponent<SkinnedModelRenderer>() : child.AddComponent<ModelRenderer>();
			drawn.Model = model;
			skin = SkinOf( skin, name );
			if ( !string.IsNullOrEmpty( skin ) )
				drawn.MaterialGroup = SkinGroup( skin );
			drawn.RenderType = ShadowsOf( mount, drawn, value( "noshadows" ), false );
			return drawn;
		}
	}

	/// <summary>What the game puts monsters and characters in before it attaches what they carry.</summary>
	const string AttachPose = "ik_pose";

	/// <summary>Where a mesh's joints are in the first frame of a model's animation, or as the mesh has them if it hasn't got it.</summary>
	Transform[] PoseOf( Md5Mesh mesh, string model, string animation )
	{
		var path = Decls.Models.GetValueOrDefault( model?.ToLowerInvariant() ?? "" ) is { } decl
			? Decls.Resolve( decl ).Animations.Where( x => x.Name == animation ).SelectMany( x => x.Paths ).FirstOrDefault() : null;
		return path is not null && mount.ReadAnimation( path, mesh ) is { } read
			? Md5Anim.ToModel( read.ReadFrame( 0 ), x => mesh.Joints[x].Parent ) : mesh.Joints.Select( x => x.Pose ).ToArray();
	}

	static BBox ActorBox( Func<string, string> value )
	{
		var keys = new MapEntity( new() { ["size"] = value( "size" ) ?? "", ["mins"] = value( "mins" ) ?? "", ["maxs"] = value( "maxs" ) ?? "" } );
		return keys.Vector( "size" ) is { } size ? new BBox( new Vector3( -size.x / 2, -size.y / 2, 0 ), new Vector3( size.x / 2, size.y / 2, size.z ) )
			: keys.Vector( "mins" ) is { } mins && keys.Vector( "maxs" ) is { } maxs ? new BBox( mins, maxs )
			: new BBox( new Vector3( -16, -16, 0 ), new Vector3( 16, 16, 64 ) );
	}

	/// <summary>
	/// The box that an actor stands and stops others with. A <c>size</c> of "0 0 0" is one without a size in the game too
	/// (0x100db213), for those who stand in others or in furniture; a collider can't be, so it's the smallest that's sound.
	/// </summary>
	internal static BoxCollider AddHull( GameObject go, Func<string, string> value )
	{
		var box = ActorBox( value );
		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = box.Size.ComponentMax( Vector3.One );
		collider.Center = box.Center.WithZ( box.Mins.z + collider.Scale.z * 0.5f );
		collider.Surface = Surface.FindByName( "flesh" );
		return collider;
	}

	/// <summary>What makes an actor one of the engine's NPCs, for as long as it lives.</summary>
	internal static Doom3Monster AddNpc( SkinnedModelRenderer renderer, string className, Func<string, string> value )
	{
		// Only for what the engine's NPCs hear: whom it sees is the actor's. An NPC takes the senses that are there before it.
		renderer.AddComponent<Sandbox.Npcs.Layers.SensesLayer>().Targets = Sandbox.Npcs.Layers.SensesLayer.SenseTargets.None;
		var npc = renderer.AddComponent<Doom3Monster>();
		npc.Renderer = renderer;
		npc.DisplayName = DisplayName( className );
		// One without any has 1 (0x100bce2b).
		int health = PlayerItems.Atoi( value( "health" ) );
		npc.Health = npc.MaxHealth = health <= 0 ? 1 : health;
		npc.EyeHeight = Number( value( "eye_height" ), ActorBox( value ).Maxs.z - 6 );
		return npc;
	}

	/// <summary>What an NPC is called in notices: the game has no names for its monsters, only their classes'.</summary>
	internal static string DisplayName( string className )
	{
		const string prefix = "monster_";
		var name = className.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ? className[prefix.Length..] : className;
		return string.Join( ' ', name.Split( '_', StringSplitOptions.RemoveEmptyEntries ).Select( x => char.ToUpperInvariant( x[0] ) + x[1..] ) );
	}

	/// <summary>A light, or null for those that aren't lights in the engine.</summary>
	GameObject AddLight( MapEntity entity )
	{
		var (lightOrigin, rotation) = LightPlacement( entity );
		var target = entity.Vector( "light_target" );
		bool isProjected = target is { } t && !t.IsNearlyZero();

		var material = Decls.FindMaterial( entity.Get( "texture" ) ?? (isProjected ? "lights/defaultprojectedlight" : "lights/defaultpointlight") );
		var kind = material?.LightKind ?? LightKind.Normal;
		// Those that fog or blend what's in them aren't lights in the engine: Doom3FogLights draws them. Every one in the
		// campaign is a point light; a projected one isn't drawn.
		if ( kind is LightKind.Fog or LightKind.Blend )
			return isProjected ? null : AddVolumeLight( entity, material );

		// A point light's box is about its origin, but the game lights from, and casts shadows from, the origin moved by
		// light_center (dhewm3's light dump: global_light_origin = origin + center). The engine's light goes there, and the
		// record holds that point for the mount's shader.
		var localCenter = isProjected ? Vector3.Zero : entity.Vector( "light_center" ) ?? Vector3.Zero;
		var center = rotation * localCenter;
		var go = new GameObject( true, entity.ToString() );
		go.WorldPosition = lightOrigin + center;
		// A parallel light lights from its center's way at a great distance (Doom3.exe 0x4cb56b: origin + normalized(axis *
		// center) * 100000; dhewm3's light dump agrees), with its box as a point light's. Only the shading takes that point:
		// the engine light stays at the center for what it's found by, and casts its shadows from there. Every campaign
		// parallel light is a point light.
		var parallel = !isProjected && entity.Bool( "parallel" ) && !localCenter.IsNearlyZero() ? localCenter.Normal : Vector3.Zero;

		Light light;
		LightPlanes planes;
		if ( isProjected )
		{
			var up = entity.Vector( "light_up" ) ?? Vector3.Up;
			var right = entity.Vector( "light_right" ) ?? Vector3.Right;
			var start = entity.Vector( "light_start" ) ?? Vector3.Zero;
			var end = entity.Vector( "light_end" ) is { } e && !e.IsNearlyZero() ? e : target.Value;
			planes = LightPlanes.Projected( target.Value, right, up, start, end );

			var direction = rotation * target.Value;
			go.WorldRotation = Rotation.LookAt( direction.Normal, (rotation * up).Normal );

			// Wide and long enough for the engine to find everything in it, which is all it's used for in the mount's
			// own shader. The rest get a cone and falloff like it.
			var (sideways, along) = ShapeOf( material, true );
			float reach = MathF.Max( Vector3.Dot( end, planes.Facing ), Vector3.Dot( target.Value, planes.Facing ) ) / planes.Distance;
			float radius = 1, cone = 1;
			foreach ( var corner in new[] { target.Value + right + up, target.Value + right - up, target.Value - right + up, target.Value - right - up } )
			{
				radius = MathF.Max( radius, corner.Length * MathF.Max( reach, 1 ) );
				cone = MathF.Max( cone, Vector3.GetAngle( corner, target.Value ) );
			}
			var spot = go.AddComponent<SpotLight>();
			spot.Radius = radius;
			spot.ConeOuter = Math.Clamp( cone, 1, 89 );
			spot.ConeInner = Math.Clamp( cone * sideways, 0.5f, spot.ConeOuter );
			spot.Attenuation = AttenuationFor( radius, along );
			light = spot;
		}
		else
		{
			// Without one, "light" is all three (0x1004d3bd).
			var size = entity.Vector( "light_radius" ) ?? new Vector3( entity.Float( "light", 300 ) );
			size = new Vector3( MathF.Max( MathF.Abs( size.x ), 1 ), MathF.Max( MathF.Abs( size.y ), 1 ), MathF.Max( MathF.Abs( size.z ), 1 ) );
			planes = LightPlanes.Point( size );

			var (sideways, along) = ShapeOf( material, false );
			var point = go.AddComponent<PointLight>();
			// To the corners of its box, from its center.
			point.Radius = size.Length + center.Length;
			// The image is across two of the three ways out of it.
			point.Attenuation = AttenuationFor( MathF.Max( size.x, MathF.Max( size.y, size.z ) ), (sideways * 2 + along) / 3 );
			light = point;
		}

		// Its colour as Doom3Light works it out in play (the light stage's colour with the light's parms), so that the
		// editor's view and play agree (a flicker shows as it is at time 0 until play works it out each frame).
		var spawnParms = Doom3Light.SpawnParms( entity.Get );
		var (lightStage, secondStage) = Doom3Light.StagesOn( Doom3Light.LightStages( Decls.FindDeclaredMaterial( material?.Name ?? "" ) ), 0, spawnParms );
		var color = Doom3Light.StageColor( lightStage, 0, spawnParms );
		light.LightColor = new Color( Linear( color.x ), Linear( color.y ), Linear( color.z ) );
		// Ambient lights cast none in the game, as fog and blend lights don't.
		light.Shadows = kind == LightKind.Normal && !entity.Bool( "noshadows" );
		// Soft shadows, the engine's default, by choice: the game's stencil shadows are sharp-edged, and hard ones came closer to
		// its pictures (11 of 13 compared).
		var (image, falloff) = RecordImages( mount, material, isProjected, kept, lightStage );
		var (matrixS, matrixT) = Doom3LightRecord.MatrixOf( lightStage, 0, spawnParms );
		int repeat = Doom3LightRecord.RepeatOf( lightStage, material );
		// What it's bound to may move it, and a light stage's texture matrix may move its image (lights/fanblade3's turns with
		// the time and parms 3 and 4), so those have a record that follows them, as do those that light with two stages, whose
		// second colour is in the record.
		if ( MasterOf( entity ) is not null || secondStage is not null || lightStage is not null && !lightStage.Matrix.IsIdentity )
		{
			var record = go.AddComponent<Doom3LightRecord>();
			(record.S, record.T, record.Q, record.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
			record.Image = image?.Index ?? -1;
			record.FalloffImage = falloff?.Index ?? -1;
			record.Ambient = kind == LightKind.Ambient;
			record.Turn = go.WorldRotation.Inverse * rotation;
			record.Origin = go.WorldTransform.PointToLocal( lightOrigin );
			record.Parallel = parallel;
			(record.MatrixS, record.MatrixT, record.Repeat) = (matrixS, matrixT, repeat);
			var (secondS, secondT) = Doom3LightRecord.MatrixOf( secondStage, 0, spawnParms );
			record.SetSecond( secondStage, material, LightImage( mount, secondStage?.Image, kept ), secondStage is null ? Vector3.Zero : Doom3Light.StageColor( secondStage, 0, spawnParms ), secondS, secondT );
		}
		else
		{
			var shadeFrom = parallel.IsNearlyZero() ? go.WorldPosition : lightOrigin + (rotation * parallel) * Doom3LightRecord.ParallelDistance;
			if ( AddRecord( image, falloff, kind, planes.ToWorld( rotation, lightOrigin ), shadeFrom, matrixS, matrixT, repeat ) is { } record )
				light.FogStrength = record;
		}

		// What it casts its shadows on, for which casters need both faces (the engine light's place; images as the shader's).
		if ( light.Shadows && shadowFaces is not null )
		{
			var falloffProgram = material?.FalloffImage
				?? Decls.FindMaterial( isProjected ? "lights/defaultprojectedlight" : "lights/defaultpointlight" )?.FalloffImage;
			float reach = light is PointLight p ? p.Radius : ((SpotLight)light).Radius;
			// Its colour key, not the stage colour at time 0, which a flicker table or a fade-in may have dark.
			var key = entity.Vector( "_color" ) ?? Vector3.One;
			shadowFaces.AddLight( new ShadowFaces.Light( go.WorldPosition, planes.ToWorld( rotation, lightOrigin ), reach,
				LightPixels( lightStage?.Image ), LightPixels( falloffProgram ), MathF.Max( key.x, MathF.Max( key.y, key.z ) ) ) );
		}

		var contribution = Light.LightContribution.Diffuse | Light.LightContribution.Specular;
		if ( entity.Bool( "nospecular" ) )
			contribution &= ~Light.LightContribution.Specular;
		if ( entity.Bool( "nodiffuse" ) )
			contribution &= ~Light.LightContribution.Diffuse;
		light.Contribution = contribution;
		light.Enabled = !entity.Bool( "start_off" );

		// What scripts, targets and its material's expressions do to it (colour, on and off, fades, parms).
		var state = go.AddComponent<Doom3Light>();
		state.Shader = material?.Name ?? "";
		state.IsProjected = isProjected;
		state.Center = center;
		// idLight::Spawn (gamex86.dll 0x1004f881, 0x1004f95c): its "broken" key, else for one with health its model's name
		// with "_broken" before the extension.
		if ( entity.Get( "broken" ) is { Length: > 0 } broken )
			state.BrokenModel = broken;
		else if ( entity.Float( "health" ) != 0 && entity.Get( "model" ) is { } model && model.LastIndexOf( '.' ) is > 0 and var dot )
			state.BrokenModel = $"{model[..dot]}_broken{model[dot..]}";
		return go;
	}

	/// <summary>
	/// A fog or blend light: a <see cref="Doom3Light"/> with no engine light, whose box <see cref="Doom3FogLights"/> draws from
	/// the light's state. Its box is about <c>light_origin</c> (else <c>origin</c>) and turned by <c>light_rotation</c> (else
	/// <c>rotation</c>), as idLight's ParseSpawnArgsToRenderLight reads them (gamex86.dll 0x1004d276, 0x1004d404); a light
	/// with a model (cpuboss's pillars) has them apart from the model's.
	/// </summary>
	GameObject AddVolumeLight( MapEntity entity, MaterialDecl material )
	{
		var go = new GameObject( true, entity.ToString() );
		(go.WorldPosition, go.WorldRotation) = LightPlacement( entity );
		var size = entity.Vector( "light_radius" ) ?? new Vector3( 300 );
		var state = go.AddComponent<Doom3Light>();
		state.Shader = material?.Name ?? "";
		state.IsVolume = true;
		state.Radius = new Vector3( MathF.Max( MathF.Abs( size.x ), 1 ), MathF.Max( MathF.Abs( size.y ), 1 ), MathF.Max( MathF.Abs( size.z ), 1 ) );
		return go;
	}

	/// <summary>
	/// Where a light's box is and how it's turned: <c>light_origin</c> (else <c>origin</c>) and <c>light_rotation</c> (else
	/// <c>rotation</c>, else <c>angle</c>), as idLight's ParseSpawnArgsToRenderLight reads them for every light (gamex86.dll
	/// 0x1004d270, 0x1004d3fe). A light with a model has them apart from the model's (Mars City 1's swing lamps: light_5456's
	/// box is 80 units under its model's origin).
	/// </summary>
	internal static (Vector3 Origin, Rotation Rotation) LightPlacement( MapEntity entity ) =>
		(entity.Vector( "light_origin" ) ?? entity.Origin,
		entity.Floats( "light_rotation", 9 ) is { } m
			? MapEntity.FromAxes( new Vector3( m[0], m[1], m[2] ), new Vector3( m[3], m[4], m[5] ), new Vector3( m[6], m[7], m[8] ) )
			: entity.Rotation);

	/// <summary>A light image's pixels, or null for one the game makes or doesn't have (taken as white).</summary>
	Image LightPixels( ImageProgram program )
	{
		if ( program is null || program.IsBuiltIn )
			return null;
		if ( !lightPixels.TryGetValue( program, out var image ) )
			lightPixels[program] = image = mount.FindImage( program );
		return image;
	}

	/// <summary>A light's color as the engine takes it, which the game doubles by default (<c>r_lightScale 2</c>).</summary>
	internal static float Linear( float value ) => MathF.Pow( Math.Max( value, 0 ) * LightScale, Gamma );

	/// <summary>
	/// A light's projected and falloff images, added to <paramref name="kept"/> if that's given: when the map is built, and
	/// when a light's material changes at run time (<see cref="Doom3Light"/>). The projected one is the material's first
	/// unless <paramref name="stage"/> says which.
	/// </summary>
	internal static (Texture Image, Texture Falloff) RecordImages( IdTech4Mount mount, MaterialDecl material, bool isProjected, List<Resource> kept, MaterialStage stage = null )
	{
		var image = LightImage( mount, (stage ?? material?.Stages.FirstOrDefault( x => x.Image is not null ))?.Image, kept );
		// What has none falls off as the default light of its kind does.
		var falloffProgram = material?.FalloffImage
			?? mount.Decls.FindMaterial( isProjected ? "lights/defaultprojectedlight" : "lights/defaultpointlight" )?.FalloffImage;
		return (image, LightImage( mount, falloffProgram, kept ));
	}

	/// <summary>
	/// Makes the record for the mount's shader of a light that stays put, and gives what the light's fog strength is
	/// set to so that the shader finds it.
	/// </summary>
	float? AddRecord( Texture image, Texture falloff, LightKind kind, LightPlanes planes, Vector3 lightOrigin, Vector3 matrixS, Vector3 matrixT, int repeat )
	{
		var data = Doom3LightRecord.Data( planes, image?.Index ?? -1, falloff?.Index ?? -1, kind == LightKind.Ambient, lightOrigin, matrixS, matrixT, repeat );
		var record = Texture.Create( Doom3LightRecord.Texels, 1, ImageFormat.RGBA32323232F ).WithName( $"{prefix}/light{lightCount++}" ).WithData( data ).Finish();
		if ( Doom3LightRecord.StrengthFor( record ) is not { } strength )
			return null;
		kept.Add( record );
		LightRecords.Add( record );
		return strength;
	}

	/// <summary>The texture of a light's image, kept for as long as the map is, or null to light as if it were white.</summary>
	internal static Texture LightImage( IdTech4Mount mount, ImageProgram program, List<Resource> kept )
	{
		if ( program is null )
			return null;
		var texture = program.IsBuiltIn ? BuiltInLightImage( mount, program.Name ) : mount.FindTexture( program );
		if ( texture is not null )
			kept?.Add( texture );
		return texture;
	}

	/// <summary>
	/// The few images that the game makes for lights, or null for those that are white enough. <c>_noFalloff</c> is
	/// 64 by 16 and white but for its edges (from <c>Doom3.exe</c>).
	/// </summary>
	static Texture BuiltInLightImage( IdTech4Mount mount, string name )
	{
		if ( name.Equals( "_noFalloff", StringComparison.OrdinalIgnoreCase ) )
			return mount.NoFalloffImage;
		if ( name.Equals( "_black", StringComparison.OrdinalIgnoreCase ) )
			return mount.BlackImage;
		return null;
	}

	/// <summary>
	/// The engine's falloff for a light that's half as bright at a fraction of its radius. The engine's falloff is
	/// <c>1 / (q d²) - 1 / (q r²)</c> with <c>q</c> a ten thousandth of this, and the shader brings it into gamma space.
	/// </summary>
	static float AttenuationFor( float radius, float halfWay )
	{
		halfWay = Math.Clamp( halfWay, 0.2f, 0.95f );
		float half = MathF.Pow( 0.5f, Gamma );
		return 10000 * (1 / (halfWay * halfWay) - 1) / (half * radius * radius);
	}

	/// <summary>
	/// How far out a light's material stays bright: across its image, and along its falloff, as fractions of the way
	/// from the middle to the edges.
	/// </summary>
	(float Sideways, float Along) ShapeOf( MaterialDecl material, bool isProjected )
	{
		var key = (material?.Name ?? "", isProjected);
		if ( lightShapes.TryGetValue( key, out var shape ) )
			return shape;

		float sideways = HalfWay( material?.Stages.FirstOrDefault( x => x.Image is not null )?.Image, true ) ?? DefaultHalfWay;
		// Projected lights mostly don't fade toward their ends.
		var falloff = material?.FalloffImage ?? (isProjected ? null : defaultFalloff);
		float along = falloff is null || falloff.IsBuiltIn ? 1 : HalfWay( falloff, false ) ?? DefaultHalfWay;
		return lightShapes[key] = (sideways, along);
	}

	float? HalfWay( ImageProgram program, bool hasColumn )
	{
		if ( program is null || program.IsBuiltIn )
			return null;
		try
		{
			return program.Run( x => TextureBuilder.Read( mount.Files, x ) ) is { } image ? LightShape.HalfWay( image, hasColumn ) : null;
		}
		catch ( InvalidDataException )
		{
			return null;
		}
	}
}
