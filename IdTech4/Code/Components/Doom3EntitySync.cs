namespace IdTech4;

/// <summary>
/// Carries what happens to a Doom 3 map's entities from the host to the clients. Every machine builds the map itself
/// (none of its objects is a network object, see <c>MapBuilder</c>), so an entity is known by its
/// <see cref="Doom3Entity.Number"/>, which is the same everywhere, and only what changes is sent.
/// </summary>
/// <remarks>
/// What's sent:
/// <list type="bullet">
/// <item>Where an entity is and what it's bound to, compared on the host each fixed update with what was last sent.
/// Left out are those that never move (static), those that were or were in a network object when they spawned (the
/// engine moves those), and those that every machine moves itself: rotaters, bobbers and pendulums. Clients play what
/// they're sent back a little behind the host, between the two messages around that time (snapshot interpolation).</item>
/// <item>Whether scripts hid or showed it, removed it, and whether a rotater is on and how far it has turned.</item>
/// <item>About once a second, the host's game clock, which clients follow (see <see cref="Doom3ScriptSystem.SetFrame"/>).</item>
/// </list>
/// When it's sent: on a Doom 3 map, a message every fixed update. Off one, while the host's scene has a Doom 3 weapon or
/// something a weapon spawned, a message when something changed and with each game clock. With nothing of Doom 3's, only
/// what's still queued (the map went, the last spawn was removed), then nothing, as the host may be running a game that
/// has no use for this mount, with players who haven't got it: each message is an error in their log.
/// <para>
/// A client asks for everything whenever its worldspawn is there (when its map is, and again if the worldspawn was
/// disabled and enabled), and once for each of the host's loads without a Doom 3 map, when a message tells it of one. So
/// it never asks a host without the mount, unless it has a Doom 3 map itself. The host answers it alone with every
/// entity that's moved or been rebound since it was spawned, hidden, shown or removed, every rotater, its game frame
/// count and the history of its GUIs, and sends the PDA store (<see cref="Doom3Progression"/>) and the script globals
/// that weapons read after it. What arrives for an entity that isn't there yet (the map loads on its own) is kept and
/// given to it when it is. The scene is taken to hold one Doom 3 map.
/// </para>
/// <para>
/// A message (<see cref="Doom3Entity.ReceiveSync"/>) is a byte, 1 for the whole state for a client that joined (then
/// the host's frame count, a long, and the scene time it reached it at, a double) or 0 for changes (then the host's scene
/// time, a double, that the message is of, see <see cref="Stamp"/>, and its game time in seconds, a double, that movers
/// were placed at and that clients play positions back by), then which of the host's map loads it's of (an int, see
/// below), then records, each a tag byte and its data, up to a 0 tag: 1, where an entity is: its number (int), its
/// master's number (int, -1 for none), position (3 floats) and rotation (x, y, z, w floats), in its master's space or
/// else the world's; 2, hidden: number, then 1 or 0 (byte); 3, removed: number; 4,
/// rotater: number, on (byte), seconds turned (float) by a frame (long); 5, a GUI's history (see
/// <see cref="Doom3Gui.WriteHistory"/>); 6, the game clock: the host's frame count (long) and the scene time it reached it
/// at (double); 7, an entity's shader parms: number, then its state as bytes with their count (see
/// <see cref="Doom3ShaderParms.Write(ref ByteStream)"/>); 8, a light's state: number, then the same (see
/// <see cref="Doom3Light.Write(ref ByteStream)"/>).
/// Those two are sent whole whenever they change; a fade goes once, as a fade. 9, the global shader parms: 12 floats, at
/// most once a message (a script ramping one every frame sends the last value each fixed update). 10, what an entity's
/// sound emitter plays: number, then its state as bytes (see <see cref="Doom3SoundEmitter.Write(ref ByteStream)"/>), sent
/// whole whenever the host starts, stops or fades a sound on it. 11, when a map spawned on the host: its worldspawn's number,
/// then the game time in milliseconds (int; see <see cref="Doom3Entity.SpawnTime"/>). 12, an entity made while the game
/// runs (<see cref="Doom3Spawner"/>): its number, then how many keys it was made from (int) and each key and value (strings);
/// a client builds it if it hasn't already. A client that joins gets these first. Removing one sends 3, after which nothing
/// is kept of it. 13, the model <c>setModel</c> gave an entity: number, then the model's name (string). 14, the host's map:
/// a number (1 when the load is a level change, see <see cref="Doom3LevelChange"/>, else 0), its worldspawn's map name and
/// the path its MapInstance loads it by (strings), then that MapInstance's object id (a Guid, empty without one); first in
/// a whole state, in the first message after the host's map started or went, and with every game clock. An empty name says
/// the host holds no Doom 3 map now (it left it), the path being what its MapInstance loads instead. 15, a key set
/// while the game runs (<see cref="SetKey"/>): number, key and value (strings); a joiner gets every such key's last value,
/// after the entity's place. 16, an fx entity's state: number, then its state as bytes (see
/// <see cref="Doom3Fx.Write(ref ByteStream)"/>), sent whole whenever the host starts or stops it. 17, what damage has made of an
/// entity that takes it: number, then its <see cref="Doom3Damageable.Phase"/> (byte).
/// </para>
/// <para>
/// The host's map can change while clients are connected (its MapInstance given another map). The engine doesn't tell
/// clients: a MapInstance is part of the scene snapshot, sent once, and only the machine whose MapInstance's map changes
/// loads another one. So the host counts its map loads, and every message says which it's of. A client applies only
/// what's of the load its own map was built for (and it asked the whole state of); anything else is dropped, as numbers
/// mean other entities in another map. When the host's load changes, the client has its own MapInstance load the host's
/// map (or load the same one again), and its worldspawn then asks for the whole state as when it joined. A client with no
/// Doom 3 map yet (it joined while the host's MapInstance held another map or none) finds the MapInstance by the id in
/// record 14. When the host's Doom 3 map goes, the clients' MapInstances are given what the host's loads now (nothing, or
/// another map), so they drop theirs too. A map opened by itself has a MapInstance as well (see
/// <see cref="MapSceneLoader"/>). On a level change each machine holds its own players while the maps change and then puts
/// them at the new map's start, a client once its map is matched with the host's load; a client that joins after the
/// change isn't moved.
/// </para>
/// </remarks>
public sealed class Doom3EntitySync : GameObjectSystem<Doom3EntitySync>
{
	/// <summary>
	/// Whether this machine runs the map's logic: the host, or any machine that isn't in a network session. Play mode in
	/// Sandbox is always networked, even alone, so that's the host there.
	/// </summary>
	public static bool IsAuthority => !Networking.IsActive || Networking.IsHost;

	const byte EndTag = 0, TransformTag = 1, HiddenTag = 2, RemovedTag = 3, RotaterTag = 4, GuiTag = 5, ClockTag = 6, ParmsTag = 7, LightTag = 8, GlobalsTag = 9, SoundTag = 10, SpawnTimeTag = 11,
		SpawnTag = 12, ModelTag = 13, MapTag = 14, KeyTag = 15, FxTag = 16, DamageTag = 17;

	/// <summary>How far a change has to jump to be snapped to rather than moved through.</summary>
	const float SnapDistance = 256;

	/// <summary>
	/// How long a client waits for the host's answer before it stops holding GUI events back. On hell1 the answer came
	/// about 35 s after the ask, while the host loaded; an event applied meanwhile would run twice.
	/// </summary>
	const float AwaitLimit = 60;

	/// <summary>Seconds between the host's game clocks.</summary>
	const double ClockInterval = 1;

	/// <summary>Seconds of messages over which a client takes the shortest time that one took to arrive.</summary>
	const double DelayWindow = 2;

	/// <summary>
	/// Seconds a second that a client's playback moves toward a new shortest delay, so that it plays back at no more than
	/// 5% off the host's speed meanwhile. A difference over <see cref="DelaySnap"/> seconds is jumped.
	/// </summary>
	const double DelaySlew = 0.05, DelaySnap = 0.25;

	/// <summary>
	/// The longest wait for a message that a client's playback allows for, in its own seconds, whatever the gaps between the
	/// host's messages (see <see cref="PlaybackLead"/>).
	/// </summary>
	const double MaxWait = 1;

	/// <summary>
	/// How far behind the newest message's game time a client plays back, in the host's game seconds: as much as playback
	/// uses up while waiting for the next message (<see cref="gameRate"/> times the longest wait between frames that got
	/// messages that followed straight on, over the last <see cref="DelayWindow"/> seconds, see <see cref="waits"/>), plus a
	/// message's spacing and a frame here. Taken at once when that grows and let go of slowly (<see cref="LeadRelease"/>):
	/// a slow host's frames came 95 to 420 ms apart, and a delay that followed each window up and down ran out each time it
	/// came down. At normal speed it's about 50 to 70 ms.
	/// </summary>
	double PlaybackLead => heldLead;
	double heldLead;

	/// <summary>Seconds of playback a second (times <see cref="gameRate"/>) that <see cref="heldLead"/> comes down by.</summary>
	const double LeadRelease = 0.02;

	/// <summary>
	/// On a client: when frames that got messages came, and how long had passed since the last such frame, less what this
	/// frame took beyond a usual one: a hitch here holds back messages that came in time, which isn't a late message (a
	/// client's 200 ms hitch counted as one held playback 400 ms behind, falling back at half speed).
	/// </summary>
	readonly List<(double At, double Wait)> waits = [];

	/// <summary>On a client: this machine's real time at the last frame, and at the last frame that got a message; a usual frame's length.</summary>
	double lastFrameReal = -1, lastArrivalFrame = -1, usualFrame = 1.0 / 60;

	/// <summary>Where the host had an entity at a game time of its (seconds), for a client to play back.</summary>
	readonly struct Snapshot
	{
		public readonly double Time;
		public readonly Vector3 Position;
		public readonly Rotation Rotation;

		public Snapshot( double time, Vector3 position, Rotation rotation )
		{
			Time = time;
			Position = position;
			Rotation = rotation;
		}
	}

	/// <summary>What's known of an entity, by its number.</summary>
	sealed class Tracked
	{
		public int Number;
		public Doom3Entity Entity;

		/// <summary>The one that had the number last, though it may have gone since.</summary>
		public Doom3Entity Last;

		/// <summary>Its func_mover or door, which moves in the scripts' frames rather than on fixed updates, if it is one.</summary>
		public IDoom3Physics Mover;

		/// <summary>What it's under when it's bound to nothing: the map's parent.</summary>
		public GameObject MapParent;

		/// <summary>Never moved here (static, a rotater that a script never bound, a bobber or a pendulum).</summary>
		public bool Excluded;

		/// <summary>On the host: a script (or a save with it) bound it to something.</summary>
		public bool Rebound;

		/// <summary>A rotater, which every machine turns itself: only where it is, and in what, is sent.</summary>
		public bool Turns;

		/// <summary>Whether it was, or was in, a network object when it spawned, which the engine moves and removes.</summary>
		public bool Networked;

		/// <summary>
		/// A network object that's bound to something (see <see cref="Rebinding"/>). On the host until clients were told that
		/// it's let go, on a client until it is.
		/// </summary>
		public bool Held;

		/// <summary>On the host: whether clients are told where it is.</summary>
		public bool IsSent => !Excluded && (!Networked || Held);

		public bool HasSpawn;
		public int SpawnMaster;
		public Vector3 SpawnPosition;
		public Rotation SpawnRotation;

		// On the host: what was last sent.
		public bool HasSent;
		public int SentMaster;
		public Vector3 SentPosition;
		public Rotation SentRotation;

		// On a client: what the host last sent, and what's being played back, by host time. Every snapshot is in the same
		// master's space: a change of master is snapped to and starts them again.
		public bool HasTarget, Moving;
		public int Master;
		public Vector3 Position;
		public Rotation Rotation;
		public readonly List<Snapshot> Snapshots = [];

		/// <summary>-1 if scripts never hid or showed it, else 1 hidden, 0 shown.</summary>
		public int Hidden = -1;
		public bool Removed;

		public bool HasRotater, RotaterOn;
		public float Turned;
		public long TurnedAt;

		/// <summary>On a client: the host's last shader parms, light state, sound state and fx state for it, given to it whenever it's there.</summary>
		public byte[] Parms, Light, Sound, Fx;

		/// <summary>On a client: for a worldspawn, when the host's map spawned.</summary>
		public int? SpawnTime;

