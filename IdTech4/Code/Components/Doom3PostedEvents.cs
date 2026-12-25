using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// What entities do later, as the game's posted events: an event's name, who it's for, when, and at most one argument.
/// They're data rather than closures so that a save can hold them (<see cref="Write"/>, <see cref="Restore"/>).
/// </summary>
/// <remarks>
/// The names are the game's own (their idEventDefs are in base gamex86.dll). What an event needs from the moment it was
/// posted is its argument, anything else is looked up when it runs. Two differ from the game's in their argument:
/// <c>levelTrigger</c> has the trigger's name here, and <c>&lt;immediateremove&gt;</c> can have a list of entities to
/// remove first (idTarget_Remove, where the game posts one event to each target and one to itself).
/// </remarks>
sealed class Doom3PostedEvents
{
	public const string ActivateSelf = "activate";
	public const string ActivateTargets = "activateTargets";
	public const string AnimationDone = "<AnimDone>";
	public const string Explode = "<explode>";
	public const string GotoFloor = "gotoFloor";
	public const string ImmediateRemove = "<immediateremove>";
	public const string InitGuiTargets = "<initguitargets>";
	public const string Kill = "<kill>";
	public const string LevelTrigger = "levelTrigger";
	public const string PostArrival = "postArrival";
	public const string SetAngularVelocity = "setAngularVelocity";
	public const string SetLinearVelocity = "setLinearVelocity";
	/// <summary>
	/// The mount's own: the player start's targets, activated by the local player (the game posts <c>activateTargets</c> to
	/// the spot with the player, 0x100787a6). As that's in the player's spawn, it waits for the host's player, who may not
	/// be there yet as the map starts (<see cref="Doom3ScriptSystem.ActivateStart"/>).
	/// </summary>
	public const string StartTargets = "<startTargets>";
	/// <summary>The end of a cutscene's camera, which the game finds in the camera's Think instead.</summary>
	public const string StopCamera = "stop";
	public const string Timer = "<timer>";
	public const string TriggerAction = "<triggerAction>";

	/// <summary>What an event does on one kind of component, and how to find that component on an entity.</summary>
	sealed class Handler
	{
		public Func<Doom3Entity, Component> Find;
		/// <summary>Runs it, or returns false if the component isn't of this kind.</summary>
		public Func<Component, object, bool> TryRun;
	}

	static Handler On<T>( Action<T, object> run ) where T : Component => new()
	{
		Find = entity => entity.Components.Get<T>( FindMode.EverythingInSelf ),
		TryRun = ( owner, argument ) =>
		{
			if ( owner is not T component )
				return false;
			run( component, argument );
			return true;
		}
	};

	/// <summary>Every event there is. One that isn't here is an error, when it runs and when it's put back from a save.</summary>
	static readonly Dictionary<string, Handler[]> handlers = new( StringComparer.Ordinal )
	{
		[ActivateSelf] = [On<Doom3Entity>( ( entity, _ ) => entity.Activate( entity.GameObject ) )],
		[AnimationDone] = [On<Doom3Animated>( ( animated, place ) => animated.Done( (int)place ) )],
		[ActivateTargets] = [On<Doom3Entity>( ( entity, activator ) => entity.ActivateTargets( (GameObject)activator ) )],
		[Explode] = [On<Doom3Damageable>( ( barrel, _ ) => barrel.ExplodeEvent() )],
		[GotoFloor] = [On<Doom3Elevator>( ( elevator, floor ) => elevator.GotoFloor( (int)floor ) )],
		[ImmediateRemove] = [On<Doom3Entity>( ( entity, first ) =>
		{
			foreach ( var other in (Doom3Entity[])first ?? [] )
				if ( other.IsValid() )
					other.Remove();
			entity.Remove();
		} )],
		[InitGuiTargets] = [On<Doom3Elevator>( ( elevator, _ ) => elevator.InitGuiTargets() )],
		[Kill] = [On<Doom3Actor>( ( actor, _ ) => actor.Kill() )],
		[LevelTrigger] = [On<Doom3Entity>( ( world, trigger ) =>
		{
			if ( Doom3ScriptSystem.Get( world.Scene ) is { } scripts )
				scripts.Find( (string)trigger, world.GameObject )?.Activate( scripts.LocalPlayer );
		} )],
		[PostArrival] = [On<Doom3Elevator>( ( elevator, _ ) => elevator.PostArrival() )],
		[Doom3RadioChatter.ResetRadioHud] = [On<Doom3RadioChatter>( ( radio, player ) => radio.Reset( (GameObject)player ) )],
		[StartTargets] = [On<Doom3Entity>( ( start, _ ) => Doom3ScriptSystem.Get( start.Scene )?.ActivateStart( start ) )],
		[SetAngularVelocity] = [On<Doom3Entity>( ( entity, velocity ) => entity.SetAngularVelocity( (Vector3)velocity ) )],
		[SetLinearVelocity] = [On<Doom3Entity>( ( entity, velocity ) => entity.SetLinearVelocity( (Vector3)velocity ) )],
		[StopCamera] = [On<Doom3CameraAnim>( ( camera, activator ) => camera.Stop( (GameObject)activator ) )],
		[Timer] = [On<Doom3TimerTrigger>( ( trigger, _ ) => trigger.Timer() ), On<Doom3Speaker>( ( speaker, _ ) => speaker.Timer() )],
		[TriggerAction] =
		[
			On<Doom3Trigger>( ( trigger, activator ) => trigger.TriggerAction( (GameObject)activator ) ),
			On<Doom3CountTrigger>( ( trigger, activator ) => trigger.TriggerAction( (GameObject)activator ) )
		],
	};

