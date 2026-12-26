using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// The <c>map</c> part of a save: where a map is, so that it goes on from there rather than from its beginning, as dhewm3's
/// does (scripts, movers, doors, delayed triggers and light fades went on to the millisecond). Only with
/// <see cref="SavesMap"/>.
/// </summary>
/// <remarks>
/// <para>
/// Entities are known by <see cref="Doom3Entity.Number"/>, and only what differs from the map as it's built is written:
/// <c>frame</c> and <c>spawned</c>, the game clock and the time the map started; <c>next</c>, the number the next entity made
/// gets; <c>skill</c>, the one the map started at (see <see cref="MapSkill"/>); <c>gone</c>, the numbers no longer there;
/// <c>made</c>, what was made at run time (number and keys); <c>entities</c>, a record for each that changed;
/// <c>globals</c>, the global shader parms; <c>scripts</c> (<see cref="Scripting.ScriptRuntime.Write"/>) and <c>events</c>
/// (<see cref="Doom3PostedEvents.Write"/>); <c>objectives</c> (<see cref="Doom3Progression.WriteMap"/>). A record has <c>at</c>, <c>turn</c> and <c>master</c> (where it is in what it's
/// bound to; with a <c>joint</c>, from that joint of a monster's), <c>keepsTurn</c>, <c>off</c>, <c>hidden</c>, <c>model</c>,
/// <c>keys</c>, <c>body</c> for what physics moves, and the state of its components by name (<see cref="IDoom3Saved"/>), its
/// light's and GUIs' too.
/// </para>
/// <para>
/// All of it is put back or none: scripts going on in a map whose doors are shut again would wait for ever. The map is built
/// and started as always, but with game time standing still (<see cref="Doom3ScriptSystem.Hold"/>), so none of what it
/// started has run. In the next frame, with every component started, what was made at run time is made again; in the one
/// after, everything is read and checked, and only then is anything changed. If something can't be used, game time just goes
/// on, and the map starts from its beginning.
/// </para>
/// </remarks>
public sealed partial class Doom3SaveState
{
	/// <summary>Whether saves keep where a map is. Only the host's counts.</summary>
	[ConVar( "doom3_save_map", Help = "Whether saves keep where a Doom 3 map is, so that it goes on from there when they're loaded. With 0 a loaded map starts from its beginning. The host's setting counts" )]
	public static bool SavesMap
	{
		get => savesMap;
		set
		{
			if ( savesMap == value )
				return;
			savesMap = value;
			Doom3Weapon.SavesMapChanged( Game.ActiveScene );
		}
	}

	static bool savesMap = true;

	/// <summary>
	/// 7: monsters keep where they're going. 6 is read too: its monsters could only stand and turn, and go on from that. So
	/// is 5, whose monsters were only models that stood there: they start as the map has them, those that had been removed or
	/// hidden by then aside. From 6 on they're entities with a state (<see cref="Doom3Actor"/>), and what's bound to one
	/// says to which joint.
	/// </summary>
	const int MapVersion = 7, OldestMapVersion = 5;

	/// <summary>What a load brought of the map, until it's put back.</summary>
	JsonObject map;

	/// <summary>
	/// The skill the map started at, which decides what's in it (<see cref="Doom3SkillFilter"/>). A changed
	/// <c>doom3_skill</c> counts for damage at once but for the map only when one starts, as in the game: dhewm3 loaded a
	/// save of recycling1, started at skill 1 and saved at 3, with g_skill 3 and all 1632 entities, and a new start of the
	/// map had 1610 (and the other way round).
	/// </summary>
	internal int MapSkill { get; private set; }

	/// <summary>What was made again of what was made at run time, or null before that.</summary>
	List<Doom3Entity> madeAgain;

	/// <summary>Putting the map back went wrong half way: it's being loaded again, and starts from its beginning.</summary>
	bool reloading;

	/// <summary>With <see cref="reloading"/>, until the map is unloaded: when that's done at the latest.</summary>
	RealTimeUntil? reloadBy;

