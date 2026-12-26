using IdTech4.Formats;
using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// Makes the entities that scripts spawn while the game runs (<c>sys.spawn</c>) and changes what an entity draws
/// (<c>setModel</c>), on every machine alike.
/// <para>
/// The host makes an entity from the spawning thread's keys over its entityDef's, through the same code as a map's
/// entities (<c>MapBuilder.BuildAtRunTime</c>), under its map's parent, gives it a number past the map's own (counted on
/// for the whole session, never given twice), names it as the game does when it has no <c>name</c> key ("C++ class _
/// classname _ number", base gamex86.dll 0x10023e62; the game's number is its entity slot, which the mount can't match),
/// and starts its script object's constructor. <see cref="Doom3EntitySync"/> sends clients the keys and the number, and
/// they build the same entity themselves (never a network object); what happens to it later reaches them by its number
/// like any map entity's, and clients that join get every one still there before anything that names it.
/// </para>
/// <para>
/// Any class goes through the map's code, so what can be made at run time is in principle what a map's entities can be.
/// Tried: <c>func_mover</c> without a model (comm1's pipes, then <c>setModel</c>), a <c>func_static</c> without one and one
/// with a model file (and its collider), in a scene with no map too. Not tried: brush-model keys (which need the map's
/// compiled files, read the first time one of its entities needs them, so that something spawned outside any map can't have
/// one), doors, lights, speakers, triggers, targets and pickups. Monsters are built as they are in a map, and act.
/// </para>
/// </summary>
public sealed class Doom3Spawner : GameObjectSystem<Doom3Spawner>
{
	/// <summary>What builds a map's entities at run time, and what it made, kept for as long as the map is.</summary>
	sealed class MapFiles
	{
		public MapBuilder Builder;
		public readonly List<Resource> Kept = [];
	}

	readonly Dictionary<Doom3Entity, MapFiles> maps = [];
	readonly Dictionary<IdTech4Mount, MapFiles> outside = [];

	/// <summary>An entity made at run time that's still there, with what it was made from.</summary>
	internal sealed class Spawned
	{
		public int Number;
		public Dictionary<string, string> Keys;
		public Doom3Entity Entity;
		public Doom3Entity World;
	}

	readonly Dictionary<int, Spawned> live = [];
	int nextNumber;

	/// <summary>
	/// Where numbers of entities spawned outside a single map start: past any map's, as a map's entities are numbered by
	/// their place in its file, and the game's maps hold a few thousand at most.
	/// </summary>
	internal const int OutsideMapNumbers = 1 << 20;

	/// <summary>
	/// The key that names the mount of an entity spawned outside any map, sent with its keys so that clients can build it
	/// (no entityDef or script reads a key of this name).
	/// </summary>
	internal const string MountKey = "_doom3_mount";

	public Doom3Spawner( Scene scene ) : base( scene )
	{
	}

	/// <summary>The entities made at run time that are still there, in the order they were made.</summary>
	internal IEnumerable<Spawned> Live => live.Values.Where( x => x.Entity.IsValid() ).OrderBy( x => x.Number );

	/// <summary>Whether anything made at run time is still there.</summary>
	internal bool HasLive => live.Count > 0;

