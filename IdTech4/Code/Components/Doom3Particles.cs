using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// A Doom 3 particle system drawn where this object is, as a <c>.prt</c> model is in the game (idRenderModelPrt,
/// Doom3.exe 0x4a7ae0): every frame each stage's particles are worked out from the view's time and the entity's shader
/// parms alone (<see cref="ParticleSim.ForEachInModel"/>). Map emitters (<c>func_emitter</c>, <c>func_static</c>,
/// <c>func_explosion</c>... with a <c>.prt</c> model) and anything else can use it.
/// </summary>
/// <remarks>
/// The parms are the game's: <see cref="TimeOffset"/> is parm 4 (seconds added to the time), <see cref="Diversity"/>
/// parm 5 (what the random sequences start from) and <see cref="StopTime"/> parm 8 (when not 0, particles that would be
/// let go at or after it, in seconds of game time, aren't drawn; those already let go live their life out). A map's
/// entities spawn with parms 4 to 11 from their <c>shaderParmN</c> keys, 0 if not given (gamex86.dll 0x10020a30).
/// </remarks>
[Title( "Doom 3 Particles" ), Category( "Doom 3" ), Icon( "grain" )]
public sealed class Doom3Particles : Component, IDoom3Activatable
{
	[Property] public string Mount { get; set; } = "doom3";

	/// <summary>The particle decl, such as <c>mc1_topvent</c> (with or without <c>.prt</c>).</summary>
	[Property] public string Particle { get; set; }

	/// <summary>Parm 4, in seconds.</summary>
	[Property] public float TimeOffset { get; set; }

	/// <summary>Parm 5.</summary>
	[Property] public float Diversity { get; set; }

	/// <summary>Parm 8, in seconds of game time; 0 for none.</summary>
	[Property] public float StopTime { get; set; }

	/// <summary>Parms 0 to 3, which stages with <c>entityColor</c> take as their colour.</summary>
	[Property] public Color EntityColor { get; set; } = Color.White;

	/// <summary>Where in its object's space it's drawn, as a monster's <c>offsetModel</c> has whatever model it has.</summary>
	[Property] public Vector3 Offset { get; set; }

	/// <summary>The clock it's drawn by, in milliseconds (the game's renderView time); null for the scene's.</summary>
	internal Func<int> Clock { get; set; }

	IdTech4Mount Game => Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount;

	ParticleDecl decl;
	string builtFor;
	readonly List<Doom3ParticleDraw> draws = [];
	BBox localBounds;
	float[] spawnParms;

	/// <summary>Parms 0 to 11 of a system that isn't a map entity, from its properties (kept, not made every frame).</summary>
	readonly float[] ownParms = new float[Expression.ParmCount];

	readonly List<ParticleGen> scratch = [];

	/// <summary><c>scratch.Add</c> as a delegate, made once (a method group passed on makes a new one every time: per stage, per frame).</summary>
	Action<ParticleGen> addScratch;

	public ParticleDecl Decl => decl;

	protected override void OnEnabled() => Doom3ParticleSystem.Get( Scene )?.Add( this );

	protected override void OnDisabled()
	{
		Doom3ParticleSystem.Get( Scene )?.Remove( this );
		foreach ( var draw in draws )
			draw.Clear();
	}

	protected override void OnDestroy() => DisposeDraws();

	void DisposeDraws()
	{
		foreach ( var draw in draws )
			draw.Dispose();
		draws.Clear();
	}

	bool Build()
	{
		if ( builtFor == Particle && decl is not null )
			return true;
		DisposeDraws();
		builtFor = Particle;
		var game = Game;
		decl = game?.Decls?.FindParticle( Particle );
		if ( decl is null )
			return false;
		localBounds = default;
		bool first = true;
		foreach ( var stage in decl.Stages )
		{
			var b = Doom3ParticleDraw.BoundsOf( stage );
			localBounds = first ? b : localBounds.AddBBox( b );
			first = false;
		}
		return true;
	}

