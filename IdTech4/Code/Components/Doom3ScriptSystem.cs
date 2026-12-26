using System.Text.Json.Nodes;
using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// What moves in the script system's game frames, as the game moves entities in its own frames before the scripts run:
/// func_movers, bobbers, pendulums and doors.
/// </summary>
internal interface IDoom3Physics
{
	/// <summary>One game frame, at a game time in milliseconds.</summary>
	void RunPhysics( int time );

	/// <summary>Whether every machine runs it (by game time alone) rather than the host only.</summary>
	bool RunsEverywhere { get; }

	/// <summary>Where it is in its parent at a game time between frames, for the host's messages to clients; null if it doesn't move.</summary>
	(Vector3 Position, Rotation Rotation)? LocalAt( float time );
}

/// <summary>
/// A time for physics steps that follows another time which stalls and jumps from step to step (a game time that frames
/// are dropped from, a client's playback of the host's messages), but goes on by nearly the same amount each step, so that
/// what's placed by it before each step changes speed by at most a tenth of its speed a step. It goes on by a step's time
/// at a rate, and the rate is steered (by at most 0.1 a step) toward the rate the followed time goes at plus what closes
/// the gap in a few steps. The rate isn't 1 when the engine runs fewer physics steps than the time it has: the Sandbox
/// game's project settings allow 2 a frame (Physics.config MaxFixedUpdates), 40 ms, while the game runs up to 83 ms a
/// frame, so below 25 frames a second it goes at up to about twice a step's time a step. It jumps to the followed time
/// when it's further off than a limit.
/// </summary>
internal struct SteppedClock
{
	double value, rate, lastTarget, targetRate;
	bool started;

	/// <summary>How many steps it means to take to close a gap.</summary>
	const double CloseSteps = 3;

	/// <summary>How much the rate may change in a step.</summary>
	const double MaxRateChange = 0.1;

	/// <param name="target">The time to follow, at this step.</param>
	/// <param name="step">How long a step is, in the same unit.</param>
	/// <param name="limit">How far off it may be before it jumps to the target.</param>
	public double Step( double target, double step, double limit )
	{
		if ( !started )
		{
			(value, rate, lastTarget, targetRate, started) = (target, 1, target, 1, true);
			return value;
		}
		// The followed time's rate, smoothed over a few steps: it comes in uneven amounts.
		targetRate += ((target - lastTarget) / step - targetRate) * 0.2;
		lastTarget = target;
		value += step * rate;
		double off = target - value;
		if ( Math.Abs( off ) > limit )
		{
			(value, rate) = (target, Math.Clamp( targetRate, 0.25, 4 ));
			return value;
		}
		double wanted = Math.Clamp( targetRate + off / (step * CloseSteps), 0.25, 4 );
		rate += Math.Clamp( wanted - rate, -MaxRateChange, MaxRateChange );
		return value;
	}

	public void Reset() => started = false;
}

/// <summary>
/// Runs Doom 3 scripts in a scene: one <see cref="ScriptRuntime"/> per mount, made when something first needs it (a
/// map starting its script, later a monster), so that scripted things work in any scene, not only in a Doom 3 map.
/// Players' weapons have runtimes of their own, which run on whichever machine controls the weapon, on a clock of their
/// own (see "Weapons" below). Map scripts run on the host only, at the game's 60 frames a second. Clients count the frames
/// too and run what moves by game time alone (bobbers, pendulums and rotaters), following the host's frame count, which it
/// sends about once a second.
/// </summary>
public sealed class Doom3ScriptSystem : GameObjectSystem<Doom3ScriptSystem>, IScriptHost
{
	/// <summary>Seconds per script frame.</summary>
	public const double FrameTime = 1.0 / 60.0;

	/// <summary>The most frames run in one engine frame, so that a slow frame doesn't snowball.</summary>
	const int MaxFramesPerUpdate = 5;

	/// <summary>The most frames a client steers its count by; further from the host's, it jumps there.</summary>
	const int SteerLimit = 10;

	/// <summary>How much of its difference from the host's frame count a client takes up a second.</summary>
	const double SteerRate = 5;