	/// <summary>
	/// The player who was the activator of an event that a load brought, by SteamID. Looked up when the event runs: the
	/// host's player is there by then, and a client's is a new one, which comes after the map has been put back.
	/// </summary>
	sealed record SavedPlayer( long Id )
	{
		public GameObject Find( Scene scene ) => Doom3SaveState.Players( scene ).FirstOrDefault( x => x.Id == Id ).Player?.GameObject;
	}

	sealed class Posted
	{
		/// <summary>The game time it's due at, in milliseconds.</summary>
		public int Due;
		/// <summary>Its place among those due at the same time.</summary>
		public long Order;
		public Component Owner;
		public string Event;
		/// <summary>An int, a string, a <see cref="Vector3"/>, an activator's <see cref="GameObject"/>, a <see cref="SavedPlayer"/>, a <see cref="Doom3Entity"/> array, or null.</summary>
		public object Argument;
	}

	readonly List<Posted> events = [];
	long count;

	public int Count => events.Count;

	public void Add( int due, Component owner, string name, object argument ) =>
		events.Add( new Posted { Due = due, Order = count++, Owner = owner, Event = name, Argument = argument } );

	/// <summary>Drops an owner's events of a name, as the game's CancelEvents.</summary>
	public void Cancel( Component owner, string name ) => events.RemoveAll( x => x.Owner == owner && x.Event == name );

	/// <summary>Drops the events whose owner is gone.</summary>
	public void DropGone() => events.RemoveAll( x => !x.Owner.IsValid() );

	/// <summary>Runs what's due, earliest first, including what that posts for now.</summary>
	public void Service( int now )
	{
		while ( events.Count > 0 )
		{
			Posted next = null;
			foreach ( var p in events )
				if ( p.Due <= now && (next is null || p.Due < next.Due || p.Due == next.Due && p.Order < next.Order) )
					next = p;
			if ( next is null )
				return;
			events.Remove( next );
			// The game cancels a removed entity's events.
			if ( !next.Owner.IsValid() || Doom3Entity.IsGone( next.Owner.GameObject ) )
				continue;
			try
			{
				// One who isn't there counts as none, as an activator does who left before the event.
				Run( next.Owner, next.Event, next.Argument is SavedPlayer player ? player.Find( next.Owner.Scene ) : next.Argument );
			}
			catch ( Exception ex )
			{
				Log.Warning( $"Doom 3: an entity's posted event {next.Event} failed: {ex.Message}" );
			}
		}
	}

	/// <summary>Runs an event now.</summary>
	public static void Run( Component owner, string name, object argument )
	{
		foreach ( var handler in HandlersOf( name ) )
			if ( handler.TryRun( owner, argument ) )
				return;
		throw new InvalidOperationException( $"{owner.GetType().Name} has no event {name}" );
	}

	/// <summary>Whether there's an event of a name.</summary>
	public static bool Knows( string name ) => handlers.ContainsKey( name ?? "" );

	static Handler[] HandlersOf( string name ) =>
		handlers.GetValueOrDefault( name ?? "" ) ?? throw new InvalidOperationException( $"there's no event called \"{name}\"" );

	/// <summary>
	/// A map's pending events in the order they'll run, for a save. Each has its due time (game time in milliseconds), its
	/// entity's number, its name, and its argument under a key that says what it is.
	/// </summary>
	public JsonArray Write( Doom3Entity world )
	{
		var list = new JsonArray();
		foreach ( var p in events.OrderBy( x => x.Due ).ThenBy( x => x.Order ) )
		{
			if ( !p.Owner.IsValid() || Doom3Entity.IsGone( p.Owner.GameObject ) || EntityOf( p.Owner.GameObject ) is not { } entity || !IsIn( world, entity ) )
				continue;
			if ( entity.Number < 0 )
			{
				Log.Warning( $"Doom 3: {entity.EntityName}'s event {p.Event} can't be saved: the entity has no number" );
				continue;
			}
			var saved = new JsonObject { ["due"] = p.Due, ["entity"] = entity.Number, ["event"] = p.Event };
			WriteArgument( saved, p.Argument );
			list.Add( (JsonNode)saved );
		}
		return list;
	}