	/// <summary>Its stages' draws, made the first time it's in view (most of a map's emitters never are at once).</summary>
	void MakeDraws()
	{
		if ( draws.Count > 0 || decl is null || Game is not { } game )
			return;
		foreach ( var stage in decl.Stages )
			draws.Add( new Doom3ParticleDraw( game, GameObject, stage ) );
	}

	/// <summary>Tests only (set by reflection): draw at this time (milliseconds) rather than the clock's, so that two ways of drawing can be compared on the same particles.</summary>
	internal int? FixedTimeMs { get; set; }

	internal int Now => FixedTimeMs ?? Clock?.Invoke() ?? (Entity is not null ? GameTime : (int)(Time.NowDouble * 1000));

	/// <summary>The map entity it's the model of, if it is one.</summary>
	Doom3Entity Entity => Components.Get<Doom3Entity>();

	/// <summary>The game time a map's entities are drawn at (the view's time, gameLocal.time), the host's on every machine.</summary>
	int GameTime => Doom3ScriptSystem.Get( Scene )?.GameTime ?? 0;

	/// <summary>
	/// idFuncEmitter::Event_Activate (gamex86.dll 0x100531c0), on the host: one that's on, unless it has
	/// <c>cycleTrigger</c>, is turned off by setting parm 8 to the game time in seconds, so that particles already let go
	/// live their life out and no new ones are; otherwise parm 8 is cleared and parm 4 set to minus the game time, which
	/// starts its cycles over from now. The game keeps an "off" flag beside parm 8; it's set exactly when parm 8 is, so
	/// parm 8 not being 0 is taken as off here (start_off sets it to 0.001, see <see cref="Doom3ShaderParms.SpawnParms"/>).
	/// Clients are sent the parms (Doom3EntitySync).
	/// </summary>
	void IDoom3Activatable.Activate( GameObject activator )
	{
		if ( Entity is not { SpawnClass: "idFuncEmitter" or "idFuncSplat" or "idExplodable" } entity || Doom3ShaderParms.For( entity ) is not { } parms )
			return;
		int time = Doom3ScriptSystem.Get( Scene )?.EventTime ?? 0;
		if ( entity.SpawnClass == "idExplodable" )
		{
			// idExplodable's Event_Activate (0x10051530): parms 0-3 to 1, parm 4 to minus the time in seconds, parm 5 to 0,
			// shown, and removed 2 s later (EV_Remove posted for 2000 ms, 0x100515cc). Its def_damage radius damage,
			// snd_explode and its targets' activation aren't done.
			for ( int i = 0; i < 4; i++ )
				parms.SetParm( i, 1 );
			parms.SetParm( 4, -time * 0.001f );
			parms.SetParm( 5, 0 );
			Doom3EntitySync.Hide( entity, false );
			Doom3ScriptSystem.Get( Scene )?.Post( entity, 2, Doom3PostedEvents.ImmediateRemove, null );
			return;
		}
		// idFuncSplat's Event_Activate (0x10053460) is idFuncEmitter's (0x100531c0) followed by its splat decals
		// (EV_Splat after splatDelay) and snd_spurt, which aren't done.
		bool off = parms.Parm( 8 ) != 0;
		bool cycleTrigger = Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "cycleTrigger" ), false ) != 0;
		if ( !off && !cycleTrigger )
			parms.SetParm( 8, time * 0.001f );
		else
		{
			parms.SetParm( 8, 0 );
			parms.SetParm( 4, -time * 0.001f );
		}
	}

	/// <summary>
	/// The box around its stages' (<see cref="ParticleSim.Bounds"/>), in the world. The game has it only in the map areas this
	/// touches (the model's bounds, 0x4a7a40); in those, each stage is culled by its own box (see <see cref="Frame"/>).
	/// </summary>
	internal BBox WorldBounds => localBounds.Transform( Place );

	Transform Place => WorldTransform.WithScale( 1 ).ToWorld( new Transform( Offset ) );

	/// <summary>The scene time at which its object is destroyed (a detonation's effect), or below 0 for never.</summary>
	public double DestroyAt { get; set; } = -1;

	/// <summary>
	/// Work out and hand over this frame's particles (<paramref name="visible"/> false: none drawn). A stage whose own box
	/// (turned with the emitter) is outside <paramref name="view"/> isn't drawn, as the game culls each of a model's surfaces
	/// by its box (0x4c919f), which for a particle model is the stage's (0x4a806d).
	/// </summary>
	internal void Frame( bool visible, Frustum? view = null )
	{
		if ( DestroyAt >= 0 && Time.NowDouble >= DestroyAt )
		{
			GameObject.Destroy();
			return;
		}
		if ( !Build() )
			return;
		if ( !visible )
		{
			foreach ( var draw in draws )
				draw.Clear();
			return;
		}
		int now = Now;
		float timeOffset = TimeOffset, diversity = Diversity, stopTime = StopTime;
		var color = EntityColor;
		float[] parms = null;
		if ( Entity is { } entity )
		{
			// A map entity's parms, which scripts, targets and activation change on the host and clients are sent
			if ( entity.IsHidden )
			{
				foreach ( var draw in draws )
					draw.Clear();
				return;
			}
			parms = Components.Get<Doom3ShaderParms>() is { } shaderParms ? shaderParms.ParmsAt( GameTime ) : spawnParms ??= Doom3ShaderParms.SpawnParms( entity );
			timeOffset = parms[4];
			diversity = parms[5];
			stopTime = parms[8];
			color = new Color( parms[0], parms[1], parms[2], parms[3] );
		}
		else
		{
			parms = ownParms;
			for ( int i = 0; i < parms.Length; i++ )
				parms[i] = Expression.DefaultParm( i );
			(parms[0], parms[1], parms[2], parms[3]) = (color.r, color.g, color.b, color.a);
			parms[4] = timeOffset;
			parms[5] = diversity;
			parms[8] = stopTime;
		}
		MakeDraws();
		var tx = Place;
		var context = Doom3ParticleSystem.Context( tx, color );
		float clockOffset = ClockOffset();
		Frustum? localView = view is { } v ? ToLocal( v, tx ) : null;
		for ( int i = 0; i < draws.Count; i++ )
		{
			var draw = draws[i];
			if ( localView is { } f && !f.IsInside( draw.Box, true ) )
			{
				draw.Clear();
				continue;
			}
			scratch.Clear();
			ParticleSim.ForEachInModel( draw.Stage, now, timeOffset, diversity, stopTime, addScratch ??= scratch.Add );
			if ( scratch.Count == 0 )
				draw.Clear();
			else
				draw.Set( scratch, tx, context, decl.DepthHack, parms, clockOffset );
		}
	}

	/// <summary>The view in an emitter's space, so that its boxes are tested as they're turned, not by the larger box around that.</summary>
	static Frustum ToLocal( in Frustum f, Transform at )
	{
		var inverse = at.Rotation.Inverse;
		Plane Turn( Plane p ) => new( inverse * p.Normal, p.Distance - Vector3.Dot( p.Normal, at.Position ) );
		return new Frustum( Turn( f.RightPlane ), Turn( f.LeftPlane ), Turn( f.TopPlane ), Turn( f.BottomPlane ), Turn( f.NearPlane ), Turn( f.FarPlane ) );
	}

	/// <summary>
	/// The clock it's drawn by less the scene's time, in seconds: what makes the time its materials read that clock, so that
	/// <c>time + parm4</c> is the time since parm 4 was set (see <see cref="Doom3ParticleDraw"/>'s live materials).
	/// </summary>
	float ClockOffset()
	{
		if ( FixedTimeMs is { } fixedMs )
			return (float)(fixedMs * 0.001 - Time.NowDouble);
		if ( Clock is { } clock )
			return (float)(clock() * 0.001 - Time.NowDouble);
		if ( Entity is not null && Doom3ScriptSystem.Get( Scene ) is { } system )
			return (float)(system.GameTimeAt( Time.NowDouble ) * 0.001 - Time.NowDouble);
		return 0;
	}

	/// <summary>
	/// Whether it has a box to test against the view: its decl and box read now if they weren't, so that a system is drawn
	/// on the frame it's made. With its decl read only then, a detonation draws nothing on its first frame (editor:
	/// the rocket's first particles one update late, where dhewm3's particle trace draws stage 0's first boomboom at age 0).
	/// </summary>
	internal bool HasBounds => Build();
}