	/// <summary>
	/// <c>sys.spawn</c> on the host: make an entity from a thread's spawn args (which have its <c>classname</c>), or null with
	/// a warning if no entityDef has that name, as idGameLocal::SpawnEntityDef does (0x10038108: "Unknown classname '%s'%s.").
	/// </summary>
	internal Doom3Entity Spawn( ScriptRuntime runtime, ScriptThread thread, Dictionary<string, string> args )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return null;
		var className = args.GetValueOrDefault( "classname" ) ?? "";
		var (world, mount) = WhereSpawned( runtime, thread );
		if ( mount?.Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() ) is null )
		{
			runtime.Host.Warning( thread, $"Unknown classname '{className}'." );
			return null;
		}
		int number = NextNumber( world );
		var keys = new Dictionary<string, string>( args, StringComparer.OrdinalIgnoreCase );
		// Outside any map, such as by a monster on an s&box map: see SpawnKeys
		if ( !world.IsValid() )
			keys[MountKey] = mount.Ident;
		var entity = Build( mount, world, number, keys );
		if ( entity is null )
			return null;
		Sent( entity, keys );
		entity.ConstructScriptObject();
		return entity;
	}

	/// <summary>The map that a thread spawns into, if there is one, and the game its entityDefs are from.</summary>
	(Doom3Entity World, IdTech4Mount Mount) WhereSpawned( ScriptRuntime runtime, ScriptThread thread )
	{
		var world = thread?.Owner as Doom3Entity ?? OnlyWorld();
		return (world, world?.Game ?? Sandbox.Mounting.Directory.GetAll().Select( x => Sandbox.Mounting.Directory.Get( x.Ident ) as IdTech4Mount ).FirstOrDefault( x => x?.CompiledScripts == runtime.Program ));
	}

	/// <summary>
	/// <c>sys.spawn</c> of a projectile, which isn't an entity of the map's here and is nothing until the script launches it
	/// (<see cref="Doom3Projectile.Unlaunched"/>); null for any other entityDef.
	/// </summary>
	internal ScriptEntity SpawnProjectile( ScriptRuntime runtime, ScriptThread thread, string className ) =>
		Doom3EntitySync.IsAuthority && WhereSpawned( runtime, thread ).Mount is { } mount
			&& mount.FindProjectile( className ) is { SpawnClass: "idProjectile" or "idGuidedProjectile" }
			? Doom3Projectile.Unlaunched( Scene, mount, className ) : null;

	/// <summary>Has the clients build what was just made, unless the engine sends it to them.</summary>
	internal void Sent( Doom3Entity entity, Dictionary<string, string> keys )
	{
		if ( entity.Components.Get<Doom3Actor>() is null )
			Doom3EntitySync.Get( Scene )?.Spawned( entity, keys );
	}

	/// <summary>
	/// The game's own spawns (idGameLocal::SpawnEntityDef from C++, such as idEntityFx::StartFx's), on the host: an entity
	/// made from keys that have its <c>classname</c>, in the map that <paramref name="near"/> is in, sent to clients as
	/// <c>sys.spawn</c>'s are. Gives null with a warning for an unknown class.
	/// </summary>
	internal Doom3Entity SpawnKeys( Doom3Entity near, Dictionary<string, string> args, IdTech4Mount mountOutside = null )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return null;
		var className = args.GetValueOrDefault( "classname" ) ?? "";
		var world = (near.IsValid() ? Doom3ScriptSystem.Get( Scene )?.WorldOf( near.GameObject ) : null) ?? OnlyWorld();
		var mount = world?.Game ?? near?.Game ?? mountOutside;
		if ( mount?.Decls.Entities.GetValueOrDefault( className.ToLowerInvariant() ) is null )
		{
			Log.Warning( $"Doom 3: Unknown classname '{className}'." );
			return null;
		}
		int number = NextNumber( world );
		var keys = new Dictionary<string, string>( args, StringComparer.OrdinalIgnoreCase );
		// Outside any map (a weapon's spawn on an s&box map) clients have no map to take the mount from: it goes with the keys
		if ( !world.IsValid() )
			keys[MountKey] = mount.Ident;
		var entity = Build( mount, world, number, keys );
		if ( entity is null )
			return null;
		Sent( entity, keys );
		entity.ConstructScriptObject();
		return entity;
	}

	/// <summary>
	/// On the host: an item of a class made for a player, who takes it at once (an idItem spawned with an <c>owner</c>, base
	/// gamex86.dll 0x1004a518, is touched by that player). What the player can't take isn't left lying.
	/// </summary>
	/// <returns>Whether it's something that all players carry together (<see cref="Doom3Item.Shared"/>), so that they all have it now.</returns>
	internal bool GiveTo( GameObject player, string className )
	{
		var at = player.WorldPosition;
		var made = SpawnKeys( null, new() { ["classname"] = className, ["origin"] = FormattableString.Invariant( $"{at.x} {at.y} {at.z}" ) } );
		if ( made is null )
			return false;
		var item = made.GameObject;
		var gives = item.Components.Get<Doom3Item>();
		bool isShared = gives is { Shared: not Doom3Item.SharedKind.None };
		gives?.Activate( player );
		if ( made.IsValid() && !Doom3Entity.IsGone( item ) )
			made.Remove();
		return isShared;
	}

	/// <summary>The only map's worldspawn in the scene, or null if there's none or several.</summary>
	Doom3Entity OnlyWorld()
	{
		Doom3Entity found = null;
		foreach ( var entity in Scene.GetAllComponents<Doom3Entity>() )
		{
			if ( !entity.IsWorld )
				continue;
			if ( found is not null )
				return null;
			found = entity;
		}
		return found;
	}

	/// <summary>The number that the next entity made gets, or 0 before the first. Set from a save, for the map it's of.</summary>
	internal int Next
	{
		get => nextNumber;
		set => nextNumber = Math.Max( value, live.Keys.DefaultIfEmpty( -1 ).Max() + 1 );
	}

	/// <summary>
	/// A number past the map's entities and every one given before in this session. Outside a single map (none in the scene,
	/// or several) numbers start at <see cref="OutsideMapNumbers"/>: numbered from just past what's there, a map loaded later
	/// would number its own entities from 0 over them, and Doom3EntitySync, which goes by number, would mix the two up.
	/// </summary>
	int NextNumber( Doom3Entity world )
	{
		int floor = world.IsValid() && world.MapEntityCount > 0 ? world.MapEntityCount
			: Math.Max( OutsideMapNumbers, Scene.GetAllComponents<Doom3Entity>().Select( x => x.Number ).Where( x => x < OwnNumbers ).DefaultIfEmpty( -1 ).Max() + 1 );
		int number = Math.Max( nextNumber, floor );
		nextNumber = number + 1;
		return number;
	}

	const int OwnNumbers = OutsideMapNumbers * 2;
	int nextOwnNumber = OwnNumbers;

	/// <summary>
	/// A number for one that neither a map nor its scripts made, such as a monster from the spawn menu: past all of those,
	/// which a save of the map has by their numbers.
	/// </summary>
	internal int NextOwnNumber() => nextOwnNumber++;

	/// <summary>
	/// Whether an entity has such a number. A save of the map leaves it out: the scene's own save has it, and what comes back
	/// from that gets another number and begins anew.
	/// </summary>
	internal static bool IsOwn( Doom3Entity entity ) => entity.Number >= OwnNumbers;

	/// <summary>
	/// Build an entity made at run time on this machine: the host as it spawns it, a client from the host's record (once:
	/// a record for a number that's there already, as when a client is sent the state twice, gives what's there). Gives its
	/// <see cref="Doom3Entity"/>, or null if nothing could be made of it.
	/// </summary>
	internal Doom3Entity Build( IdTech4Mount mount, Doom3Entity world, int number, Dictionary<string, string> keys )
	{
		if ( live.TryGetValue( number, out var existing ) && existing.Entity.IsValid() )
			return existing.Entity;
		if ( mount is null )
			return null;
		var files = FilesFor( mount, world );
		// What's kept and sent are the keys it was spawned with; every machine puts in the texts itself.
		var entity = mount.Localize( new MapEntity( new Dictionary<string, string>( keys, StringComparer.OrdinalIgnoreCase ) ) );
		var def = mount.Decls.Entities.GetValueOrDefault( entity.ClassName.ToLowerInvariant() );
		var spawnClass = entity.Get( "spawnclass" ) ?? (def is null ? null : mount.Decls.ValueOf( def, "spawnclass" )) ?? "";
		var name = entity.Name is { Length: > 0 } given ? given : $"{spawnClass}_{entity.ClassName}_{number}";
		GameObject go;
		using ( Scene.Push() )
		{
			try
			{
				go = files.Builder.BuildAtRunTime( entity, number, name );
			}
			catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException or ArgumentException )
			{
				Log.Warning( $"Doom 3: can't spawn {entity.ClassName}: {ex.Message}" );
				return null;
			}
		}
		if ( go is null || go.Components.Get<Doom3Entity>() is not { } made )
		{
			go?.Destroy();
			return null;
		}
		made.IsSpawned = true;
		var actor = go.Components.Get<Doom3Actor>();
		// Every machine builds it itself, as the map's entities are, unless it's a monster: that's the host's network object.
		go.NetworkMode = NetworkMode.Never;
		// Nor is it saved with the scene, as the map's own objects aren't: what Sandbox's save put back would belong to no
		// script and have no number the spawner knows.
		go.Flags |= GameObjectFlags.NotSaved;
		if ( world.IsValid() && Doom3EntitySync.MapParentOf( world.GameObject ) is { } parent )
			go.SetParent( parent, true );
		// Bound to an entity by its "bind" key, as a map's entities are (idEntity::Spawn posts the bind, 0x10023fb8).
		if ( entity.Get( "bind" ) is { Length: > 0 } masterName && Doom3ScriptSystem.Get( Scene )?.Find( masterName, go ) is { } master && master != made )
		{
			if ( Doom3JointFollower.IsFor( made, master ) )
				go.AddComponent<Doom3JointFollower>().Bind( master, entity.Get( "bindToJoint" ) );
			else
				go.SetParent( master.GameObject, true );
		}
		// Its components were enabled as they were made, before their entity had its number and keys: once more now, so that
		// the scripts and the sync system know it by them.
		go.Enabled = false;
		go.Enabled = true;
		if ( actor is not null )
		{
			MapBuilder.NetworkActor( go );
			if ( Networking.IsActive )
				go.NetworkSpawn();
		}
		live[number] = new Spawned { Number = number, Keys = keys, Entity = made, World = world.IsValid() ? world : null };
		return made;
	}

	/// <summary>The run-time builder for a map's entities (or, with no map, for its mount's), made the first time it's needed.</summary>
	MapFiles FilesFor( IdTech4Mount mount, Doom3Entity world )
	{
		if ( world.IsValid() )
		{
			if ( maps.TryGetValue( world, out var files ) )
				return files;
			files = new MapFiles();
			Proc proc = null;
			CollisionMap collision = null;
			if ( world.MapName is { Length: > 0 } map )
			{
				// The brush models kept from building the map's scene; read again only if they aren't there (a scene built in an
				// earlier session and loaded from its file), which on comm1 costs 600 to 800 ms.
				if ( mount.BrushModelsOf( map ) is { } kept )
					(proc, collision) = kept;
				else
				{
					var watch = System.Diagnostics.Stopwatch.StartNew();
					if ( mount.Files.Has( $"maps/{map}.proc" ) )
						proc = new Proc( mount.Files.Read( $"maps/{map}.proc" ) );
					if ( mount.Files.Has( $"maps/{map}.cm" ) )
						collision = new CollisionMap( mount.Files.Read( $"maps/{map}.cm" ) );
					Log.Info( $"Doom 3: read {map}'s brush models for entities made at run time in {watch.ElapsedMilliseconds} ms" );
				}
			}
			files.Builder = MapBuilder.AtRunTime( mount, $"{mount.Ident}/maps/{world.MapName ?? "none"}/runtime", proc, collision, files.Kept );
			maps[world] = files;
			return files;
		}
		if ( !outside.TryGetValue( mount, out var none ) )
		{
			none = new MapFiles();
			none.Builder = MapBuilder.AtRunTime( mount, $"{mount.Ident}/runtime", null, null, none.Kept );
			outside[mount] = none;
		}
		return none;
	}

	/// <summary>
	/// <c>setModel( name )</c>: what the entity draws becomes the model of that name, as the game looks it up
	/// (renderModelManager's FindModel in idEntity::SetModel, base gamex86.dll 0x100241d0): one of its map's brush models (as
	/// comm1's pipes take "pipe1", the brush model of the map's own entity pipe1) or a model file. What it collides with
	/// doesn't change: the game's SetModel leaves the clip model alone, so comm1's spawned pipes collide with nothing. On the
	/// host it's sent to clients, which do the same; a client that joins is sent each entity's last model.
	/// </summary>
	internal void SetModel( Doom3Entity entity, string name )
	{
		if ( !entity.IsValid() )
			return;
		if ( Doom3EntitySync.IsAuthority )
			Doom3EntitySync.Get( Scene )?.ModelSet( entity, name ?? "" );
		ApplyModel( entity, name );
	}

	/// <summary>Puts a model on an entity on this machine only (see <see cref="SetModel"/>).</summary>
	internal void ApplyModel( Doom3Entity entity, string name )
	{
		if ( !entity.IsValid() || entity.Game is not { } mount )
			return;
		var go = entity.GameObject;
		foreach ( var renderer in go.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelf ).ToArray() )
			renderer.Destroy();
		if ( string.IsNullOrWhiteSpace( name ) )
			return;
		var world = Doom3ScriptSystem.Get( Scene )?.WorldOf( go );
		var builder = FilesFor( mount, world ).Builder;
		ModelRenderer made;
		if ( builder.HasBrushModel( name ) )
		{
			if ( builder.BrushRenderModel( name ) is not { } brush )
				return;
			made = go.AddComponent<ModelRenderer>();
			made.Model = brush;
		}
		else if ( builder.FileModel( name ) is { } file )
		{
			if ( file.IsSkinned )
			{
				var skinned = go.AddComponent<SkinnedModelRenderer>();
				skinned.UseAnimGraph = false;
				made = skinned;
			}
			else
				made = go.AddComponent<ModelRenderer>();
			made.Model = file.Model;
		}
		else
		{
			Log.Warning( $"Doom 3: setModel on {entity.EntityName}: no model \"{name}\"" );
			return;
		}
		made.RenderType = MapBuilder.ShadowsOf( mount, made, Doom3EntityEvents.Value( entity, "noshadows" ), false );
		made.Enabled = !entity.IsHidden;
	}

	/// <summary>Whether an entity made at run time is still counted as there, and in which map (null for none).</summary>
	internal bool IsLive( Doom3Entity entity, out Doom3Entity world )
	{
		bool isLive = live.TryGetValue( entity.Number, out var spawned ) && spawned.Entity == entity;
		world = isLive ? spawned.World : null;
		return isLive;
	}

	/// <summary>An entity made at run time was destroyed (removed, or its map went).</summary>
	internal void Gone( Doom3Entity entity )
	{
		if ( entity.Number >= 0 && live.TryGetValue( entity.Number, out var spawned ) && spawned.Entity == entity )
			live.Remove( entity.Number );
	}

	/// <summary>A map went: what was made in it at run time goes with it, as do the models made for it.</summary>
	internal void MapGone( Doom3Entity world )
	{
		foreach ( var spawned in live.Values.Where( x => x.World == world ).ToArray() )
		{
			live.Remove( spawned.Number );
			if ( spawned.Entity.IsValid() )
				spawned.Entity.GameObject.Destroy();
		}
		if ( maps.Remove( world, out var files ) )
			files.Kept.Clear();
	}
}
