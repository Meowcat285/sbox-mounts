using System.Text.Json.Nodes;
using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// An idEntityFx entity (<c>func_fx</c>, <c>func_teleporter</c>, and those <see cref="StartFx"/> spawns): runs its <c>fx</c>
/// decl as the game does (<see cref="FxEntity"/> and <see cref="FxRun"/>, engine-free) and makes what its actions make: lights,
/// particle and other models, sounds and view kicks.
/// </summary>
/// <remarks>
/// <para>
/// Who decides (the sync rule): the host spawns, activates, kills, restarts and removes it, rolling the random delays;
/// <see cref="Doom3EntitySync"/> sends clients its state by entity number whenever it starts or stops (start time, kill time,
/// delays). Every machine then runs the timeline itself in its game frames from the host's game time, and makes its own
/// lights and models; a client cleans up at the kill time it was sent. Sounds go through the entity's emitter, which the host
/// starts and the sync carries (one owner). A client that joins while an fx runs runs every frame since its start at once
/// (<see cref="CatchUp"/>), with sounds, shakes and launches older than <see cref="StaleMs"/> left out. The game itself gives
/// a client an fx only if it's younger than <c>effect_lapse</c> (default 1000 ms, gamex86.dll 0x10032083..0x100320aa); the
/// mount shows a joiner the current state of longer ones too.
/// </para>
/// <para>
/// Not done (nothing is drawn or done for them): decals (assumed not to show on the mount's surface
/// shader with the engine's decals; not tried), the shake's push on physics objects (RadiusPush), idTeleporter's
/// teleport, binding to joints of a map's characters (the whole entity is taken, as elsewhere in the mount), and surfaces of a spectrum other than 0 (a light of another spectrum, such as the teleporter's
/// <c>lights/spectrumlight</c>, lights nothing here, as on the game's maps). attachlight makes no light, as in the game;
/// attachentity goes through the model case as in the game (its data names an entity, which is no model file, so nothing
/// is drawn).
/// </para>
/// </remarks>
[Title( "Doom 3 Fx" ), Category( "Doom 3" ), Icon( "auto_awesome" )]
public sealed class Doom3Fx : Component, IDoom3Activatable, IDoom3Animated, IDoom3Saved, IFxWorld
{
	/// <summary>How old a sound, shake or launch can be when a late joiner catches up and still be played (the game's effect_lapse default).</summary>
	public const int StaleMs = 1000;

	/// <summary>The fx decl's name, from the entity's <c>fx</c> key.</summary>
	[Property] public string Fx { get; set; }

	FxEntity logic;
	FxRandom random;
	bool initialized, spawned;

	/// <summary>On the host: whether it changed since the map spawned, so a client that joins is sent its state.</summary>
	internal bool Changed { get; private set; }

	/// <summary>When tracing, the timeline that sits between the run and this (see <see cref="Doom3FxTrace"/>).</summary>
	internal FxTimeline Timeline { get; set; }

	IFxWorld World => (IFxWorld)Timeline ?? this;

	Doom3Entity Entity => Components.Get<Doom3Entity>();
	IdTech4Mount Game => Entity?.Game;
	Doom3ScriptSystem Scripts => Doom3ScriptSystem.Get( Scene );

	internal FxEntity Logic
	{
		get
		{
			Initialize();
			return logic;
		}
	}

	internal FxDecl Decl => Logic?.Decl;

	void Initialize()
	{
		if ( initialized )
			return;
		initialized = true;
		var entity = Entity;
		string Key( string key ) => entity is null ? null : Doom3EntityEvents.Value( entity, key );
		float Number( string key ) => Doom3EntityEvents.LeadingNumber( Key( key ), false );
		bool Flag( string key ) => Doom3EntityEvents.LeadingNumber( Key( key ), true ) != 0;
		Fx ??= Key( "fx" );
		var decl = Game?.Decls.FindFx( Fx );
		if ( decl is null && !string.IsNullOrWhiteSpace( Fx ) )
			Log.Warning( $"Doom 3: {entity?.EntityName}: no fx decl \"{Fx}\"" );
		logic = new FxEntity( decl )
		{
			HasFxKey = entity is not null && entity.Keys.ContainsKey( "fx" ),
			Triggered = Flag( "triggered" ),
			StartKey = Flag( "start" ),
			Test = Flag( "test" ),
			Restart = Number( "restart" ),
			ActionDelay = Number( "fxActionDelay" ),
			Changed = OnChanged,
		};
		// The game shares one generator; each entity has its own here, seeded by its number so that machines agree on
		// nothing that matters (the host's delays are what's sent).
		random = new FxRandom( unchecked((entity?.Number ?? 0) * 7919 + 1) );
		slots = new Slot[decl?.Actions.Count ?? 0];
	}