/// <summary>
/// Works out every Doom 3 particle system of a scene each frame, before the engine steps its particles and gathers its
/// sprites (both at <c>FinishUpdate</c>, orders 0 and 1), and keeps the game's smoke systems (muzzle smoke, projectile
/// trails, impacts: gamex86.dll idSmokeParticles) by particle decl. Systems out of the camera's view, or further than
/// <see cref="MaxDistance"/>, draw nothing and aren't worked out.
/// </summary>
public sealed class Doom3ParticleSystem : GameObjectSystem<Doom3ParticleSystem>
{
	/// <summary>Further than this from the camera nothing is drawn (Doom 3's own maps cull by area; this is the mount's).</summary>
	public const float MaxDistance = 8192;

	readonly List<Doom3Particles> systems = [];

	sealed class SmokeEntry
	{
		public ParticleSmoke Smoke;
		public List<Doom3ParticleDraw> Draws = [];
		public GameObject Holder;
	}

	readonly Dictionary<(string Mount, string Decl), SmokeEntry> smokes = [];

	/// <summary>The same entries as <c>smokes</c>, by the names they were asked for by.</summary>
	readonly Dictionary<(string, string), SmokeEntry> smokesByName = [];

	/// <summary>Keys of smoke entries whose holder is gone, found this frame.</summary>
	readonly List<(string Mount, string Decl)> deadSmokes = [];