		/// <summary>Its <see cref="Doom3Damageable.Phase"/>, or -1 if damage hasn't changed it.</summary>
		public int Damage = -1;

		/// <summary>The model <c>setModel</c> last gave it, or null if none did.</summary>
		public string Model;

		/// <summary>On a client: for an entity made at run time, the keys the host made it from, until it's built.</summary>
		public Dictionary<string, string> SpawnKeys;

		/// <summary>
		/// Keys set at run time (script <c>setKey</c>, <c>target_setkeyval</c>, a GUI's <c>setkeyval</c>, <c>setGuiParm</c>'s
		/// <c>gui_</c> keys...), the last value of each: on the host for a joiner's whole state, on a client until it's there.
		/// Null if none was.
		/// </summary>
		public Dictionary<string, string> SetKeys;

		/// <summary>On the host: the shader parms' and the light's state as last sent to clients (see <see cref="QueueState"/>).</summary>
		public byte[] SentParms, SentLight;
	}

	/// <summary>A change on the host that isn't a move, waiting for the next message.</summary>
	struct Change
	{
		public byte Tag;
		public int Number;
		public bool Flag;
		public float Value;
		public long Frame;
		public byte[] Data;
		public string Text, Path;
		public IReadOnlyDictionary<string, string> Keys;
		public Guid Instance;

		/// <summary>For a state written when the message is (see <see cref="QueueState"/>): what it's the state of.</summary>
		public Component Source;

		public Change( byte tag, int number, bool flag, float value, long frame = 0, byte[] data = null )
		{
			Tag = tag;
			Number = number;
			Flag = flag;
			Value = value;
			Frame = frame;
			Data = data;
			Text = null;
			Path = null;
			Keys = null;
			Instance = Guid.Empty;
			Source = null;
		}
	}

	/// <summary>
	/// On the host: how many maps it has started (and left), which every message says it's of; and the last one's name (empty
	/// once it's gone), the path its MapInstance loads, that MapInstance's object, and its worldspawn while it's there.
	/// </summary>
	int mapLoad;
	string mapName, mapPath;
	Guid mapInstance;
	Doom3Entity hostWorld;

	/// <summary>
	/// On the host: whether the map load now is a level change (record 14's number is 1), and whether the next one will be
	/// (<see cref="LevelChangeStarted"/>).
	/// </summary>
	bool mapIsLevelChange, levelChangeNext;

	/// <summary>
	/// On a client: the host's map load as its last message said, and that map's name and path once a record 14 said them
	/// (null until then; the name empty when the host holds no Doom 3 map), and the host's MapInstance's object.
	/// </summary>
	int hostLoad = -1;
	string hostMapName, hostMapPath;
	Guid hostInstance;

	/// <summary>
	/// On a client: which of the host's map loads this machine's map was built for: -1 not known yet (a map built here that
	/// no message has been matched with), -2 an earlier one (the host has changed maps since).
	/// </summary>
	int builtLoad = -1;

	/// <summary>On a client: this machine's worldspawn, and whether its MapInstance was told to load the host's map.</summary>
	Doom3Entity world;
	bool switching, warnedNoInstance;

	/// <summary>
	/// On a client: whether the host's load changed since the last record 14 from a load this machine knew, so a record 14
	/// that says level change moves this machine's players; and the load whose map they wait for (-1 none).
	/// </summary>
	bool loadChanged;
	int levelChangeLoad = -1;

	/// <summary>On a client: whether the host's load is a level change, as its last record 14 said.</summary>
	bool hostIsLevelChange;

	/// <summary>On the host: the load of the Doom 3 map it's on, or null without one.</summary>
	internal int? MapLoadNow => hostWorld.IsValid() ? mapLoad : null;

	/// <summary>On a client: the host's load that this machine's map was built for, or null while it isn't the one the host is on.</summary>
	internal int? MapLoadHere => builtLoad == hostLoad && world.IsValid() ? builtLoad : null;

	readonly Dictionary<int, Tracked> tracked = [];
	readonly List<Change> changes = [];
	readonly List<Tracked> moving = [];
	readonly HashSet<int> waiting = [];
	bool awaiting;
	RealTimeSince awaitingSince;

	/// <summary>Where each key change queued for the next message is in the queue (see <see cref="QueueKey"/>).</summary>
	readonly Dictionary<(int Number, string Key), int> queuedKeys = [];

	/// <summary>Entities whose parms or light state is queued for the next message, so it's queued once (see <see cref="QueueState"/>).</summary>
	readonly HashSet<(byte Tag, int Number)> queuedStates = [];

	/// <summary>The Doom 3 weapons in the scene, held, put away or lying about (see <see cref="SendChanges"/>).</summary>
	readonly HashSet<Doom3Weapon> weapons = [];

	/// <summary>Whether a Doom 3 weapon is in the scene, held, put away or lying about.</summary>
	internal bool HasWeapons => weapons.Count > 0;

	/// <summary>
	/// A weapon is in the scene: lying there (first enabled) or, on the host, given to a player. One given straight from its
	/// prefab stays disabled until it's taken out, so the engine doesn't awake it before that.
	/// </summary>
	internal void WeaponMade( Doom3Weapon weapon ) => weapons.Add( weapon );

	/// <summary>A weapon was destroyed.</summary>
	internal void WeaponGone( Doom3Weapon weapon ) => weapons.Remove( weapon );

	/// <summary>On the host: when the game clock was last sent, in scene time.</summary>
	double clockSent = double.NegativeInfinity;

	/// <summary>
	/// On a client: how long the host's messages took to arrive (this machine's real time then, less the host's scene time
	/// in the message, so a difference of clocks too), over the last <see cref="DelayWindow"/> seconds, and the shortest of
	/// them, which playback and the game clock go by (<see cref="HostNow"/>). The shortest rather than an average, as a
	/// message is only ever late (it waited for a frame here, or on the way), and the shortest is the one that waited
	/// least; it's taken over a window so that a change in either clock is followed. The shortest jumps as the window
	/// passes messages by, so what's used (<see cref="appliedDelay"/>) slews to it.
	/// <para>
	/// Real time rather than this machine's scene time, which the engine sets from the host's heartbeat with nothing for
	/// how late that arrived (here 30 to 55 ms behind the host's at 14 frames a second), and steps when it's far off, as
	/// after a hitch: by it, a client's frame count was 30 to 50 frames off for 2 s after a 500 ms hitch.
	/// </para>
	/// </summary>
	readonly List<(double At, double Delay)> delays = [];
	double delay, appliedDelay;
	bool hasDelay;

	/// <summary>
	/// On a client: until when (real time) the shortest delay is taken as it is rather than slewed to: just after the host
	/// starts sending again, when nothing is being played back (see <see cref="NoteStart"/>).
	/// </summary>
	double settleUntil;

	/// <summary>
	/// On a client: the host's game time being played back. Snapshots are kept by the game time the host sent them at, and
	/// a mover's place is a function of game time, so what's played back moves as evenly as this clock does, however
	/// unevenly the messages come. It goes on by this machine's frame time times <see cref="playRate"/>: the host's game rate
	/// (<see cref="gameRate"/>), a little faster or slower to stay <see cref="PlaybackLead"/> behind the newest message, and
	/// slowing down toward a stop as that runs out. It never goes back, past the newest message or (while anything is
	/// played back) jumps, so a lift never goes faster than about its own speed and never jumps under its rider; when the
	/// host or this machine lags it only goes slower or waits. Stamped by the host's scene time instead, an irregular slow host
	/// (frames up to 410 ms, game time 10 to 16% of scene time) had a client's lift play at 7 units a second and then over
	/// 100 in bursts, and its rider 19 units into the platform.
	/// </summary>
	double playback;
	bool hasPlayback, wasMoving;

	/// <summary>On a client: game seconds that <see cref="playback"/> goes on by a second of this machine's.</summary>
	double playRate = 1;

	/// <summary>The fastest playback goes, in game seconds a second (a lift at most 10% faster than it moves at normal speed).</summary>
	const double MaxPlayRate = 1.1;

	/// <summary>On a client: this machine's scene time when <see cref="playback"/> was last moved on.</summary>
	double playbackAt;

	/// <summary>On a client, where the host's scene time is now, as far as its messages tell; null before the first.</summary>
	internal double? HostNow => hasDelay ? RealTime.NowDouble - appliedDelay : null;

	/// <summary>
	/// Whether a client asked for the host's state and is waiting for it. Its GUIs ignore events meanwhile, as those are in
	/// the history it'll be given.
	/// </summary>
	public bool AwaitingState => awaiting && awaitingSince < AwaitLimit;

