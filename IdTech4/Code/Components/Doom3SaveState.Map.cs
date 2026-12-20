using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// The <c>map</c> part of a save: where a map is, so that it goes on from there rather than from its beginning, as dhewm3's
/// does (2026-12-19: scripts, movers, doors, delayed triggers and light fades went on to the millisecond). Only with
/// <see cref="SavesMap"/>.
/// </summary>
/// <remarks>
/// <para>
/// Entities are known by <see cref="Doom3Entity.Number"/>, and only what differs from the map as it's built is written:
/// <c>frame</c> and <c>spawned</c>, the game clock and the time the map started; <c>next</c>, the number the next entity made
/// gets; <c>gone</c>, the numbers no longer there; <c>made</c>, what was made at run time (number and keys); <c>entities</c>,
/// a record for each that changed; <c>scripts</c> (<see cref="Scripting.ScriptRuntime.Write"/>) and <c>events</c>
/// (<see cref="Doom3PostedEvents.Write"/>). A record has <c>at</c>, <c>turn</c> and <c>master</c> (where it is in what it's
/// bound to), <c>keepsTurn</c>, <c>off</c>, <c>hidden</c>, <c>model</c>, <c>keys</c>, and the state of its components by
/// name (<see cref="IDoom3Saved"/>).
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
	[ConVar( "doom3_save_map", Help = "Experimental: saves keep where a Doom 3 map is (scripts, movers, triggers), so that a loaded one goes on from there" )]
	public static bool SavesMap { get; set; }

	const int MapVersion = 1;

	/// <summary>What a load brought of the map, until it's put back.</summary>
	JsonObject map;

	/// <summary>What was made again of what was made at run time, or null before that.</summary>
	List<Doom3Entity> madeAgain;

	/// <summary>Putting the map back went wrong half way: it's being loaded again, and starts from its beginning.</summary>
	bool reloading;

	/// <summary>Whether the map is still to be put back, and game time stands still for it.</summary>
	internal bool HoldsMap => map is not null || reloading;

	/// <summary>The map's entities, by number: not what a player has taken from it, which is the player's.</summary>
	Dictionary<int, Doom3Entity> MapEntities()
	{
		var found = new Dictionary<int, Doom3Entity>();
		var scripts = Doom3ScriptSystem.Get( Scene );
		foreach ( var entity in Scene.Components.GetAll<Doom3Entity>( FindMode.EverythingInSelfAndDescendants ) )
			if ( entity.Number >= 0 && !Doom3Entity.IsGone( entity.GameObject ) && scripts.WorldOf( entity.GameObject ) == world
				&& entity.Components.GetInAncestors<PlayerController>( true ) is null )
				found[entity.Number] = entity;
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
		// First, as it's what throws.
		var threads = scripts.WriteScripts( world ) ?? throw new InvalidOperationException( "the map has no scripts" );
		var entities = MapEntities();
		var records = new JsonArray();
		foreach ( var entity in entities.Values.OrderBy( x => x.Number ) )
			if ( WriteEntity( entity ) is { Count: > 0 } record )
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
			// With those that the mount builds without an entity (most weapons) or not at all, which aren't found after a load either.
			["gone"] = new JsonArray( Enumerable.Range( 0, world.MapEntityCount ).Where( x => !entities.ContainsKey( x ) ).Select( x => (JsonNode)x ).ToArray() ),
			["made"] = made,
			["entities"] = records,
			["scripts"] = threads,
			["events"] = scripts.PostedEvents.Write( world ),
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

	JsonObject WriteEntity( Doom3Entity entity )
	{
		var record = new JsonObject();
		var go = entity.GameObject;
		var (keys, model, moved) = Doom3EntitySync.Get( Scene ).ChangesOf( entity );
		if ( moved || entity.IsSpawned )
		{
			var place = entity.Components.Get<Doom3Mover>( FindMode.EverythingInSelf )?.FramePlace ?? (go.LocalPosition, go.LocalRotation);
			record["at"] = Doom3StateFields.Json( place.Item1 );
			record["turn"] = Doom3StateFields.Json( place.Item2 );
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
		foreach ( var component in entity.Components.GetAll<IDoom3Saved>( FindMode.EverythingInSelf ) )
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
			Instance.UnloadMap();
		}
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
		if ( version != MapVersion )
			throw new InvalidOperationException( $"it has version {version}, and this version of the mount reads {MapVersion}" );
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
			Doom3EntitySync.Get( Scene ).Spawned( entity, keys );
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
		long frame = (long)map["frame"];
		int spawned = (int)map["spawned"], next = (int)map["next"];
		// One that isn't there in this map either is as it should be.
		var gone = map["gone"].AsArray().Select( x => (int)x ).Where( entities.ContainsKey ).ToHashSet();
		var records = new Dictionary<int, JsonObject>();
		// What changes its master, and to which (null for none).
		var bound = new List<(Doom3Entity Entity, Doom3Entity Master)>();
		var placed = new List<(Doom3Entity Entity, Vector3 Position, Rotation Rotation)>();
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
			var components = entity.Components.GetAll<IDoom3Saved>( FindMode.EverythingInSelf ).ToArray();
			foreach ( var component in components )
				Doom3StateFields.Check( component, record[component.StateName] as JsonObject );
			foreach ( var (name, node) in record )
				if ( node is JsonObject && name != "keys" && !components.Any( x => x.StateName == name ) )
					throw new InvalidOperationException( $"entity {number} ({entity.EntityName}) isn't a {name}" );
			if ( record["at"] is not { } at )
				continue;
			placed.Add( (entity, Doom3StateFields.VectorOf( at ), Doom3StateFields.RotationOf( record["turn"] )) );
			Doom3Entity master = null;
			if ( (int?)record["master"] is { } masterNumber && (!entities.TryGetValue( masterNumber, out master ) || gone.Contains( masterNumber ) || master == entity) )
				throw new InvalidOperationException( $"entity {number} ({entity.EntityName}) is bound to entity {masterNumber}, which isn't there" );
			if ( Doom3EntitySync.MasterOf( entity.GameObject ) != master )
				bound.Add( (entity, master) );
		}
		var putScripts = scripts.PrepareScripts( world, map["scripts"] as JsonObject );
		var putEvents = scripts.PostedEvents.Prepare( world, map["events"].AsArray() );

		return () =>
		{
			scripts.SetClock( frame );
			world.SpawnTime = spawned;
			sync.SpawnTimeSet( world );
			spawner.Next = next;

			// All loose first, as two can have changed places.
			foreach ( var (entity, _) in bound )
				Unbind( entity.GameObject );
			foreach ( var (entity, master) in bound )
				if ( master is not null )
					entity.GameObject.SetParent( master.GameObject, true );
			foreach ( var (entity, position, rotation) in placed )
				PlaceExactly( entity.GameObject, position, rotation );
			// Nothing that stays is under what goes any more.
			foreach ( int number in gone )
				Discard( entities[number] );
			foreach ( var (number, entity) in entities )
				if ( !gone.Contains( number ) )
					RestoreEntity( sync, spawner, entity, records.GetValueOrDefault( number ) ?? [] );
			// What collides is there at once too, where it would otherwise get there in the next physics step and take whoever is
			// on the way with it.
			foreach ( int number in records.Keys )
				if ( entities[number].IsValid() )
					entities[number].Transform.ClearInterpolation();
			putScripts();
			putEvents();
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

	static void Unbind( GameObject go )
	{
		// As Doom3Entity.Unbind does it, but for Doom3BindPosition, which RestoreEntity sees to.
		if ( !Doom3EntitySync.IsNetworked( go ) )
			go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.SetParent( Doom3EntitySync.MapParentOf( go ), true );
	}

	/// <summary>An entity as its record has it; what the record doesn't name is as the map was built, or at its default in a component.</summary>
	void RestoreEntity( Doom3EntitySync sync, Doom3Spawner spawner, Doom3Entity entity, JsonObject record )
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
		foreach ( var component in entity.Components.GetAll<IDoom3Saved>( FindMode.EverythingInSelf ).ToArray() )
			Doom3StateFields.Read( component, record[component.StateName] as JsonObject );
		bool on = (bool?)record["off"] != true;
		if ( go.Enabled != on )
			go.Enabled = on;
	}
}