	protected override void OnStart()
	{
		if ( Scene.IsEditor )
			return;
		Initialize();
		Scripts?.AddFx( this );
	}

	/// <summary>Registered as soon as it's enabled, so that one spawned during a frame thinks from the next frame on, as in the game.</summary>
	protected override void OnEnabled()
	{
		if ( !Scene.IsEditor )
			Scripts?.AddFx( this );
	}

	protected override void OnDisabled()
	{
		Scripts?.RemoveFx( this );
	}

	protected override void OnDestroy()
	{
		Scripts?.RemoveFx( this );
		for ( int i = 0; i < (slots?.Length ?? 0); i++ )
		{
			FreeLightObject( i );
			FreeModelObject( i );
		}
		kept.Clear();
	}

	/// <summary>The game time of the frame being run, or of the next one between frames (gameLocal.time).</summary>
	int Now => Scripts?.EventTime ?? 0;

	// ---- The game's frames (Doom3ScriptSystem.RunFx)

	/// <summary>The entity's think in the frame at <paramref name="now"/>: on the host its spawn the first time, then its fx's Run.</summary>
	internal void Think( int now )
	{
		Initialize();
		if ( logic is null )
			return;
		if ( !spawned && Doom3EntitySync.IsAuthority )
		{
			spawned = true;
			logic.Spawn( now, ref random );
		}
		if ( Timeline is { } timeline )
			timeline.GameMs = now;
		if ( Doom3EntitySync.IsAuthority )
		{
			logic.Think( now, World, ref random, isClient: false, now, -1 );
			return;
		}
		// A client runs every game frame it hasn't run of the host's run (see CatchUp), then this one.
		if ( logic.Thinking && logic.Run is { Started: >= 0 } run && now > run.Started )
		{
			int from = Math.Max( lastThought, run.Started );
			if ( now - from > CatchUpGap )
				CatchUp( from, now - 1, now );
		}
		logic.Think( now, World, ref random, isClient: true, now, StaleMs );
		lastThought = now;
	}

	/// <summary>On a client: the game time it last ran its fx at (int.MinValue for none since the host's last start).</summary>
	int lastThought = int.MinValue;

	/// <summary>More than a frame since the last run (or since the host's start: a late message, a joiner, a clock that jumped): the frames between are run.</summary>
	const int CatchUpGap = 17;

	/// <summary>Its posted events at the end of the frame: on the host its kill, re-activation and removal; on a client its kill.</summary>
	internal void Service( int now )
	{
		if ( logic is null )
			return;
		if ( Doom3EntitySync.IsAuthority )
		{
			if ( logic.Service( now, World, ref random ) )
				Entity?.Remove();
		}
		else
		{
			logic.ServiceClient( now, World );
			if ( Timeline is { } timeline && appliedStarted >= 0 && logic.Run is { Started: < 0 } && lastClientStop != appliedStarted )
			{
				lastClientStop = appliedStarted;
				timeline.WriteStop( appliedStarted );
			}
		}
		Timeline?.WriteSample( logic.IsSetUp );
	}