	/// <summary>A smoke decl's particles by stage this frame, as many lists as the most stages seen.</summary>
	readonly List<List<ParticleGen>> perStage = [];

	/// <summary>Sorts a smoke system's particles into <see cref="perStage"/>: made once (a lambda here would be a new delegate per system per frame).</summary>
	Action<int, ParticleGen> addToStage;

	// Profiler scopes, under the engine's System.Doom3ParticleSystem.Doom3Particles.
	static readonly Sandbox.Diagnostics.ProfileScope ScopeSystems = new( "Doom3Particles.Systems" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeWounds = new( "Doom3Particles.Wounds" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeSmoke = new( "Doom3Particles.Smoke" );

	public Doom3ParticleSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, -5, Update, "Doom3Particles" );
	}

	public static new Doom3ParticleSystem Get( Scene scene ) => scene?.GetSystem<Doom3ParticleSystem>();

	internal void Add( Doom3Particles particles )
	{
		if ( !systems.Contains( particles ) )
			systems.Add( particles );
	}

	internal void Remove( Doom3Particles particles ) => systems.Remove( particles );

	/// <summary>The scene's time in milliseconds, which smoke is let go and drawn by.</summary>
	public static int SmokeNow => (int)(Time.NowDouble * 1000);

	/// <summary>What stages are drawn against, for an entity at <paramref name="entity"/>.</summary>
	internal static ParticleContext Context( Transform entity, Color color )
	{
		var inverse = entity.Rotation.Inverse;
		return new ParticleContext
		{
			ViewForward = Vector3.Forward,
			ViewLeft = Vector3.Left,
			ViewUp = Vector3.Up,
			WorldUp = inverse * Vector3.Up,
			EntityColor = new Vector4( color.r, color.g, color.b, color.a ),
		};
	}