	/// <summary>How long ago a client was last still coming in, and the map's networked objects were deleted.</summary>
	RealTimeSince clientJoining;
	RealTimeSince? propsGone;

	/// <summary>How long to wait at most for clients that are still loading before the map is loaded again, in seconds.</summary>
	const float ReloadWait = 30;

	/// <summary>Whether the map is still to be put back, and game time stands still for it.</summary>
	internal bool HoldsMap => map is not null || reloading;

	/// <summary>
	/// The map's entities, by number: not what a player has taken from it, which is the player's, nor what no map or script
	/// made (<see cref="Doom3Spawner.IsOwn"/>).
	/// </summary>
	Dictionary<int, Doom3Entity> MapEntities()
	{
		var found = new Dictionary<int, Doom3Entity>();
		var scripts = Doom3ScriptSystem.Get( Scene );
		foreach ( var entity in Scene.Components.GetAll<Doom3Entity>( FindMode.EverythingInSelfAndDescendants ) )
			if ( entity.Number >= 0 && !Doom3Spawner.IsOwn( entity ) && !Doom3Entity.IsGone( entity.GameObject ) && scripts.WorldOf( entity.GameObject ) == world
				&& entity.Components.GetInAncestors<PlayerController>( true ) is null )
				found[entity.Number] = entity;
		return found;
	}

	/// <summary>The scene's GUIs by the entity they belong to.</summary>
	ILookup<Doom3Entity, Doom3Gui> GuisByEntity() =>
		Scene.Components.GetAll<Doom3Gui>( FindMode.EverythingInSelfAndDescendants ).ToLookup( x => x.GameObject.Parent?.Components.GetInAncestorsOrSelf<Doom3Entity>( true ) );

	/// <summary>An entity's components with state: its own, the light of one with a model, which is an object of its own, and its GUIs.</summary>
	static List<IDoom3Saved> SavedOf( Doom3Entity entity, ILookup<Doom3Entity, Doom3Gui> guis )
	{
		var found = entity.Components.GetAll<IDoom3Saved>( FindMode.EverythingInSelf ).ToList();
		if ( Doom3Light.Of( entity ) is { } light && light.GameObject != entity.GameObject )
			found.Add( light );
		found.AddRange( guis[entity] );
		// Components have no fixed order
		if ( found.Count > 1 )
			found.Sort( ( a, b ) => string.CompareOrdinal( a.StateName, b.StateName ) );
		return found;
	}

	/// <summary>The map part, or null with <see cref="SavesMap"/> off. Throws inside a game frame, where half of it has been run.</summary>
	JsonObject WriteMap()
	{
		if ( !SavesMap || !world.IsValid() || world.SpawnTime is not { } spawned || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return null;
		// A map that's being unloaded would be saved with everything in it gone.
		if ( Doom3Entity.IsGone( world.GameObject ) )
			return null;
		// Or what's still bound to something that has just been destroyed would be saved so.
		scripts.RemoveLost( destroyedNow: true );
		// First, as it's what throws.
		var threads = scripts.WriteScripts( world ) ?? throw new InvalidOperationException( "the map has no scripts" );
		var entities = MapEntities();
		var guis = GuisByEntity();
		var records = new JsonArray();
		foreach ( var entity in entities.Values.OrderBy( x => x.Number ) )
			if ( WriteEntity( entity, SavedOf( entity, guis ) ) is { Count: > 0 } record )
			{
				record["n"] = entity.Number;
				records.Add( (JsonNode)record );
			}
		var made = new JsonArray();
		foreach ( var one in Doom3Spawner.Get( Scene ).Live )
			if ( entities.ContainsKey( one.Number ) )
				made.Add( (JsonNode)new JsonObject { ["n"] = one.Number, ["keys"] = KeysJson( one.Keys ) } );
		return new JsonObject
		{
			["version"] = MapVersion,
			["count"] = world.MapEntityCount,
			["frame"] = scripts.Frame,
			["spawned"] = spawned,
			["next"] = Doom3Spawner.Get( Scene ).Next,
			["skill"] = MapSkill,
			// With those that the mount doesn't build at all, which aren't found after a load either.
			["gone"] = new JsonArray( Enumerable.Range( 0, world.MapEntityCount ).Where( x => !entities.ContainsKey( x ) ).Select( x => (JsonNode)x ).ToArray() ),
			["made"] = made,
			["entities"] = records,
			["globals"] = new JsonArray( scripts.GlobalParms.Select( x => (JsonNode)x ).ToArray() ),
			["grabDistance"] = scripts.GrabDistance,
			["scripts"] = threads,
			["events"] = scripts.PostedEvents.Write( world ),
			// The map's objectives and the PDA's mission objective, when they aren't what a map starts with.
			["objectives"] = Doom3Progression.Get( Scene )?.WriteMap(),
		};
	}

	static JsonObject KeysJson( IReadOnlyDictionary<string, string> keys )
	{
		var json = new JsonObject();
		foreach ( var (key, value) in keys )
			json[key] = value;
		return json;
	}

	static Dictionary<string, string> KeysOf( JsonNode json )
	{
		var keys = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (key, value) in json as JsonObject ?? [] )
			keys[key] = (string)value;
		return keys;
	}