	/// <summary>Activated (a trigger, a target, a script), on the host (idEntityFx's Event_Activate, see <see cref="FxEntity"/>).</summary>
	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || Logic is null )
			return;
		logic.Activate( Now, ref random );
	}

	void OnChanged()
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		if ( Timeline is { } timeline && logic.Run is { } run )
		{
			if ( run.Started >= 0 )
				timeline.WriteStart( run.Started );
			else
				timeline.WriteStop( lastStarted );
		}
		lastStarted = logic.Run?.Started ?? -1;
		Changed = true;
		Doom3EntitySync.Get( Scene )?.FxChanged( this );
	}

	int lastStarted = -1;

	/// <summary>On a client: the host's state last taken.</summary>
	int appliedStarted = int.MinValue, appliedKill = int.MinValue, lastClientStop = int.MinValue;

	// ---- Sync

	/// <summary>Its state for clients: the start time (−1 when it isn't running), the kill time (−1 for none), and the delays.</summary>
	internal void Write( ref ByteStream stream )
	{
		var run = Logic?.Run;
		stream.Write( run?.Started ?? -1 );
		stream.Write( logic?.NextKill ?? -1 );
		var delays = run?.Delays ?? [];
		stream.Write( delays.Length );
		foreach ( var d in delays )
			stream.Write( d );
	}

	/// <summary>The host's state, on a client: runs it from the host's start time (catching up when that's in the past).</summary>
	internal void Read( ref ByteStream stream )
	{
		int started = stream.Read<int>();
		int killAt = stream.Read<int>();
		int count = stream.Read<int>();
		var delays = new float[Math.Max( count, 0 )];
		for ( int i = 0; i < delays.Length; i++ )
			delays[i] = stream.Read<float>();
		if ( Logic is null || Doom3EntitySync.IsAuthority )
			return;
		// The same state given again (the entity enabled again, a whole state after changes) changes nothing.
		if ( started == appliedStarted && killAt == appliedKill )
			return;
		(appliedStarted, appliedKill) = (started, killAt);
		spawned = true;
		int now = Scripts?.GameTime ?? 0;
		logic.Follow( started, delays, killAt, World, now );
		if ( started >= 0 && Timeline is { } timeline )
			timeline.WriteStart( started );
		// The frames since the start are run by the next think, by when this machine's clock has taken the host's (a whole
		// state for a joiner brings both, and its clock only jumps at its next update).
		lastThought = int.MinValue;
	}

	/// <summary>
	/// Runs the game frames after <paramref name="from"/> up to <paramref name="to"/> at once, as a client that's late to an fx
	/// (the host's message took a while, it joined while the fx ran, or its clock jumped) does: lights and models are made at
	/// the frames the host made them (their parm 4 is that frame's time), one-time actions older than <see cref="StaleMs"/>
	/// before <paramref name="now"/> aren't played. Without this at each think, a late joiner's sparks models had the join
	/// time as parm 4 and their 0.5 s lights were never made.
	/// </summary>
	void CatchUp( int from, int to, int now )
	{
		long frame = (long)Math.Floor( from * 60 / 1000.0 );
		while ( Doom3ScriptSystem.FrameMs( frame ) <= from )
			frame++;
		for ( int guard = 0; guard < 60 * 60 * 10; guard++, frame++ )
		{
			// Up to the frame that ran last (a message is read between frames): three machines' snapshots had a client's
			// models made a frame later than the host's when this stopped short of it.
			int t = Doom3ScriptSystem.FrameMs( frame );
			if ( t > to )
				break;
			logic.Think( t, World, ref random, isClient: true, now, StaleMs );
			logic.ServiceClient( t, World );
			if ( !logic.Thinking )
				break;
		}
	}

	// ---- Saves

	string IDoom3Saved.StateName => "fx";

	/// <summary>
	/// Its run and posted events, and the lights and models it has there, which are made again as they were. dhewm3 went on
	/// with a running fx after a load: a light's fade, and a sound and a model that were still to come. What its
	/// sounds play is the emitter's, as with any entity.
	/// </summary>
	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		Initialize();
		spawned = state.Value( "spawned", spawned );
		random.Seed = state.Value( "seed", random.Seed );
		lastStarted = state.Value( "lastStarted", lastStarted + 1 ) - 1;
		Changed = state.Value( "changed", Changed );
		bool isSetUp = state.Value( "setUp", logic.IsSetUp ), thinking = state.Value( "thinking", logic.Thinking );
		int nextTrigger = state.Value( "nextTrigger", logic.NextTriggerTime );
		int started = state.Value( "started", (logic.Run?.Started ?? -1) + 1 ) - 1;
		var posted = state.List( "posted", logic.Pending.Count > 0 ? logic.Pending : null,
			x => new JsonArray( x.Due, x.Order, (int)x.Kind ), x => new FxEntity.Posted( (int)x[0], (long)x[1], (FxEntity.EventKind)(int)x[2] ) );
		var actions = state.List( "actions", logic.IsSetUp ? logic.Run?.States : null, WriteAction, ReadAction );
		if ( actions is not null && actions.Count != (logic.Decl?.Actions.Count ?? 0) )
			throw new InvalidOperationException( $"fx {Fx} has {logic.Decl?.Actions.Count ?? 0} actions, not {actions.Count}" );
		var made = state.List( "made", logic.IsSetUp ? Made() : null, WriteMade, ReadMade );
		if ( !state.IsReading )
			return;
		logic.Restore( isSetUp, thinking, nextTrigger, posted ?? [] );
		if ( actions is not null )
			logic.Run?.Restore( started, actions );
		foreach ( var one in made ?? [] )
			MakeAgain( one );
		if ( Changed )
			Doom3EntitySync.Get( Scene )?.FxChanged( this );
	}

	static JsonNode WriteAction( FxRun.ActionState x )
	{
		int bits = (x.HasLight ? 1 : 0) | (x.HasModel ? 2 : 0) | (x.SoundStarted ? 4 : 0) | (x.ShakeStarted ? 8 : 0) | (x.DecalDropped ? 16 : 0) | (x.Launched ? 32 : 0);
		return new JsonArray( x.Start, x.Delay, bits );
	}

	static FxRun.ActionState ReadAction( JsonNode json )
	{
		int bits = (int)json[2];
		return new FxRun.ActionState( (int)json[0], (float)json[1], (bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0, (bits & 32) != 0 );
	}

	/// <summary>A light or model that's there: whose it is, which action made it and when, where, and the colour it has faded to.</summary>
	readonly record struct MadeThing( int Slot, bool IsLight, int Action, int TimeMs, Vector3 Position, Rotation Rotation, Vector3 Color );

	IEnumerable<MadeThing> Made()
	{
		for ( int i = 0; i < slots.Length; i++ )
		{
			if ( slots[i] is not { } slot )
				continue;
			if ( slot.HasLight )
				yield return new MadeThing( i, true, slot.LightAction, slot.LightMs, slot.LightObject.WorldPosition, slot.LightObject.WorldRotation, slot.Color );
			if ( slot.ModelObject.IsValid() )
				yield return new MadeThing( i, false, slot.ModelAction, slot.ModelMs, slot.ModelObject.WorldPosition, slot.ModelObject.WorldRotation, new Vector3( slot.ModelValue ) );
		}
	}

	static JsonNode WriteMade( MadeThing x ) => new JsonObject
	{
		[x.IsLight ? "light" : "model"] = x.Slot,
		["action"] = x.Action,
		["time"] = x.TimeMs,
		["at"] = Doom3StateFields.Json( x.Position ),
		["turn"] = Doom3StateFields.Json( x.Rotation ),
		["color"] = Doom3StateFields.Json( x.Color ),
	};

	MadeThing ReadMade( JsonNode json )
	{
		var light = json["light"];
		var one = new MadeThing( (int)(light ?? json["model"]), light is not null, (int)json["action"], (int)json["time"],
			Doom3StateFields.VectorOf( json["at"] ), Doom3StateFields.RotationOf( json["turn"] ), Doom3StateFields.VectorOf( json["color"] ) );
		if ( one.Slot < 0 || one.Slot >= slots.Length || one.Action < 0 || one.Action >= slots.Length )
			throw new InvalidOperationException( $"fx {Fx} has no action {one.Slot} or {one.Action}" );
		return one;
	}

	void MakeAgain( MadeThing one )
	{
		IFxWorld world = this;
		var action = Decl.Actions[one.Action];
		if ( one.IsLight )
			world.MakeLight( one.Slot, action, one.TimeMs );
		else
			world.MakeModel( one.Slot, action, one.TimeMs );
		var go = one.IsLight ? slots[one.Slot]?.LightObject : slots[one.Slot]?.ModelObject;
		if ( go.IsValid() )
		{
			go.WorldPosition = one.Position;
			go.WorldRotation = one.Rotation;
		}
		if ( one.IsLight )
			world.SetLightColor( one.Slot, one.Color );
		else if ( one.Color.x != 1 )
			world.SetModelColor( one.Slot, one.Color.x );
	}

	// ---- What it makes (IFxWorld)

	sealed class Slot
	{
		/// <summary>The actions that made its light and its model, and when, for a save.</summary>
		public int LightAction, LightMs, ModelAction, ModelMs;

		public GameObject LightObject;
		public PointLight Light;
		public Doom3LightRecord Record;

		/// <summary>Whether the action's light is lit: false once freed, while its object is kept (disabled) for the next start.</summary>
		public bool LightOn;

		/// <summary>A lit light to work out: not one that's freed and kept.</summary>
		public bool HasLight => LightOn && Light.IsValid();
		public MaterialStage Stage;
		public bool ReadsSound, ReadsTime, LightsNothing;
		public Vector3 Color;
		public float Parm4;

		public GameObject ModelObject;
		public Doom3Particles Particles;
		public ModelRenderer Renderer;
		public Doom3ModelParms Parms;
		public float ModelValue = 1;
	}

	Slot[] slots = [];

	/// <summary>The light images its lights use, held while it's there (the light record's own texture goes with the record).</summary>
	readonly HashSet<Resource> kept = [];

	Slot SlotOf( int i )
	{
		if ( i < 0 || i >= slots.Length )
			return null;
		return slots[i] ??= new Slot();
	}

	/// <summary>A new object for something an fx makes: in the world (the game's light and model don't follow the fx entity), under the map's parent.</summary>
	GameObject MakeObject( string what )
	{
		var go = new GameObject( true, $"{Entity?.EntityName ?? GameObject.Name} fx {what}" ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		if ( Doom3EntitySync.MapParentOf( GameObject ) is { } parent )
			go.SetParent( parent, false );
		return go;
	}

	/// <summary>
	/// The game's light (0x1003092e): at the fx entity's origin plus the offset (not turned), turned as the entity is, a point
	/// light of the action's radius in each direction, its material's colour from parms 0 to 2 (the action's colour), 3 at 1
	/// and 4 at minus the time in seconds, and its reference sound the fx entity's (so a <c>sound</c> material follows what the
	/// entity plays). Lit the way <see cref="Doom3Light"/> lights a map's lights: the material's light stage worked out with
	/// those parms, with its projected and falloff images in a record for the mount's shader.
	/// </summary>
	void IFxWorld.MakeLight( int index, FxAction action, int timeMs )
	{
		if ( SlotOf( index ) is not { } slot || Game is not { } mount )
			return;
		FreeLightObject( index, keep: true );
		(slot.LightAction, slot.LightMs) = (IndexOf( action ), timeMs);
		// The action's object from its last start, disabled, if it's there; else a new one.
		bool reuse = slot.LightObject.IsValid() && slot.Light.IsValid() && slot.Record.IsValid();
		var go = reuse ? slot.LightObject : MakeObject( $"light {index}" );
		go.WorldPosition = WorldPosition + action.Offset;
		go.WorldRotation = WorldRotation;
		var radius = new Vector3( MathF.Max( MathF.Abs( action.LightRadius ), 1 ) );
		var material = mount.Decls.FindDeclaredMaterial( action.Data );
		slot.Stage = Doom3Light.LightStage( material, keepSound: true );
		slot.ReadsSound = slot.Stage is not null && (slot.Stage.Color.Take( 3 ).Any( x => x.HasSound ) || slot.Stage.Condition.HasSound);
		// A stage whose texture matrix reads the time moves its image every frame, as a map light's does.
		slot.ReadsTime = slot.Stage is not null && (slot.Stage.Color.Take( 3 ).Any( x => x.HasTime ) || slot.Stage.Condition.HasTime
			|| !slot.Stage.Matrix.IsIdentity && slot.Stage.Matrix.Rows.Any( x => x.HasTime ));
		slot.Color = action.LightColor;
		slot.Parm4 = -timeMs * 0.001f;
		// A light of another spectrum than the map's surfaces (all 0) lights none of them (dhewm3: fx/teleporter's
		// lights/spectrumlight, spectrum 1, lit 0 surfaces): it's made, and kept off.
		slot.LightsNothing = (material?.Spectrum ?? 0) != 0;
		var light = reuse ? slot.Light : go.AddComponent<PointLight>();
		light.Radius = radius.Length;
		light.Shadows = !action.NoShadows && material?.LightKind is null or LightKind.Normal;
		var record = reuse ? slot.Record : go.AddComponent<Doom3LightRecord>( false );
		var planes = LightPlanes.Point( radius );
		(record.S, record.T, record.Q, record.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
		var images = new List<Resource>();
		var (image, falloff) = MapBuilder.RecordImages( mount, mount.Decls.FindMaterial( action.Data ), false, images );
		// Kept for as long as the fx entity is, once each (every cycle of a looping fx makes its light again).
		kept.UnionWith( images );
		record.Image = image?.Index ?? -1;
		record.FalloffImage = falloff?.Index ?? -1;
		record.Ambient = material?.LightKind == LightKind.Ambient;
		record.Repeat = Doom3LightRecord.RepeatOf( slot.Stage, material );
		record.Enabled = true;
		slot.Record = record;
		slot.LightObject = go;
		slot.Light = light;
		slot.LightOn = true;
		if ( reuse )
		{
			// Its record holds the last start's planes, images and matrix (a new record is written as it's enabled).
			record.MatrixS = new Vector3( 1, 0, 0 );
			record.MatrixT = new Vector3( 0, 1, 0 );
			go.Enabled = true;
			record.Rewrite();
		}
		DrawLight( slot, timeMs, "MakeLight" );
		Scripts?.Animate( this );
	}

	int IndexOf( FxAction action )
	{
		var actions = Decl.Actions;
		for ( int i = 0; i < actions.Count; i++ )
			if ( ReferenceEquals( actions[i], action ) )
				return i;
		return 0;
	}

	/// <summary>Debugging: when set, every light worked out is written here (who asked, time, sound amplitude, colour, on).</summary>
	public static List<string> LightLog { get; set; }

	/// <summary>The parms a light is worked out with, kept (a light whose material reads the time is worked out every frame).</summary>
	float[] drawParms;

	void DrawLight( Slot slot, int time, string caller )
	{
		if ( !slot.HasLight )
			return;
		var p = drawParms ??= new float[Expression.ParmCount];
		Array.Clear( p );
		(p[0], p[1], p[2], p[3], p[4]) = (slot.Color.x, slot.Color.y, slot.Color.z, 1, slot.Parm4);
		float sound = slot.ReadsSound ? Entity?.Components.Get<Doom3SoundEmitter>()?.Amplitude( time ) ?? 0 : 1;
		var color = Doom3Light.StageColor( slot.Stage, time * 0.001f, p, Scripts?.GlobalParms, sound );
		slot.Light.LightColor = new Color( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
		slot.Light.Enabled = !slot.LightsNothing && (color.x > 0 || color.y > 0 || color.z > 0);
		if ( slot.Stage is { Matrix.IsIdentity: false } && slot.Record.IsValid() )
		{
			var (s, t) = Doom3LightRecord.MatrixOf( slot.Stage, time * 0.001f, p, Scripts?.GlobalParms, sound );
			slot.Record.SetMatrix( s, t );
		}
		LightLog?.Add( $"{Entity?.EntityName} {caller} t={time} game={Scripts?.GameTime ?? -1} parm4={slot.Parm4:0.000} sound={sound:0.0000} color={color.x:0.0000},{color.y:0.0000},{color.z:0.0000} enabled={slot.Light.Enabled}" );
	}

	/// <summary>
	/// The game's model (0x10030ef4): at the fx entity's origin plus the offset, turned as the entity (or by the action's
	/// <c>axis</c>/<c>angle</c>), parms 0 to 3 at 1, 4 at minus the time in seconds, 5 at 0. A <c>.prt</c> is drawn by
	/// <see cref="Doom3Particles"/>; another model file as the mount loads it, its blended draws sorted translucent. A name
	/// that's neither (the <c>.particle</c> and <c>.ips</c> files some decls name, which aren't in the paks) draws nothing.
	/// </summary>
	void IFxWorld.MakeModel( int index, FxAction action, int timeMs )
	{
		if ( SlotOf( index ) is not { } slot || Game is not { } mount )
			return;
		FreeModelObject( index );
		var go = MakeObject( $"model {index}" );
		Place( go, action );
		(slot.ModelAction, slot.ModelMs, slot.ModelValue) = (IndexOf( action ), timeMs, 1);
		if ( action.Data.EndsWith( ".prt", StringComparison.OrdinalIgnoreCase ) && mount.Decls.FindParticle( action.Data ) is not null )
		{
			var particles = go.AddComponent<Doom3Particles>();
			particles.Mount = mount.Ident;
			particles.Particle = action.Data;
			particles.TimeOffset = -timeMs * 0.001f;
			particles.Diversity = 0;
			particles.EntityColor = Color.White;
			particles.Clock = () => Doom3ScriptSystem.Get( Scene )?.GameTime ?? 0;
			slot.Particles = particles;
		}
		else if ( Model.Load( $"mount://{mount.Ident}/{GameFiles.Normalize( action.Data )}.vmdl" ) is { IsError: false } loaded )
		{
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = loaded;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			slot.Renderer = renderer;
			slot.Parms = new Doom3ModelParms();
			slot.Parms.Bind( renderer );
			// Parm 4 is on the game's clock, as the fx's own time is: its materials read the game's time too (see Animate).
			slot.Parms.Set( 4, -timeMs * 0.001f );
			slot.Parms.SetTimeOffset( GameClockOffset );
			Scripts?.Animate( this );
		}
		slot.ModelObject = go;
	}

	/// <summary>The game's time now less the scene's, in seconds: what makes a live material's time the game's (as <see cref="Doom3ShaderParms"/>'s TimeOffset).</summary>
	float GameClockOffset => Scripts is { } system ? (float)(system.GameTimeAt( Time.NowDouble ) * 0.001 - Time.Now) : 0;

	void Place( GameObject go, FxAction action )
	{
		go.WorldPosition = WorldPosition + action.Offset;
		go.WorldRotation = action.ExplicitAxis ? MapEntity.FromAxes( action.AxisForward, action.AxisLeft, action.AxisUp ) : WorldRotation;
	}

	void IFxWorld.PlaceModel( int index, FxAction action )
	{
		if ( SlotOf( index )?.ModelObject is { } go && go.IsValid() )
			Place( go, action );
	}

	void IFxWorld.SetLightColor( int index, Vector3 color )
	{
		if ( SlotOf( index ) is not { } slot )
			return;
		slot.Color = color;
		DrawLight( slot, Scripts?.GameTime ?? 0, "SetLightColor" );
	}

	void IFxWorld.SetModelColor( int index, float value )
	{
		if ( SlotOf( index ) is not { } slot )
			return;
		slot.ModelValue = value;
		if ( slot.Particles.IsValid() )
			slot.Particles.EntityColor = new Color( value, value, value, 1 );
		if ( slot.Parms is { } parms )
		{
			parms.Set( 0, value );
			parms.Set( 1, value );
			parms.Set( 2, value );
			parms.Apply( Game );
		}
	}

	void IFxWorld.ModelsCastNoShadows()
	{
		foreach ( var slot in slots )
			if ( slot?.Renderer is { } renderer && renderer.IsValid() )
				renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
	}

	/// <summary>
	/// Sound (0x10030ab4): on the fx entity's emitter, channel any, on the host (its emitter's state reaches clients). Shake
	/// (0x10030ba6): in a Doom 3 map, each machine kicks its own player's view if it's nearer than the shake's distance (a
	/// strict test of the squares, so a distance of 0 kicks nobody: dhewm3 gave fx/earthquake and fx/hkwalk no view kick);
	/// with <c>ignoreMaster</c> in multiplayer, not the player it's bound to. Launch (0x100310b0): the projectile from the
	/// fx entity's origin along its forward axis, on the host. Shockwave (d3xp 0x10034e6c): an entity of that class there
	/// (<see cref="Doom3Shockwave"/>), on the host too. Decals aren't done.
	/// </summary>
	void IFxWorld.OneShot( int index, FxAction action, bool stale )
	{
		if ( stale )
			return;
		switch ( action.Type )
		{
			case FxActionType.Sound:
				if ( Doom3EntitySync.IsAuthority && Entity is { } entity )
					Doom3SoundEmitter.For( entity )?.StartShader( action.Data, 0 );
				break;
			case FxActionType.Shake:
				Shake( action );
				break;
			case FxActionType.Launch:
				if ( Doom3EntitySync.IsAuthority && Game is { } mount )
					Doom3Projectile.Launch( Scene, mount, action.Data, WorldPosition, Rotation.LookAt( WorldRotation.Forward ), 0, 1, 1, null, null );
				break;
			case FxActionType.Shockwave:
			{
				var keys = KeysAt( new Transform( WorldPosition + action.Offset ) );
				keys["classname"] = action.Data;
				Doom3Spawner.Get( Scene )?.SpawnKeys( Entity, keys );
				break;
			}
		}
	}

	void Shake( FxAction action )
	{
		// Only in a Doom 3 map, as for sounds (Doom3SoundEmitter): elsewhere anybody could shake everybody's view over and over.
		if ( Scripts is not { HasWorld: true } scripts )
			return;
		if ( action.ShakeTime == 0 || scripts.LocalPlayer is not { } player || !player.IsValid() )
			return;
		if ( (player.WorldPosition - WorldPosition).LengthSquared >= action.ShakeDistance * action.ShakeDistance )
			return;
		if ( action.ShakeIgnoreMaster && Networking.IsActive && GameObject.Parent == player )
			return;
		Doom3ViewKick.Impulse( Scene, action.Offset, action.ShakeTime, action.ShakeAmplitude );
	}

	void IFxWorld.FreeLight( int index ) => FreeLightObject( index, keep: true );

	void IFxWorld.FreeModel( int index ) => FreeModelObject( index );

	/// <summary>
	/// Puts out an action's light. With <paramref name="keep"/> its object is only disabled, to be lit again by the action's
	/// next start: a looping fx (sparks) started its light again every cycle, and making an object, a light and a record
	/// each time was most of the scripts' frame (Doom3LightRecord.OnEnabled, Component.Create, GameObject.Create).
	/// </summary>
	void FreeLightObject( int index, bool keep = false )
	{
		if ( SlotOf( index ) is not { } slot )
			return;
		slot.LightOn = false;
		if ( keep && slot.LightObject.IsValid() && slot.Light.IsValid() && slot.Record.IsValid() )
		{
			slot.LightObject.Enabled = false;
			return;
		}
		if ( slot.LightObject.IsValid() )
			slot.LightObject.Destroy();
		slot.LightObject = null;
		slot.Light = null;
		slot.Record = null;
	}

	void FreeModelObject( int index )
	{
		if ( SlotOf( index ) is not { } slot )
			return;
		slot.Parms?.Release();
		slot.Parms = null;
		if ( slot.ModelObject.IsValid() )
			slot.ModelObject.Destroy();
		slot.ModelObject = null;
		slot.Particles = null;
		slot.Renderer = null;
	}

	/// <summary>Profiler scope for an fx's per-frame lights and draws (under Doom3Scripts.Animate per frame).</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeAnimate = new( "Doom3Fx.Animate" );

	/// <summary>Each update: lights whose material reads the time or sound are worked out again, and models' materials get their parms.</summary>
	bool IDoom3Animated.Animate( int time )
	{
		if ( !this.IsValid() )
			return false;
		using var profile = ScopeAnimate.Start();
		bool keep = false;
		foreach ( var slot in slots )
		{
			if ( slot is null )
				continue;
			if ( slot.HasLight && (slot.ReadsTime || slot.ReadsSound) )
			{
				DrawLight( slot, time, "Animate" );
				keep = true;
			}
			// A model's materials that read the time follow the game's clock, which parts from the scene's (a client steering
			// to the host's, a slow frame), as long as the model is there.
			if ( slot.Renderer.IsValid() && slot.Parms is { } parms )
			{
				parms.SetTimeOffset( GameClockOffset );
				parms.Apply( Game );
				keep |= parms.ReadsTime;
			}
		}
		if ( !keep )
			LightLog?.Add( $"{Entity?.EntityName} Animate t={time} unregistered" );
		return keep;
	}

	// ---- StartFx

	/// <summary>
	/// idEntityFx::StartFx (gamex86.dll 0x100313a0), as the script event <c>startFx</c> (idEntity::Event_StartFx 0x1001ce00:
	/// at the entity, bound to it) calls it: an fx entity spawned with the keys <c>start 1</c> and <c>fx</c>, at the entity's
	/// origin and axis (the decl's <c>bindto</c> joint's when the entity draws an animated model with it), bound to it unless
	/// it's the world. It plays once and removes itself 0.1 s after its kill. On the host, through <see cref="Doom3Spawner"/>,
	/// so every machine builds it and follows it by number. With <paramref name="at"/> it starts there instead.
	/// </summary>
	public static Doom3Entity StartFx( Doom3Entity on, string fx, Transform? at = null )
	{
		if ( !Doom3EntitySync.IsAuthority || on is null || !on.IsValid() || string.IsNullOrWhiteSpace( fx ) )
			return null;
		var mount = on.Game;
		var decl = mount?.Decls.FindFx( fx );
		var place = at ?? on.WorldTransform;
		if ( at is null && decl?.Joint is { Length: > 0 } joint && on.Components.Get<SkinnedModelRenderer>( FindMode.EverythingInSelfAndDescendants ) is { } skinned
			&& skinned.TryGetBoneTransform( joint, out var bone ) )
			place = bone;
		var keys = KeysAt( place );
		keys["classname"] = "func_fx";
		keys["start"] = "1";
		keys["fx"] = fx;
		if ( !on.IsWorld && on.EntityName is { Length: > 0 } master )
			keys["bind"] = master;
		return Doom3Spawner.Get( on.Scene )?.SpawnKeys( on, keys );
	}

	/// <summary>The keys of an entity to be spawned that say where it is and how it's turned.</summary>
	internal static Dictionary<string, string> KeysAt( Transform at ) => new( StringComparer.OrdinalIgnoreCase )
	{
		["origin"] = Vec( at.Position ),
		["rotation"] = $"{Vec( at.Rotation.Forward )} {Vec( at.Rotation.Left )} {Vec( at.Rotation.Up )}",
	};

	static string Vec( Vector3 v ) => FormattableString.Invariant( $"{v.x} {v.y} {v.z}" );
}