	/// <summary>
	/// The smoke system's EmitSmoke (gamex86.dll 0x10095720) for a decl: lets go its particles due by now for a system
	/// started at <paramref name="startMs"/> (in <see cref="SmokeNow"/>'s milliseconds), from <paramref name="origin"/>
	/// along <paramref name="axis"/>. <paramref name="previousMs"/> is the time of this system's last call, kept by the
	/// caller (see <see cref="ParticleSmoke.Emit"/>; <see cref="StartSmoke"/> gives the value for a new system). Gives
	/// whether it has more to let go; false when it's done, or the decl isn't there. <paramref name="nowMs"/> lets go what
	/// was due by an earlier time than now (a caller stepping through the tics a frame covered); by default now.
	/// </summary>
	internal bool EmitSmoke( IdTech4Mount mount, string particle, int startMs, ref int previousMs, float diversity, Vector3 origin, Rotation axis, int nowMs = int.MinValue )
	{
		if ( mount is null || string.IsNullOrEmpty( particle ) || Application.IsDedicatedServer )
			return false;
		if ( FindSmoke( mount, particle ) is not { } entry )
			return false;
		return entry.Smoke.Emit( startMs, ref previousMs, diversity, origin, axis.Forward, axis.Left, axis.Up, nowMs == int.MinValue ? SmokeNow : nowMs );
	}

	/// <summary>
	/// The same with axes that needn't be a rotation: the chainsaw's strike smoke goes along the negated identity (see
	/// <see cref="Doom3Weapon"/>'s strike smoke), which turns no way a rotation can.
	/// </summary>
	internal bool EmitSmoke( IdTech4Mount mount, string particle, int startMs, ref int previousMs, float diversity, Vector3 origin, Vector3 axisX, Vector3 axisY, Vector3 axisZ, int nowMs = int.MinValue )
	{
		if ( mount is null || string.IsNullOrEmpty( particle ) || Application.IsDedicatedServer || FindSmoke( mount, particle ) is not { } entry )
			return false;
		return entry.Smoke.Emit( startMs, ref previousMs, diversity, origin, axisX, axisY, axisZ, nowMs == int.MinValue ? SmokeNow : nowMs );
	}

	/// <summary>The <c>previousMs</c> of a smoke system started at <paramref name="startMs"/>: as if called a tic before.</summary>
	internal static int StartSmoke( int startMs ) => startMs - ParticleSmoke.TicMs;

	/// <summary>
	/// The longest gap a smoke system that lets go a tic at a time catches up on, tic by tic. Callers step from their last
	/// call to now in <see cref="ParticleSmoke.TicMs"/> steps, as the game's code that lets smoke go runs once a tic on its
	/// steady 16 ms clock (gamex86.dll 0x1004333b; EmitSmoke looks back exactly one tic, 0x10095835): a frame here isn't a
	/// tic, and a system that restarts or ends between two tics lets go only what the game's tics would. After a longer gap
	/// (the weapon put away and taken out again) there's one call for now.
	/// </summary>
	internal const int MaxSmokeCatchUpMs = 250;

	/// <summary>
	/// A wound's smoke (gamex86.dll idEntity::AddDamageEffect 0x10023523 keeps the damage's <c>smoke_wound_*</c> system,
	/// its place on the joint and the time; idEntity::UpdateDamageEffects 0x1001ff90 lets go what's due of it every frame
	/// while <c>g_bloodEffects</c> is on (its default, 0x1001ffc6), from where that place is now and with a new random
	/// diversity, until EmitSmoke says it's done, then drops it). Here the place follows <paramref name="target"/> (the object
	/// that was hit) rather than a joint; with none it stays put.
	/// </summary>
	internal void AddWound( IdTech4Mount mount, string particle, GameObject target, Vector3 position, Rotation axis )
	{
		if ( mount is null || string.IsNullOrEmpty( particle ) || Application.IsDedicatedServer || FindSmoke( mount, particle ) is null )
			return;
		int now = SmokeNow;
		var local = target.IsValid() ? target.WorldTransform.WithScale( 1 ).ToLocal( new Transform( position, axis ) ) : new Transform( position, axis );
		wounds.Add( new Wound { Mount = mount, Particle = particle, Target = target, Local = local, World = new Transform( position, axis ), StartMs = now, PreviousMs = StartSmoke( now ) } );
	}

