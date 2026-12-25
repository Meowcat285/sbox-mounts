using IdTech4.Scripting;

namespace IdTech4;

/// <summary>What reacts to being targeted, as the game's entities do to <c>activate</c>.</summary>
public interface IDoom3Activatable
{
	void Activate( GameObject activator );
}

/// <summary>A component that answers some of the events that scripts call on its entity.</summary>
public interface IDoom3ScriptEvents
{
	/// <summary>Answer a call, or return false to leave it to others.</summary>
	bool OnScriptEvent( ref ScriptCall call );

	/// <summary>Whether a script that <c>sys.waitFor</c>s the entity has to keep waiting.</summary>
	bool IsScriptBusy => false;

	/// <summary>A script started to <c>sys.waitFor</c> the entity: whether it has to wait (then while <see cref="IsScriptBusy"/>).</summary>
	bool StartScriptWait() => IsScriptBusy;
}

/// <summary>
/// A map entity's name, keys and what it targets, so that triggers, doors and scripts can find it. The game's targets
/// are every key that starts with <c>target</c>.
/// <para>
/// In multiplayer every machine builds the map itself, and what the entity does (being activated, firing, calling
/// scripts) happens on the host only; <see cref="Doom3EntitySync"/> carries the outcome to the clients by
/// <see cref="Number"/>.
/// </para>
/// </summary>
[Title( "Doom 3 Entity" ), Category( "Doom 3" ), Icon( "label" )]
public sealed class Doom3Entity : Component, IScriptEventHandler
{
	[Property] public string EntityName { get; set; }

	/// <summary>
	/// Which of its map's entities it is (its place in the <c>.map</c> file), or -1 for one that isn't a map's. Every
	/// machine builds the map from the same files, so it's the same everywhere, which object ids aren't. The scene is
	/// taken to hold one Doom 3 map, as a MapInstance loads one.
	/// </summary>
	[Property] public int Number { get; set; } = -1;
	[Property] public List<string> Targets { get; set; } = [];

	/// <summary>The entity's own keys in the map, which scripts read with <c>getKey</c>.</summary>
	[Property] public Dictionary<string, string> Keys { get; set; } = [];

	/// <summary>The mount whose scripts this runs, by its ident.</summary>
	[Property] public string Mount { get; set; }

	/// <summary>The worldspawn of a map, which starts the map's script.</summary>
	[Property] public bool IsWorld { get; set; }

	/// <summary>The game's C++ class for it (its entityDef's <c>spawnclass</c>), which decides what hiding it does.</summary>
	[Property] public string SpawnClass { get; set; }

	/// <summary>For a worldspawn: its map's path under <c>maps/</c> without an extension, whose files entities made while it runs are built from.</summary>
	[Property] public string MapName { get; set; }

	/// <summary>For a worldspawn: how many entities its map has, past which entities made while it runs are numbered.</summary>
	[Property] public int MapEntityCount { get; set; }

	/// <summary>
	/// For a worldspawn: the game time in milliseconds at which its map spawned on the host (when the worldspawn started there),
	/// which what the map's entities play when they spawn starts from; null until it's known. The scene's game clock goes on
	/// across maps, so a map loaded later spawns later. Clients are sent the host's (see <see cref="Doom3EntitySync"/>) and
	/// never use their own load time. Not kept in the saved scene.
	/// </summary>
	public int? SpawnTime { get; internal set; }

	/// <summary>
	/// It was made while the game ran (<c>sys.spawn</c>), not by its map: it has a number past the map's that the host gave it,
	/// and every machine built it from the host's record (see <see cref="Doom3Spawner"/>).
	/// </summary>
	[Property] public bool IsSpawned { get; set; }

	/// <summary>
	/// It has the <c>hide</c> key, so it starts hidden (idEntity::Spawn). Every machine builds it and hides its own copy;
	/// scripts show it on the host, and <see cref="Doom3EntitySync"/> tells the clients.
	/// </summary>
	[Property] public bool StartHidden { get; set; }

	/// <summary>
	/// The skills at which the game doesn't spawn it (bit N for skill N; see <see cref="Formats.PlayerItems.Inhibited"/>).
	/// Every machine builds it whatever the skill, as the map's built form is shared; the host takes it away at the map's
	/// start by the host's skill (<see cref="Doom3SkillFilter"/>), which reaches clients as a removal.
	/// </summary>
	[Property] public int InhibitedSkills { get; set; }

	/// <summary>The light it is, once <see cref="Doom3Light.Of"/> has found it.</summary>
	internal Doom3Light Light { get; set; }

