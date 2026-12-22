using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// What a save keeps of the mount's own state. A mount can't write to Sandbox's save file, but Sandbox saves every
/// component on the MapInstance's object, so the host puts this one there while a Doom 3 map is loaded. Its one hidden
/// property reads as the state of that moment; set by a load, it holds the state until the map has started.
/// </summary>
/// <remarks>
/// <para>
/// Sandbox sets the property while it makes the scene, seconds before the map's worldspawn starts, so the text waits here.
/// When the map a save was made on is loaded already and the MapInstance's JSON is the same as the saved one, Sandbox keeps
/// the map and sets nothing. The text therefore never reads the same twice (a new Guid each time), which makes every load
/// of a Doom 3 map a full one: the saved map from its beginning, then this state.
/// </para>
/// <para>
/// The text is a line "doom3-save version guid" and a JSON object under it: <c>map</c>, the MapInstance's path;
/// <c>arriving</c>, true if it was saved during a level change, when the map named is the one players were on their way to;
/// and <c>parts</c>, each with a name and read on its own, so one that can't be read doesn't lose the others and later
/// versions can add theirs. A new part doesn't need a new version: one that isn't known is skipped. Values are absolute
/// (an amount of ammo, not what to add), so restoring twice does no harm.
/// </para>
/// <para>
/// Parts: <c>session</c> (<see cref="Doom3Progression"/>'s store and <see cref="Doom3LevelChange"/>'s level triggers) and
/// <c>players</c>, by SteamID. Sandbox gives players their weapons itself, new ones, so clips, ammo, the weapon in hand,
/// the soul cube's health and powers come from here. dhewm3 has all of these as they were after <c>loadgame</c>, powerups
/// with the time they had left (mc_underground and Resurrection of Evil's erebus1). The map itself starts from
/// its beginning, unless there's a <c>map</c> too (see <see cref="SavesMap"/>).
/// </para>
/// </remarks>
[Title( "Doom 3 Save State" ), Hide]
public sealed partial class Doom3SaveState : Component
{
	const string Header = "doom3-save";
	const int Version = 1;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeRestore = new( "Doom3SaveState.Restore" );

	/// <summary>What a load brought, until its map has started, or is as it was. A save made until then has this again.</summary>
	JsonObject waiting;

	/// <summary>
	/// Saved players who haven't got theirs back yet, by SteamID. One who isn't there when the save is loaded stays here,
	/// and in what's saved next, until they join.
	/// </summary>
	readonly Dictionary<long, JsonObject> waitingPlayers = [];

	/// <summary>When each of those was first seen with a player of their own.</summary>
	readonly Dictionary<long, TimeSince> seen = [];
	TimeUntil nextLook;

	/// <summary>How long to wait for Sandbox to give a player their weapons before giving what's missing, in seconds.</summary>
	const float WeaponsTime = 1;

	/// <summary>How often to look for players who haven't got theirs yet, in seconds.</summary>
	const float LookTime = 0.1f;

	Doom3Entity world;

	/// <summary>With a saved state waiting: since when the MapInstance has had a map that isn't a Doom 3 one.</summary>
	RealTimeSince? otherMapSince;

	bool failed;

	/// <summary>Whether writing the state has failed and said so: it says so once only.</summary>
	internal bool HasFailed => failed;

	/// <summary>Whether the state written last had a <c>map</c> part.</summary>
	internal bool WroteMap { get; private set; }

	MapInstance Instance => Components.Get<MapInstance>( FindMode.EverythingInSelf );

	/// <summary>The state as text (see the class). Reading it changes nothing in the game.</summary>
	[Property, Hide]
	public string State
	{
		get
		{
			try
			{
				return $"{Header} {Version} {Guid.NewGuid()}\n{(waiting ?? Write()).ToJsonString()}";
			}
			catch ( Exception ex )
			{
				// A save must go through whatever happens here.
				if ( !failed )
					Log.Warning( $"Doom 3: can't write the state of {Instance?.MapName} for a save: {ex.Message}" );
				failed = true;
				return $"{Header} {Version} {Guid.NewGuid()}\n{{}}";
			}
		}
		set
		{
			// A load doesn't bring the flag back, and the map starts seconds later: a client let in before that would be sent this.
			Flags |= ComponentFlags.NotNetworked;
			waiting = Parse( value );
			HoldMap();
		}
	}