	sealed class Wound
	{
		public IdTech4Mount Mount;
		public string Particle;
		public GameObject Target;
		public Transform Local, World;
		public int StartMs, PreviousMs;
	}

	readonly List<Wound> wounds = [];

	void UpdateWounds()
	{
		for ( int i = wounds.Count - 1; i >= 0; i-- )
		{
			var wound = wounds[i];
			// Where it was last if what it's on is gone
			if ( wound.Target.IsValid() )
				wound.World = wound.Target.WorldTransform.WithScale( 1 ).ToWorld( wound.Local );
			var at = wound.World;
			// A tic at a time (see MaxSmokeCatchUpMs). The diversity is crandom here (0x100201c8..0x100201e6:
			// (rand / 32768 - 0.5) * 2), not 0..1 as for trails
			int now = SmokeNow;
			if ( now - wound.PreviousMs > MaxSmokeCatchUpMs )
				wound.PreviousMs = now - ParticleSmoke.TicMs;
			bool done = false;
			while ( !done && wound.PreviousMs + ParticleSmoke.TicMs <= now )
			{
				int tic = wound.PreviousMs + ParticleSmoke.TicMs;
				done = !EmitSmoke( wound.Mount, wound.Particle, wound.StartMs, ref wound.PreviousMs, System.Random.Shared.Float( -1, 1 ), at.Position, at.Rotation, tic );
				wound.PreviousMs = tic;
			}
			if ( done )
				wounds.RemoveAt( i );
		}
	}

	SmokeEntry FindSmoke( IdTech4Mount mount, string particle )
	{
		// By the name as asked for first: normalising it makes two strings on every call (each tic of every trail).
		if ( smokesByName.TryGetValue( (mount.Ident, particle), out var named ) && named.Holder.IsValid() )
			return named;
		var key = (mount.Ident, GameFiles.WithoutExtension( GameFiles.Normalize( particle ) ));
		// A scene loaded into this one (DeleteEverything, as a map change does) takes the holders with everything else while
		// this system stays: an entry whose holder is gone is made again, or that decl's smoke is never drawn again (seen:
		// muzzle smoke gone on flatgrass after Alpha Labs 1)
		if ( smokes.TryGetValue( key, out var stale ) && !stale.Holder.IsValid() )
		{
			foreach ( var draw in stale.Draws )
				draw.Dispose();
			smokes.Remove( key );
		}
		if ( !smokes.TryGetValue( key, out var entry ) )
		{
			var decl = mount.Decls.FindParticle( particle );
			if ( decl is null )
				return null;
			var holder = new GameObject( true, $"doom3 smoke {decl.Name}" );
			holder.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
			holder.NetworkMode = NetworkMode.Never;
			entry = new SmokeEntry { Smoke = new ParticleSmoke( decl ), Holder = holder };
			foreach ( var stage in decl.Stages )
				entry.Draws.Add( new Doom3ParticleDraw( mount, holder, stage ) );
			smokes[key] = entry;
		}
		smokesByName[(mount.Ident, particle)] = entry;
		return entry;
	}

	/// <summary>How many smoke particles are alive or waiting (tests).</summary>
	internal int SmokeCount => smokes.Values.Sum( x => x.Smoke.Singles.Count );

	/// <summary>Tests only (frame time with and without, set by reflection): nothing is worked out or drawn while set.</summary>
	internal static bool Disabled { get; set; }