	/// <summary>Whether it's hidden on this machine now (the game's fl.hidden, which <c>isHidden</c> reads).</summary>
	public bool IsHidden { get; internal set; }

	/// <summary>
	/// Whether its rigidbody simulates on this machine when it's shown: on the host, unless it's bound (the game's rigid
	/// bodies stand still in their master, see <see cref="Bind"/>) or a pickup that isn't loose. Clients never simulate map props: a loose one is the host's network object, a bound one is moved by
	/// <see cref="Doom3EntitySync"/>. The same rule as <see cref="OnStart"/>'s.
	/// </summary>
	internal bool SimulatesHere => Doom3EntitySync.IsAuthority && !IsBound
		&& (Doom3EntitySync.IsNetworked( GameObject ) || !StaysPut);

	/// <summary>Whether it's a pickup that hangs where it was put, as an idItem does. A weapon that a monster dropped is an idMoveableItem.</summary>
	bool StaysPut => (Components.Get<BaseInventoryItem>() is not null || Components.Get<Doom3Ammo>() is not null) && SpawnClass != "idMoveableItem";

	/// <summary>Whether it's bound to another entity: under it, or kept on a joint of it.</summary>
	internal bool IsBound => Doom3EntitySync.MasterOf( GameObject ) is not null || Components.Get<Doom3JointFollower>() is not null;

	/// <summary>On the host: its removal has been seen to, or its map is going, so nothing is left to do as it's destroyed (see <see cref="Doom3ScriptSystem.Lost"/>).</summary>
	internal bool IsRemovalKnown { get; set; }

	bool startHiddenDone;
	List<string> resolvedTargets;

	ScriptEntity script;

	/// <summary>The entity's GUIs (its <c>gui</c>, <c>gui2</c>, <c>gui3</c> and those its materials name), as they're enabled.</summary>
	public List<Doom3Gui> Guis { get; } = [];

	internal void AddGui( Doom3Gui gui )
	{
		if ( !Guis.Contains( gui ) )
			Guis.Add( gui );
	}

	internal void RemoveGui( Doom3Gui gui ) => Guis.Remove( gui );