	public Doom3EntitySync( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishFixedUpdate, 10, SendChanges, "Doom3EntitySync" );
		Listen( Stage.StartUpdate, 20, Interpolate, "Doom3EntityInterpolate" );
		Listen( Stage.StartFixedUpdate, 20, PlaceForPhysics, "Doom3EntityPlaceForPhysics" );
	}

	Tracked Track( int number )
	{
		if ( !tracked.TryGetValue( number, out var t ) )
			tracked[number] = t = new Tracked { Number = number };
		return t;
	}

	/// <summary>The entity of a number, on any machine, or null.</summary>
	internal Doom3Entity EntityOf( int number ) => tracked.TryGetValue( number, out var t ) && t.Entity.IsValid() ? t.Entity : null;

	internal void Register( Doom3Entity entity )
	{
		if ( entity.Number < 0 )
			return;
		var t = Track( entity.Number );
		var go = entity.GameObject;
		// The next map's network objects come to a client while its last map is still here, whose entities have the same
		// numbers. The engine takes a removed network object away itself, so one that comes under a removed number, or one
		// that another has or had, is such an object, and what's known of that number isn't about it.
		if ( !IsAuthority && !Scene.IsEditor && (t.Removed || t.Last is not null && t.Last != entity) && IsNetworked( go ) )
			tracked[entity.Number] = t = new Tracked { Number = entity.Number };
		t.Entity = t.Last = entity;
		// Its own flag, which the map gives what never moves: IsStatic is also true under a static parent, and a
		// MapInstance's object may be static.
		t.Turns = entity.Components.Get<Doom3Rotating>() is not null;
		t.Excluded = go.Flags.Contains( GameObjectFlags.Static ) || t.Turns && !t.Rebound || entity.Components.Get<Doom3Mover>() is { RunsEverywhere: true }
			// Every machine keeps it on its joint itself.
			|| !t.Rebound && entity.Components.Get<Doom3JointFollower>() is not null;
		t.Mover = entity.Components.Get<Doom3Mover>() is { RunsEverywhere: false } mover ? mover : entity.Components.Get<Doom3Door>();
		if ( !t.HasSpawn )
		{
			t.HasSpawn = true;
			// Once, here: only what was in a network object when the map was built is part of it on clients, so one
			// that's bound under a network object later is still sent, with that object's entity as its master.
			t.Networked = IsNetworked( go );
			t.MapParent = MapParentOf( go );
			(t.SpawnMaster, t.SpawnPosition, t.SpawnRotation) = Placement( entity );
		}
		if ( IsAuthority || Scene.IsEditor )
			return;
		if ( entity.IsWorld && world != entity )
		{
			// A map built here: which of the host's loads it's of is known once it's matched with the host's map.
			world = entity;
			builtLoad = -1;
			switching = false;
			Follow();
			// The host's network props of this map may have come (and been refreshed, see Doom3Entity.OnRefresh) while the
			// old map was still here, which forgot them when it went: they're this map's, so they're known again.
			foreach ( var prop in Scene.GetAllComponents<Doom3Entity>().Where( x => x.Number >= 0 && x != entity && x.GameObject.Network.Active && x.GameObject.NetworkMode == NetworkMode.Object ).ToArray() )
				if ( !tracked.TryGetValue( prop.Number, out var known ) || known.Entity != prop )
					Register( prop );
		}
		// Whenever a client's worldspawn is there it asks what happened in the map before; an answer that came while it
		// wasn't (the map's objects were made again, or it was disabled) can't be told from one that never came.
		if ( entity.IsWorld && Networking.IsActive )
			RequestState();
		ApplyAll( t );
		RetryWaiting();
		if ( entity.IsWorld )
			foreach ( var pending in tracked.Values.Where( x => x.SpawnKeys is not null && !x.Entity.IsValid() ).ToArray() )
				BuildSpawned( pending );
	}

	internal void Unregister( Doom3Entity entity )
	{
		if ( entity.Number < 0 || !tracked.TryGetValue( entity.Number, out var t ) || t.Entity != entity )
			return;
		t.Entity = null;
		StopMoving( t );
		held.Remove( t );
	}

	/// <summary>
	/// A worldspawn was destroyed: the map is going, and the next one numbers its entities from the start again, so
	/// nothing of this one is kept. Not when it's only disabled, as the map's other entities are still there.
	/// </summary>
	internal void MapGone( Doom3Entity world )
	{
		if ( world.Number < 0 || tracked.TryGetValue( world.Number, out var t ) && t.Entity is { } other && other != world && other.IsValid() )
			return;
		Forget();
		awaiting = false;
		if ( this.world == world )
		{
			this.world = null;
			builtLoad = -1;
			// Whatever it was told to load has taken the old map away; what comes next is matched when its worldspawn is there.
			switching = false;
			// Unless the host has no Doom 3 map now: then nothing comes, and this machine is already where the host is
			if ( !IsAuthority && hostMapName is { Length: 0 } )
				Follow();
		}
		if ( IsAuthority && !Scene.IsEditor && hostWorld == world )
			HostMapLeft();
	}

	/// <summary>
	/// On the host: its map went. If its MapInstance now loads a map that isn't Doom 3's (or nothing), a new load begins
	/// with no Doom 3 map in it: record 14 with no name and the path the MapInstance loads now, so that clients drop theirs
	/// (or load what it loads), and a client that joins later doesn't load the old one. A Doom 3 map next (or the same one
	/// again) starts its own load when its worldspawn starts (<see cref="MapStarted"/>).
	/// </summary>
	void HostMapLeft()
	{
		hostWorld = null;
		var path = (mapInstance != Guid.Empty ? Scene.Directory.FindByGuid( mapInstance )?.Components.Get<MapInstance>() : null)?.MapName ?? "";
		// Another Doom 3 map (or the same again) is coming: its worldspawn starts the next load, and clients follow that as
		// before, at the same moment as before.
		if ( IsDoom3Map( path ) )
			return;
		mapLoad++;
		mapName = "";
		mapPath = path;
		mapIsLevelChange = levelChangeNext = false;
		Queue( MapChange() );
	}

	/// <summary>Whether a MapInstance path is a Doom 3 map's scene in an idTech 4 mount.</summary>
	static bool IsDoom3Map( string path ) =>
		path.EndsWith( ".scene", StringComparison.OrdinalIgnoreCase ) && Sandbox.Mounting.MountUtility.TryParse( path, out var ident )
			&& Sandbox.Mounting.Directory.Get( ident ) is IdTech4Mount;

	/// <summary>On the host: record 14 for the map it's on (see the class).</summary>
	Change MapChange() => new( MapTag, mapIsLevelChange ? 1 : 0, false, 0 ) { Text = mapName, Path = mapPath, Instance = mapInstance };

	/// <summary>
	/// On the host: its map is about to go for the next map of a level change (<see cref="Doom3LevelChange"/>), so the load
	/// that the next map starts tells clients to move their players to its start.
	/// </summary>
	internal void LevelChangeStarted() => levelChangeNext = true;

	/// <summary>On the host: the next map of a level change never came, so the next load is an ordinary one.</summary>
	internal void LevelChangeFailed() => levelChangeNext = false;

	/// <summary>Drops everything known of the map's entities.</summary>
	void Forget()
	{
		tracked.Clear();
		changes.Clear();
		queuedStates.Clear();
		queuedKeys.Clear();
		moving.Clear();
		held.Clear();
		waiting.Clear();
	}

	/// <summary>
	/// On the host: a map's worldspawn started, so a new map load begins, which every message from now on is of. Clients
	/// are told its name and path first thing.
	/// </summary>
	internal void MapStarted( Doom3Entity world )
	{
		if ( !IsAuthority || Scene.IsEditor )
			return;
		mapLoad++;
		mapIsLevelChange = levelChangeNext;
		levelChangeNext = false;
		hostWorld = world;
		mapName = world.MapName ?? "";
		// The path that this machine's MapInstance loaded it by, which a client's MapInstance can load too. The
		// MapInstance's object is in the scene the host sent, with the same id on clients, so a client that has no Doom 3
		// map (none to find its MapInstance by) loads it with that one.
		var instance = world.Components.Get<MapInstance>( FindMode.EverythingInAncestors );
		mapInstance = instance?.GameObject.Id ?? Guid.Empty;
		mapPath = instance?.MapName ?? "";
		Queue( MapChange() );
	}

	/// <summary>
	/// On a client: the host's messages are of another map load than before, so its map changed (or this is the first
	/// message). What's known of this machine's map is of the old one; until its map is built again for the new load, the
	/// host's records are dropped and its GUIs ignore events (see <see cref="AwaitingState"/>).
	/// </summary>
	void HostMapChanged( int load )
	{
		loadChanged = hostLoad >= 0;
		hostLoad = load;
		hostMapName = hostMapPath = null;
		if ( builtLoad >= 0 && builtLoad != load )
		{
			Forget();
			builtLoad = -2;
		}
		// Load 0 is the host's session before its first Doom 3 map (MapStarted counts from 1), which sends no record 14: with no
		// map here either, both are on no Doom 3 map, and what's spawned outside any map (a weapon's, Doom3Spawner.MountKey)
		// is of that
		bool noMaps = load == 0 && !world.IsValid() && builtLoad != 0;
		if ( load == 0 && !world.IsValid() )
			builtLoad = 0;
		if ( builtLoad != load )
		{
			awaiting = true;
			awaitingSince = 0;
		}
		else
			awaiting = false;
		// Nor is there a worldspawn here to ask for what was spawned before this machine came (see StateOfNoMap)
		if ( noMaps )
			StateOfNoMap();
	}

	/// <summary>Whether the message being read is a whole state (one asked for, see <see cref="RequestState"/>).</summary>
	bool readingFull;

	/// <summary>
	/// On a client that has no Doom 3 map, as the host hasn't: what the host spawned outside any map (a weapon's spawns,
	/// <see cref="Doom3Spawner.MountKey"/>) and is still live came before this machine knew of this load, and no worldspawn
	/// will ask for it, so it's asked for here, once per load. Not while reading a whole state, which is that answer.
	/// </summary>
	void StateOfNoMap()
	{
		if ( !readingFull )
			RequestState();
	}

	/// <summary>
	/// On a client: matches this machine's map with the host's. A map built here that no message was matched with yet and
	/// is the host's map is taken to be of the host's current load (its worldspawn has asked for the whole state, which is
	/// of that load). Otherwise its MapInstance is told to load the host's map, or to load the same map again when it's of
	/// an earlier load; when that map's worldspawn is there it asks for the whole state.
	/// </summary>
	void Follow()
	{
		if ( hostMapName is null || builtLoad == hostLoad )
			return;
		bool hostHasMap = hostMapName.Length > 0;
		// The same map name in another mount is another map (Resurrection of Evil's mount has base's maps too).
		if ( hostHasMap && world.IsValid() && builtLoad == -1 && string.Equals( world.MapName, hostMapName, StringComparison.OrdinalIgnoreCase ) && IsOfMount( hostMapPath, world.Mount ) )
		{
			builtLoad = hostLoad;
			bool levelChange = levelChangeLoad == hostLoad;
			if ( levelChange )
				levelChangeLoad = -1;
			Doom3LevelChange.Get( Scene )?.MapFollowed( world, levelChange );
			return;
		}
		// The host has no Doom 3 map and neither has this machine: nothing to follow (other maps are the engine's business),
		// and the host's records of this load (what's spawned outside any map) are this machine's too.
		if ( !hostHasMap && !world.IsValid() )
		{
			builtLoad = hostLoad;
			awaiting = false;
			// The map it was told to load may never come (it failed here): that mustn't keep it from the host's next one.
			switching = false;
			StateOfNoMap();
			return;
		}
		if ( switching )
			return;
		if ( FindInstance() is not { } instance || hostHasMap && string.IsNullOrEmpty( hostMapPath ) )
		{
			if ( !warnedNoInstance && hostHasMap )
				Log.Warning( $"Doom 3: the host is on {hostMapName}, and this machine has no MapInstance to load it with" );
			warnedNoInstance |= hostHasMap;
			return;
		}
		if ( instance.MapName != hostMapPath )
		{
			Log.Info( hostHasMap ? $"Doom 3: the host changed its map to {hostMapName}; loading it here" : $"Doom 3: the host left its Doom 3 map; loading '{hostMapPath}' here" );
			LeaveMap();
			instance.MapName = hostMapPath;
			switching = true;
		}
		else if ( world.IsValid() && builtLoad == -2 )
		{
			// The same map again: what's here was built for an earlier load.
			Log.Info( $"Doom 3: the host loaded its map again; loading it here" );
			LeaveMap();
			instance.UnloadMap();
			switching = true;
		}
		// Otherwise it holds or is loading that path already, and its worldspawn is matched when it's there.
	}

	/// <summary>
	/// On a client: its map is about to go for the next one of a level change, so its own players are held until that's there
	/// and then go to its start. Also on one that joined with the old map still in the scene it was sent.
	/// </summary>
	void LeaveMap()
	{
		if ( !hostIsLevelChange || levelChangeLoad == hostLoad )
			return;
		levelChangeLoad = hostLoad;
		Doom3LevelChange.Get( Scene )?.Leaving();
	}

	/// <summary>
	/// On a client: the MapInstance to load the host's map with: the one this machine's map is under, else the one whose
	/// object is the host's (the host's scene is this one, objects keep their ids), else the scene's only one.
	/// </summary>
	MapInstance FindInstance()
	{
		if ( world.IsValid() && world.Components.Get<MapInstance>( FindMode.EverythingInAncestors ) is { } own )
			return own;
		if ( hostInstance != Guid.Empty && Scene.Directory.FindByGuid( hostInstance )?.Components.Get<MapInstance>() is { } same )
			return same;
		var all = Scene.GetAllComponents<MapInstance>().Take( 2 ).ToArray();
		return all.Length == 1 ? all[0] : null;
	}

	/// <summary>Whether a map's path is in a mount: true for a path that isn't a <c>mount://</c> one, which names none.</summary>
	static bool IsOfMount( string path, string mount ) =>
		string.IsNullOrEmpty( path ) || !path.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase )
			|| path.AsSpan( "mount://".Length ).StartsWith( $"{mount}/", StringComparison.OrdinalIgnoreCase );

	// ---- What's being compared

	/// <summary>The nearest map entity that it's under, which is what it's bound to, or null.</summary>
	internal static Doom3Entity MasterOf( GameObject go )
	{
		for ( var at = go.Parent; at.IsValid() && at != at.Scene; at = at.Parent )
			if ( at.Components.Get<Doom3Entity>() is { Number: >= 0 } master )
				return master;
		return null;
	}

	/// <summary>What the outermost entity that it's bound to (or it) is under: the map's own parent.</summary>
	internal static GameObject MapParentOf( GameObject go )
	{
		var top = go;
		for ( var at = go.Parent; at.IsValid() && at != at.Scene; at = at.Parent )
			if ( at.Components.Get<Doom3Entity>() is not null )
				top = at;
		return top.Parent;
	}

	/// <summary>
	/// Its master's number and where it is in its master, or -1 and where it is in the world. Not in its parent's space
	/// when it's bound to nothing, so that it doesn't matter what an unbound entity is under (the map's parent on the host,
	/// the map on clients).
	/// </summary>
	static (int Master, Vector3 Position, Rotation Rotation) Placement( Doom3Entity entity )
	{
		var go = entity.GameObject;
		if ( MasterOf( go ) is not { } master )
			return (-1, go.WorldPosition, go.WorldRotation);
		if ( go.Parent == master.GameObject )
			return (master.Number, go.LocalPosition, go.LocalRotation);
		var space = master.GameObject.WorldTransform;
		return (master.Number, space.PointToLocal( go.WorldPosition ), space.RotationToLocal( go.WorldRotation ));
	}

	/// <summary><see cref="Placement(Doom3Entity)"/> as if it were at <paramref name="local"/> in its parent.</summary>
	static (int Master, Vector3 Position, Rotation Rotation) Placement( Doom3Entity entity, Transform local )
	{
		var go = entity.GameObject;
		var master = MasterOf( go );
		if ( master is not null && go.Parent == master.GameObject )
			return (master.Number, local.Position, local.Rotation);
		var world = go.Parent is { } parent ? parent.WorldTransform.ToWorld( local ) : local;
		if ( master is null )
			return (-1, world.Position, world.Rotation);
		var space = master.GameObject.WorldTransform;
		return (master.Number, space.PointToLocal( world.Position ), space.RotationToLocal( world.Rotation ));
	}

	/// <summary>
	/// Its <see cref="Placement(Doom3Entity)"/> at a game time (milliseconds) of the host's. A func_mover or a door moves in the
	/// scripts' frames, 60 a second, which don't fall on fixed updates, so where it is when a message is made is where it
	/// was at its last frame; played back by the message's time, it would move one frame's way in some messages and two in
	/// others. So it's worked out at the message's game time from its motion.
	/// </summary>
	(int Master, Vector3 Position, Rotation Rotation) PlacementAt( Tracked t, float? gameTime )
	{
		if ( t.Mover is not Component { IsValid: true } || t.Mover is not { } mover || gameTime is not { } time || mover.LocalAt( time ) is not { } local )
		{
			var placement = Placement( t.Entity );
			return t.Turns ? (placement.Master, placement.Position, t.SpawnRotation) : placement;
		}
		return Placement( t.Entity, new Transform( local.Position, local.Rotation, t.Entity.LocalScale ) );
	}

	/// <summary>
	/// Whether it is, or is bound into, a network object, which the engine moves and removes: map props that roll
	/// around (see <c>MapBuilder</c>).
	/// </summary>
	internal static bool IsNetworked( GameObject go )
	{
		for ( var at = go; at.IsValid() && at != at.Scene; at = at.Parent )
		{
			if ( at != go && at.Components.Get<Doom3Entity>() is null )
				break;
			// Kept out of what it's under: every machine has its own.
			if ( at.NetworkMode == NetworkMode.Never )
				return false;
			if ( at.Network.Active || at.NetworkMode == NetworkMode.Object )
				return true;
		}
		return false;
	}

	// ---- On the host

	/// <summary>
	/// On the host: an entity is about to be bound to something, or was just let go. A rotater is sent from now on. A network
	/// object (a barrel that alphalabs3's crane picks up) is sent as well while it's bound: the engine sends its place in its
	/// parent, which isn't a network object, so clients don't find it and would take that for a place in the world. The
	/// engine stops sending it meanwhile, and clients keep it in its master (see <see cref="Hold"/>).
	/// </summary>
	internal void Rebinding( Doom3Entity entity, bool bound )
	{
		if ( !IsAuthority || Scene.IsEditor || entity.Number < 0 )
			return;
		var t = Track( entity.Number );
		t.Rebound = true;
		if ( t.Turns || entity.Components.Get<Doom3JointFollower>() is not null )
			t.Excluded = entity.GameObject.Flags.Contains( GameObjectFlags.Static );
		if ( !t.Networked )
			return;
		var network = entity.GameObject.Network;
		if ( bound )
		{
			t.Held = true;
			// The host's meanwhile: the rigidbody of one that a client owns (it carried it before) puts it back here.
			network.DropOwnership();
			network.SetOwnerTransfer( OwnerTransfer.Fixed );
			network.Flags |= NetworkFlags.NoTransformSync;
		}
		else
		{
			// As the map gives its props (MapBuilder.SetNetworkModes).
			network.SetOwnerTransfer( OwnerTransfer.Takeover );
			network.Flags &= ~NetworkFlags.NoTransformSync;
		}
	}

	/// <summary>
	/// Hides or shows an entity, and on the host keeps that for clients and sends it to them. A door hides and shows its
	/// whole team (idDoor::Hide / Show, gamex86.dll 0x1005eda0 / 0x10061b90, go to the team master and walk the team),
	/// each member being kept and sent as itself.
	/// </summary>
	public static void Hide( Doom3Entity entity, bool hidden )
	{
		if ( !entity.IsValid() )
			return;
		var members = entity.Components.Get<Doom3Door>() is { } door
			? door.TeamDoors().Select( x => x.Components.Get<Doom3Entity>() ).Where( x => x.IsValid() ).Prepend( entity ).Distinct().ToArray()
			: [entity];
		foreach ( var member in members )
		{
			bool changes = IsAuthority && member.IsHidden != hidden;
			// While its colliders are there.
			if ( changes && hidden )
				Doom3Navigation.Get( member.Scene )?.Changed( member.GameObject );
			Doom3EntityEvents.SetHidden( member, hidden );
			if ( changes && !hidden )
				Doom3Navigation.Get( member.Scene )?.Changed( member.GameObject );
			if ( !IsAuthority || member.Number < 0 || Get( member.Scene ) is not { } sync )
				continue;
			sync.Track( member.Number ).Hidden = hidden ? 1 : 0;
			sync.Queue( new Change( HiddenTag, member.Number, hidden, 0 ) );
		}
	}

	/// <summary>
	/// Sets one of an entity's keys (its spawnArgs) while the game runs, as script <c>setKey</c> (gamex86.dll 0x1001cc30:
	/// spawnArgs.Set and nothing else), <c>target_setkeyval</c>, a GUI's <c>setkeyval</c> and <c>setGuiParm</c>'s <c>gui_</c>
	/// keys do. On the host the key goes to clients (record 15) and is kept for those that join: only keys set this way
	/// are sent, never the map's own. On a client only the key is set; whatever else the change does (a door's lock, a GUI's
	/// state, a light's colour) reaches it by its own record.
	/// </summary>
	public static void SetKey( Doom3Entity entity, string key, string value )
	{
		if ( !entity.IsValid() || string.IsNullOrEmpty( key ) )
			return;
		value ??= "";
		(entity.Keys ??= new( StringComparer.OrdinalIgnoreCase ))[key] = value;
		if ( !IsAuthority || entity.Number < 0 || Get( entity.Scene ) is not { } sync )
			return;
		var sent = sync.Track( entity.Number ).SetKeys ??= new( StringComparer.OrdinalIgnoreCase );
		// A script may set the same value over and over: clients have it already.
		if ( sent.TryGetValue( key, out var last ) && last == value )
			return;
		sent[key] = value;
		sync.QueueKey( entity.Number, key, value );
	}

	/// <summary>
	/// Queues a key change, once per entity and key a message: a script that sets a GUI parm to a new value every frame
	/// (setGuiParm keeps <c>gui_</c> keys as the entity's) would otherwise queue one change a frame, ~60 in each message at
	/// a 60 Hz script frame against 50 messages a second. A later value overwrites the one queued.
	/// </summary>
	void QueueKey( int number, string key, string value )
	{
		if ( !Networking.IsActive || !Networking.IsHost || Scene.IsEditor )
			return;
		if ( queuedKeys.TryGetValue( (number, key), out int index ) && index < changes.Count && changes[index].Tag == KeyTag )
		{
			var queued = changes[index];
			queued.Path = value;
			changes[index] = queued;
			return;
		}
		queuedKeys[(number, key)] = changes.Count;
		changes.Add( new Change( KeyTag, number, false, 0 ) { Text = key, Path = value } );
	}

	/// <summary>
	/// What was done to an entity since it spawned, for a save: the keys set since and the model it was given (null if none
	/// was), and whether it has moved or been bound to something else since. Not told of a network object, which physics moves.
	/// </summary>
	internal (IReadOnlyDictionary<string, string> Keys, string Model, bool Moved) ChangesOf( Doom3Entity entity )
	{
		// A disabled one isn't registered, but what was done to it is still known.
		if ( !tracked.TryGetValue( entity.Number, out var t ) || t.Entity is not null && t.Entity != entity )
			return default;
		var (master, position, rotation) = Placement( entity );
		return (t.SetKeys, t.Model, !t.Networked && t.HasSpawn && (master != t.SpawnMaster || !position.Equals( t.SpawnPosition ) || !rotation.Equals( t.SpawnRotation )));
	}

	/// <summary>Hides or shows an entity as a save has it, itself only: the other doors of its team have records of their own.</summary>
	internal void RestoreHidden( Doom3Entity entity, bool hidden )
	{
		Doom3EntityEvents.SetHidden( entity, hidden );
		Track( entity.Number ).Hidden = hidden ? 1 : 0;
		Queue( new Change( HiddenTag, entity.Number, hidden, 0 ) );
	}

	/// <summary>The host is about to remove an entity: clients remove theirs.</summary>
	internal void Removed( Doom3Entity entity )
	{
		if ( !IsAuthority || entity.Number < 0 )
			return;
		entity.IsRemovalKnown = true;
		// Nothing is kept of one made at run time: clients that join later never had it (comm1 makes and removes pipes for as
		// long as it runs).
		if ( entity.IsSpawned )
		{
			if ( tracked.TryGetValue( entity.Number, out var t ) )
				StopMoving( t );
			tracked.Remove( entity.Number );
		}
		else
			Track( entity.Number ).Removed = true;
		Queue( new Change( RemovedTag, entity.Number, false, 0 ) );
	}

	/// <summary>The host made an entity at run time: clients make theirs from the same keys.</summary>
	internal void Spawned( Doom3Entity entity, IReadOnlyDictionary<string, string> keys )
	{
		if ( !IsAuthority || entity.Number < 0 )
			return;
		Queue( new Change( SpawnTag, entity.Number, false, 0 ) { Keys = keys } );
	}

	/// <summary><c>setModel</c> changed what an entity draws on the host.</summary>
	internal void ModelSet( Doom3Entity entity, string model )
	{
		if ( !IsAuthority || entity.Number < 0 )
			return;
		Track( entity.Number ).Model = model;
		Queue( new Change( ModelTag, entity.Number, false, 0 ) { Text = model } );
	}

	/// <summary>A rotater was started or stopped on the host.</summary>
	internal void RotaterChanged( Doom3Rotating rotating )
	{
		if ( !IsAuthority || rotating.Components.Get<Doom3Entity>() is not { Number: >= 0 } entity )
			return;
		var (on, turned, frame) = rotating.State;
		Queue( new Change( RotaterTag, entity.Number, on, turned, frame ) );
	}

	/// <summary>An entity's shader parms changed on the host.</summary>
	internal void ParmsChanged( Doom3ShaderParms parms )
	{
		if ( !IsAuthority || parms.Components.Get<Doom3Entity>() is not { Number: >= 0 } entity || !Networking.IsActive )
			return;
		QueueState( ParmsTag, entity.Number, parms );
	}

	/// <summary>A light's state changed on the host.</summary>
	internal void LightChanged( Doom3Light light )
	{
		if ( !IsAuthority || light.Components.GetInAncestorsOrSelf<Doom3Entity>() is not { Number: >= 0 } entity || !Networking.IsActive )
			return;
		QueueState( LightTag, entity.Number, light );
	}

	/// <summary>
	/// Queues an entity's shader parms or light state, written when the message is (<see cref="WriteState"/>). An entity's
	/// state goes once per message, as it is then, and not at all if it's what clients were last sent: map scripts set them
	/// every frame in loops (doom_util.script's fadeOutEnt, setColor each frame; map_hellhole.script, four setShaderParm a
	/// frame on one entity), and queueing a whole state per call would send it even when nothing had changed.
	/// </summary>
	void QueueState( byte tag, int number, Component source )
	{
		if ( !Networking.IsActive || !Networking.IsHost || Scene.IsEditor || !queuedStates.Add( (tag, number) ) )
			return;
		changes.Add( new Change( tag, number, false, 0 ) { Source = source } );
	}

	/// <summary>Writes a queued state (see <see cref="QueueState"/>) unless clients have it already.</summary>
	void WriteState( ref ByteStream stream, Change change )
	{
		byte[] data = change.Source switch
		{
			Doom3ShaderParms parms when parms.IsValid() => StateOf( parms ),
			Doom3Light light when light.IsValid() => StateOf( light ),
			_ => null,
		};
		if ( data is null )
			return;
		var t = Track( change.Number );
		ref var sent = ref change.Tag == LightTag ? ref t.SentLight : ref t.SentParms;
		if ( sent is not null && data.AsSpan().SequenceEqual( sent ) )
			return;
		sent = data;
		change.Data = data;
		WriteChange( ref stream, change );
	}

	/// <summary>An entity's spawn time was set on the host (record 11).</summary>
	internal void SpawnTimeSet( Doom3Entity world )
	{
		if ( !IsAuthority || world.Number < 0 || world.SpawnTime is not { } time )
			return;
		Queue( new Change( SpawnTimeTag, world.Number, false, 0, time ) );
	}

	/// <summary>What an entity's sound emitter plays changed on the host.</summary>
	internal void SoundChanged( Doom3SoundEmitter emitter )
	{
		if ( !IsAuthority || emitter.Components.Get<Doom3Entity>() is not { Number: >= 0 } entity || !Networking.IsActive )
			return;
		Queue( new Change( SoundTag, entity.Number, false, 0, data: StateOf( emitter ) ) );
	}

	/// <summary>Damage changed what an entity that takes it is on the host (see <see cref="Doom3Damageable"/>).</summary>
	internal void DamageChanged( Doom3Entity entity, byte phase )
	{
		if ( !IsAuthority || entity.Number < 0 )
			return;
		Track( entity.Number ).Damage = phase;
		Queue( new Change( DamageTag, entity.Number, false, phase ) );
	}

	/// <summary>An fx entity started or stopped on the host (see <see cref="Doom3Fx"/>).</summary>
	internal void FxChanged( Doom3Fx fx )
	{
		if ( !IsAuthority || fx.Components.Get<Doom3Entity>() is not { Number: >= 0 } entity || !Networking.IsActive )
			return;
		Queue( new Change( FxTag, entity.Number, false, 0, data: StateOf( fx ) ) );
	}

	static byte[] StateOf( Doom3Fx fx )
	{
		var stream = ByteStream.Create( 64 );
		try
		{
			fx.Write( ref stream );
			return stream.ToArray();
		}
		finally
		{
			stream.Dispose();
		}
	}

	static byte[] StateOf( Doom3SoundEmitter emitter )
	{
		var stream = ByteStream.Create( 128 );
		try
		{
			emitter.Write( ref stream );
			return stream.ToArray();
		}
		finally
		{
			stream.Dispose();
		}
	}

	static byte[] StateOf( Doom3ShaderParms parms )
	{
		var stream = ByteStream.Create( 128 );
		try
		{
			parms.Write( ref stream );
			return stream.ToArray();
		}
		finally
		{
			stream.Dispose();
		}
	}

	static byte[] StateOf( Doom3Light light )
	{
		var stream = ByteStream.Create( 160 );
		try
		{
			light.Write( ref stream );
			return stream.ToArray();
		}
		finally
		{
			stream.Dispose();
		}
	}

	void Queue( Change change )
	{
		if ( Networking.IsActive && Networking.IsHost && !Scene.IsEditor )
			changes.Add( change );
	}

	/// <summary>Profiler scope for the host's pass over every tracked entity, under the engine's System.Doom3EntitySync.Doom3EntitySync.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeTransforms = new( "Doom3EntitySync.WriteTransforms" );

	/// <summary>Profiler scope for writing the queued changes (states written then, see <see cref="QueueState"/>) into the host's message.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeChanges = new( "Doom3EntitySync.WriteChanges" );

	/// <summary>
	/// Each fixed update on the host: now and then the game clock, what moved or was rebound since the last message and the
	/// other changes, in one message of this fixed update's time. Nothing with no Doom 3 content in the scene, and off a
	/// Doom 3 map only a message that has something in it.
	/// </summary>
	void SendChanges()
	{
		if ( Scene.IsEditor || !Networking.IsActive || !Networking.IsHost )
		{
			changes.Clear();
			queuedStates.Clear();
			queuedKeys.Clear();
			return;
		}
		var scripts = Doom3ScriptSystem.Get( Scene );
		if ( askedWhileHeld.Count > 0 && scripts is not { IsHeld: true } )
		{
			var asked = askedWhileHeld.ToArray();
			askedWhileHeld.Clear();
			foreach ( var id in asked )
				SendState( Connection.Find( id ) );
		}
		// Its map went for another Doom 3 map that hasn't started: that may have failed, or been given up for something else.
		if ( mapName is { Length: > 0 } && !hostWorld.IsValid() )
			HostMapLeft();
		// Between two Doom 3 maps too, as HostMapLeft keeps the old one's name until the next starts.
		bool onMap = hostWorld.IsValid() || mapName is { Length: > 0 };
		bool content = onMap || weapons.Count > 0 || Doom3Spawner.Get( Scene ) is { HasLive: true };
		if ( !content && changes.Count == 0 && scripts is not { GlobalsChanged: true } )
		{
			// The first message after this is stamped with its scene time, as the first of all is.
			hasStamp = false;
			return;
		}
		double now = Time.NowDouble;
		double stamp = Stamp( now );
		// The game time movers are sent at, which the message is also stamped with for playing them back (see playback).
		float? gameTime = scripts?.GameTimeAt( now );
		var stream = ByteStream.Create( 256 );
		try
		{
			stream.Write( (byte)0 );
			stream.Write( stamp );
			stream.Write( gameTime is { } ms ? ms / 1000.0 : now );
			stream.Write( mapLoad );
			int empty = stream.Length;
			// The clock and the map before the rest: the first message after a quiet time may spawn something, which a client
			// builds by the game clock, and one that joined meanwhile can't tell what load this is without its record 14.
			if ( now - clockSent >= ClockInterval && scripts is not null )
			{
				clockSent = now;
				var (frame, at) = scripts.Clock;
				stream.Write( ClockTag );
				stream.Write( frame );
				stream.Write( at );
				// The map too, for a client that missed the message it was first in.
				if ( mapName is not null )
					WriteChange( ref stream, MapChange() );
			}
			using ( ScopeTransforms.Start() )
			foreach ( var t in tracked.Values )
			{
				if ( t.Entity is not { } entity || !entity.IsValid() || !t.IsSent )
					continue;
				var (master, position, rotation) = PlacementAt( t, gameTime );
				// Told this once that it's let go, and the engine sends it again.
				if ( t.Networked && master < 0 )
					t.Held = false;
				if ( !t.HasSent )
				{
					t.HasSent = true;
					(t.SentMaster, t.SentPosition, t.SentRotation) = (t.SpawnMaster, t.SpawnPosition, t.SpawnRotation);
				}
				if ( master == t.SentMaster && position == t.SentPosition && rotation == t.SentRotation )
					continue;
				(t.SentMaster, t.SentPosition, t.SentRotation) = (master, position, rotation);
				WriteTransform( ref stream, t.Number, master, position, rotation );
			}
			using ( ScopeChanges.Start() )
			{
				foreach ( var change in changes )
				{
					if ( change.Source is not null )
						WriteState( ref stream, change );
					else
						WriteChange( ref stream, change );
				}
			}
			changes.Clear();
			queuedStates.Clear();
			queuedKeys.Clear();
			if ( scripts is { GlobalsChanged: true } )
			{
				scripts.GlobalsChanged = false;
				WriteGlobals( ref stream, scripts );
			}
			// Off a map nothing moves that clients play back (what weapons spawn stays where it is), so an empty message has no use.
			if ( !onMap && stream.Length == empty )
				return;
			// On a map it's sent even with nothing in it (every fixed update): clients' playback never passes the newest message's
			// game time, so on a quiet map a mover's last place was the newest for up to a second (till the next game clock),
			// playback waited there, and the next move a moment later was played back that much late, closing at 10% a
			// second (Mars City 1, a door opened 0.5 s after another stopped: up to 923 ms behind, 151 ms on average).
			stream.Write( EndTag );
			Doom3Entity.ReceiveSync( stream.ToArray() );
		}
		finally
		{
			stream.Dispose();
		}
	}

	/// <summary>
	/// On the host: the scene time a fixed update's message is stamped with, which clients follow the host's clock by
	/// (<see cref="HostNow"/>) and take its game rate against (positions are played back by the message's game time,
	/// see <see cref="playback"/>).
	/// </summary>
	/// <remarks>
	/// Movers are sent where they are at the step's game time, and game time leaves out scene time the physics never ran
	/// while the host is too slow (<see cref="Doom3ScriptSystem.DroppedTime"/>): at 10 frames a second its two steps a frame
	/// are 20 ms apart in game time but 20 then 80 ms apart in scene time, so stamped with scene time a client played a lift
	/// back at full speed and then a quarter of it, by turns, and threw its rider. So the stamp is the step's game clock
	/// (scene time less what was taken out, even from step to step) plus what was taken out added back smoothly: it follows
	/// scene time on average, as clients' clocks need, and goes on evenly, so a lift is played back at an even (slower)
	/// speed. While nothing is taken out (normal speed, and single hitches, which game time doesn't leave out) it's the
	/// scene time itself.
	/// </remarks>
	double Stamp( double now )
	{
		double dropped = Doom3ScriptSystem.Get( Scene )?.DroppedTime ?? 0;
		if ( !hasStamp || Math.Abs( dropped - stampDropped ) > DelaySnap )
		{
			(stampDropped, stampDroppedStep, hasStamp) = (dropped, 0, true);
		}
		else
		{
			// The amount taken out a step, averaged (it comes as a whole frame's worth at every other step at 10 frames a
			// second), and what's left over closed a little at a time.
			stampDroppedStep += (dropped - lastDropped - stampDroppedStep) * 0.1;
			stampDropped += stampDroppedStep + (dropped - stampDropped) * 0.05;
		}
		lastDropped = dropped;
		return now - dropped + stampDropped;
	}

	double stampDropped, stampDroppedStep, lastDropped;
	bool hasStamp;

	/// <summary>
	/// On the host: clients that asked for the state while a save's map was still being put back. It takes the host half a
	/// second, and a client that's quick to load gets its map in that time (mc_underground).
	/// </summary>
	readonly List<Guid> askedWhileHeld = [];

	/// <summary>On the host: everything a client that joined needs, to it alone.</summary>
	internal void SendState( Connection connection )
	{
		if ( !Networking.IsHost || connection is null )
			return;
		// What it is now is about to be replaced, and not all of that goes to clients as changes do.
		if ( Doom3ScriptSystem.Get( Scene ) is { IsHeld: true } )
		{
			if ( !askedWhileHeld.Contains( connection.Id ) )
				askedWhileHeld.Add( connection.Id );
			return;
		}
		var stream = ByteStream.Create( 4096 );
		try
		{
			var (frame, at) = Doom3ScriptSystem.Get( Scene )?.Clock ?? (0, Time.NowDouble);
			stream.Write( (byte)1 );
			stream.Write( frame );
			stream.Write( at );
			stream.Write( mapLoad );
			// Which map it is first, so that the client can tell whether it has it.
			if ( mapName is not null )
				WriteChange( ref stream, MapChange() );
			// What was made at run time first, so that it's there before what names it.
			if ( Doom3Spawner.Get( Scene ) is { } spawner )
				foreach ( var spawned in spawner.Live )
					WriteChange( ref stream, new Change( SpawnTag, spawned.Number, false, 0 ) { Keys = spawned.Keys } );
			foreach ( var t in tracked.Values )
			{
				if ( t.Removed )
				{
					WriteChange( ref stream, new Change( RemovedTag, t.Number, false, 0 ) );
					continue;
				}
				if ( t.Entity is not { } entity || !entity.IsValid() )
					continue;
				if ( t.IsSent )
				{
					var (master, position, rotation) = PlacementAt( t, null );
					if ( master != t.SpawnMaster || position != t.SpawnPosition || rotation != t.SpawnRotation )
						WriteTransform( ref stream, t.Number, master, position, rotation );
				}
				// Keys set while it ran, before what reads them could.
				if ( t.SetKeys is not null )
					foreach ( var (key, value) in t.SetKeys )
						WriteChange( ref stream, new Change( KeyTag, t.Number, false, 0 ) { Text = key, Path = value } );
				if ( t.Hidden >= 0 )
					WriteChange( ref stream, new Change( HiddenTag, t.Number, t.Hidden == 1, 0 ) );
				if ( t.Model is not null )
					WriteChange( ref stream, new Change( ModelTag, t.Number, false, 0 ) { Text = t.Model } );
				if ( entity.Components.Get<Doom3Rotating>() is { } rotating )
				{
					var (on, turned, turnedAt) = rotating.State;
					WriteChange( ref stream, new Change( RotaterTag, t.Number, on, turned, turnedAt ) );
				}
				// The light before its model's parms, which may differ from what the light would give them.
				if ( Doom3Light.Of( entity ) is { Changed: true } light )
					WriteChange( ref stream, new Change( LightTag, t.Number, false, 0, data: StateOf( light ) ) );
				if ( entity.Components.Get<Doom3ShaderParms>() is { Changed: true } parms )
					WriteChange( ref stream, new Change( ParmsTag, t.Number, false, 0, data: StateOf( parms ) ) );
				if ( entity.IsWorld && entity.SpawnTime is { } spawnTime )
					WriteChange( ref stream, new Change( SpawnTimeTag, t.Number, false, 0, spawnTime ) );
				if ( entity.Components.Get<Doom3SoundEmitter>() is { Changed: true } emitter )
					WriteChange( ref stream, new Change( SoundTag, t.Number, false, 0, data: StateOf( emitter ) ) );
				// After its sound, whose amplitude its lights may read.
				if ( entity.Components.Get<Doom3Fx>() is { Changed: true } fx )
					WriteChange( ref stream, new Change( FxTag, t.Number, false, 0, data: StateOf( fx ) ) );
				if ( t.Damage >= 0 )
					WriteChange( ref stream, new Change( DamageTag, t.Number, false, t.Damage ) );
			}
			if ( Doom3ScriptSystem.Get( Scene ) is { HasGlobals: true } withGlobals )
				WriteGlobals( ref stream, withGlobals );
			if ( Doom3GuiFocus.Get( Scene ) is { } focus )
			{
				foreach ( var gui in focus.All.ToArray() )
				{
					if ( !gui.IsValid() || !gui.HasHistory )
						continue;
					stream.Write( GuiTag );
					gui.WriteHistory( ref stream );
				}
			}
			stream.Write( EndTag );
			var data = stream.ToArray();
			using ( Rpc.FilterInclude( connection ) )
			{
				Doom3Entity.ReceiveSync( data );
				Doom3Progression.Get( Scene )?.Send();
				Doom3ScriptSystem.Get( Scene )?.SendAllSharedGlobals();
			}
		}
		finally
		{
			stream.Dispose();
		}
	}

	static void WriteGlobals( ref ByteStream stream, Doom3ScriptSystem scripts )
	{
		stream.Write( GlobalsTag );
		foreach ( var value in scripts.GlobalParms )
			stream.Write( value );
	}

	static void WriteTransform( ref ByteStream stream, int number, int master, Vector3 position, Rotation rotation )
	{
		stream.Write( TransformTag );
		stream.Write( number );
		stream.Write( master );
		stream.Write( position.x );
		stream.Write( position.y );
		stream.Write( position.z );
		stream.Write( rotation.x );
		stream.Write( rotation.y );
		stream.Write( rotation.z );
		stream.Write( rotation.w );
	}

	static void WriteChange( ref ByteStream stream, Change change )
	{
		stream.Write( change.Tag );
		stream.Write( change.Number );
		switch ( change.Tag )
		{
			case HiddenTag:
				stream.Write( (byte)(change.Flag ? 1 : 0) );
				break;
			case RotaterTag:
				stream.Write( (byte)(change.Flag ? 1 : 0) );
				stream.Write( change.Value );
				stream.Write( change.Frame );
				break;
			case SpawnTimeTag:
				stream.Write( (int)change.Frame );
				break;
			case ParmsTag or LightTag or SoundTag or FxTag:
				stream.WriteArray( change.Data ?? [] );
				break;
			case ModelTag:
				stream.Write( change.Text ?? "" );
				break;
			case DamageTag:
				stream.Write( (byte)change.Value );
				break;
			case MapTag:
				stream.Write( change.Text ?? "" );
				stream.Write( change.Path ?? "" );
				stream.Write( change.Instance );
				break;
			case KeyTag:
				stream.Write( change.Text ?? "" );
				stream.Write( change.Path ?? "" );
				break;
			case SpawnTag:
				var keys = change.Keys ?? new Dictionary<string, string>();
				stream.Write( keys.Count );
				foreach ( var (key, value) in keys )
				{
					stream.Write( key ?? "" );
					stream.Write( value ?? "" );
				}
				break;
		}
	}

	// ---- On a client

	/// <summary>Asks the host for everything that happened before this client's map was there.</summary>
	internal void RequestState()
	{
		if ( !Networking.IsActive || Networking.IsHost )
			return;
		awaiting = true;
		awaitingSince = 0;
		Doom3Entity.RequestSync();
	}

	/// <summary>A message from the host (see the class for its layout).</summary>
	internal void Receive( byte[] data )
	{
		if ( IsAuthority || Scene.IsEditor )
			return;
		var stream = ByteStream.CreateReader( data );
		bool full = false, apply = false;
		try
		{
			full = stream.Read<byte>() == 1;
			readingFull = full;
			double hostGame = 0;
			if ( full )
			{
				long frame = stream.Read<long>();
				double at = stream.Read<double>();
				Doom3ScriptSystem.Get( Scene )?.SetFrame( frame, at );
			}
			else
			{
				double hostTime = stream.Read<double>();
				hostGame = stream.Read<double>();
				if ( delays.Count == 0 || RealTime.NowDouble - delays[^1].At > DelayWindow )
					NoteStart();
				NoteDelay( hostTime );
				NoteGame( hostTime, hostGame );
			}
			int load = stream.Read<int>();
			if ( load != hostLoad )
				HostMapChanged( load );
			// Only what's of the map load this machine's map was built for; the rest is read past.
			apply = builtLoad == load;
			while ( true )
			{
				byte tag = stream.Read<byte>();
				if ( tag == EndTag )
					break;
				if ( tag == GuiTag )
				{
					Doom3Gui.ReadHistory( ref stream, apply ? Doom3GuiFocus.Get( Scene ) : null );
					continue;
				}
				if ( tag == GlobalsTag )
				{
					var values = new float[Formats.Expression.ParmCount];
					for ( int i = 0; i < values.Length; i++ )
						values[i] = stream.Read<float>();
					if ( apply )
						Doom3ScriptSystem.Get( Scene )?.SetGlobals( values );
					continue;
				}
				if ( tag == ClockTag )
				{
					// The game clock goes on across maps.
					long frame = stream.Read<long>();
					double at = stream.Read<double>();
					Doom3ScriptSystem.Get( Scene )?.SetFrame( frame, at );
					continue;
				}
				if ( tag == MapTag )
				{
					// A level change that this machine saw happen: its own players wait for the next map and then go to its
					// start. One that joins with that map in the scene it's sent is placed by Sandbox, as on any map.
					hostIsLevelChange = stream.Read<int>() != 0;
					if ( loadChanged )
						LeaveMap();
					loadChanged = false;
					hostMapName = stream.Read<string>() ?? "";
					hostMapPath = stream.Read<string>() ?? "";
					hostInstance = stream.Read<Guid>();
					// No Doom 3 map on the host: nothing of one to wait for.
					if ( hostMapName.Length == 0 )
						awaiting = false;
					Follow();
					apply = builtLoad == load;
					continue;
				}
				// What isn't applied goes to an entry that isn't kept.
				int number = stream.Read<int>();
				var t = apply ? Track( number ) : new Tracked { Number = number };
				switch ( tag )
				{
					case TransformTag:
						ReceiveTransform( ref stream, t, full, hostGame );
						break;
					case HiddenTag:
						t.Hidden = stream.Read<byte>() != 0 ? 1 : 0;
						if ( t.Entity.IsValid() )
							Doom3EntityEvents.SetHidden( t.Entity, t.Hidden == 1 );
						break;
					case RemovedTag:
						if ( !apply )
							break;
						t.Removed = true;
						Remove( t );
						// One made at run time is gone for good; nothing is kept of it.
						if ( t.SpawnKeys is not null || t.Entity is { IsSpawned: true } )
							tracked.Remove( t.Number );
						break;
					case SpawnTag:
					{
						int count = stream.Read<int>();
						var keys = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
						for ( int i = 0; i < count; i++ )
						{
							var key = stream.Read<string>() ?? "";
							keys[key] = stream.Read<string>() ?? "";
						}
						t.SpawnKeys = keys;
						if ( apply )
							BuildSpawned( t );
						break;
					}
					case ModelTag:
						t.Model = stream.Read<string>() ?? "";
						if ( t.Entity.IsValid() )
							Doom3Spawner.Get( Scene )?.ApplyModel( t.Entity, t.Model );
						break;
					case RotaterTag:
						t.HasRotater = true;
						t.RotaterOn = stream.Read<byte>() != 0;
						t.Turned = stream.Read<float>();
						t.TurnedAt = stream.Read<long>();
						if ( t.Entity.IsValid() )
							t.Entity.Components.Get<Doom3Rotating>()?.SetState( t.RotaterOn, t.Turned, t.TurnedAt );
						break;
					case ParmsTag:
						t.Parms = stream.ReadArray<byte>();
						if ( t.Entity.IsValid() )
							ApplyParms( t );
						break;
					case LightTag:
						t.Light = stream.ReadArray<byte>();
						if ( t.Entity.IsValid() )
							ApplyLight( t );
						break;
					case SpawnTimeTag:
						t.SpawnTime = stream.Read<int>();
						if ( t.Entity.IsValid() )
							t.Entity.SpawnTime = t.SpawnTime;
						break;
					case SoundTag:
						t.Sound = stream.ReadArray<byte>();
						if ( t.Entity.IsValid() )
							ApplySound( t );
						break;
					case FxTag:
						t.Fx = stream.ReadArray<byte>();
						if ( t.Entity.IsValid() )
							ApplyFx( t );
						break;
					case DamageTag:
						t.Damage = stream.Read<byte>();
						if ( t.Entity.IsValid() )
							t.Entity.Components.Get<Doom3Damageable>()?.ApplyPhase( (Doom3Damageable.Phase)t.Damage );
						break;
					case KeyTag:
					{
						var key = stream.Read<string>() ?? "";
						var value = stream.Read<string>() ?? "";
						(t.SetKeys ??= new( StringComparer.OrdinalIgnoreCase ))[key] = value;
						if ( t.Entity.IsValid() )
						{
							(t.Entity.Keys ??= new( StringComparer.OrdinalIgnoreCase ))[key] = value;
							if ( key == Doom3Animated.StateKey )
								t.Entity.Components.Get<Doom3Animated>()?.Apply();
						}
						break;
					}
					default:
						Log.Warning( $"Doom 3 entity sync: unknown record {tag}" );
						return;
				}
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3 entity sync: can't read a message from the host: {ex.Message}" );
		}
		finally
		{
			stream.Dispose();
			readingFull = false;
			// A whole state for a map this machine hasn't got yet isn't the answer it waits for.
			if ( full && apply )
				awaiting = false;
		}
	}

	/// <summary>
	/// On a client: the first message, or the first after the host sent nothing for a while (<see cref="DelayWindow"/>), as it
	/// does with no Doom 3 content. The host's game rate is taken from here on: across the gap it would have in it whatever
	/// held the host up meanwhile, such as loading the map that the messages start for. <see cref="newestGame"/> is kept, as
	/// it's what shows <see cref="NoteGame"/> that this message isn't a late one.
	/// </summary>
	void NoteStart()
	{
		rateWindow.Clear();
		gameRate = 1;
		settleUntil = RealTime.NowDouble + 0.5;
	}

	/// <summary>
	/// On a client: whether the host sent anything in the last <see cref="DelayWindow"/> seconds. It's silent while it has no
	/// Doom 3 content, and <see cref="NoteStart"/> starts the clocks again when it isn't any more.
	/// </summary>
	bool Receiving => delays.Count > 0 && RealTime.NowDouble - delays[^1].At <= DelayWindow;

	/// <summary>How long a message from the host took to arrive (see <see cref="delays"/>).</summary>
	void NoteDelay( double hostTime )
	{
		double now = RealTime.NowDouble;
		delays.Add( (now, now - hostTime) );
		int old = 0;
		while ( old < delays.Count - 1 && delays[old].At < now - DelayWindow )
			old++;
		if ( old > 0 )
			delays.RemoveRange( 0, old );
		delay = double.PositiveInfinity;
		foreach ( var (_, d) in delays )
			delay = Math.Min( delay, d );
		if ( !hasDelay || now < settleUntil || Math.Abs( delay - appliedDelay ) > DelaySnap )
			appliedDelay = delay;
		hasDelay = true;
	}

	/// <summary>
	/// On a client: a message's game time (see <see cref="playback"/>). The host's game rate is its game time over its scene
	/// stamps across the last <see cref="RateWindow"/> seconds: both are the host's clocks, so neither this machine's frames
	/// nor how the messages travelled change it.
	/// </summary>
	void NoteGame( double hostTime, double hostGame )
	{
		if ( hasGame && hostGame < newestGame - 1 )
		{
			// Far back: a map the host started again (game time is the frame count, which goes on across maps, but be safe).
			rateWindow.Clear();
			hasGame = false;
		}
		rateWindow.Add( (hostTime, hostGame) );
		int old = 0;
		while ( old < rateWindow.Count - 2 && rateWindow[old].Stamp < hostTime - RateWindow )
			old++;
		if ( old > 0 )
			rateWindow.RemoveRange( 0, old );
		var (firstStamp, firstGame) = rateWindow[0];
		if ( hostTime - firstStamp > RateWindow * 0.5 )
		{
			double rate = (hostGame - firstGame) / (hostTime - firstStamp);
			// A host at normal speed is followed at exactly its speed, so that nothing is played back unevenly by noise.
			gameRate = rate >= 0.97 ? 1 : Math.Clamp( rate, MinGameRate, 1 );
		}
		if ( !hasGame )
		{
			(newestGame, hasGame) = (hostGame, true);
			return;
		}
		double spacing = hostGame - newestGame;
		if ( spacing <= 0 )
			return;
		// The first message this frame came straight after the last one before it: so the time since that frame is how late
		// it was (see Interpolate). Not after a pause in what the host sends (nothing moved), which isn't a late message.
		if ( !arrivedThisFrame )
			contiguousThisFrame = spacing <= gameStep * 2.5;
		arrivedThisFrame = true;
		if ( spacing <= gameStep * 3 )
			gameStep = Math.Max( gameStep + (spacing - gameStep) * 0.2, 0.001 );
		newestGame = hostGame;
	}

	/// <summary>Seconds of the host's stamps over which its game rate is taken.</summary>
	const double RateWindow = 1;

	/// <summary>The slowest game rate taken: the host is then taken to have stopped, and playback waits for its messages.</summary>
	const double MinGameRate = 0.02;

	/// <summary>On a client: the host's game time over its scene time lately, 1 at normal speed (see <see cref="NoteGame"/>).</summary>
	double gameRate = 1;
	readonly List<(double Stamp, double Game)> rateWindow = [];

	/// <summary>On a client: the newest game time a message was stamped with, and how far apart they are stamped (a fixed update's time).</summary>
	double newestGame, gameStep = 1.0 / 50;
	bool hasGame;

	/// <summary>On a client: whether a message came since the last frame, and whether the first of them followed straight on from the last before.</summary>
	bool arrivedThisFrame, contiguousThisFrame;

	void ReceiveTransform( ref ByteStream stream, Tracked t, bool full, double hostTime )
	{
		int master = stream.Read<int>();
		var position = new Vector3( stream.Read<float>(), stream.Read<float>(), stream.Read<float>() );
		var rotation = new Rotation( stream.Read<float>(), stream.Read<float>(), stream.Read<float>(), stream.Read<float>() );
		t.HasTarget = true;
		t.Master = master;
		t.Position = position;
		t.Rotation = rotation;
		MoveTo( t, full, hostTime );
	}

	/// <summary>Everything kept for an entity, given to it when it's there.</summary>
	void ApplyAll( Tracked t )
	{
		if ( t.Removed )
		{
			Remove( t );
			return;
		}
		if ( t.SetKeys is not null )
			foreach ( var (key, value) in t.SetKeys )
				(t.Entity.Keys ??= new( StringComparer.OrdinalIgnoreCase ))[key] = value;
		if ( t.SetKeys?.ContainsKey( Doom3Animated.StateKey ) == true )
			t.Entity.Components.Get<Doom3Animated>()?.Apply();
		if ( t.HasTarget )
			MoveTo( t, true );
		if ( t.Hidden >= 0 )
			Doom3EntityEvents.SetHidden( t.Entity, t.Hidden == 1 );
		if ( t.HasRotater )
			t.Entity.Components.Get<Doom3Rotating>()?.SetState( t.RotaterOn, t.Turned, t.TurnedAt );
		if ( t.Light is not null )
			ApplyLight( t );
		if ( t.Parms is not null )
			ApplyParms( t );
		if ( t.SpawnTime is not null )
			t.Entity.SpawnTime = t.SpawnTime;
		if ( t.Sound is not null )
			ApplySound( t );
		if ( t.Model is not null )
			Doom3Spawner.Get( Scene )?.ApplyModel( t.Entity, t.Model );
		if ( t.Fx is not null )
			ApplyFx( t );
		if ( t.Damage >= 0 )
			t.Entity.Components.Get<Doom3Damageable>()?.ApplyPhase( (Doom3Damageable.Phase)t.Damage );
	}

	void ApplyFx( Tracked t )
	{
		if ( t.Entity.Components.Get<Doom3Fx>() is not { } fx )
			return;
		var stream = ByteStream.CreateReader( t.Fx );
		try
		{
			fx.Read( ref stream );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3 entity sync: bad fx state for entity {t.Number}: {ex.Message}" );
		}
		finally
		{
			stream.Dispose();
		}
	}

	/// <summary>
	/// On a client: builds an entity that the host made at run time from its keys, under this machine's map, unless it's
	/// built already. Without a map yet, it's built when the map's worldspawn is there.
	/// </summary>
	void BuildSpawned( Tracked t )
	{
		if ( t.SpawnKeys is null || t.Removed || t.Entity.IsValid() )
			return;
		var map = world.IsValid() ? world : Scene.GetAllComponents<Doom3Entity>().FirstOrDefault( x => x.IsWorld && x.IsValid() );
		if ( map is null )
		{
			// Spawned outside any map (a weapon's spawn on an s&box map): its keys name its mount
			if ( t.SpawnKeys.GetValueOrDefault( Doom3Spawner.MountKey ) is { Length: > 0 } ident && Sandbox.Mounting.Directory.Get( ident ) is IdTech4Mount mount )
				Doom3Spawner.Get( Scene )?.Build( mount, null, t.Number, t.SpawnKeys );
			return;
		}
		Doom3Spawner.Get( Scene )?.Build( map.Game, map, t.Number, t.SpawnKeys );
	}

	void ApplySound( Tracked t )
	{
		if ( Doom3SoundEmitter.For( t.Entity ) is not { } emitter )
			return;
		var stream = ByteStream.CreateReader( t.Sound );
		try
		{
			emitter.Read( ref stream );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3 entity sync: bad sound state for entity {t.Number}: {ex.Message}" );
		}
		finally
		{
			stream.Dispose();
		}
	}

	void ApplyParms( Tracked t )
	{
		if ( Doom3ShaderParms.For( t.Entity ) is not { } parms )
			return;
		var stream = ByteStream.CreateReader( t.Parms );
		try
		{
			parms.Read( ref stream );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3 entity sync: bad shader parms for entity {t.Number}: {ex.Message}" );
		}
		finally
		{
			stream.Dispose();
		}
	}

	void ApplyLight( Tracked t )
	{
		if ( Doom3Light.Of( t.Entity ) is not { } light )
			return;
		var stream = ByteStream.CreateReader( t.Light );
		try
		{
			light.Read( ref stream );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3 entity sync: bad light state for entity {t.Number}: {ex.Message}" );
		}
		finally
		{
			stream.Dispose();
		}
	}

	/// <summary>Moves those whose master wasn't there before, now that another entity is.</summary>
	void RetryWaiting()
	{
		if ( waiting.Count == 0 )
			return;
		var numbers = waiting.ToArray();
		waiting.Clear();
		foreach ( var number in numbers )
			if ( tracked.TryGetValue( number, out var t ) && t.HasTarget && !t.Removed )
				MoveTo( t, true );
	}

	void Remove( Tracked t )
	{
		if ( t.Entity is { } entity && entity.IsValid() && !t.Networked )
			entity.GameObject.Destroy();
	}

	void StopMoving( Tracked t )
	{
		t.Snapshots.Clear();
		if ( !t.Moving )
			return;
		t.Moving = false;
		moving.Remove( t );
	}

	/// <summary>
	/// Puts an entity where the host sent, or queues that to be played back at <paramref name="hostTime"/>. One that was
	/// at rest starts from where it is, one host fixed update before, so that it sets off smoothly rather than jumping.
	/// </summary>
	void MoveTo( Tracked t, bool snap, double hostTime = 0 )
	{
		if ( t.Entity is not { } entity || !entity.IsValid() )
			return;
		if ( t.Networked )
		{
			Hold( t );
			return;
		}
		// Before it moves (see Doom3Light.Follow).
		Doom3Light.Of( entity )?.Follow();
		// The host only sends one that this machine kept on a joint once it's off it.
		entity.Components.Get<Doom3JointFollower>()?.Destroy();
		var go = entity.GameObject;
		if ( (MasterOf( go )?.Number ?? -1) != t.Master )
		{
			// Bound to something else: put under it (or back under the map), then where it is in that.
			GameObject parent;
			if ( t.Master < 0 )
			{
				parent = t.MapParent.IsValid() ? t.MapParent : null;
				// A root object of the map's parent now: one left a snapshot object would outlive the map here, as a
				// client's MapInstance keeps those when it unloads (the host's unbind does the same, Doom3EntityEvents).
				if ( go.NetworkMode == NetworkMode.Snapshot )
					go.NetworkMode = NetworkMode.Never;
			}
			else if ( tracked.TryGetValue( t.Master, out var master ) && master.Entity.IsValid() )
				parent = master.Entity.GameObject;
			else
			{
				waiting.Add( t.Number );
				return;
			}
			go.SetParent( parent, false );
			snap = true;
		}

		var (_, position, rotation) = Placement( entity );
		if ( snap || position.Distance( t.Position ) > SnapDistance )
		{
			Place( t, t.Position, t.Rotation );
			StopMoving( t );
			return;
		}
		var snapshots = t.Snapshots;
		if ( snapshots.Count > 0 && hostTime <= snapshots[^1].Time )
			return;
		// From where it is, one message's spacing before (a fixed update's game time), so that it sets off at the speed the
		// next messages carry on at.
		if ( snapshots.Count == 0 )
			snapshots.Add( new Snapshot( hostTime - gameStep, position, rotation ) );
		snapshots.Add( new Snapshot( hostTime, t.Position, t.Rotation ) );
		if ( !t.Moving )
		{
			t.Moving = true;
			moving.Add( t );
		}
	}

	/// <summary>On a client: the network objects that are bound to something, which are placed in it each frame and physics step.</summary>
	readonly List<Tracked> held = [];

	/// <summary>
	/// On a client: a network object was bound to something or let go (see <see cref="Rebinding"/>). The engine doesn't let a
	/// client put it under its master, so it's placed where it is in that instead. Its rigidbody is off meanwhile: while the
	/// engine doesn't send its place it runs that here, and even one that stands still puts it back where the body was.
	/// </summary>
	void Hold( Tracked t )
	{
		if ( t.Master >= 0 && !(tracked.TryGetValue( t.Master, out var master ) && master.Entity.IsValid()) )
		{
			waiting.Add( t.Number );
			return;
		}
		held.Remove( t );
		t.Held = t.Master >= 0;
		if ( t.Entity.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is { } body )
		{
			body.Enabled = !t.Held;
			// One that joined meanwhile was given the host's, which stood still.
			if ( !t.Held )
				body.MotionEnabled = true;
		}
		if ( !t.Held )
			return;
		held.Add( t );
		Place( t, t.Position, t.Rotation );
	}

	void PlaceHeld()
	{
		foreach ( var t in held )
			if ( t.Entity.IsValid() )
				Place( t, t.Position, t.Rotation );
	}

	/// <summary>Puts an entity somewhere in its master's space, or the world's. A rotater turns itself.</summary>
	void Place( Tracked t, Vector3 position, Rotation rotation )
	{
		var go = t.Entity.GameObject;
		if ( t.Master >= 0 && tracked.TryGetValue( t.Master, out var m ) && m.Entity.IsValid() )
		{
			var master = m.Entity.GameObject;
			if ( go.Parent == master )
			{
				go.LocalPosition = position;
				if ( !t.Turns )
					go.LocalRotation = rotation;
			}
			else
			{
				go.WorldPosition = master.WorldTransform.PointToWorld( position );
				if ( !t.Turns )
					go.WorldRotation = master.WorldRotation * rotation;
			}
			return;
		}
		go.WorldPosition = position;
		if ( !t.Turns )
			go.WorldRotation = rotation;
	}

	/// <summary>
	/// Each frame on a client: moves <see cref="playback"/> on and puts moving entities where the host had them at that game
	/// time, between the two snapshots around it. One whose snapshots ran out stays at the last, and stops once playback is
	/// <see cref="PlaybackLead"/> past it (what comes next then starts as from rest).
	/// </summary>
	void Interpolate()
	{
		if ( Scene.IsEditor )
			return;
		if ( moving.Count == 0 && !Receiving )
		{
			// Nothing to play back and nothing to time it by: playback and the frame times start again with the next message.
			hasPlayback = wasMoving = false;
			lastFrameReal = -1;
			droppedSinceFrame = 0;
			return;
		}
		double slew = DelaySlew * Time.Delta;
		appliedDelay += Math.Clamp( delay - appliedDelay, -slew, slew );
		AdvancePlayback();
		if ( moving.Count == 0 || !hasPlayback )
		{
			// Their masters may have been put somewhere at once (a joiner's whole state).
			PlaceHeld();
			return;
		}
		// Drawn as what stands on it is (see DrawPlayback).
		double drawAt = DrawPlayback() ?? playback;
		for ( int i = moving.Count - 1; i >= 0; i-- )
		{
			var t = moving[i];
			if ( !t.Entity.IsValid() )
			{
				t.Moving = false;
				t.Snapshots.Clear();
				moving.RemoveAt( i );
				continue;
			}
			var snapshots = t.Snapshots;
			while ( snapshots.Count > 1 && snapshots[1].Time <= drawAt )
				snapshots.RemoveAt( 0 );
			var from = snapshots[0];
			if ( snapshots.Count == 1 )
			{
				Place( t, from.Position, from.Rotation );
				// Kept moving for as long as a message may still be on its way (playback never passes the newest message, and
				// is PlaybackLead behind it), not one fixed update: a client that had a 40 ms step gap mid-ride dropped its
				// lift here, so the physics steps stopped placing it (the body was left at the drawn place, half a unit
				// back) and the next message started it again as from rest.
				if ( drawAt - from.Time > Math.Max( heldLead, gameStep * 2 ) )
				{
					t.Moving = false;
					snapshots.Clear();
					moving.RemoveAt( i );
				}
				continue;
			}
			if ( drawAt < from.Time )
				continue;
			var to = snapshots[1];
			float f = (float)((drawAt - from.Time) / (to.Time - from.Time));
			Place( t, from.Position.LerpTo( to.Position, f ), Rotation.Slerp( from.Rotation, to.Rotation, f ) );
		}
		PlaceHeld();
	}

	/// <summary>
	/// Each frame on a client: <see cref="PlaybackLead"/> from how long frames waited for messages, then
	/// <see cref="playback"/> moved on (see there). Checked here rather than as messages come: the engine reads the network
	/// before the frame's fixed updates and updates, so after a hitch here the messages held back by it are all in by now,
	/// and the lead isn't used up by the hitch.
	/// </summary>
	void AdvancePlayback()
	{
		// This machine's scene time that its physics never ran since the last frame is left out, after a single hitch (see
		// SkippedTime); the drop share then takes this frame in.
		double delta = Math.Max( 0, Time.Delta - SkippedTime );
		if ( Time.Delta > 0 )
			dropShare += (Math.Min( droppedSinceFrame / Time.Delta, 1 ) - dropShare) * Math.Min( 1, Time.Delta / 0.5 );
		droppedSinceFrame = 0;
		double now = RealTime.NowDouble;
		double frame = lastFrameReal >= 0 ? now - lastFrameReal : usualFrame;
		lastFrameReal = now;
		usualFrame += (Math.Min( frame, usualFrame * 2 ) - usualFrame) * 0.1;
		if ( arrivedThisFrame )
		{
			if ( contiguousThisFrame && lastArrivalFrame >= 0 )
				waits.Add( (now, now - lastArrivalFrame - Math.Max( 0, frame - usualFrame )) );
			lastArrivalFrame = now;
			arrivedThisFrame = false;
		}
		int old = 0;
		while ( old < waits.Count && waits[old].At < now - DelayWindow )
			old++;
		if ( old > 0 )
			waits.RemoveRange( 0, old );
		double wait = 0;
		foreach ( var (_, w) in waits )
			wait = Math.Max( wait, w );
		double wanted = Math.Min( wait, MaxWait ) * gameRate + gameStep + usualFrame * gameRate;
		heldLead = wanted >= heldLead ? wanted : Math.Max( wanted, heldLead - LeadRelease * gameRate * Time.Delta );
		if ( !hasGame )
			return;

		double lead = newestGame - playback;
		bool any = moving.Count > 0;
		// Set where it should be when nothing is played back, when playback starts, and when it's far behind (the host went on
		// for a long time with nothing reaching here); never while something is played back otherwise.
		if ( !hasPlayback || !any || !wasMoving || lead > heldLead + MaxWait )
		{
			(playback, playRate, hasPlayback) = (newestGame - heldLead, gameRate, true);
		}
		else
		{
			// A little faster or slower to keep the lead: up to 10% faster, half as fast, a second's difference closed in about
			// a second; and slowing toward a stop as it runs out, rather than running past the newest message.
			double off = (lead - heldLead) / Math.Max( gameRate, MinGameRate );
			double factor = 1 + Math.Clamp( off, -0.5, 0.1 );
			bool braking = lead < heldLead * 0.5;
			if ( braking )
				factor *= Math.Max( lead / (heldLead * 0.5), 0 );
			double target = Math.Min( gameRate * factor, MaxPlayRate );
			playRate += (target - playRate) * Math.Min( 1, delta / (braking && target < playRate ? 0.05 : 0.25) );
			playback = Math.Min( playback + playRate * delta, Math.Max( playback, newestGame ) );
		}
		wasMoving = any;
		playbackAt = Time.NowDouble;
	}

	/// <summary>On a client: the scene time of the last physics step, below 0 before the first.</summary>
	double lastStepAt = -1;

	/// <summary>On a client: scene time its physics never ran since the last frame (the engine runs at most <c>MaxFixedUpdates</c> steps a frame).</summary>
	double droppedSinceFrame;

	/// <summary>On a client: the share of scene time its physics dropped lately (over about half a second).</summary>
	double dropShare;

	/// <summary>A physics step on a client: scene time since the last step beyond one step's time was dropped (as on the host, see Doom3ScriptSystem).</summary>
	void CountPhysicsStep()
	{
		double at = Time.NowDouble, step = Time.Delta;
		if ( lastStepAt >= 0 && step > 0 )
		{
			double gap = at - lastStepAt - step;
			if ( gap > step * 0.5 )
				droppedSinceFrame += gap;
		}
		lastStepAt = at;
	}

	/// <summary>
	/// What of this machine's scene time since the last frame playback leaves out: what its physics never ran, after a
	/// single hitch. A player standing on a lift is moved by the physics, which lost that time, so the lift loses it too and
	/// goes on from where it was; the lead it then has over <see cref="PlaybackLead"/> is taken up at up to 10% faster.
	/// Played on through it, the lift caught up 160 ms in a few steps after a 200 ms hitch (286 units a second against its
	/// 190) and threw its rider 19 units up. Not while this machine is slow for long (over a fifth of its time dropped
	/// lately): playback would fall ever further behind the host.
	/// </summary>
	double SkippedTime => dropShare < 0.2 ? droppedSinceFrame : 0;

	/// <summary>
	/// Before each physics step on a client: what's being played back is put where it was at the host game time that this
	/// step falls on (the playback time moved on at <see cref="playRate"/> by this machine's scene time since the last frame,
	/// less what its physics skipped, see <see cref="SkippedTime"/>), so that its collider (a keyframed body, moved to
	/// wherever the object is at each step) goes at an even speed and carries the player standing on it, as
	/// <see cref="Doom3Mover.PlaceForPhysics"/> does on the host. The frame then puts it where <see cref="Interpolate"/> has
	/// it.
	/// </summary>
	SteppedClock playbackClock;

	/// <summary>The playback times of the last two physics steps, the scene time of the last and a step's length.</summary>
	(double Previous, double Last) stepPlayback;
	double stepAt = -1, stepDelta;

	/// <summary>
	/// The playback time what's played back is drawn at in this render frame: between the last two physics steps' times,
	/// by how far the frame is past the last step, as the engine draws the physics bodies standing on it (see
	/// Doom3ScriptSystem's DrawTime); null with no steps to go by, or after a jump.
	/// </summary>
	double? DrawPlayback()
	{
		if ( stepAt < 0 || stepDelta <= 0 || Math.Abs( stepPlayback.Last - stepPlayback.Previous ) > stepDelta * 4 * Math.Max( playRate, 0.05 ) || Math.Abs( stepPlayback.Last - playback ) > 0.25 )
			return null;
		double f = Math.Clamp( (Time.NowDouble - stepAt) / stepDelta, 0, 1 );
		return stepPlayback.Previous + (stepPlayback.Last - stepPlayback.Previous) * f;
	}

	/// <summary>Called before each physics step on a client with the playback time and the time movers are put at (for tests).</summary>
	internal static Action<double, double> PlaybackTrace { get; set; }

	void PlaceForPhysics()
	{
		if ( moving.Count == 0 && !Receiving )
		{
			lastStepAt = -1;
			playbackClock.Reset();
			return;
		}
		if ( !IsAuthority && !Scene.IsEditor )
			CountPhysicsStep();
		if ( moving.Count == 0 || !hasPlayback || IsAuthority || Scene.IsEditor )
		{
			playbackClock.Reset();
			return;
		}
		double target = Math.Min( playback + Math.Max( 0, Time.NowDouble - playbackAt - SkippedTime ) * playRate, Math.Max( playback, newestGame ) );
		// By a time that goes on evenly from step to step, as on the host (see Doom3ScriptSystem.PlaceForPhysics): the
		// playback time jumps after a hitch here. A step is this machine's step at the playback rate, so the clock's own
		// rate stays about 1 (it keeps that within 0.25 to 4) however slowly the host's game time goes.
		double at = Doom3ScriptSystem.EvenPhysicsSteps ? playbackClock.Step( target, Time.Delta * Math.Max( playRate, 0.01 ), 0.25 ) : target;
		PlaybackTrace?.Invoke( target, at );
		(stepPlayback, stepAt, stepDelta) = ((stepPlayback.Last, at), Time.NowDouble, Time.Delta);
		foreach ( var t in moving )
		{
			var snapshots = t.Snapshots;
			if ( !t.Entity.IsValid() || snapshots.Count == 0 )
				continue;
			// Placed as it is, not smoothed toward as what's set in a fixed update otherwise is (see Doom3Mover.PlaceForPhysics).
			t.Entity.GameObject.Flags |= GameObjectFlags.NoInterpolation;
			int i = 0;
			while ( i < snapshots.Count - 1 && snapshots[i + 1].Time <= at )
				i++;
			var from = snapshots[i];
			if ( i == snapshots.Count - 1 && i > 0 && at > from.Time && Doom3ScriptSystem.EvenPhysicsSteps )
			{
				// Past the newest snapshot (the stepped clock can run a little ahead of playback): carried on at the last
				// speed for up to two messages' game time, rather than held. Held, a lift stood still for a step and then made
				// up for it in the next (191 units a second against 0 and 47 around it, on a hidden-desktop client), which
				// threw its rider off. No further: carried on for 300 ms behind a slow host, the lift went 30 units too far
				// and came back.
				var previous = snapshots[i - 1];
				double span = from.Time - previous.Time;
				double ahead = Math.Min( at - from.Time, gameStep * 2 );
				var position = span > 0 ? from.Position + (from.Position - previous.Position) * (float)(ahead / span) : from.Position;
				Place( t, position, from.Rotation );
				continue;
			}
			if ( i == snapshots.Count - 1 || at <= from.Time )
			{
				Place( t, from.Position, from.Rotation );
				continue;
			}
			var to = snapshots[i + 1];
			float f = (float)((at - from.Time) / (to.Time - from.Time));
			Place( t, from.Position.LerpTo( to.Position, f ), Rotation.Slerp( from.Rotation, to.Rotation, f ) );
		}
		PlaceHeld();
	}
}