	static void WritePlace( JsonObject record, Vector3 position, Rotation rotation )
	{
		record["at"] = Doom3StateFields.Json( position );
		record["turn"] = Doom3StateFields.Json( rotation );
	}

	/// <summary>How something that physics moves is moving. One that's held still (Sandbox's physics gun does it) is <c>frozen</c>.</summary>
	static JsonObject WriteBody( Rigidbody body, bool hidden )
	{
		var json = new JsonObject();
		if ( !body.MotionEnabled )
		{
			if ( !hidden )
				json["frozen"] = true;
			return json;
		}
		if ( body.Sleeping )
		{
			json["asleep"] = true;
			return json;
		}
		if ( !body.Velocity.Equals( Vector3.Zero ) )
			json["velocity"] = Doom3StateFields.Json( body.Velocity );
		if ( !body.AngularVelocity.Equals( Vector3.Zero ) )
			json["spin"] = Doom3StateFields.Json( body.AngularVelocity );
		return json;
	}

	/// <summary>Reads what <see cref="WriteBody"/> wrote. Gives what sets it, once it's in its place.</summary>
	static Action PrepareBody( GameObject go, JsonNode json )
	{
		if ( json is null )
			return null;
		if ( go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is null )
			throw new InvalidOperationException( $"{go.Name} isn't moved by physics" );
		bool frozen = (bool?)json["frozen"] ?? false, asleep = (bool?)json["asleep"] ?? false;
		var velocity = json["velocity"] is { } v ? Doom3StateFields.VectorOf( v ) : default;
		var spin = json["spin"] is { } s ? Doom3StateFields.VectorOf( s ) : default;
		return () =>
		{
			if ( !go.IsValid() || go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is not { } body )
				return;
			if ( frozen )
				body.MotionEnabled = false;
			if ( !body.MotionEnabled )
				return;
			body.Velocity = velocity;
			body.AngularVelocity = spin;
			body.Sleeping = asleep;
		};
	}