	/// <summary>Its GUIs' <c>onTrigger</c> runs, as the game's TriggerGuis (gamex86.dll 0x1001c9a0) does. On the host only.</summary>
	public void TriggerGuis()
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		foreach ( var gui in Guis.ToArray() )
			if ( gui.IsValid() )
				gui.Trigger();
	}

	/// <summary>What scripts see of this entity, made the first time they need it.</summary>
	public ScriptEntity Script => script ??= new ScriptEntity( EntityName ?? GameObject.Name, this );

	/// <summary>What scripts see of it, if they've seen it at all (nothing can be waiting for its signals otherwise).</summary>
	internal ScriptEntity ScriptIfMade => script;

	/// <summary>
	/// The classes that don't start their script object's constructor when they spawn: idActor and what derives from it (idAI,
	/// idAI_Vagary, idPlayer), idWeapon and idTestModel. They have the object from the start all the same (0x100122b0), so
	/// that others' scripts can use it: hell1's seekers tell the guardian of themselves before it first thinks, and it calls
	/// its spawner as soon as it has made it.
	/// </summary>
	/// <remarks>
	/// Their vtable slot 45 (which idEntity::Spawn asks before constructing, 0x10023fe5) is 0x1000e290, returning false,
	/// where every other entity class has idEntity's 0x1001c6c0, returning true (base gamex86.dll).
	/// </remarks>
	static readonly HashSet<string> constructsLater = new( StringComparer.Ordinal ) { "idActor", "idAI", "idAI_Vagary", "idPlayer", "idWeapon", "idTestModel" };

	bool constructed;

	/// <summary>
	/// Give it the script object that its <c>scriptobject</c> spawnArg (its key or its entityDef's) names and start its
	/// constructor, as the end of idEntity::Spawn does (base gamex86.dll 0x10023fe1 to 0x10024030): see
	/// <see cref="ScriptRuntime.Construct"/>. A name that isn't a script object is a fatal error in the game ("Script object
	/// '%s' not found on entity '%s'."); here it's warned of. Once, on the host. Its thread belongs to its map.
	/// </summary>
	internal void ConstructScriptObject()
	{
		if ( constructed || !Doom3EntitySync.IsAuthority || Scene.IsEditor )
			return;
		var name = Doom3EntityEvents.Value( this, "scriptobject" );
		if ( string.IsNullOrWhiteSpace( name ) || Doom3ScriptSystem.Get( Scene ) is not { } system || system.RuntimeFor( this ) is not { } runtime )
			return;
		constructed = true;
		if ( runtime.Program.FindObject( name ) is not { } type )
		{
			Log.Warning( $"Script object '{name}' not found on entity '{EntityName}'." );
			return;
		}
		if ( constructsLater.Contains( SpawnClass ?? "" ) )
			Script.SetObject( type );
		else
			runtime.Construct( Script, type, system.WorldOf( GameObject ) );
	}

	/// <summary>Null as well for one that a client was sent and that doesn't have its properties yet (see <see cref="OnRefresh"/>).</summary>
	internal IdTech4Mount Game => Sandbox.Mounting.Directory.Get( Mount ?? "" ) as IdTech4Mount;

	public string Key( string key ) => Keys?.GetValueOrDefault( key );

	protected override void OnAwake()
	{
		IgnoreKeyCase();
		// What the spawner makes is told apart by its number once it's there; this one came with being made at run time: a
		// prefab's copy, a pasted one or one from the scene's save.
		if ( IsSpawned && Doom3EntitySync.IsAuthority && !Scene.IsEditor && Doom3Spawner.Get( Scene ) is { } spawner )
			Adopt( spawner.NextOwnNumber() );
	}

	/// <summary>On the host: one that no map or script made is known from now on by a number of its own, before anything is told of it.</summary>
	void Adopt( int number )
	{
		Number = number;
		EntityName = $"{SpawnClass}_{Key( "classname" )}_{number}";
	}

	/// <summary>
	/// The game's spawnArgs ignore case ("shaderparm7", "fadeTime" against "fadetime"). The map makes the dictionary so,
	/// but a scene loaded from its saved form (or a network message) gets a plain one back.
	/// </summary>
	void IgnoreKeyCase()
	{
		if ( Keys is not null && Keys.Comparer != StringComparer.OrdinalIgnoreCase )
		{
			var keys = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (key, value) in Keys )
				keys[key] = value;
			Keys = keys;
		}
	}

	/// <summary>
	/// On a client, a network prop refreshed by the host (see <see cref="OnStart"/>): it was made from a create message
	/// with every property at its default, so it's told to the systems again now that it has its name, number and keys.
	/// </summary>
	protected override void OnRefresh()
	{
		IgnoreKeyCase();
		if ( !Active )
			return;
		ApplyStartHidden();
		Doom3ScriptSystem.Get( Scene )?.Register( this );
		Doom3EntitySync.Get( Scene )?.Register( this );
	}

	protected override void OnEnabled()
	{
		// Before the sync system is told of it, which on a client gives it what the host did to it since (shown, say).
		ApplyStartHidden();
		// Disabling it hid it from scripts (OnDisabled); enabled again, it's there again. A removed one is destroyed, never enabled.
		if ( script is not null )
			script.IsRemoved = false;
		Doom3ScriptSystem.Get( Scene )?.Register( this );
		Doom3EntitySync.Get( Scene )?.Register( this );
	}

	protected override void OnDisabled()
	{
		Doom3ScriptSystem.Get( Scene )?.Unregister( this );
		Doom3EntitySync.Get( Scene )?.Unregister( this );
		if ( script is not null )
			script.IsRemoved = true;
	}

	protected override void OnStart()
	{
		// A loose prop that clients build themselves is moved by the host's copy (see Doom3EntitySync). A pickup that's a
		// map entity is one bound to another, which it rides everywhere, as its class (idItem) isn't a moveable one. Here
		// rather than in the map, as the scene it's saved to doesn't keep the flag on a prefab's copy.
		if ( Components.Get<Rigidbody>() is { } body && !Doom3EntitySync.IsNetworked( GameObject ) && (!Doom3EntitySync.IsAuthority || IsBound || StaysPut) )
			body.MotionEnabled = false;
		if ( IsWorld )
			Doom3LevelChange.Get( Scene )?.WorldStarted( this );
		if ( !Doom3EntitySync.IsAuthority )
			return;
		if ( IsWorld )
		{
			RefreshNetworkObjects();
			var saveState = Doom3SaveState.MapStarting( this );
			if ( Doom3ScriptSystem.Get( Scene ) is { } scripts && !Scene.IsEditor )
			{
				// A new map load for clients, before anything of this map is sent to them.
				Doom3EntitySync.Get( Scene )?.MapStarted( this );
				SpawnTime = scripts.EventTime;
				Doom3EntitySync.Get( Scene )?.SpawnTimeSet( this );
			}
			// Players' air is full in a new map (before a load puts the save's back).
			Doom3Air.Get( Scene )?.MapStarted( this );
			// So are the objectives, which are the map's (a load with the map puts the save's back with it).
			Doom3Progression.Get( Scene )?.MapStarted();
			saveState?.Restore();
			// After a load has said which skill, before scripts see the map.
			Doom3SkillFilter.Apply( this, saveState?.MapSkill ?? Doom3Vitals.Skill );
			Doom3FloorDrop.Apply( this );
			Doom3ScriptSystem.Get( Scene )?.StartMap( this );
			Doom3LevelChange.Get( Scene )?.MapStarted( this );
		}
	}

	/// <summary>
	/// For a worldspawn on the host: the map's network objects (loose props and pickups, see MapBuilder.SetNetworkModes)
	/// went to the clients already connected with every component property at its default (no model, number or keys).
	/// They're set by now, so each goes again whole.
	/// </summary>
	/// <remarks>
	/// The engine's MapInstance network-spawns each straight after deserializing it inside a callback batch, which sets
	/// the properties only when the batch ends, and the create message is written at once (sbox-public
	/// MapInstance.LoadMapSceneGameObjects, GameObject.Deserialize, SceneNetworkSystem.NetworkSpawnBroadcast). Clients that
	/// join later get them from the snapshot, which is right already. Only under a MapInstance, whose object holds nothing
	/// but the map.
	/// </remarks>
	void RefreshNetworkObjects()
	{
		if ( !Networking.IsHost || Doom3EntitySync.MapParentOf( GameObject ) is not { } parent || parent.Components.Get<MapInstance>() is null )
			return;
		foreach ( var go in parent.Children.Where( x => x.NetworkMode == NetworkMode.Object && x.Network.Active && !x.IsProxy ).ToArray() )
			go.Network.Refresh();
	}

	protected override void OnDestroy()
	{
		if ( IsWorld )
		{
			Doom3EntitySync.Get( Scene )?.MapGone( this );
			Doom3ScriptSystem.Get( Scene )?.MapGone( this );
			Doom3Spawner.Get( Scene )?.MapGone( this );
			Doom3SaveState.MapGone( this );
		}
		// Not one whose object stays, such as a weapon that a player keeps. One whose map isn't known any more went with it.
		else if ( Number >= 0 && !IsRemovalKnown && Doom3EntitySync.IsAuthority && !Scene.IsEditor && GameObject.IsDestroyed && Doom3ScriptSystem.Get( Scene ) is { } system )
		{
			var world = IsSpawned ? null : system.WorldOf( GameObject );
			if ( IsSpawned ? Doom3Spawner.Get( Scene )?.IsLive( this, out world ) == true : world is not null )
				system.Lost( this, world );
		}
		if ( IsSpawned )
		{
			Doom3Spawner.Get( Scene )?.Gone( this );
			Doom3ScriptSystem.Get( Scene )?.Forget( this );
		}
	}

	/// <summary>Hides it on this machine once, if it starts hidden (see <see cref="StartHidden"/>).</summary>
	internal void ApplyStartHidden()
	{
		if ( !StartHidden || startHiddenDone )
			return;
		startHiddenDone = true;
		Doom3EntityEvents.SetHidden( this, true, starts: true );
	}

	/// <summary>
	/// The names of what it targets that were there when the map spawned, in the order of its keys: what
	/// <c>numTargets</c> counts and <c>getTarget</c> indexes (see <see cref="Doom3ScriptSystem.WasSpawned"/>). Worked out
	/// the first time it's needed, by when every entity of the map has been registered.
	/// </summary>
	public IReadOnlyList<string> ResolvedTargets
	{
		get
		{
			if ( resolvedTargets is not null )
				return resolvedTargets;
			var system = Doom3ScriptSystem.Get( Scene );
			if ( system is null )
				return Targets;
			return resolvedTargets = Targets.Where( system.WasSpawned ).ToList();
		}
	}

	/// <summary>Every entity that it targets and that's still there, in order.</summary>
	public IEnumerable<Doom3Entity> TargetEntities()
	{
		var system = Doom3ScriptSystem.Get( Scene );
		if ( system is null )
			yield break;
		foreach ( var name in ResolvedTargets.ToArray() )
			if ( system.Find( name, GameObject ) is { } target && target.IsValid() )
				yield return target;
	}

	/// <summary>
	/// Activate everything that this targets. From idEntity::ActivateTargets (gamex86.dll 0x1001f100): in the order of its
	/// targets, each is activated at once (ProcessEvent) and its GUIs are triggered. On the host only.
	/// </summary>
	public void ActivateTargets( GameObject activator ) => ActivateTargets( Scene, Targets.ToArray(), activator );

	/// <summary><see cref="ActivateTargets(GameObject)"/> for one that's no longer in the map, by its targets' names.</summary>
	internal static void ActivateTargets( Scene scene, string[] targets, GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		foreach ( var target in targets )
			Activate( scene, target, activator, triggerGuis: true, signal: true );
	}

	/// <summary>
	/// What a trigger does when it goes off: activate its targets, then run its script, as idTrigger_Multi's TriggerAction
	/// (gamex86.dll 0x1009db50), idTrigger_EntityName's (0x1009e220) and idTrigger_Count's (0x1009cc70) do. On the host
	/// only.
	/// </summary>
	public void Fire( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		ActivateTargets( activator );
		CallScript();
	}

	/// <summary>
	/// Remove the entity, on the host, and have clients remove theirs. As ~idEntity does (base gamex86.dll 0x1002f0d0): its
	/// object's destructor runs at once and its object is freed (0x1002f189, see <see cref="ScriptRuntime.Destruct"/>), then
	/// <c>SIG_REMOVED</c> is raised (0x1002f1cd), then what's bound to it goes too, then it's gone. Threads running its
	/// methods aren't ended (the game doesn't; the probe's went on with its fields at 0), but scripts find nothing by it from
	/// now on.
	/// </summary>
	public void Remove()
	{
		if ( !Doom3EntitySync.IsAuthority || !this.IsValid() )
			return;
		EndInMap( Scene, Doom3ScriptSystem.Get( Scene )?.WorldOf( GameObject ) );
		Doom3Navigation.Get( Scene )?.Changed( GameObject );
		GameObject.Destroy();
	}

	/// <summary>
	/// What <see cref="Remove"/> does, for one that's destroyed already (see <see cref="Doom3ScriptSystem.Lost"/>). Its
	/// destructor finds the script object as it was (a sentry's removes its light), but events on the entity give nothing.
	/// </summary>
	/// <param name="scene">The scene it was in.</param>
	/// <param name="world">The worldspawn of its map, or null for none.</param>
	internal void RemoveDestroyed( Scene scene, Doom3Entity world )
	{
		if ( script is not null )
			(script.Handler, script.IsRemoved) = (new Destroyed(), false);
		EndInMap( scene, world );
		if ( script is not null )
			script.IsRemoved = true;
	}

	/// <summary>Answers every event with nothing.</summary>
	sealed class Destroyed : IScriptEventHandler
	{
		bool IScriptEventHandler.TryCall( ref ScriptCall call ) => true;
	}

	/// <summary>All of its removal but destroying its object.</summary>
	void EndInMap( Scene scene, Doom3Entity world )
	{
		var system = Doom3ScriptSystem.Get( scene );
		if ( script is not null && system?.ExistingRuntimeFor( this ) is { } runtime )
		{
			runtime.Destruct( script, world );
			runtime.Signal( script, Doom3Signal.Removed );
			script.IsRemoved = true;
			// Threads running its methods carry on, as the game's do (dhewm3: a removed entity's loop
			// ran to its end, its fields reading 0), and events on it give nothing (ScriptRuntime.CallEvent). Its handler, this
			// component, is let go so they don't keep the destroyed GameObject's components reachable until they end.
			script.Handler = null;
		}
		RemoveBound( scene, system );
		Doom3EntitySync.Get( scene )?.Removed( this );
	}

	/// <summary>
	/// What's bound to it directly is unbound, and its own removal posted for now (RemoveBinds, 0x1001e260), so it goes in the
	/// same frame once the threads that are due have run, and what's bound to that after it. A dhewm3 probe had the same
	/// order: the master, its children as they were bound, then their children, each with its destructor and its signal.
	/// </summary>
	void RemoveBound( Scene scene, Doom3ScriptSystem system )
	{
		// Not a map's own object, which everything in the map is under without being bound to it.
		if ( IsWorld )
			return;
		// What was under one that's destroyed already went with it.
		var under = this.IsValid() ? GameObject.Components.GetAll<Doom3Entity>( FindMode.EverythingInDescendants ) : [];
		foreach ( var bound in under.Where( x => x.Number >= 0 && Doom3EntitySync.MasterOf( x.GameObject ) == this )
			.Concat( Doom3Actors.Get( scene )?.FollowersOf( this ).Select( x => x.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) ).Where( x => x.IsValid() ) ?? [] ).ToArray() )
		{
			bound.Unbind();
			if ( system?.ExistingRuntimeFor( bound ) is { } runtime )
				runtime.RunLater( bound.Script, Doom3PostedEvents.ImmediateRemove, system.WorldOf( bound.GameObject ) );
			else
				bound.Remove();
		}
	}

	/// <summary>
	/// Moves with a master from now on, staying where it is. Its physics stands still meanwhile: in dhewm3 a barrel that
	/// alphalabs3's crane holds is at rest with no contacts, at the same place in the crane all the way. Being hit still
	/// hurts it (the held barrel exploded).
	/// </summary>
	/// <param name="master">What it's bound to.</param>
	/// <param name="joint">The joint of the master's that it's kept on, for a master that's an actor.</param>
	internal void Bind( Doom3Entity master, string joint = null )
	{
		// Before it moves, as its light's place on it is read from where its keys put it.
		Doom3Light.Of( this )?.Follow();
		Doom3EntitySync.Get( Scene )?.Rebinding( this, true );
		if ( Doom3JointFollower.IsFor( this, master ) )
		{
			if ( Doom3EntitySync.MasterOf( GameObject ) is not null )
				GameObject.SetParent( Doom3EntitySync.MapParentOf( GameObject ), true );
			(Components.Get<Doom3JointFollower>() ?? AddComponent<Doom3JointFollower>()).Bind( master, joint );
		}
		else
		{
			Components.Get<Doom3JointFollower>()?.Destroy();
			GameObject.SetParent( master.GameObject, true );
		}
		if ( Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is { } body )
			body.MotionEnabled = false;
	}

	/// <summary>Let go of its master, staying where it is (Unbind, 0x1001e100).</summary>
	internal void Unbind()
	{
		Components.Get<Doom3BindPosition>()?.Destroy();
		LetGo();
	}

	/// <summary><see cref="Unbind"/>, but for its <see cref="Doom3BindPosition"/>.</summary>
	internal void LetGo()
	{
		var go = GameObject;
		var follower = Components.Get<Doom3JointFollower>();
		bool wasBound = IsBound;
		// Back under the map's own parent (the MapInstance's object, or the scene), and kept out of the network
		// snapshot: as a root object of its own it would otherwise be sent to clients that join, which have their own
		// copy of it already (mc_underground's bridge floor pieces, unbound by its script, were doubled on a late
		// joiner).
		if ( !Doom3EntitySync.IsNetworked( go ) )
			go.NetworkMode = NetworkMode.Never;
		// And out of the saved scene, where its master's flag kept it until now: a Sandbox save would put a copy of it
		// beside the one that the map loads with. Only a map's entities, as a player's own objects are saved.
		if ( Number >= 0 )
			go.Flags |= GameObjectFlags.NotSaved;
		go.SetParent( Doom3EntitySync.MapParentOf( go ), true );
		if ( !wasBound )
			return;
		Doom3EntitySync.Get( Scene )?.Rebinding( this, false );
		follower?.Destroy();
		// Its physics goes on: the crane's barrel falls at once.
		if ( Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is { } body && SimulatesHere && !IsHidden )
		{
			body.MotionEnabled = true;
			body.Sleeping = false;
		}
	}

	/// <summary>
	/// Whether an object is gone as far as the game is concerned: destroyed, or under something that is. The engine keeps a
	/// destroyed object until the end of its frame, which can be a few game frames on, and marks only the object itself.
	/// </summary>
	internal static bool IsGone( GameObject go )
	{
		if ( !go.IsValid() )
			return true;
		for ( ; go is not null; go = go.Parent )
			if ( go.IsDestroyed )
				return true;
		return false;
	}

	/// <summary>
	/// Run the script function that the <c>call</c> key names, as triggers do once they've activated their targets
	/// (idTrigger::CallScript, gamex86.dll 0x1009c8c0: a new thread with no self, DelayedStart( 0 ), 0x10140e90, so it runs
	/// when the frame's events are serviced, not inside the trigger). On the host only, where scripts run.
	/// </summary>
	public void CallScript()
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		if ( Key( "call" ) is { Length: > 0 } function )
			Doom3ScriptSystem.Get( Scene )?.Call( this, function, "call" );
	}

	/// <summary>
	/// Do what being activated does to this entity. On the host only. Besides its components' own (doors, triggers,
	/// targets...), from base gamex86.dll:
	/// <list type="bullet">
	/// <item>idStaticEntity (0x10052fd0): one with a <c>hide</c> key (any value) is shown if it's hidden and hidden if it's
	/// not; then its shader parms 4, 5 and 7 change (see <see cref="Doom3ShaderParms.StaticActivated"/>).</item>
	/// <item>idLight (0x1004eda0): see <see cref="Doom3Light.Activate"/>.</item>
	/// <item>idMoveable and idBarrel (0x1005a4a0): shown, its physics woken (<c>notPushable</c> only keeps later impacts
	/// from it) and given its <c>init_velocity</c> and <c>init_avelocity</c>, each after its <c>...Delay</c> in seconds if
	/// that's set. The way it takes with <c>curve_Nurbs</c> (0x10059e60) isn't done.</item>
	/// <item>idAFEntity_Generic and idAFEntity_WithAttachedHead (0x100076c0): shown. The game then throws them by the same
	/// keys, but here they're scenery (<see cref="PlacedFigure"/>).</item>
	/// </list>
	/// </summary>
	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		switch ( SpawnClass )
		{
			case "idStaticEntity":
				if ( Keys.ContainsKey( "hide" ) )
					Doom3EntitySync.Hide( this, !IsHidden );
				Doom3ShaderParms.For( this )?.StaticActivated();
				break;
			case "idLight":
				Doom3Light.Of( this )?.Activate( activator );
				break;
			case "idMoveable" or "idBarrel":
				Doom3EntitySync.Hide( this, false );
				if ( WakeBody() is not null )
				{
					Launch( "init_velocity", Doom3PostedEvents.SetLinearVelocity );
					Launch( "init_avelocity", Doom3PostedEvents.SetAngularVelocity );
				}
				break;
			case "idAFEntity_Generic" or "idAFEntity_WithAttachedHead":
				Doom3EntitySync.Hide( this, false );
				break;
			// idExplodingBarrel (0x100577f0): killed, by the activator.
			case "idExplodingBarrel":
				Components.Get<Doom3Damageable>()?.Activated( activator );
				break;
		}
		// Its own, not those of entities bound to it, which are its children here (GetAll looks in descendants by default:
		// activating func_door_161 activated an fx a script had bound to it, which the game doesn't).
		foreach ( var activatable in Components.GetAll<IDoom3Activatable>().ToArray() )
			if ( activatable is not Component c || c.Components.GetInAncestorsOrSelf<Doom3Entity>() == this )
				activatable.Activate( activator );
	}

	/// <summary>One of a moveable's velocities for when it's activated, now or after the key's delay.</summary>
	void Launch( string key, string name )
	{
		var velocity = Doom3EntityEvents.Vector( Doom3EntityEvents.Value( this, key ) );
		float delay = Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( this, $"{key}Delay" ), false );
		if ( delay == 0 )
			Doom3PostedEvents.Run( this, name, velocity );
		else
			Doom3ScriptSystem.Get( Scene )?.Post( this, delay, name, velocity );
	}

	/// <summary>Has its body move (see <see cref="Doom3Damageable.StartsStill"/>) and wakes it. Gives the body, or null if it has none.</summary>
	Rigidbody WakeBody()
	{
		if ( Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is not { } body )
			return null;
		Components.Get<Doom3Damageable>( FindMode.EverythingInSelf )?.LetMove( body );
		body.Sleeping = false;
		return body;
	}

	/// <summary>Wakes its physics and gives it a velocity (idEntity's event, 0x1001cac0, and see <see cref="Activate(GameObject)"/>).</summary>
	internal void SetLinearVelocity( Vector3 velocity )
	{
		if ( WakeBody() is { } body )
			body.Velocity = velocity;
	}

	/// <summary>The same for how it spins, in radians a second (0x1001cb00).</summary>
	internal void SetAngularVelocity( Vector3 velocity )
	{
		if ( WakeBody() is { } body )
			body.AngularVelocity = velocity;
	}

	/// <summary>
	/// Activate every entity with a name, and trigger their GUIs if asked. With <paramref name="signal"/>, <c>SIG_TRIGGER</c> is
	/// raised on each first, as ActivateTargets does (base gamex86.dll 0x1001f17b, before ProcessEvent( EV_Activate )). On the
	/// host only.
	/// </summary>
	public static void Activate( Scene scene, string name, GameObject activator, bool triggerGuis = false, bool signal = false )
	{
		if ( scene is null || string.IsNullOrEmpty( name ) || !Doom3EntitySync.IsAuthority )
			return;
		using var profile = ScopeActivateByName.Start();
		// From the script system's name index; a list of its own per call, as activating one can activate others by name.
		var found = activateLists.Count > 0 ? activateLists.Pop() : [];
		try
		{
			if ( Doom3ScriptSystem.Get( scene ) is { } system )
				system.AllNamed( name, found );
			else
				found.AddRange( scene.GetAllComponents<Doom3Entity>().Where( x => string.Equals( x.EntityName, name, StringComparison.OrdinalIgnoreCase ) ) );
			foreach ( var entity in found )
			{
				if ( !entity.IsValid() )
					continue;
				if ( signal )
					Doom3Signal.Raise( entity, Doom3Signal.Trigger );
				entity.Activate( activator );
				if ( triggerGuis )
					entity.TriggerGuis();
			}
		}
		finally
		{
			found.Clear();
			activateLists.Push( found );
		}
	}

	/// <summary>Lists for <see cref="Activate(Scene, string, GameObject, bool, bool)"/>, kept for the next call.</summary>
	static readonly Stack<List<Doom3Entity>> activateLists = new();

	static readonly Sandbox.Diagnostics.ProfileScope ScopeActivateByName = new( "Doom3Entity.ActivateByName" );

	/// <summary>The player that a collider belongs to, if any.</summary>
	public static PlayerController PlayerOf( Collider other ) =>
		other.IsValid() ? other.GameObject.Components.GetInAncestorsOrSelf<PlayerController>() : null;

	/// <summary>The player that a game object belongs to, if any.</summary>
	public static PlayerController PlayerOf( GameObject other ) =>
		other.IsValid() ? other.Components.GetInAncestorsOrSelf<PlayerController>() : null;

	/// <summary>
	/// A monster's or a character's, the only one of its components that answers scripts. Those ask it things in every frame,
	/// where going through a list of the components would make garbage.
	/// </summary>
	IDoom3ScriptEvents Actor => Components.Get<Doom3Actor>( FindMode.EverythingInSelf );

	bool IScriptEventHandler.TryCall( ref ScriptCall call )
	{
		if ( Actor is { } actor )
		{
			if ( actor.OnScriptEvent( ref call ) )
				return true;
		}
		else
			foreach ( var handler in Components.GetAll<IDoom3ScriptEvents>( FindMode.EverythingInSelf ) )
				if ( handler.OnScriptEvent( ref call ) )
					return true;
		if ( Doom3Gui.EntityEvent( this, ref call ) )
			return true;
		return Doom3EntityEvents.TryCall( this, ref call );
	}

	// ---- The messages of Doom3EntitySync. They're static, as no map object is a network object, and here because an
	// RPC needs a type that the TypeLibrary knows, which a component is.

	/// <summary>A client asks the host for everything that happened in the map before it joined.</summary>
	[Rpc.Host]
	internal static void RequestSync()
	{
		if ( Rpc.Caller is { } caller && Sandbox.Game.ActiveScene is { } scene )
			Doom3EntitySync.Get( scene )?.SendState( caller );
	}

	/// <summary>A client has built the host's map of a load, and its player, if it has one, is in it (see <see cref="Doom3LevelChange.IsComing"/>).</summary>
	[Rpc.Host]
	internal static void ClientArrived( int load, bool hasPlayer, Vector3 at )
	{
		if ( Rpc.Caller is { } caller && Sandbox.Game.ActiveScene is { } scene )
			Doom3LevelChange.Get( scene )?.ClientArrived( caller, load, hasPlayer ? at : null );
	}

	/// <summary>What changed on the host, or the whole state for one client (see <see cref="Doom3EntitySync"/> for the layout).</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void ReceiveSync( byte[] data )
	{
		if ( Networking.IsHost || data is null )
			return;
		if ( Sandbox.Game.ActiveScene is { } scene )
			Doom3EntitySync.Get( scene )?.Receive( data );
	}

	/// <summary>Every machine puts its own players at a place of the map (<see cref="Doom3PlayerTeleport"/>).</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void MovePlayers( Vector3 place, float yaw )
	{
		if ( Sandbox.Game.ActiveScene is { } scene )
			Doom3LevelChange.Get( scene )?.MovePlayers( place, yaw );
	}

	string IScriptEventHandler.Kind => string.IsNullOrEmpty( SpawnClass ) ? Key( "classname" ) ?? "?" : SpawnClass;

	bool IScriptEventHandler.IsBusy => Actor is { } actor ? actor.IsScriptBusy : Components.GetAll<IDoom3ScriptEvents>( FindMode.EverythingInSelf ).Any( x => x.IsScriptBusy );

	bool IScriptEventHandler.StartWaiting()
	{
		bool wait = false;
		foreach ( var handler in Components.GetAll<IDoom3ScriptEvents>( FindMode.EverythingInSelf ) )
			wait |= handler.StartScriptWait();
		return wait;
	}
}