	// Profiler scopes, under the engine's System.Doom3ScriptSystem.Doom3Scripts (and .Doom3Weapons for the weapon ones).
	static readonly Sandbox.Diagnostics.ProfileScope ScopeFrame = new( "Doom3Scripts.Frame" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeFx = new( "Doom3Scripts.RunFx" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopePosted = new( "Doom3Scripts.ServicePosted" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopePhysics = new( "Doom3Scripts.MoverPhysics" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeThreads = new( "Doom3Scripts.Run" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopePlaceMovers = new( "Doom3Scripts.PlaceMoversForDrawing" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeAnimate = new( "Doom3Scripts.Animate" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeWeaponRuntimes = new( "Doom3Weapons.RunRuntimes" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeWeaponTick = new( "Doom3Weapons.Tick" );

	readonly Dictionary<string, ScriptRuntime> runtimes = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The runtimes being run this frame (see Update), kept to be reused.</summary>
	readonly List<ScriptRuntime> runtimesNow = [];
	readonly Dictionary<string, List<Doom3Entity>> entities = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> reported = new( StringComparer.Ordinal );

	/// <summary>What has failed in <see cref="Update"/>, each warned of once (it would fail again every frame).</summary>
	readonly HashSet<string> failures = [];

	/// <summary>Every entity name that was ever registered in this scene, removed ones too (see <see cref="WasSpawned"/>).</summary>
	readonly HashSet<string> spawned = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The worldspawns of the maps in this scene, which own the threads their maps start.</summary>
	readonly List<Doom3Entity> worlds = [];

	/// <summary>The enabled Doom 3 entities of this scene, named or not (see <see cref="HasContent"/>).</summary>
	readonly HashSet<Doom3Entity> present = [];

	/// <summary>Whether a Doom 3 map is in this scene, enabled or not.</summary>
	internal bool HasWorld => worlds.Count > 0;

	/// <summary>The game of a map in this scene, for what isn't in any map (a player's def keys).</summary>
	internal IdTech4Mount AnyGame => worlds.FirstOrDefault( x => x.IsValid() )?.Game;

	/// <summary>The worldspawn of the first map in this scene, or null.</summary>
	internal Doom3Entity FirstWorld => worlds.FirstOrDefault( x => x.IsValid() );

	Doom3PlayerScript.Registry players;

	/// <summary>Players as script entities (see <see cref="Doom3PlayerScript"/>), made when a script first reaches one.</summary>
	internal Doom3PlayerScript.Registry Players => players ??= new Doom3PlayerScript.Registry( this );

	/// <summary>
	/// Whether anything of Doom 3's that needs the clocks and scripts is in this scene: a map, an entity (made at run time,
	/// outside any map, included) or a weapon, held, put away or lying about. A mount's scene systems run in every scene of
	/// every game, so this is what they go by to do nothing in one that has none of it. It looks for nothing: entities and
	/// weapons register themselves.
	/// </summary>
	internal bool HasContent => present.Count > 0 || worlds.Count > 0 || Doom3EntitySync.Get( Scene ) is { HasWeapons: true };

	readonly List<IDoom3Physics> physics = [];
	readonly List<Doom3Rotating> rotaters = [];

	/// <summary>Copies of <see cref="physics"/> and <see cref="rotaters"/> for running a frame over, kept between frames.</summary>
	readonly List<IDoom3Physics> physicsNow = [];
	readonly List<Doom3Rotating> rotatersNow = [];

	/// <summary>Fx entities, which run their fx in every game frame on every machine (see <see cref="Doom3Fx"/>).</summary>
	readonly List<Doom3Fx> fxs = [];
	readonly List<Doom3Fx> fxsNow = [];

	/// <summary>What changes its look over game time (fades, lights whose material reads the time), brought up to date each update.</summary>
	readonly List<IDoom3Animated> animated = [];
	double time, accumulated;
	long frame;

	/// <summary>What entities do later (see <see cref="Post"/>). A save takes these and puts them back.</summary>
	internal Doom3PostedEvents PostedEvents { get; } = new();

	/// <summary>The scene time at which the frame count became <see cref="frame"/>.</summary>
	double frameAt;

	/// <summary>On a client: the host's frame count and the scene time it reached it at, as it last sent them.</summary>
	long hostFrame;
	double hostFrameAt;
	bool hasHostClock;

	/// <summary>On a client: the host's game time per its scene time, from its last two clock records (see <see cref="SetFrame"/>).</summary>
	double hostRate = 1;

	/// <summary>
	/// Game time in milliseconds, which movers, events and scripts run on: frames at 60 a second, rounded down to whole
	/// milliseconds as dhewm3 does (16, 33, 50, 66, 83: steps of 16, 17, 17).
	/// </summary>
	/// <remarks>
	/// dhewm3: sys.getTime gave 33, 50, 66, 83, 100 ms on consecutive tics, and a mover's steps
	/// were 17, 16, 17, 17, 16 ms of its motion, the same clock. Rounded up (17, 34, 50), movers and events would run 1 ms
	/// ahead of sys.wait on two frames in three. The script runtime's time is the same (frame / 60 s, see
	/// <see cref="ScriptRuntime.TimeMs"/>). The original game adds 16 ms a frame (gamex86.dll 0x1003c0aa), so it runs 4%
	/// slower than real time; the mount keeps to real time.
	/// </remarks>
	public int GameTime => FrameMs( frame );

	/// <summary>The game time of a frame, in milliseconds (see <see cref="GameTime"/>).</summary>
	internal static int FrameMs( long frame ) => (int)(frame * 1000 / 60);

	/// <summary>The game time of the first frame at or after a game time in milliseconds (see <see cref="GameTime"/>).</summary>
	internal static float NextFrameTime( float time )
	{
		long n = Math.Max( 0, (long)Math.Floor( time * 60 / 1000.0 ) - 1 );
		while ( FrameMs( n ) < time )
			n++;
		return FrameMs( n );
	}

	/// <summary>Whether a script frame is being run now (posted events, physics, threads).</summary>
	bool inFrame;

	/// <summary>Whether a game frame is running now.</summary>
	internal bool InFrame => inFrame;

	/// <summary>
	/// The game time that what happens now belongs to, in milliseconds (the game's gameLocal.time): the frame being run,
	/// or between frames (a player touching a trigger, a GUI click) the next one, as the game handles those inside its next
	/// frame. Checked against the dhewm3 trace of a delayed relay: posted from a trigger, it went off 600 frames later.
	/// </summary>
	public int EventTime => inFrame ? GameTime : FrameMs( frame + 1 );

	public Doom3ScriptSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 10, Update, "Doom3Scripts" );
		Listen( Stage.FinishUpdate, 10, TickWeapons, "Doom3Weapons" );
		Listen( Stage.StartFixedUpdate, 10, PlaceForPhysics, "Doom3MoversForPhysics" );
		Listen( Stage.FinishFixedUpdate, 0, RestoreAfterPhysics, "Doom3MoversAfterPhysics" );
	}

	/// <summary>Movers go back to the last game frame's place once the physics step has read them (see <see cref="Doom3Mover.RestoreFramePlace"/>).</summary>
	void RestoreAfterPhysics()
	{
		foreach ( var item in physics )
			if ( item is Doom3Mover { IsValid: true } mover )
				mover.RestoreFramePlace();
	}

	/// <summary>
	/// Scene time the physics never ran, in seconds: the engine runs at most <c>MaxFixedUpdates</c> steps an engine frame
	/// (Sandbox's Physics.config: 2 at 50 Hz) and drops the rest (FixedUpdate.Run clamps its step count), so below about
	/// 25 frames a second, and over a hitch, physics time falls behind scene time. Game time leaves it out too:
	/// game frames are counted from the scene time less this, so game time never goes faster than
	/// physics and a lift's motion in physics time is what it is in game time (counted from the scene time itself, at 5 to
	/// 12 frames a second it's twice as fast, with a deceleration four times as strong, and throws its riders off). At
	/// normal frame rates nothing is dropped and this stays 0.
	/// </summary>
	double droppedTime;

	/// <summary>Scene time taken out of game time so far (see <see cref="droppedTime"/>), which the host's messages are stamped by.</summary>
	internal double DroppedTime => droppedTime;

	/// <summary>What of <see cref="droppedTime"/> was found since the last update (it's found at the physics steps, which run before it).</summary>
	double droppedSinceUpdate;

	/// <summary>The scene time of the last physics step, or below 0 before the first.</summary>
	double lastStepAt = -1;

	/// <summary>Scene time dropped by the engine since the last update, whether game time leaves it out or not.</summary>
	double rawDropped;

	/// <summary>The share of scene time the engine dropped lately (over about half a second).</summary>
	double dropShare;

	/// <summary>A physics step: scene time between it and the last step beyond one step's time was dropped by the engine.</summary>
	void CountPhysicsStep()
	{
		double at = Time.NowDouble, step = Time.Delta;
		if ( lastStepAt >= 0 && step > 0 )
		{
			double gap = at - lastStepAt - step;
			if ( gap > step * 0.5 )
			{
				rawDropped += gap;
				if ( slowPhysics )
				{
					droppedTime += gap;
					droppedSinceUpdate += gap;
				}
			}
		}
		lastStepAt = at;
	}

	/// <summary>
	/// Whether the physics has been dropping time for a while (over a fifth of it lately), so game time leaves it out. A
	/// single slow frame (any over 40 ms) isn't: the movers' physics clock catches up with it smoothly
	/// (<see cref="SteppedClock"/>, riders carried through 200 ms hitches), and taking it out of game time would stamp the
	/// host's messages unevenly against its scene time, which clients play movers back by (a lift played back at half
	/// speed for two steps threw a client's rider).
	/// </summary>
	bool slowPhysics;

	void UpdateDropShare( double delta )
	{
		if ( delta <= 0 )
			return;
		dropShare += (Math.Min( rawDropped / delta, 1 ) - dropShare) * Math.Min( 1, delta / 0.5 );
		rawDropped = 0;
		slowPhysics = dropShare > 0.2;
	}

	/// <summary>A scene time with the time physics never ran taken out, which game frames are counted in.</summary>
	double GameClock( double at ) => at - droppedTime;

	/// <summary>
	/// The game time that movers are put at for physics steps (see <see cref="PlaceForPhysics"/>), which goes on by a step's
	/// time each step.
	/// </summary>
	SteppedClock physicsClock;

	/// <summary>Whether movers are put at <see cref="physicsClock"/>'s time rather than the step's game time itself (for comparing the two).</summary>
	internal static bool EvenPhysicsSteps { get; set; } = true;

	/// <summary>Called before each physics step with the step's game time and the time movers are put at (for tests).</summary>
	internal static Action<float, float> PhysicsTrace { get; set; }

	/// <summary>
	/// Before each physics step: the movers that run here are put where their motion has them at the step's time (see
	/// <see cref="Doom3Mover.PlaceForPhysics"/>), so that players standing on them are carried along. Not at the step's game
	/// time itself: after a slow engine frame the next step's scene time was 120 to 300 ms after the last one's, and
	/// <see cref="GameTimeAt"/> holds at <see cref="MaxFramesPerUpdate"/> frames past the last frame, so comm1's lift moved
	/// 89 ms' way in one step (842 units a second) and not at all in the next. Either gives its rider a speed against it
	/// over the Sandbox player's limit for staying on the ground (140 up, PlayerController.Ground.cs CategorizeGround), and
	/// the rider flew off. Each step moves them on by its own time, steered back toward the step's game time a little at a
	/// time (see <see cref="SteppedClock"/>).
	/// </summary>
	void PlaceForPhysics()
	{
		if ( Scene.IsEditor )
			return;
		if ( IsHeld )
		{
			lastStepAt = -1;
			return;
		}
		if ( physics.Count == 0 && !HasContent )
		{
			// Time dropped with nothing of Doom 3's here is nobody's: counting starts again with the first step that has some.
			lastStepAt = -1;
			physicsClock.Reset();
			return;
		}
		CountPhysicsStep();
		if ( physics.Count == 0 )
		{
			physicsClock.Reset();
			return;
		}
		bool runs = Runs;
		float target = GameTimeAt( Time.NowDouble );
		float time = EvenPhysicsSteps ? (float)physicsClock.Step( target, Time.Delta * 1000, 250 ) : target;
		PhysicsTrace?.Invoke( target, time );
		(stepTimes, stepDelta) = ((stepTimes.Last, time), Time.Delta);
		foreach ( var item in physics )
			if ( item is Doom3Mover { IsValid: true } mover && (runs || mover.RunsEverywhere) )
				mover.PlaceForPhysics( time );
	}

	/// <summary>The game times movers were put at for the last two physics steps, and a step's length in seconds.</summary>
	(float Previous, float Last) stepTimes;
	double stepDelta;

	/// <summary>
	/// The game time movers are drawn at in this render frame: what a player standing on one is drawn at. A rider is a
	/// physics body, and the engine draws what a fixed update sets between its last two places, the last stamped a step
	/// after its step's time (GameTransform.UpdateInterpolatedLocal: Time.NowDouble + Time.Delta), which is where the
	/// physics has it at the frame's time. The mover's collider got to its place for a step by that step's end, so it's
	/// drawn the same way: between the times of the last two steps, by how far the frame is past the last step. That's
	/// about a step behind the game frames, but it goes on evenly every render frame (drawn at the game frames alone, it
	/// stands still in two of three frames at 200 frames a second and jumps in the third), and the rider stays put on it.
	/// </summary>
	double DrawTime()
	{
		if ( stepDelta <= 0 || lastStepAt < 0 )
			return -1;
		double f = Math.Clamp( (Time.NowDouble - lastStepAt) / stepDelta, 0, 1 );
		// The clock jumped (its first step, or far behind): no in-between.
		if ( Math.Abs( stepTimes.Last - stepTimes.Previous ) > stepDelta * 1000 * 4 )
			return stepTimes.Last;
		return stepTimes.Previous + (stepTimes.Last - stepTimes.Previous) * f;
	}

	/// <summary>The runtime for a mount's scripts in this scene, made if it isn't there yet, or null if they don't compile.</summary>
	internal ScriptRuntime RuntimeFor( IdTech4Mount mount )
	{
		if ( mount is null )
			return null;
		if ( runtimes.TryGetValue( mount.Ident, out var runtime ) )
			return runtime;
		if ( mount.Scripts is not { } program )
			return null;
		runtime = new ScriptRuntime( program, this ) { FrameTime = FrameTime };
		Doom3EntityEvents.AddSystemNatives( runtime, this );
		runtimes[mount.Ident] = runtime;
		return runtime;
	}

	internal ScriptRuntime RuntimeFor( Doom3Entity entity ) => RuntimeFor( entity.Game );

	static bool Runs => Doom3EntitySync.IsAuthority;

	/// <summary>The game frames counted so far, which clients take from the host.</summary>
	internal long Frame => frame;

	/// <summary>The save that a map is to be put back from, if one is (see <see cref="Hold"/>).</summary>
	Doom3SaveState holder;

	/// <summary>Whether game time stands still until a map is as its save has it: no game frame runs and no trigger goes off.</summary>
	internal bool IsHeld => holder.IsValid() && holder.HoldsMap;

	/// <summary>
	/// On the host, as a save is loaded and before its map is there: game time stands still from now on, at the frame that map
	/// started in, as what its entities play from their spawn starts by the clock. It goes on once the save doesn't hold the
	/// map any more, which its going away counts as.
	/// </summary>
	internal void Hold( Doom3SaveState save, long atFrame )
	{
		holder = save;
		SetClock( atFrame );
	}

	/// <summary>On the host: the game frames counted so far become a save's. Not inside a frame.</summary>
	internal void SetClock( long to )
	{
		frame = to;
		time = frame * FrameTime;
		accumulated = 0;
		frameAt = GameClock( Time.NowDouble );
		// What movers are placed by for physics steps and drawing starts again from here.
		physicsClock.Reset();
		stepTimes = default;
		stepDelta = 0;
		// They outlive a load, and a thread started at a later time than now would wait for it to come.
		foreach ( var runtime in runtimes.Values )
			runtime.SetTime( time );
	}

	/// <summary>
	/// The game frames counted so far and the scene time the last of them was reached at, which the host sends clients. The
	/// time is scene time (with the dropped physics time added back, see <see cref="droppedTime"/>), which clients compare
	/// with the host's scene time.
	/// </summary>
	internal (long Frame, double At) Clock => (frame, frameAt + droppedTime);

	/// <summary>
	/// The game time in milliseconds at a scene time, between frames too, from the last frame reached; from one frame
	/// before it (a physics step can fall just before the last frame) to <see cref="MaxFramesPerUpdate"/> frames on.
	/// Scene time the physics never ran doesn't count (see <see cref="droppedTime"/>).
	/// </summary>
	internal float GameTimeAt( double at ) => (float)((frame + Math.Clamp( (GameClock( at ) - frameAt) / FrameTime, -1, MaxFramesPerUpdate )) * 1000.0 / 60);

	void Update()
	{
		// These free what's left of content that has gone, so they run without any, and return at once with nothing to free.
		LiveMaterial.Collect();
		MapLoader.Collect();
		if ( Scene.IsEditor )
			return;
		RemoveLost();
		// Scene time the physics didn't run since the last update isn't game time either (see droppedTime).
		double dropped = droppedSinceUpdate;
		droppedSinceUpdate = 0;
		if ( HasContent )
			UpdateDropShare( Time.Delta );
		else
			ContentGone();
		if ( IsHeld )
		{
			// Scene time goes by without it.
			accumulated = 0;
			frameAt = GameClock( Time.NowDouble );
			holder.PutMapBack();
			return;
		}
		var actors = Doom3Actors.Get( Scene );
		if ( runtimes.Count == 0 && actors is not { Count: > 0 } && physics.Count == 0 && rotaters.Count == 0 && PostedEvents.Count == 0 && animated.Count == 0 && fxs.Count == 0 && !globalsDirty && FrameTrace is null )
		{
			CountIdleFrames( dropped );
			return;
		}
		bool runs = Runs;
		if ( runs && worlds.Count > 0 )
			Doom3Progression.Get( Scene )?.GivePdaWeapons();
		// Movers back where the last frame had them (they're drawn behind it, see DrawTime), for the frames' events and scripts.
		foreach ( var item in physics )
			if ( item is Doom3Mover { IsValid: true } mover && (runs || mover.RunsEverywhere) )
				mover.RestoreFramePlace( always: true );
		accumulated = Math.Min( accumulated + Math.Max( 0, Time.Delta - dropped ), FrameTime * MaxFramesPerUpdate );
		if ( !runs )
			FollowHost();
		while ( accumulated >= FrameTime )
		{
			accumulated -= FrameTime;
			frame++;
			// From the frame, not added up, so it stays the same clock as GameTime.
			time = frame * FrameTime;
			// The game runs entities' physics before script threads in a frame, so a mover a script moves starts on the
			// next frame and a script waiting for one carries on in the frame it stops. A client runs only the movers
			// that move by game time alone; the host's position of the rest reaches it through Doom3EntitySync.
			int now = GameTime;
			inFrame = true;
			using var frameScope = ScopeFrame.Start();
			// Each step on its own: one that throws mustn't skip the others, later frames or the rest of the update, nor
			// leave the frame marked as running (EventTime reads inFrame).
			try
			{
				try
				{
					FrameTrace?.Invoke( frame, now );
				}
				catch ( Exception ex )
				{
					Failed( "the frame trace", ex );
				}
				using ( ScopeFx.Start() )
				{
					try
					{
						RunFx( now );
					}
					catch ( Exception ex )
					{
						Failed( "running fx", ex );
					}
				}
				// Entities think before the events that are due and the scripts' threads.
				if ( runs && actors is { Count: > 0 } )
				{
					foreach ( var runtime in runtimes.Values )
						runtime.SetTime( time );
					actors.Think( now, FrameMs( frame - 1 ), Failed );
				}
				if ( runs )
				{
					using ( ScopePosted.Start() )
					{
						try
						{
							PostedEvents.Service( now );
						}
						catch ( Exception ex )
						{
							Failed( "posted events", ex );
						}
					}
				}
				using ( ScopePhysics.Start() )
				{
					// Copied first (a mover may come or go as one runs), into lists kept for it rather than a new array every
					// game frame (which made Doom3Scripts.MoverPhysics ~0.3 MiB per 2 s idle on Alpha Labs 1).
					physicsNow.Clear();
					physicsNow.AddRange( physics );
					foreach ( var mover in physicsNow )
					{
						if ( mover is not Component { IsValid: true } || !(runs || mover.RunsEverywhere) )
							continue;
						try
						{
							mover.RunPhysics( now );
						}
						catch ( Exception ex )
						{
							Failed( $"{mover.GetType().Name}'s physics", ex );
						}
					}
					physicsNow.Clear();
					rotatersNow.Clear();
					rotatersNow.AddRange( rotaters );
					foreach ( var rotater in rotatersNow )
					{
						if ( !rotater.IsValid() )
							continue;
						try
						{
							rotater.RunFrame( frame );
						}
						catch ( Exception ex )
						{
							Failed( "a rotater's frame", ex );
						}
					}
					rotatersNow.Clear();
				}
				if ( runs )
				{
					using ( ScopeThreads.Start() )
					{
						// From a copy: a script can make another mount's runtime (a map loaded from a script), which would change
						// the dictionary under the loop.
						runtimesNow.AddRange( runtimes.Values );
						foreach ( var runtime in runtimesNow )
						{
							try
							{
								runtime.RunFrame( time );
							}
							catch ( Exception ex )
							{
								Failed( "a script runtime's frame", ex );
							}
						}
						runtimesNow.Clear();
					}
				}
			}
			finally
			{
				inFrame = false;
			}
		}
		frameAt = GameClock( Time.NowDouble ) - accumulated;

		// Movers drawn as their riders are (see DrawTime).
		if ( DrawTime() is var drawTime and >= 0 )
			using ( ScopePlaceMovers.Start() )
				foreach ( var item in physics )
				{
					if ( item is not Doom3Mover { IsValid: true } mover || !(runs || mover.RunsEverywhere) )
						continue;
					try
					{
						mover.PlaceForDrawing( (float)drawTime );
					}
					catch ( Exception ex )
					{
						Failed( "placing a mover for drawing", ex );
					}
				}

		if ( globalsDirty )
		{
			globalsDirty = false;
			try
			{
				NotifyGlobals();
			}
			catch ( Exception ex )
			{
				Failed( "sending globals", ex );
			}
		}

		// On every machine, by the game time of the last frame, as the game draws by it.
		int gameTime = GameTime;
		using var animateScope = ScopeAnimate.Start();
		for ( int i = animated.Count - 1; i >= 0; i-- )
		{
			bool keep;
			try
			{
				keep = animated[i].Animate( gameTime );
			}
			catch ( Exception ex )
			{
				Log.Warning( $"Doom 3: drawing a fade failed: {ex.Message}" );
				keep = false;
			}
			if ( !keep )
				animated.RemoveAt( i );
		}
	}

	/// <summary>
	/// With no content (see <see cref="HasContent"/>): the physics' drop share starts again from none, and the runtimes are
	/// let go once no thread is left in them (one that belongs to no map can outlive what started it). What comes next makes
	/// its own, as the first map or weapon of a scene does.
	/// </summary>
	void ContentGone()
	{
		rawDropped = dropShare = 0;
		slowPhysics = false;
		DropIdle( runtimes );
		DropIdle( weaponRuntimes );
	}

	static void DropIdle( Dictionary<string, ScriptRuntime> from )
	{
		if ( from.Count == 0 )
			return;
		foreach ( var runtime in from.Values )
			if ( runtime.Threads.Count > 0 )
				return;
		from.Clear();
	}

	/// <summary>Entities that something other than the game destroyed, and the map each was in (null for none).</summary>
	readonly List<(Doom3Entity Entity, Doom3Entity World)> lost = [];

	/// <summary>
	/// An entity was destroyed on the host without <see cref="Doom3Entity.Remove"/>: Sandbox clears bodies away after a
	/// while, and its remover takes them. It counts as removed by the game, but only in the next update: an entity that goes
	/// with its map can be destroyed before the map's worldspawn is, and by then that has gone too.
	/// </summary>
	internal void Lost( Doom3Entity entity, Doom3Entity world ) => lost.Add( (entity, world) );

	/// <summary>Does what's left to do for those that were <see cref="Lost"/>.</summary>
	/// <param name="destroyedNow">Also for those marked as destroyed that are still there until the end of the engine's frame.</param>
	internal void RemoveLost( bool destroyedNow = false )
	{
		if ( destroyedNow )
			foreach ( var entity in Scene.GetAllComponents<Doom3Entity>().Where( x => x.Number >= 0 && !x.IsWorld && !x.IsRemovalKnown && Doom3Entity.IsGone( x.GameObject ) ).ToArray() )
				if ( WorldOf( entity.GameObject ) is { } world && !Doom3Entity.IsGone( world.GameObject ) )
					entity.Remove();
		if ( lost.Count == 0 )
			return;
		var gone = lost.ToArray();
		lost.Clear();
		foreach ( var (entity, world) in gone )
		{
			if ( entity.IsRemovalKnown || (world is null ? worlds.Count > 0 : !world.IsValid() || Doom3Entity.IsGone( world.GameObject )) )
				continue;
			try
			{
				entity.RemoveDestroyed( Scene, world );
			}
			catch ( Exception ex )
			{
				Failed( "removing a destroyed entity", ex );
			}
		}
	}

	/// <summary>A step of the update threw: warned once per step, and the update goes on with the next.</summary>
	void Failed( string what, Exception ex )
	{
		if ( failures.Add( what ) )
			Log.Warning( $"Doom 3: {what} failed (reported once): {ex}" );
	}

	// ---- Weapons

	/// <summary>
	/// The runtimes that players' weapons run their scripts in, one per mount: the same compiled program as the maps', with
	/// globals and threads of their own. Kept apart from the maps' runtimes because weapons run on whichever machine holds
	/// them (a client too) and every frame there, while map scripts run on the host only. Weapon scripts share only
	/// <c>sys.</c> events with map scripts and one global: <c>global_flashlight_intensity</c>, which the flashlight reads and
	/// alphalabs2's scientist script (ai_alphalabs2_scientist1.script) writes to dim it during the plasma discharges. That
	/// one is copied from the map runtime each weapon frame (<see cref="SharedGlobals"/>) on the host, and sent to clients
	/// when it changes, whose weapon runtimes take it from there.
	/// </summary>
	readonly Dictionary<string, ScriptRuntime> weaponRuntimes = new( StringComparer.OrdinalIgnoreCase );
	readonly List<Doom3Weapon> weapons = [];
	readonly List<Doom3Weapon> addedWeapons = [];

	/// <summary>The globals that map scripts write and weapon scripts read, copied from a mount's map runtime to its weapon runtime.</summary>
	static readonly string[] SharedGlobals = ["global_flashlight_intensity"];

	/// <summary>Per mount, the index of each of <see cref="SharedGlobals"/> in its program (-1 if it hasn't got it), looked up once.</summary>
	readonly Dictionary<string, int[]> sharedGlobalIndices = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>On the host, what was last sent of each shared global; on a client, what the host sent.</summary>
	readonly Dictionary<(string Mount, int Index), float> sentGlobals = [], receivedGlobals = [];

	int[] SharedGlobalIndices( string mount, ScriptProgram program )
	{
		if ( !sharedGlobalIndices.TryGetValue( mount, out var indices ) )
		{
			indices = new int[SharedGlobals.Length];
			for ( int i = 0; i < SharedGlobals.Length; i++ )
				indices[i] = program.Globals.FirstOrDefault( x => x.Name == SharedGlobals[i] )?.Index ?? -1;
			sharedGlobalIndices[mount] = indices;
		}
		return indices;
	}

	/// <summary>The shared globals into a weapon runtime: from the map runtime where one runs (the host), else as the host sent them.</summary>
	void CopySharedGlobals( string mount, ScriptRuntime weaponRuntime )
	{
		runtimes.TryGetValue( mount, out var map );
		foreach ( int index in SharedGlobalIndices( mount, weaponRuntime.Program ) )
		{
			if ( index < 0 || index >= weaponRuntime.Globals.Length )
				continue;
			if ( map is not null && index < map.Globals.Length )
				weaponRuntime.Globals[index] = map.Globals[index];
			else if ( receivedGlobals.TryGetValue( (mount, index), out float value ) )
				weaponRuntime.Globals[index] = ScriptValue.FromFloat( value );
		}
	}

	/// <summary>On the host, the shared globals that changed in a map runtime, to every client (a client's weapon runs its own script).</summary>
	void SendSharedGlobals()
	{
		if ( !Networking.IsActive || !Networking.IsHost )
			return;
		foreach ( var (mount, map) in runtimes )
		{
			foreach ( int index in SharedGlobalIndices( mount, map.Program ) )
			{
				if ( index < 0 || index >= map.Globals.Length )
					continue;
				float value = map.Globals[index].X;
				if ( sentGlobals.TryGetValue( (mount, index), out float last ) && last == value )
					continue;
				sentGlobals[(mount, index)] = value;
				Doom3Weapon.BroadcastSharedGlobal( mount, index, value );
			}
		}
	}

	/// <summary>
	/// On the host, every shared global sent so far, to the clients that messages go to now: to one that asks for the state
	/// (<see cref="Doom3EntitySync.SendState"/>), which may have joined after they changed.
	/// </summary>
	internal void SendAllSharedGlobals()
	{
		foreach ( var ((mount, index), value) in sentGlobals )
			Doom3Weapon.BroadcastSharedGlobal( mount, index, value );
	}

	/// <summary>A shared global as the host sent it (see <see cref="SendSharedGlobals"/>).</summary>
	internal void ReceiveSharedGlobal( string mount, int index, float value ) => receivedGlobals[(mount, index)] = value;

	/// <summary>
	/// The weapon clock: game frames at 60 a second counted from this machine's own scene time alone (a client's map frames
	/// follow the host's, which jumps; weapons' don't), so a weapon runs the same on every machine and at any frame rate.
	/// Up to <see cref="MaxFramesPerUpdate"/> frames an update, so below 12 frames a second it falls behind real time, as
	/// the game does.
	/// </summary>
	long weaponFrame;
	double weaponAccumulated;
	bool inWeaponFrame;

	/// <summary>The weapon clock's game time in milliseconds (16, 33, 50, ... as dhewm3's).</summary>
	internal int WeaponTimeMs => (int)Math.Floor( weaponFrame * 1000.0 / 60 );

	/// <summary>The weapon clock's time between its frames, in milliseconds, which view models are drawn at.</summary>
	internal double WeaponDrawMs => (weaponFrame + weaponAccumulated / FrameTime) * 1000.0 / 60;

	/// <summary>How many weapon frames have run.</summary>
	internal long WeaponFrame => weaponFrame;

	/// <summary>
	/// For traces: the next weapon frame is at game time 0, as dhewm3's first frame of a map is, so that float times
	/// (<c>sys.getTime</c> + a fire rate) round as they do there. Only before any weapon script has started waiting.
	/// </summary>
	internal void ResetWeaponClock()
	{
		weaponFrame = -1;
		weaponAccumulated = 0;
	}

	/// <summary>The runtime for a mount's weapon scripts in this scene, made if it isn't there yet, or null if they don't compile.</summary>
	internal ScriptRuntime WeaponRuntimeFor( IdTech4Mount mount )
	{
		if ( mount is null )
			return null;
		if ( weaponRuntimes.TryGetValue( mount.Ident, out var runtime ) )
			return runtime;
		if ( mount.Scripts is not { } program )
			return null;
		runtime = new ScriptRuntime( program, this ) { FrameTime = FrameTime };
		Weapons.WeaponScript.AddSystemNatives( runtime );
		runtime.RunFrame( WeaponTimeMs / 1000.0 );
		weaponRuntimes[mount.Ident] = runtime;
		return runtime;
	}

	/// <summary>Run a weapon's script on the weapon clock, from its next frame (or this one, if one is being run).</summary>
	internal void AddWeapon( Doom3Weapon weapon )
	{
		if ( weapon is null || weapons.Contains( weapon ) )
			return;
		weapons.Add( weapon );
		if ( inWeaponFrame )
			addedWeapons.Add( weapon );
	}

	internal void RemoveWeapon( Doom3Weapon weapon )
	{
		weapons.Remove( weapon );
		addedWeapons.Remove( weapon );
	}

	/// <summary>
	/// The weapon frames due since the last update, after every component's update (so input that the inventory pumped this
	/// render frame is in them): each weapon runtime's frame (threads that aren't a weapon's own, as <c>delayRemove</c>'s), then
	/// each weapon's. A weapon taken out during a frame (the next one, once the last is holstered) runs in that frame too, as
	/// the game raises the next weapon in the frame it takes it out.
	/// </summary>
	void TickWeapons()
	{
		if ( Scene.IsEditor )
			return;
		// Powers run out on the host, even while the artifact that gave them is put away, dropped or gone.
		Doom3Powers.Get( Scene )?.UpdateHost();
		// The weapon clock is this machine's alone and only weapons read it, so it stands still until there's one.
		if ( weapons.Count == 0 && weaponRuntimes.Count == 0 && Doom3WeaponTrace.Active is null && !HasContent )
			return;
		weaponAccumulated = Math.Min( weaponAccumulated + Time.Delta, FrameTime * MaxFramesPerUpdate );
		while ( weaponAccumulated >= FrameTime )
		{
			weaponAccumulated -= FrameTime;
			weaponFrame++;
			SendSharedGlobals();
			if ( weapons.Count == 0 && weaponRuntimes.Count == 0 && Doom3WeaponTrace.Active is null )
				continue;
			int now = WeaponTimeMs;
			inWeaponFrame = true;
			try
			{
				using ( ScopeWeaponRuntimes.Start() )
					foreach ( var (mount, runtime) in weaponRuntimes )
					{
						try
						{
							CopySharedGlobals( mount, runtime );
							runtime.RunFrame( now / 1000.0 );
						}
						catch ( Exception ex )
						{
							Failed( "a weapon script runtime's frame", ex );
						}
					}
				Doom3WeaponTrace.Active?.BeforeFrame( this );
				addedWeapons.Clear();
				foreach ( var weapon in weapons.ToArray() )
					TickWeapon( weapon, now );
				for ( int guard = 0; addedWeapons.Count > 0 && guard < 8; guard++ )
				{
					var added = addedWeapons.ToArray();
					addedWeapons.Clear();
					foreach ( var weapon in added )
						TickWeapon( weapon, now );
				}
				Doom3WeaponTrace.Active?.AfterFrame( this );
			}
			finally
			{
				inWeaponFrame = false;
			}
		}
	}

	void TickWeapon( Doom3Weapon weapon, int now )
	{
		if ( !weapon.IsValid() )
		{
			weapons.Remove( weapon );
			return;
		}
		using var profile = ScopeWeaponTick.Start();
		try
		{
			weapon.Tick( now );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: {weapon.Definition}'s script frame failed: {ex}" );
			weapons.Remove( weapon );
		}
	}

	/// <summary>Which events weapon scripts have called in this scene, how often, and whether anything answered them.</summary>
	public IEnumerable<(string Event, int Calls, bool Handled)> WeaponCoverage =>
		weaponRuntimes.Values.SelectMany( x => x.EventUse ).Select( x => (x.Key, x.Value.Calls, x.Value.Handled) ).OrderByDescending( x => x.Calls );

	// ---- Global shader parms

	readonly float[] globalParms = new float[Formats.Expression.ParmCount];
	readonly HashSet<Doom3Light> globalReaders = [];
	bool globalsDirty;

	/// <summary>
	/// The global shader parms (gameLocal's globalShaderParms, base gamex86.dll 0x101f6b50, 12 floats) that
	/// <c>sys.setShaderParm</c> sets and materials read as <c>global0</c> to <c>global7</c>. The game clears them when a map
	/// is set up and when it's shut down (rep stosd at 0x1003bcda and 0x1003e40f), so a map starts with them at 0; here they
	/// belong to the scene and are cleared when its map goes (<see cref="MapGone"/>). The game also sends them in its
	/// multiplayer snapshots (0x10045870 / 0x1004637f); here <see cref="Doom3EntitySync"/> does.
	/// </summary>
	public IReadOnlyList<float> GlobalParms => globalParms;

	/// <summary>
	/// How far every player's grabber reaches (<c>grabberGrabDistance</c> on the player's weapon, d3xp 0x100b53c0): the
	/// helltime hunter's fight has it reach further. On the host, whose weapons send it on (<see cref="Doom3Weapon"/>).
	/// </summary>
	internal float GrabDistance { get; set; } = Doom3Weapon.GrabDefaultDistance;

	/// <summary>Whether the host changed a global parm since the last message to clients.</summary>
	internal bool GlobalsChanged { get; set; }

	/// <summary>Whether a global parm isn't 0, so that clients that join are sent them.</summary>
	internal bool HasGlobals => globalParms.Any( x => x != 0 );

	/// <summary>
	/// <c>sys.setShaderParm( index, value )</c> (idThread, base gamex86.dll 0x10141350): an index outside 0 to 11 only warns
	/// (the game then writes past its array; here it's ignored). On the host; clients are sent the values.
	/// </summary>
	internal void SetGlobalParm( int index, float value )
	{
		if ( index is < 0 or >= Formats.Expression.ParmCount )
		{
			Log.Warning( $"shader parm index ({index}) out of range" );
			return;
		}
		if ( globalParms[index] == value )
			return;
		globalParms[index] = value;
		GlobalsChanged = true;
		// Once per update, after its frames: a ramp sets three of them each frame.
		globalsDirty = true;
	}

	/// <summary>The global parms as a save has them, on the host.</summary>
	internal void RestoreGlobals( IReadOnlyList<float> values )
	{
		SetGlobals( values );
		GlobalsChanged = true;
		globalsDirty = true;
	}

	/// <summary>On a client: the host's global parms.</summary>
	internal void SetGlobals( IReadOnlyList<float> values )
	{
		bool changed = false;
		for ( int i = 0; i < globalParms.Length && i < values.Count; i++ )
		{
			changed |= globalParms[i] != values[i];
			globalParms[i] = values[i];
		}
		if ( changed )
			globalsDirty = true;
	}

	/// <summary>
	/// The lights whose colour reads a global are worked out again. A script ramping one sets it every frame (delta1's
	/// power_level_0..2): that only sets those lights' colours, which makes nothing new.
	/// </summary>
	void NotifyGlobals()
	{
		// The surface materials that read them (delta1's strip lights and flares), whose numbers are written again.
		foreach ( var info in Sandbox.Mounting.Directory.GetAll() )
			if ( Sandbox.Mounting.Directory.Get( info.Ident ) is IdTech4Mount mount )
				mount.ApplyGlobals( globalParms );
		foreach ( var light in globalReaders.ToArray() )
		{
			if ( light.IsValid() )
				light.GlobalsChanged();
			else
				globalReaders.Remove( light );
		}
	}

	/// <summary>Has a light told (or no longer told) when a global parm changes.</summary>
	internal void WatchGlobals( Doom3Light light, bool watch )
	{
		if ( watch )
			globalReaders.Add( light );
		else
			globalReaders.Remove( light );
	}

	/// <summary>Keeps something up to date with the game time each update, until it says it no longer changes.</summary>
	internal void Animate( IDoom3Animated thing )
	{
		if ( !animated.Contains( thing ) )
			animated.Add( thing );
	}

	/// <summary>
	/// With nothing to run (an s&amp;box map before anything of Doom 3's needs the frames), the frames are still counted, so
	/// that the game time goes on as the game's always does. With the game time standing still, a weapon's in-hand
	/// explosion (env_grenade_explodeinhand, env_bfg_overcharge, spawned by its script with its parm 4 at minus the game
	/// time) stood on the host at age -0.016 s with no particle drawn; on a client, which takes the host's clock as running
	/// on from the frame it last sent (<see cref="FollowHost"/>), the same explosion was 98 s old and drew nothing either.
	/// A client keeps following the host's clock here too. They're counted with nothing of
	/// Doom 3's in the scene as well: the host's first message about new content is sent from a fixed update, before the
	/// next update here, and has the frame count in it.
	/// </summary>
	void CountIdleFrames( double dropped )
	{
		accumulated += Math.Max( 0, Time.Delta - dropped );
		if ( !Runs )
			FollowHost();
		long frames = (long)Math.Floor( accumulated / FrameTime );
		if ( frames > 0 )
		{
			frame += frames;
			accumulated -= frames * FrameTime;
			time = frame * FrameTime;
		}
		frameAt = GameClock( Time.NowDouble ) - accumulated;
	}

	/// <summary>
	/// On a client, takes the host's frame count, which it reached at its scene time <paramref name="hostAt"/>; the frames
	/// are then steered to it (see <see cref="FollowHost"/>). Bobbers, pendulums and rotaters are then where the host's
	/// are: their curves never stop, so where they are is a function of the frame count alone, and a jump in it is safe.
	/// </summary>
	internal void SetFrame( long hostFrame, double hostAt )
	{
		if ( Runs )
			return;
		// The first record, or the first after the host sent none for a while (it does with no Doom 3 content in the scene).
		bool starts = !hasHostClock || hostAt - hostFrameAt > MaxClockGap;
		// How fast the host's game time went against its scene time since the last record: below 1 while it's too slow
		// for its physics to keep up (see droppedTime). Taken as 1 from 0.97 up, so a normal host's clock is followed unscaled.
		if ( starts )
			hostRate = 1;
		else if ( hostAt - hostFrameAt > 0.2 && hostFrame >= this.hostFrame )
		{
			double rate = (hostFrame - this.hostFrame) * FrameTime / (hostAt - hostFrameAt);
			hostRate = rate >= 0.97 ? 1 : Math.Clamp( rate, 0.1, 1 );
		}
		this.hostFrame = hostFrame;
		hostFrameAt = hostAt;
		hasHostClock = true;
		// At once rather than at the next update: the rest of the message may spawn something, which starts by this clock.
		if ( starts )
			FollowHost();
	}

	/// <summary>Seconds of the host's scene time between two clock records past which it's taken to have sent none, and no rate is taken.</summary>
	const double MaxClockGap = 3;

	/// <summary>
	/// On a client, before running this update's frames: where the host's frame count is now is the last one it sent,
	/// moved on by the host's scene time since, as <see cref="Doom3EntitySync.HostNow"/> tells it (before any message
	/// has, this machine's scene time, which the engine keeps near the host's). A difference of up to
	/// <see cref="SteerLimit"/> frames is taken up over a few updates, by running frames sooner (catching up) or later
	/// (skipping, rather than stepping back); a bigger one, as after a hitch, is jumped.
	/// </summary>
	void FollowHost()
	{
		if ( !hasHostClock )
			return;
		double hostNow = Doom3EntitySync.Get( Scene )?.HostNow ?? Time.NowDouble;
		double target = hostFrame + (hostNow - hostFrameAt) * hostRate / FrameTime;
		double behind = target - (frame + accumulated / FrameTime);
		if ( Math.Abs( behind ) > SteerLimit )
		{
			// One frame before, so that the frame that's run puts everything there.
			long to = (long)Math.Floor( target );
			frame = to - 1;
			time = frame * FrameTime;
			accumulated = (target - to + 1) * FrameTime;
			return;
		}
		accumulated += behind * FrameTime * Math.Min( 1, Time.Delta * SteerRate );
	}

	/// <summary>
	/// Has an entity do something after some seconds of game time, as the game's PostEventSec / PostEventMS do: on the
	/// host, at the start of the first script frame whose game time has reached it (0 seconds: the next frame's start).
	/// What's posted for an owner that's gone by then is dropped, as the game drops a removed entity's events. The name is
	/// one of <see cref="Doom3PostedEvents"/>, which says what it does and what argument it takes.
	/// </summary>
	internal void Post( Component owner, double seconds, string name, object argument = null )
	{
		if ( !Runs )
			return;
		// The game takes whole milliseconds (PostEventSec: SEC2MS).
		PostedEvents.Add( EventTime + (int)MathF.Round( (float)(seconds * 1000) ), owner, name, argument );
	}

	/// <summary>Drops an owner's posted events of a name, as the game's CancelEvents.</summary>
	internal void CancelPosted( Component owner, string name ) => PostedEvents.Cancel( owner, name );

	/// <summary>
	/// The player that the game's "the player" stands for, such as <c>sys.trigger</c>'s activator (gamex86.dll 0x101419b0
	/// takes the local client's player, 0x10036d70). In a session that's this machine's own player (the host's, where the
	/// map logic runs); a dedicated host, or a scene whose players aren't networked, takes the first.
	/// </summary>
	internal GameObject LocalPlayer
	{
		get
		{
			// Every monster asks for its enemy many times in a frame.
			if ( localPlayer.IsValid() && localPlayerAt == Time.NowDouble )
				return localPlayer;
			localPlayerAt = Time.NowDouble;
			return localPlayer = FindLocalPlayer();
		}
	}

	GameObject localPlayer;
	double localPlayerAt;

	GameObject FindLocalPlayer()
	{
		PlayerController first = null;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( !player.IsValid() )
				continue;
			first ??= player;
			if ( Networking.IsActive && player.Network.Owner == Connection.Local )
				return player.GameObject;
		}
		return first?.GameObject;
	}

	/// <summary>
	/// Whether an entity of a name was ever there in this scene. The game resolves an entity's targets once, when the map
	/// has spawned (idGameLocal::GetTargets, gamex86.dll 0x1003c8e0, from idEntity::FindTargets 0x1001eff0), dropping the
	/// names that nothing has; one removed later stays in the list as a null entity.
	/// </summary>
	internal bool WasSpawned( string name ) => !string.IsNullOrEmpty( name ) && spawned.Contains( name );

	/// <summary>
	/// The worldspawn of the map that an object is in: the only map's, or with several, the one under the same root; null
	/// for what's in no map (a weapon, say), whose threads then belong to nothing and outlive maps.
	/// </summary>
	internal Doom3Entity WorldOf( GameObject go )
	{
		worlds.RemoveAll( x => !x.IsValid() );
		if ( go is null || worlds.Count == 0 )
			return null;
		var root = go.Root;
		foreach ( var world in worlds )
			if ( world.GameObject.Root == root )
				return world;
		if ( go.Components.GetInAncestorsOrSelf<Doom3Entity>() is null )
			return null;
		return worlds.Count == 1 ? worlds[0] : null;
	}

	/// <summary>
	/// A map's worldspawn is going (the map is unloaded or replaced): every thread its map started ends, along with the
	/// threads those started. When it was the last map of its mount here, the scripts' global variables go back to their
	/// defaults too, as in the game. With another map of that mount still here they stay, as both maps use them.
	/// </summary>
	/// <remarks>
	/// The game resets its program at map shutdown (base gamex86.dll 0x10041f05 calls 0x101406f0). dhewm3 showed it in base
	/// and Resurrection of Evil (a target_endLevel to the same map): a counter and a string were back to 0 and
	/// "", global_flashlight_intensity to 1, and a looping thread was gone. The game ends every thread there; here those of
	/// what's in no map go on, as what they belong to stays (see <see cref="WorldOf"/>).
	/// </remarks>
	internal void MapGone( Doom3Entity world )
	{
		worlds.Remove( world );
		// The game clears its global shader parms when a map shuts down (base gamex86.dll 0x1003e40f).
		Array.Clear( globalParms );
		GrabDistance = Doom3Weapon.GrabDefaultDistance;
		GlobalsChanged = false;
		// The mount's materials that read them go back to 0 for the next map.
		globalsDirty = true;
		int killed = 0;
		foreach ( var (ident, runtime) in runtimes )
		{
			killed += runtime.KillOwnedBy( world );
			if ( string.Equals( world.Mount, ident, StringComparison.OrdinalIgnoreCase )
				&& !worlds.Any( x => x.IsValid() && string.Equals( x.Mount, ident, StringComparison.OrdinalIgnoreCase ) ) )
				runtime.ResetGlobals();
		}
		// Now, as the weapon clock that otherwise sends them may stop with the map: clients' weapons read them.
		SendSharedGlobals();
		// What its entities posted goes with them: an event whose owner is gone is dropped when it comes due.
		PostedEvents.DropGone();
		if ( killed > 0 )
			Log.Info( $"Doom 3 script: {world.Mount} map gone, ended {killed} of its threads" );
	}

	/// <summary>Turn a rotater in this scene's frames.</summary>
	internal void AddRotater( Doom3Rotating rotater )
	{
		if ( !rotaters.Contains( rotater ) )
			rotaters.Add( rotater );
	}

	internal void RemoveRotater( Doom3Rotating rotater ) => rotaters.Remove( rotater );

	/// <summary>Run a mover's or a door's physics in this scene's frames.</summary>
	internal void AddPhysics( IDoom3Physics mover )
	{
		if ( !physics.Contains( mover ) )
			physics.Add( mover );
	}

	internal void RemovePhysics( IDoom3Physics mover ) => physics.Remove( mover );

	internal void AddFx( Doom3Fx fx )
	{
		if ( !fxs.Contains( fx ) )
			fxs.Add( fx );
	}

	internal void RemoveFx( Doom3Fx fx ) => fxs.Remove( fx );

	/// <summary>Tests only: called at the start of each game frame with the frame count and its game time, before anything runs in it.</summary>
	internal static Action<long, int> FrameTrace { get; set; }

	/// <summary>
	/// The fx of a game frame: every fx entity's think (its Run), then their own posted events (kill, re-activation,
	/// removal), as the game runs every entity's think before it services events. Before the frame's other events and
	/// scripts, so an fx they activate first runs in the next frame (dhewm3: age 17 for an activation posted at spawn).
	/// </summary>
	void RunFx( int now )
	{
		if ( fxs.Count == 0 )
			return;
		// Copied into a list kept for it (an fx may come or go as they run)
		var all = fxsNow;
		all.Clear();
		all.AddRange( fxs );
		foreach ( var fx in all )
			RunFx( fx, now, service: false );
		foreach ( var fx in all )
			RunFx( fx, now, service: true );
		all.Clear();
	}

	/// <summary>One fx's think or its events. One that throws is taken away with its lights and models, and the others go on.</summary>
	static void RunFx( Doom3Fx fx, int now, bool service )
	{
		if ( !fx.IsValid() )
			return;
		try
		{
			if ( service )
				fx.Service( now );
			else
				fx.Think( now );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"Doom 3: the fx of {fx.GameObject.Name} failed: {ex}" );
			fx.Destroy();
		}
	}

	/// <summary>How many fx entities are registered.</summary>
	internal int FxCount => fxs.Count;

	internal void Register( Doom3Entity entity )
	{
		present.Add( entity );
		if ( string.IsNullOrEmpty( entity.EntityName ) )
			return;
		spawned.Add( entity.EntityName );
		if ( entity.IsWorld && !worlds.Contains( entity ) )
			worlds.Add( entity );
		if ( !entities.TryGetValue( entity.EntityName, out var list ) )
			entities[entity.EntityName] = list = [];
		if ( !list.Contains( entity ) )
			list.Add( entity );
	}

	internal void Unregister( Doom3Entity entity )
	{
		present.Remove( entity );
		if ( !string.IsNullOrEmpty( entity.EntityName ) && entities.TryGetValue( entity.EntityName, out var list ) )
			list.Remove( entity );
	}

	/// <summary>
	/// An entity made at run time is gone for good: its name is dropped, as comm1 makes pipes under new names for as long as
	/// it runs. (Map entities' names are kept, as their targets were resolved against them.)
	/// </summary>
	internal void Forget( Doom3Entity entity )
	{
		if ( string.IsNullOrEmpty( entity.EntityName ) || !entities.TryGetValue( entity.EntityName, out var list ) )
			return;
		list.Remove( entity );
		if ( list.Count > 0 )
			return;
		entities.Remove( entity.EntityName );
		spawned.Remove( entity.EntityName );
	}

	/// <summary>
	/// Every entity of a name that's there (enabled), in every map of the scene, added to a list: the same set a scan of the
	/// scene's enabled entities gives, from the name index (entities register when enabled or refreshed from the host, and
	/// leave when disabled or forgotten), so activating a target doesn't look at every entity.
	/// </summary>
	internal void AllNamed( string name, List<Doom3Entity> into )
	{
		if ( string.IsNullOrEmpty( name ) || !entities.TryGetValue( name, out var list ) )
			return;
		foreach ( var entity in list )
			if ( entity.IsValid() && entity.Active )
				into.Add( entity );
	}

	/// <summary>
	/// An entity by name. With several maps in a scene, the one in the same map as the asking entity comes first;
	/// otherwise the first that was registered.
	/// </summary>
	public Doom3Entity Find( string name, GameObject near = null )
	{
		if ( string.IsNullOrEmpty( name ) || !entities.TryGetValue( name, out var list ) || list.Count == 0 )
			return null;
		if ( near is not null && list.Count > 1 )
		{
			var root = near.Root;
			foreach ( var entity in list )
				if ( entity.IsValid() && entity.GameObject.Root == root )
					return entity;
		}
		return list.FirstOrDefault( x => x.IsValid() );
	}

	/// <summary>
	/// Start the map's script: the functions that its worldspawn's <c>call</c> keys name (gamex86.dll 0x100a781c), then the
	/// constructors of its entities' script objects in the map's order. The game spawns the worldspawn first, which posts
	/// those threads (idWorldspawn::Spawn, 0x100a7816), then each entity in turn, whose spawn posts its constructor
	/// (DelayedStart, 0x10140e90, all for the same first frame); the posted threads are taken to run in the order they were
	/// posted. No base map has a script object on an entity that makes it at spawn (they're all monsters and characters).
	/// </summary>
	internal void StartMap( Doom3Entity world )
	{
		if ( !Runs || RuntimeFor( world ) is null )
			return;
		foreach ( var (key, value) in world.Keys.OrderBy( x => x.Key, StringComparer.Ordinal ) )
			if ( key.StartsWith( "call", StringComparison.OrdinalIgnoreCase ) && key[4..].All( char.IsAsciiDigit ) && !string.IsNullOrWhiteSpace( value ) )
				Call( world, value, key );
		foreach ( var entity in Scene.GetAllComponents<Doom3Entity>().Where( x => x != world && x.Number >= 0 && !x.IsSpawned && WorldOf( x.GameObject ) == world ).OrderBy( x => x.Number ).ToArray() )
			entity.ConstructScriptObject();
		// The player start's targets, activated with the player in the first game frame (SelectInitialSpawnPoint posts
		// activateTargets to the start for 0 ms, base gamex86.dll 0x1007878b..0x100787a6). A load puts its save's events in
		// place of this one. The start has an entity only when it's the map's first and has targets (MapLoader).
		if ( Scene.GetAllComponents<Doom3Entity>().Where( x => x.Number >= 0 && WorldOf( x.GameObject ) == world
			&& string.Equals( x.Key( "classname" ), "info_player_start", StringComparison.OrdinalIgnoreCase ) ).OrderBy( x => x.Number ).FirstOrDefault() is { } start )
			Post( start, 0, Doom3PostedEvents.StartTargets );
	}

	/// <summary>The frame in which the map's start gave the player what it targets, or -1.</summary>
	long startFrame = -1;

	/// <summary>
	/// Whether a map is only just starting for its player, what the game goes by its first ten frames for (its frame count is
	/// 10 or less, base gamex86.dll 0x1008304e).
	/// </summary>
	internal bool IsStarting => startFrame >= 0 && frame >= startFrame && frame - startFrame <= 10;

	/// <summary>
	/// The player start's targets, with the player they're for: items they get (Resurrection of Evil's flashlight,
	/// artifact and PDA), relays. While there's no player it looks again every 100 ms.
	/// </summary>
	internal void ActivateStart( Doom3Entity start )
	{
		if ( LocalPlayer is not { } player )
		{
			Post( start, 0.1, Doom3PostedEvents.StartTargets );
			return;
		}
		startFrame = frame;
		start.ActivateTargets( player );
	}

	/// <summary>
	/// Start a thread on a script function named by an entity's key, on <paramref name="self"/> if that's given. With
	/// <paramref name="now"/> it runs straight away until it ends or waits (idThread::Start, gamex86.dll 0x10143020) rather
	/// than later in the frame (DelayedStart( 0 ), 0x10140e90).
	/// </summary>
	internal void Call( Doom3Entity entity, string function, string cause, ScriptEntity self = null, bool now = false )
	{
		if ( !Runs || RuntimeFor( entity ) is not { } runtime )
			return;
		var target = runtime.Program.FindFunction( function.Trim() );
		if ( target is null )
		{
			Log.Warning( $"Doom 3 script: {entity.EntityName} {cause} names \"{function}\", which isn't a script function" );
			return;
		}
		if ( now )
		{
			runtime.Call( target, self, default, WorldOf( entity.GameObject ) );
			return;
		}
		var thread = runtime.Start( target, self, default, null, WorldOf( entity.GameObject ) );
		thread.Cause = $"{entity.EntityName} {cause}";
	}

	/// <summary>The state of a map's scripts for a save (see <see cref="ScriptRuntime.Write"/>), or null if it has none.</summary>
	internal JsonObject WriteScripts( Doom3Entity world )
	{
		if ( inFrame )
			throw new ScriptStateException( "a game frame is running: the scripts' state can only be written between frames" );
		return ExistingRuntimeFor( world )?.Write( new Doom3ScriptNames( world, this ) );
	}

	/// <summary>
	/// Puts a map's scripts back as <see cref="WriteScripts"/> gave them, in place of what they're doing now. Due times are
	/// kept as they are, so the game clock has to be the save's, and every entity of the save has to be there under its
	/// number. Throws if it can't be done, and then nothing has changed.
	/// </summary>
	internal void RestoreScripts( Doom3Entity world, JsonObject saved ) => PrepareScripts( world, saved )();

	/// <summary>The first half of <see cref="RestoreScripts"/>: throws if it can't be done, else gives what does it, which can't fail.</summary>
	internal Action PrepareScripts( Doom3Entity world, JsonObject saved )
	{
		if ( inFrame )
			throw new ScriptStateException( "a game frame is running: the scripts' state can only be put back between frames" );
		var runtime = RuntimeFor( world ) ?? throw new ScriptStateException( $"the scripts of {world.Mount} don't compile" );
		return runtime.Prepare( saved, new Doom3ScriptNames( world, this ) );
	}

	/// <summary>The runtime of an entity's mount in this scene if one was made, without making it.</summary>
	internal ScriptRuntime ExistingRuntimeFor( Doom3Entity entity ) =>
		entity.Game is { } mount && runtimes.TryGetValue( mount.Ident, out var runtime ) ? runtime : null;

	/// <summary>
	/// Start a thread on a script function with no self, as a GUI's runScript does (gamex86.dll 0x10024cc6). The runtime is
	/// that of the mount the object's map entity, or failing that the first, belongs to.
	/// </summary>
	internal ScriptThread RunScript( string function, string cause, GameObject from )
	{
		if ( !Runs )
			return null;
		var entity = from?.Components.GetInAncestorsOrSelf<Doom3Entity>();
		var runtime = entity is not null ? RuntimeFor( entity ) : runtimes.Values.FirstOrDefault();
		runtime ??= RuntimeFor( from?.Components.GetInAncestorsOrSelf<Doom3Gui>()?.GameMount );
		if ( runtime is null )
			return null;
		var target = runtime.Program.FindFunction( function.Trim() );
		if ( target is null )
		{
			Log.Warning( $"Doom 3 script: can't find function '{function}' for gui in {cause}" );
			return null;
		}
		var thread = runtime.Start( target, null, default, null, from is null ? null : WorldOf( from ) );
		thread.Cause = cause;
		return thread;
	}

	public ScriptEntity FindEntity( string name, ScriptThread thread )
	{
		// A weapon's own scripts name its holder $player1 (Resurrection of Evil's artifact: $player1.weaponAvailable, its
		// getWeaponEntity, selectWeapon): in the single-player game that's who holds every weapon, so here the weapon's owner,
		// whichever player that is.
		if ( (thread?.Owner ?? thread?.Self?.Handler) is Weapons.WeaponScript weapon && string.Equals( name?.TrimStart( '$' ), "player1", StringComparison.OrdinalIgnoreCase ) )
			return weapon.Owner;
		var near = (thread?.Self?.Handler as Doom3Entity)?.GameObject;
		if ( "player1".Equals( name?.TrimStart( '$' ), StringComparison.OrdinalIgnoreCase ) && Doom3PlayerScript.IsNearestFor( thread?.Self )
			&& near?.Components.Get<Doom3Actor>( FindMode.EverythingInSelf )?.NearestPlayer() is { } fought )
			return fought;
		// A map's entity first; then players, $player1 the host's (see Doom3PlayerScript).
		return Find( name, near )?.Script ?? Players.Find( name?.TrimStart( '$' ) );
	}

	public void Print( ScriptThread thread, string text, bool newline ) => Log.Info( $"[Doom 3 script] {text.TrimEnd( '\n' )}" );

	public void Warning( ScriptThread thread, string message ) =>
		Log.Warning( $"Doom 3 script: {thread?.Function?.File}({thread?.Line}): Thread '{thread?.Name}': {message}" );

	public void UnknownEvent( ScriptEvent e, bool isSystem )
	{
		if ( reported.Add( e.Name ) )
			Log.Info( $"Doom 3 script: no native for {(isSystem ? "sys." : "")}{e.Name} yet" );
	}

	public void RunPosted( ScriptEntity entity, string name )
	{
		// One that has been removed since has no handler, or a destroyed one.
		if ( entity.Handler is Doom3Entity target && target.IsValid() )
			Doom3PostedEvents.Run( target, name, null );
	}

	/// <summary>Which events scripts have called in this scene, how often, and whether anything answered them.</summary>
	public IEnumerable<(string Event, int Calls, bool Handled)> Coverage =>
		runtimes.Values.SelectMany( x => x.EventUse ).Select( x => (x.Key, x.Value.Calls, x.Value.Handled) ).OrderByDescending( x => x.Calls );

	[ConCmd( "doom3_script_coverage", Help = "List the script events called in this scene and whether they're implemented" )]
	static void PrintCoverage()
	{
		if ( Current is not { } system )
			return;
		var all = system.Coverage.ToArray();
		foreach ( var (name, calls, handled) in all )
			Log.Info( $"{(handled ? "   " : "!! ")}{calls,7} {name}" );
		Log.Info( $"{all.Count( x => x.Handled )}/{all.Length} events called are implemented" );
		var unanswered = system.Unanswered.ToArray();
		foreach ( var ((name, kind), calls) in unanswered )
			Log.Info( $"!! unanswered {calls,7} {name} on {kind}" );
		Log.Info( $"{unanswered.Length} event and class pairs went unanswered" );

		var weaponEvents = system.WeaponCoverage.ToArray();
		if ( weaponEvents.Length == 0 )
			return;
		Log.Info( "Weapon scripts:" );
		foreach ( var (name, calls, handled) in weaponEvents )
			Log.Info( $"{(handled ? "   " : "!! ")}{calls,7} {name}" );
		Log.Info( $"{weaponEvents.Count( x => x.Handled )}/{weaponEvents.Length} events called by weapon scripts are implemented" );
		foreach ( var ((name, kind), calls) in system.weaponRuntimes.Values.SelectMany( x => x.Unanswered ) )
			Log.Info( $"!! unanswered {calls,7} {name} on {kind}" );
	}

	/// <summary>Calls that nothing answered, by event and by the spawn class of the entity they were called on.</summary>
	public IEnumerable<((string Event, string Kind) Key, int Calls)> Unanswered =>
		runtimes.Values.SelectMany( x => x.Unanswered ).Select( x => (x.Key, x.Value) ).OrderByDescending( x => x.Value );

	[ConCmd( "doom3_script_threads", Help = "List the running Doom 3 script threads" )]
	static void PrintThreads()
	{
		if ( Current is not { } system )
			return;
		foreach ( var runtime in system.runtimes.Values )
			foreach ( var thread in runtime.Threads )
				if ( thread is { IsPosted: false, IsDone: false } )
					Log.Info( $"{thread.Number,5} {thread.Name} ({thread.Function?.Name}:{thread.Line}) {thread.Wait}" );
	}
}