	JsonObject WriteEntity( Doom3Entity entity, List<IDoom3Saved> components )
	{
		var record = new JsonObject();
		var go = entity.GameObject;
		var (keys, model, moved) = Doom3EntitySync.Get( Scene ).ChangesOf( entity );
		// Physics may have moved it before its time is let go on again, so its place is always told.
		var body = entity.Components.Get<Rigidbody>( FindMode.EverythingInSelf );
		if ( body is not null )
			record["body"] = WriteBody( body, entity.IsHidden );
		if ( entity.Components.Get<Doom3JointFollower>() is { } follower )
		{
			WritePlace( record, follower.Offset.Position, follower.Offset.Rotation );
			record["master"] = follower.MasterNumber;
			record["joint"] = follower.Joint ?? "";
		}
		else if ( moved || entity.IsSpawned || body is not null || entity.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is not null )
		{
			var place = entity.Components.Get<Doom3Mover>( FindMode.EverythingInSelf )?.FramePlace ?? (go.LocalPosition, go.LocalRotation);
			WritePlace( record, place.Item1, place.Item2 );
			if ( Doom3EntitySync.MasterOf( go ) is { } master )
				record["master"] = master.Number;
		}
		if ( entity.Components.Get<Doom3BindPosition>( FindMode.EverythingInSelf ) is { } bound )
			record["keepsTurn"] = Doom3StateFields.Json( bound.Turn );
		if ( !go.Enabled )
			record["off"] = true;
		if ( entity.IsHidden != entity.StartHidden )
			record["hidden"] = entity.IsHidden;
		if ( model is not null )
			record["model"] = model;
		if ( keys is { Count: > 0 } )
			record["keys"] = KeysJson( keys );
		foreach ( var component in components )
			if ( Doom3StateFields.Write( component ) is { } state )
				record[component.StateName] = state;
		return record;
	}

	/// <summary>A load brought a state: with <see cref="SavesMap"/> and a map in it, game time stands still until it's back.</summary>
	void HoldMap()
	{
		map = null;
		madeAgain = null;
		stood.Clear();
		if ( !SavesMap || waiting is null || Scene is null || Scene.IsEditor || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		try
		{
			// A map that players were on their way to hadn't begun.
			if ( (bool?)waiting["arriving"] == true || waiting["parts"]?["map"] is not JsonObject saved )
				return;
			map = saved;
			// The frame before the one it started in (see Doom3ScriptSystem.EventTime), from that one's time rounded down to milliseconds.
			scripts.Hold( this, ((long)saved["spawned"] * 60 + 999) / 1000 - 1 );
		}
		catch ( Exception ex )
		{
			map = null;
			Log.Warning( $"Doom 3: the map starts from its beginning, as where it was can't be read from the save: {ex.Message}" );
		}
	}

	/// <summary>
	/// Each update while game time stands still (see <see cref="Doom3ScriptSystem.IsHeld"/>): once the map has started, what
	/// was made at run time is made, and an update later, with that started too, everything is put back.
	/// </summary>
	internal void PutMapBack()
	{
		if ( reloadBy is not null )
			LoadAgain();
		if ( map is null )
			return;
		// Those of other machines move their own.
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			if ( !player.IsProxy )
				stood.TryAdd( player, player.WorldPosition );
		if ( !world.IsValid() )
			return;
		using var _ = ScopeRestore.Start();
		Action apply;
		try
		{
			if ( madeAgain is null )
			{
				MakeAgain();
				return;
			}
			apply = PrepareMap();
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: the map starts from its beginning, as the save's state of it can't be used: {ex.Message}" );
			foreach ( var entity in madeAgain ?? [] )
				Discard( entity );
			map = waiting = null;
			return;
		}
		try
		{
			apply();
			map = waiting = null;
			PutPlayersBack();
		}
		catch ( Exception ex )
		{
			// Not expected, as everything was checked. Some of it is changed by now, so the map is loaded anew.
			Log.Warning( $"Doom 3: the map starts again from its beginning, as putting it back from the save failed: {ex}" );
			map = waiting = null;
			reloading = true;
			reloadBy = ReloadWait;
			clientJoining = 0;
		}
	}

	/// <summary>
	/// Unloads the map, which its MapInstance then loads again at once. A map's objects have the same ids every time, and a
	/// client that hears in one frame that an object went and that it's there again ignores the second ("an object with
	/// that id already exists"), so it would be left without some or all of the map's props (8 to 140 on
	/// erebus1). So with clients the props go first, once everyone has been in for a second, and the map a second later.
	/// </summary>
	void LoadAgain()
	{
		if ( Networking.IsActive && Connection.All.Count > 1 )
		{
			if ( Connection.All.Any( x => !x.IsActive ) && !reloadBy.Value )
				clientJoining = 0;
			if ( clientJoining < 1 )
				return;
			if ( propsGone is null )
			{
				propsGone = 0;
				foreach ( var prop in Instance.GameObject.Children.Where( x => x.Network.Active && !x.IsProxy ).ToArray() )
				{
					// They go with the map, a moment before it.
					foreach ( var entity in prop.Components.GetAll<Doom3Entity>( FindMode.EverythingInSelfAndDescendants ) )
						entity.IsRemovalKnown = true;
					prop.Destroy();
				}
			}
			if ( propsGone.Value < 1 )
				return;
		}
		(reloadBy, propsGone) = (null, null);
		Instance.UnloadMap();
	}

	/// <summary>
	/// Where this machine's players were as the save was loaded. Until the map is put back its movers are where they start,
	/// which can be inside a player who was on a lift, and the physics pushes them out (45 units on commoutside's).
	/// </summary>
	readonly Dictionary<PlayerController, Vector3> stood = [];

	void PutPlayersBack()
	{
		foreach ( var (player, position) in stood )
		{
			if ( !player.IsValid() )
				continue;
			player.WorldPosition = position;
			if ( player.Body.IsValid() )
				player.Body.Velocity = 0;
			player.Transform.ClearInterpolation();
		}
		stood.Clear();
	}

	void MakeAgain()
	{
		int version = (int)map["version"];
		if ( version is < OldestMapVersion or > MapVersion )
			throw new InvalidOperationException( $"it has version {version}, and this version of the mount reads {OldestMapVersion} to {MapVersion}" );
		if ( (int)map["count"] != world.MapEntityCount )
			throw new InvalidOperationException( $"the map had {map["count"]} entities and has {world.MapEntityCount} now" );
		madeAgain = [];
		foreach ( var one in map["made"].AsArray() )
		{
			int number = (int)one["n"];
			var keys = KeysOf( one["keys"] );
			// Only a class that the game could have spawned it as (see Doom3Spawner.Spawn); one with none would be made as an empty object.
			var className = keys.GetValueOrDefault( "classname" ) ?? "";
			if ( world.Game.Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() ) is null )
				throw new InvalidOperationException( $"entity {number} is a \"{className}\", which this game doesn't have" );
			if ( number < world.MapEntityCount || Doom3Spawner.Get( Scene ).Build( world.Game, world, number, keys ) is not { } entity )
				throw new InvalidOperationException( $"entity {number} ({keys.GetValueOrDefault( "classname" )}) can't be made again" );
			madeAgain.Add( entity );
			Doom3Spawner.Get( Scene ).Sent( entity, keys );
		}
	}