	/// <summary>
	/// Puts a map's events back as <see cref="Write"/> gave them, in place of those the map has now. Due times are kept as
	/// they are, so the game clock has to be the save's. Throws if one can't be put back, and then nothing has changed.
	/// </summary>
	public void Restore( Doom3Entity world, JsonArray list ) => Prepare( world, list )();

	/// <summary>The first half of <see cref="Restore"/>: throws if the events can't be put back, else gives what puts them back, which can't fail.</summary>
	public Action Prepare( Doom3Entity world, JsonArray list )
	{
		var entities = new Dictionary<int, Doom3Entity>();
		foreach ( var entity in world.Scene.Components.GetAll<Doom3Entity>( FindMode.EverythingInSelfAndDescendants ) )
			if ( entity.Number >= 0 && IsIn( world, entity ) )
				entities[entity.Number] = entity;
		var read = new List<Posted>();
		foreach ( var node in list )
		{
			var name = (string)node["event"];
			int number = (int)node["entity"];
			var found = HandlersOf( name );
			if ( !entities.TryGetValue( number, out var entity ) )
				throw new InvalidOperationException( $"event {name} is for entity {number}, which isn't there" );
			var owner = found.Select( x => x.Find( entity ) ).FirstOrDefault( x => x is not null )
				?? throw new InvalidOperationException( $"entity {number} ({entity.EntityName}) has no event {name}" );
			read.Add( new Posted { Due = (int)node["due"], Owner = owner, Event = name, Argument = ReadArgument( node, entities ) } );
		}
		return () =>
		{
			events.RemoveAll( x => !x.Owner.IsValid() || IsIn( world, EntityOf( x.Owner.GameObject ) ) );
			foreach ( var p in read )
			{
				p.Order = count++;
				events.Add( p );
			}
		};
	}

	static Doom3Entity EntityOf( GameObject go ) => go.Components.Get<Doom3Entity>( FindMode.EverythingInSelf );

	static bool IsIn( Doom3Entity world, Doom3Entity entity ) =>
		entity is not null && !Doom3Spawner.IsOwn( entity ) && Doom3ScriptSystem.Get( world.Scene )?.WorldOf( entity.GameObject ) == world;

	static void WriteArgument( JsonObject saved, object argument )
	{
		switch ( argument )
		{
			case null:
				break;
			case int number:
				saved["int"] = number;
				break;
			case string text:
				saved["string"] = text;
				break;
			case Vector3 v:
				saved["vector"] = new JsonArray( v.x, v.y, v.z );
				break;
			case Doom3Entity[] entities:
				saved["entities"] = new JsonArray( entities.Where( x => x.IsValid() && !Doom3Entity.IsGone( x.GameObject ) && x.Number >= 0 ).Select( x => (JsonNode)x.Number ).ToArray() );
				break;
			case SavedPlayer player:
				saved["player"] = player.Id;
				break;
			case GameObject activator:
				// One that's gone counts as none, as it does for what it activates.
				if ( Doom3Entity.IsGone( activator ) )
					break;
				if ( EntityOf( activator ) is { Number: >= 0 } entity )
					saved["activator"] = entity.Number;
				else if ( activator.Components.GetInAncestorsOrSelf<PlayerController>() is { } controller
					&& Doom3SaveState.Players( controller.Scene ).FirstOrDefault( x => x.Player == controller ) is { Player: not null } known )
					saved["player"] = known.Id;
				else
					Log.Warning( $"Doom 3: {activator.Name}, the activator of a pending {saved["event"]}, can't be saved" );
				break;
			default:
				throw new InvalidOperationException( $"event {saved["event"]}: a {argument.GetType().Name} can't be saved" );
		}
	}

	static object ReadArgument( JsonNode saved, Dictionary<int, Doom3Entity> entities )
	{
		if ( saved["int"] is { } number )
			return (int)number;
		if ( saved["string"] is { } text )
			return (string)text;
		if ( saved["vector"] is JsonArray v )
			return new Vector3( (float)v[0], (float)v[1], (float)v[2] );
		if ( saved["entities"] is JsonArray list )
			return list.Select( x => entities.GetValueOrDefault( (int)x ) ).Where( x => x is not null ).ToArray();
		if ( saved["activator"] is { } activator )
			return entities.GetValueOrDefault( (int)activator )?.GameObject;
		if ( saved["player"] is { } id )
			return new SavedPlayer( (long)id );
		return null;
	}
}