	static JsonObject Parse( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) )
			return null;
		int end = text.IndexOf( '\n' );
		var header = (end < 0 ? text : text[..end]).Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		if ( end < 0 || header.Length < 2 || header[0] != Header || !int.TryParse( header[1], out int version ) )
		{
			Log.Warning( "Doom 3: the save's state isn't in a format this version of the mount knows, so it's ignored" );
			return null;
		}
		if ( version != Version )
		{
			Log.Warning( $"Doom 3: the save's state has format {version} and this version of the mount reads {Version}, so it's ignored" );
			return null;
		}
		try
		{
			return JsonNode.Parse( text[(end + 1)..] ) as JsonObject;
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: the save's state can't be read, so it's ignored: {ex.Message}" );
			return null;
		}
	}

	JsonObject Write()
	{
		var parts = new JsonObject();
		void Part( string name, Func<JsonNode> write )
		{
			try
			{
				if ( write() is { } part )
					parts[name] = part;
			}
			catch ( Exception ex )
			{
				if ( !failed )
					Log.Warning( $"Doom 3: can't write \"{name}\" for a save: {ex.Message}" );
				failed = true;
			}
		}
		bool arriving = Doom3LevelChange.Get( Scene ) is { IsChanging: true };
		Part( "session", WriteSession );
		Part( "players", () => WritePlayers( arriving ) );
		if ( !arriving )
			Part( "map", WriteMap );
		WroteMap = parts.ContainsKey( "map" );
		return new JsonObject { ["map"] = Instance?.MapName, ["arriving"] = arriving, ["parts"] = parts };
	}

	/// <summary>
	/// On the host, as a map's worldspawn starts and before clients are told of it: its MapInstance has this component from
	/// now on, with the state that a load brought, if it's of this map.
	/// </summary>
	internal static Doom3SaveState MapStarting( Doom3Entity world )
	{
		if ( world.Scene.IsEditor || world.Components.Get<MapInstance>( FindMode.EverythingInAncestors ) is not { } instance )
			return null;
		Doom3LevelChange.Get( world.Scene )?.ForgetLost();
		world.Game?.LoadMapScenes();
		var state = instance.GameObject.GetOrAddComponent<Doom3SaveState>();
		// Only the host's: clients get what's in it as they get everything else of the game's.
		state.Flags |= ComponentFlags.NotNetworked;
		state.world = world;
		state.MapSkill = Doom3Vitals.Skill;
		if ( state.waiting is null )
			return state;
		var map = (string)state.waiting["map"];
		if ( !string.Equals( map, instance.MapName, StringComparison.OrdinalIgnoreCase ) )
		{
			Log.Warning( $"Doom 3: the save's state is of {map ?? "no map"}, not {instance.MapName}, so it's ignored" );
			state.waiting = state.map = null;
		}
		else if ( (bool?)state.waiting["arriving"] == true )
			Doom3LevelChange.Get( state.Scene )?.Resume( instance );
		return state;
	}

	/// <summary>
	/// On the host, once the map has its time and before its scripts and level triggers start: the session gets what was
	/// saved, and the players get theirs as soon as they're there. The map itself is put back a little later, with everything
	/// in it started (see <see cref="PutMapBack"/>).
	/// </summary>
	internal void Restore()
	{
		if ( waiting is null )
			return;
		using var _ = ScopeRestore.Start();
		var parts = waiting["parts"] as JsonObject;
		if ( map is null )
			waiting = null;
		waitingPlayers.Clear();
		seen.Clear();
		void Part( string name, Action<JsonNode> read )
		{
			if ( parts?[name] is not { } part )
				return;
			try
			{
				read( part );
			}
			catch ( Exception ex )
			{
				Log.Warning( $"Doom 3: can't restore \"{name}\" from the save: {ex.Message}" );
			}
		}
		Part( "session", ReadSession );
		Part( "players", ReadPlayers );
		// A save without it is of a map that started at the skill it was saved with, unless that was changed on it.
		MapSkill = map?["skill"] is JsonValue skill && skill.TryGetValue<int>( out int level ) ? Math.Clamp( level, 0, 3 ) : Doom3Vitals.Skill;
		Log.Info( $"Doom 3: restored the save's state, {waitingPlayers.Count} player(s) to come" );
	}

	/// <summary>The map went: nothing to save here any more, unless the next map of a level change is on its way.</summary>
	internal static void MapGone( Doom3Entity world )
	{
		foreach ( var state in world.Scene.GetAllComponents<Doom3SaveState>().Where( x => x.world == world ).ToArray() )
		{
			state.world = null;
			state.map = state.waiting = null;
			if ( state.reloading )
				// The same map again: what the players and the session got from the save stays theirs.
				(state.reloading, state.reloadBy, state.propsGone) = (false, null, null);
			else if ( Doom3LevelChange.Get( state.Scene ) is not { IsChanging: true } )
				state.Destroy();
			else
				// Powers end with the map (Doom3LevelChange.Leaving), those of players who aren't here too.
				foreach ( var player in state.waitingPlayers.Values )
					player.Remove( "powers" );
		}
	}

	/// <summary>The next map of a level change never came.</summary>
	internal static void ChangeFailed( Scene scene )
	{
		foreach ( var state in scene.GetAllComponents<Doom3SaveState>().Where( x => !x.world.IsValid() ).ToArray() )
			state.Destroy();
	}

	protected override void OnUpdate()
	{
		if ( waiting is not null )
		{
			// The map has started and is about to be put back.
			if ( world.IsValid() )
				return;
			// Sandbox can be told to load a save on another map. A Doom 3 one starts right after it's loaded.
			if ( Instance is not { IsLoaded: true } || Scene.IsLoading )
				otherMapSince = null;
			else if ( (otherMapSince ??= 0) > 5 )
			{
				Log.Warning( $"Doom 3: the save's state is of {(string)waiting["map"]}, which isn't what was loaded, so it's ignored" );
				Destroy();
			}
			return;
		}
		if ( waitingPlayers.Count == 0 || !world.IsValid() || !nextLook )
			return;
		nextLook = LookTime;
		using var _ = ScopeRestore.Start();
		foreach ( var (player, id) in Players( Scene ) )
		{
			if ( !waitingPlayers.TryGetValue( id, out var saved ) || InventoryOf( player ) is not { } inventory )
				continue;
			if ( !seen.ContainsKey( id ) )
				seen[id] = 0;
			bool done = true;
			try
			{
				done = RestorePlayer( player.GameObject, inventory, saved, seen[id] > WeaponsTime );
			}
			catch ( Exception ex )
			{
				Log.Warning( $"Doom 3: can't restore player {id} from the save: {ex.Message}" );
			}
			if ( !done )
				continue;
			waitingPlayers.Remove( id );
			seen.Remove( id );
		}
	}

	JsonNode WriteSession()
	{
		var session = new JsonObject();
		Doom3Progression.Get( Scene )?.Write( session );
		session["levelTriggers"] = new JsonArray( (Doom3LevelChange.Get( Scene )?.LevelTriggers ?? [])
			.Select( x => (JsonNode)new JsonArray( x.Level, x.Trigger ) ).ToArray() );
		// The game's save has g_skill (SaveGame, base 0x10039a1e) and a load sets it (0x1003e9dd).
		session["skill"] = Doom3Vitals.Skill;
		return session;
	}

	void ReadSession( JsonNode part )
	{
		if ( part is not JsonObject session )
			return;
		Doom3Progression.Get( Scene )?.Restore( session );
		if ( session["skill"] is JsonValue skill && skill.TryGetValue<int>( out int level ) )
			Doom3Vitals.SkillSetting = Math.Clamp( level, 0, 3 );
		if ( session["levelTriggers"] is JsonArray triggers )
			Doom3LevelChange.Get( Scene )?.RestoreLevelTriggers( triggers.OfType<JsonArray>().Where( x => x.Count == 2 ).Select( x => ((string)x[0], (string)x[1]) ) );
	}

	/// <summary>
	/// The players here, each with its owner's SteamID. One that nobody owns is left out (a save loaded without its owner
	/// leaves it standing there), and so is one whose owner is still loading: after a load, a client drops the scene with
	/// the player that Sandbox has just restored for it, and gets a new one once it's in.
	/// </summary>
	internal static IEnumerable<(PlayerController Player, long Id)> Players( Scene scene )
	{
		var found = new HashSet<long>();
		foreach ( var player in scene.GetAllComponents<PlayerController>() )
		{
			var owner = Networking.IsActive ? player.Network.Owner : Connection.Local;
			if ( owner is not null && (owner == Connection.Local || owner.IsActive) && owner.SteamId.Value != 0 && found.Add( owner.SteamId.Value ) )
				yield return (player, owner.SteamId.Value);
		}
	}

	static BaseInventoryComponent InventoryOf( PlayerController player ) =>
		player.GameObject.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );

	JsonNode WritePlayers( bool leaving )
	{
		var players = new JsonObject();
		foreach ( var (id, saved) in waitingPlayers )
			players[id.ToString()] = saved.DeepClone();
		foreach ( var (player, id) in Players( Scene ) )
			if ( !waitingPlayers.ContainsKey( id ) && InventoryOf( player ) is { } inventory )
				players[id.ToString()] = WritePlayer( player.GameObject, inventory, leaving );
		return players;
	}

	void ReadPlayers( JsonNode part )
	{
		foreach ( var (key, node) in part as JsonObject ?? [] )
			if ( long.TryParse( key, out long id ) && node is JsonObject player )
				waitingPlayers[id] = player.DeepClone() as JsonObject;
	}

	/// <summary>The prefab an item is given from. A weapon taken from a map wasn't made from it, but is the same weapon.</summary>
	static string PrefabOf( BaseInventoryItem item ) =>
		item is Doom3Weapon weapon ? $"mount://{weapon.Mount}/{IdTech4Mount.WeaponPath( weapon.Definition )}" : item.GameObject.PrefabInstanceSource;

	/// <summary>
	/// Every kind of ammo of the games that are mounted, once: Resurrection of Evil uses Doom 3's own when that's there
	/// (<see cref="IdTech4Mount.SharedAmmo"/>), so it comes second.
	/// </summary>
	static IEnumerable<(string Mount, string Name, BaseAmmoResource Type)> AmmoTypes()
	{
		var found = new HashSet<BaseAmmoResource>();
		foreach ( var mount in Games().OrderBy( x => x is ResurrectionOfEvilMount ) )
			foreach ( var name in mount.AmmoNames )
				if ( mount.FindAmmo( name ) is { } type && found.Add( type ) )
					yield return (mount.Ident, name, type);
	}

	static IEnumerable<IdTech4Mount> Games() => Sandbox.Mounting.Directory.GetAll().Select( x => Sandbox.Mounting.Directory.Get( x.Ident ) )
		.OfType<IdTech4Mount>().Where( x => x.IsMounted );

	JsonObject WritePlayer( GameObject player, BaseInventoryComponent inventory, bool leaving )
	{
		var weapons = new JsonArray();
		foreach ( var weapon in inventory.Items.OfType<Doom3Weapon>() )
			weapons.Add( new JsonObject { ["prefab"] = PrefabOf( weapon ), ["clip"] = weapon.Clip1, ["raised"] = weapon.WasRaised || weapon.KeepsClip } );
		var ammo = new JsonArray();
		foreach ( var (mount, name, type) in AmmoTypes() )
			if ( inventory.GetAmmo( type ) is > 0 and var amount )
				ammo.Add( new JsonArray( mount, name, amount ) );
		var saved = new JsonObject
		{
			["weapons"] = weapons,
			["ammo"] = ammo,
			["hand"] = inventory.ActiveItem.IsValid() ? PrefabOf( inventory.ActiveItem ) : null,
		};
		if ( !leaving && Doom3Powers.Get( Scene )?.TimesLeft( player ) is { Count: > 0 } powers )
			saved["powers"] = new JsonArray( powers.Select( x => (JsonNode)new JsonArray( x.Number, x.Seconds ) ).ToArray() );
		if ( Doom3SoulCube.Get( Scene )?.PoolOf( player ) is { } pool )
			saved["healthPool"] = new JsonObject { ["mount"] = pool.Mount, ["amount"] = pool.Amount, ["next"] = pool.Seconds };
		// Air, when some is gone: not to another map, whose players spawn with full air (see Doom3Air).
		if ( !leaving && Doom3Air.Get( Scene )?.AirOf( player ) is { } air && air < Doom3Air.MaxAir )
			saved["air"] = air;
		return saved;
	}

	/// <summary>
	/// Gives a player what was saved, or false to look again: Sandbox gives its weapons a frame after the load, and players
	/// who join theirs a frame after they spawn. Doom 3 weapons that don't come are given here: a client's player is a new
	/// one after a load, with a new player's weapons.
	/// </summary>
	static bool RestorePlayer( GameObject player, BaseInventoryComponent inventory, JsonObject saved, bool late )
	{
		Doom3Weapon Find( string prefab ) => inventory.Items.OfType<Doom3Weapon>().FirstOrDefault( x => PrefabOf( x ) == prefab );
		var weapons = (saved["weapons"] as JsonArray ?? []).OfType<JsonObject>().ToList();
		var hand = (string)saved["hand"];
		if ( !late && (!inventory.Items.Any() || weapons.Any( x => Find( (string)x["prefab"] ) is null )
			|| hand is not null && !inventory.Items.Any( x => PrefabOf( x ) == hand )) )
			return false;
		foreach ( var weapon in weapons )
		{
			var prefab = (string)weapon["prefab"];
			if ( Find( prefab ) is null && Sandbox.Mounting.MountUtility.TryParse( prefab, out var ident ) && Sandbox.Mounting.Directory.Get( ident ) is IdTech4Mount { IsMounted: true } )
				inventory.Pickup( prefab );
			if ( Find( prefab ) is not { } item )
			{
				Log.Warning( $"Doom 3: the save's {prefab} can't be given back" );
				continue;
			}
			item.Clip1 = (int)weapon["clip"];
			item.KeepsClip = (bool?)weapon["raised"] == true;
		}
		// All of them, as the weapons came with some ammo. By name if its game isn't mounted now: the other has the same ones.
		var ammo = (saved["ammo"] as JsonArray ?? []).OfType<JsonArray>().Select( x => (Mount: (string)x[0], Name: (string)x[1], Amount: (int)x[2]) ).ToList();
		foreach ( var (mount, name, type) in AmmoTypes() )
		{
			bool Same( string other ) => string.Equals( other, name, StringComparison.OrdinalIgnoreCase );
			var entry = ammo.FirstOrDefault( x => Same( x.Name ) && x.Mount == mount );
			if ( entry.Name is null )
				entry = ammo.FirstOrDefault( x => Same( x.Name ) && Sandbox.Mounting.Directory.Get( x.Mount ) is not { IsMounted: true } );
			inventory.SetAmmo( type, entry.Amount );
		}
		if ( hand is not null && inventory.Items.FirstOrDefault( x => PrefabOf( x ) == hand ) is { } held )
			Doom3Weapon.SwitchAtOnce( inventory, held );
		if ( saved["powers"] is JsonArray powers && inventory.Items.OfType<Doom3Weapon>().FirstOrDefault( x => x.IsArtifact ) is { } artifact )
			foreach ( var power in powers.OfType<JsonArray>() )
				Doom3Powers.Get( player.Scene )?.Give( player, (int)power[0], (float)power[1], artifact );
		if ( saved["healthPool"] is JsonObject pool )
			Doom3SoulCube.Get( player.Scene )?.SetPool( player, (float)pool["amount"], (float)pool["next"], (string)pool["mount"] );
		if ( saved["air"] is JsonNode air )
			Doom3Air.Get( player.Scene )?.SetAir( player, (int)air );
		return true;
	}

	/// <summary>
	/// On the host, for a weapon just added to an inventory: whether a load is about to set its clip, which was filled
	/// before it was saved. Known this early so that its owner hears of it with the weapon, and doesn't fill it on raising it.
	/// </summary>
	internal static bool WillKeepClip( Doom3Weapon weapon, BaseInventoryComponent inventory )
	{
		if ( weapon.Scene.GetAllComponents<Doom3SaveState>().FirstOrDefault() is not { } state )
			return false;
		var owner = Networking.IsActive ? inventory.Network.Owner : Connection.Local;
		var key = owner?.SteamId.Value ?? 0;
		var saved = state.waitingPlayers.GetValueOrDefault( key ) ?? state.waiting?["parts"]?["players"]?[key.ToString()] as JsonObject;
		return (saved?["weapons"] as JsonArray)?.OfType<JsonObject>().Any( x => (string)x["prefab"] == PrefabOf( weapon ) && (bool?)x["raised"] == true ) == true;
	}
}