	/// <summary>Takes an entity away without what the game does as one is removed, which the save's map has been through.</summary>
	void Discard( Doom3Entity entity )
	{
		if ( !entity.IsValid() || entity.GameObject.IsDestroyed )
			return;
		Doom3EntitySync.Get( Scene )?.Removed( entity );
		entity.GameObject.Destroy();
	}

	/// <summary>Reads and checks all of the map part, changing nothing. Throws if any of it can't be used, else gives what puts it back.</summary>
	Action PrepareMap()
	{
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var scripts = Doom3ScriptSystem.Get( Scene );
		var sync = Doom3EntitySync.Get( Scene );
		var spawner = Doom3Spawner.Get( Scene );
		var entities = MapEntities();
		var guis = GuisByEntity();
		long frame = (long)map["frame"];
		int spawned = (int)map["spawned"], next = (int)map["next"];
		// One that isn't there in this map either is as it should be.
		var gone = map["gone"].AsArray().Select( x => (int)x ).Where( x => entities.ContainsKey( x ) ).ToHashSet();
		var records = new Dictionary<int, JsonObject>();
		var states = new Dictionary<int, List<IDoom3Saved>>();
		var bodies = new List<Action>();
		// What changes its master, and to which (null for none).
		var bound = new List<(Doom3Entity Entity, Doom3Entity Master)>();
		// What's kept on a monster's joint, or is a monster kept on something, and from where.
		var followers = new List<(Doom3Entity Entity, Doom3Entity Master, string Joint, Transform Offset)>();
		bool knowsMonsters = (int)map["version"] > OldestMapVersion;
		var placed = new List<(GameObject Object, Vector3 Position, Rotation Rotation)>();
		foreach ( var record in map["entities"].AsArray().Select( x => x.AsObject() ) )
		{
			int number = (int)record["n"];
			if ( !entities.TryGetValue( number, out var entity ) || gone.Contains( number ) )
				throw new InvalidOperationException( $"entity {number} isn't there" );
			records[number] = record;
			_ = KeysOf( record["keys"] );
			_ = ((string)record["model"], (bool?)record["hidden"], (bool?)record["off"]);
			if ( record["keepsTurn"] is { } turn )
				Doom3StateFields.RotationOf( turn );
			// These are made when something first changes them, so they're empty until then.
			if ( record[Doom3ShaderParms.SavedAs] is not null )
				Doom3ShaderParms.For( entity );
			if ( record[Doom3SoundEmitter.SavedAs] is not null )
				Doom3SoundEmitter.For( entity );
			var components = states[number] = SavedOf( entity, guis );
			foreach ( var component in components )
				Doom3StateFields.Check( component, record[component.StateName] as JsonObject );
			foreach ( var (name, node) in record )
				if ( node is JsonObject && name is not ("keys" or "body") && !components.Any( x => x.StateName == name ) )
					throw new InvalidOperationException( $"entity {number} ({entity.EntityName}) isn't a {name}" );
			if ( PrepareBody( entity.GameObject, record["body"] ) is { } putBody )
				bodies.Add( putBody );
			if ( record["at"] is not { } at )
				continue;
			var place = new Transform( Doom3StateFields.VectorOf( at ), Doom3StateFields.RotationOf( record["turn"] ) );
			Doom3Entity master = null;
			if ( (int?)record["master"] is { } masterNumber && (!entities.TryGetValue( masterNumber, out master ) || gone.Contains( masterNumber ) || master == entity) )
				throw new InvalidOperationException( $"entity {number} ({entity.EntityName}) is bound to entity {masterNumber}, which isn't there" );
			if ( (string)record["joint"] is { } joint )
			{
				followers.Add( (entity, master ?? throw new InvalidOperationException( $"entity {number} ({entity.EntityName}) is on a joint of nothing" ), joint, place) );
				continue;
			}
			// It was in the monster's place, not its joint's: it stays on the joint that the map has it on.
			if ( !knowsMonsters && master is not null && Doom3JointFollower.IsFor( entity, master ) )
				continue;
			placed.Add( (entity.GameObject, place.Position, place.Rotation) );
			if ( Doom3EntitySync.MasterOf( entity.GameObject ) != master )
				bound.Add( (entity, master) );
		}
		var globals = map["globals"].AsArray().Select( x => (float)x ).ToArray();
		if ( globals.Length != scripts.GlobalParms.Count )
			throw new InvalidOperationException( $"there are {scripts.GlobalParms.Count} global parms, not {globals.Length}" );
		var putScripts = scripts.PrepareScripts( world, map["scripts"] as JsonObject );
		var putEvents = scripts.PostedEvents.Prepare( world, map["events"].AsArray() );
		var objectives = map["objectives"]?.DeepClone();

		return () =>
		{
			scripts.SetClock( frame );
			world.SpawnTime = spawned;
			sync.SpawnTimeSet( world );
			spawner.Next = next;

			// Before anything moves (see Doom3Light.Follow), those that were let go again too.
			foreach ( var (go, _, _) in placed )
				Doom3Light.Of( go.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) )?.Follow();
			// What the map has on a joint and the save doesn't was let go.
			if ( knowsMonsters )
				foreach ( var entity in entities.Values )
					if ( entity.Components.Get<Doom3JointFollower>() is not null && !followers.Any( x => x.Entity == entity ) )
						entity.LetGo();
			// All loose first, as two can have changed places. RestoreEntity sees to their Doom3BindPosition.
			foreach ( var (entity, _) in bound )
				entity.LetGo();
			foreach ( var (entity, master) in bound )
				if ( master is not null )
					entity.Bind( master );
			foreach ( var (entity, master, joint, offset) in followers )
			{
				if ( entity.Components.Get<Doom3JointFollower>() is not { } follower || follower.MasterNumber != master.Number || (follower.Joint ?? "") != joint )
					entity.Bind( master, joint );
				entity.Components.Get<Doom3JointFollower>().Offset = offset;
			}
			foreach ( var (go, position, rotation) in placed )
				PlaceExactly( go, position, rotation );
			// Nothing that stays is under what goes any more.
			foreach ( int number in gone )
				Discard( entities.GetValueOrDefault( number ) );
			// Before the lights whose colour reads them.
			scripts.RestoreGlobals( globals );
			// Not in a save from before the map's script could change it
			scripts.GrabDistance = (float?)map["grabDistance"] ?? Doom3Weapon.GrabDefaultDistance;
			foreach ( var (number, entity) in entities )
				if ( !gone.Contains( number ) )
					RestoreEntity( sync, spawner, entity, states.GetValueOrDefault( number ) ?? SavedOf( entity, guis ), records.GetValueOrDefault( number ) ?? [] );
			// What collides is there at once too, where it would otherwise get there in the next physics step and take whoever is
			// on the way with it.
			foreach ( int number in records.Keys )
				if ( entities[number].IsValid() )
					entities[number].Transform.ClearInterpolation();
			foreach ( var putBody in bodies )
				putBody();
			putScripts();
			putEvents();
			Doom3Progression.Get( Scene )?.RestoreMap( objectives );
			Log.Info( $"Doom 3: {world.MapName} goes on from frame {frame} of its save: {records.Count} entities changed, {gone.Count} gone, {madeAgain.Count} made again, "
				+ $"{scripts.PostedEvents.Count} events to come, in {watch.Elapsed.TotalMilliseconds:0} ms" );
		};
	}

	/// <summary>The engine ignores a place that's nearly the one something has, and it's the last digits that add up over a long move.</summary>
	internal static void PlaceExactly( GameObject go, Vector3 position, Rotation rotation )
	{
		if ( go.LocalPosition.Equals( position ) && go.LocalRotation.Equals( rotation ) )
			return;
		go.LocalTransform = new Transform( position + Vector3.Up, rotation * Rotation.FromYaw( 90 ), go.LocalScale );
		go.LocalTransform = new Transform( position, rotation, go.LocalScale );
	}

	/// <summary>An entity as its record has it; what the record doesn't name is as the map was built, or at its default in a component.</summary>
	void RestoreEntity( Doom3EntitySync sync, Doom3Spawner spawner, Doom3Entity entity, List<IDoom3Saved> components, JsonObject record )
	{
		var go = entity.GameObject;
		var keepsTurn = entity.Components.Get<Doom3BindPosition>( FindMode.EverythingInSelf );
		if ( record["keepsTurn"] is { } turn )
			(keepsTurn ?? entity.AddComponent<Doom3BindPosition>()).Turn = Doom3StateFields.RotationOf( turn );
		else
			keepsTurn?.Destroy();
		foreach ( var (key, value) in KeysOf( record["keys"] ) )
			Doom3EntitySync.SetKey( entity, key, value );
		if ( (string)record["model"] is { } model )
			spawner.SetModel( entity, model );
		bool hidden = (bool?)record["hidden"] ?? entity.StartHidden;
		if ( entity.IsHidden != hidden )
			sync.RestoreHidden( entity, hidden );
		foreach ( var component in components )
			Doom3StateFields.Read( component, record[component.StateName] as JsonObject );
		if ( record["keys"]?["anim"] is not null && record[Doom3Animated.SavedAs] is null )
			entity.Components.Get<Doom3Animated>( FindMode.EverythingInSelf )?.ShowEnd();
		bool on = (bool?)record["off"] != true;
		if ( go.Enabled != on )
			go.Enabled = on;
	}
}