	void Update()
	{
		if ( systems.Count == 0 && smokes.Count == 0 && wounds.Count == 0 || Application.IsDedicatedServer )
			return;
		if ( Disabled )
		{
			foreach ( var system in systems )
				if ( system.IsValid() )
					system.Frame( false );
			foreach ( var entry in smokes.Values )
				foreach ( var draw in entry.Draws )
					draw.Clear();
			return;
		}
		var camera = Scene.Camera;
		Frustum? frustum = camera.IsValid() ? camera.GetFrustum() : null;
		var eye = camera.IsValid() ? camera.WorldPosition : Vector3.Zero;
		// Only in map areas the camera can see through the portals, as the game draws nothing of areas its view doesn't reach.
		var areas = camera.IsValid() && Doom3Areas.Get( Scene ) is { HasMap: true } found ? found : null;

		using ( ScopeSystems.Start() )
		for ( int i = systems.Count - 1; i >= 0; i-- )
		{
			var system = systems[i];
			if ( !system.IsValid() )
			{
				systems.RemoveAt( i );
				continue;
			}
			bool visible = system.HasBounds;
			if ( visible && frustum is { } f )
			{
				var bounds = system.WorldBounds;
				visible = f.IsInside( bounds, true ) && bounds.ClosestPoint( eye ).Distance( eye ) < MaxDistance && (areas is null || areas.CanSeeBox( camera, bounds ));
			}
			system.Frame( visible, frustum );
		}

		using ( ScopeWounds.Start() )
			UpdateWounds();

		int now = SmokeNow;
		var identity = Transform.Zero;
		var context = Context( identity, Color.White );
		using var smokeScope = ScopeSmoke.Start();
		foreach ( var (key, entry) in smokes )
		{
			// A scene reset destroys the holders (they aren't saved): the entry's draws are freed and it's dropped here, not
			// kept and worked out every frame until something asks for that smoke again.
			if ( !entry.Holder.IsValid() )
			{
				deadSmokes.Add( key );
				continue;
			}
			int stages = entry.Draws.Count;
			while ( perStage.Count < stages )
				perStage.Add( [] );
			for ( int s = 0; s < stages; s++ )
				perStage[s].Clear();
			entry.Smoke.ForEach( now, addToStage ??= ( index, g ) => perStage[index].Add( g ) );
			for ( int s = 0; s < stages; s++ )
			{
				if ( perStage[s].Count == 0 )
					entry.Draws[s].Clear();
				else
					entry.Draws[s].Set( perStage[s], identity, context );
			}
		}
		// The smoke of what has gone is drawn to its end, then its objects go too.
		if ( smokes.Count > 0 && wounds.Count == 0 && Doom3ScriptSystem.Get( Scene ) is not { HasContent: true } && !AnySmoke() )
			foreach ( var (key, entry) in smokes )
			{
				if ( entry.Holder.IsValid() )
					entry.Holder.Destroy();
				deadSmokes.Add( key );
			}
		if ( deadSmokes.Count > 0 )
			DropSmokes();
	}

	bool AnySmoke()
	{
		foreach ( var entry in smokes.Values )
			if ( entry.Smoke.Singles.Count > 0 )
				return true;
		return false;
	}

	void DropSmokes()
	{
		foreach ( var key in deadSmokes )
		{
			if ( !smokes.Remove( key, out var entry ) )
				continue;
			foreach ( var draw in entry.Draws )
				draw.Dispose();
			foreach ( var (name, byName) in smokesByName.ToArray() )
				if ( byName == entry )
					smokesByName.Remove( name );
		}
		deadSmokes.Clear();
	}

	public override void Dispose()
	{
		foreach ( var entry in smokes.Values )
		{
			foreach ( var draw in entry.Draws )
				draw.Dispose();
			entry.Holder?.Destroy();
		}
		smokes.Clear();
		smokesByName.Clear();
		base.Dispose();
	}
}
