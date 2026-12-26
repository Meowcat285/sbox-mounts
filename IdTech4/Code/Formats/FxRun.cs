namespace IdTech4.Formats;

/// <summary>
/// What an fx makes and does in the world, for <see cref="FxRun"/>. Every call is about one action (its index in the decl).
/// Lights and models are held in the slot of the action that made them (a <c>uselight</c>/<c>useModel</c> action changes its
/// sibling's slot), as the game keeps one renderLight and one renderEntity per action state.
/// </summary>
public interface IFxWorld
{
	/// <summary>Make the light of slot <paramref name="slot"/> as action <paramref name="action"/> says, at the game time <paramref name="timeMs"/> (its parm 4 is minus that in seconds).</summary>
	void MakeLight( int slot, FxAction action, int timeMs );

	/// <summary>Make the model of slot <paramref name="slot"/> (a model, particle or attachentity action) at the game time <paramref name="timeMs"/>.</summary>
	void MakeModel( int slot, FxAction action, int timeMs );

	/// <summary>A <c>trackorigin</c> model is put where the fx entity is now, plus the action's offset.</summary>
	void PlaceModel( int slot, FxAction action );

	/// <summary>A light's colour (parms 0 to 2) after a fade.</summary>
	void SetLightColor( int slot, Vector3 color );

	/// <summary>A model's parms 0 to 2 after a fade.</summary>
	void SetModelColor( int slot, float value );

	/// <summary>
	/// A light with <c>noshadows</c> was made: every model the fx has now stops casting shadows (the game sets their
	/// renderEntity's noShadow, 0x10030a5d..0x10030a97).
	/// </summary>
	void ModelsCastNoShadows();

	/// <summary>A one-time action: sound, decal, shake or launch. <paramref name="stale"/> when it's being caught up on long after it happened (see <see cref="FxRun.Run"/>).</summary>
	void OneShot( int index, FxAction action, bool stale );

	void FreeLight( int slot );
	void FreeModel( int slot );

	/// <summary>For a timeline: an action started (after its delay), ended (its duration is over) or had what it made freed.</summary>
	void ActionEvent( int index, FxAction action, FxEvent kind, int ageMs ) { }
}

public enum FxEvent { Start, End, Free }

/// <summary>
/// The game's random numbers (idRandom, gamex86.dll's at 0x101f6b80): seed = seed × 0x10DCD + 1, an int is its low 15
/// bits and a float that over 32768. The fx code takes its random delays from it.
/// </summary>
public struct FxRandom
{
	public int Seed;

	public FxRandom( int seed ) => Seed = seed;

	public int RandomInt()
	{
		Seed = unchecked(Seed * 0x10DCD + 1);
		return Seed & 0x7fff;
	}

	public float RandomFloat() => RandomInt() / 32768f;
}

/// <summary>
/// One run of an fx decl as gamex86.dll's idEntityFx runs it: Setup (0x10031b80: each action's delay, random if it has
/// <c>random</c>), Start (0x10030200: every action starts its delay at the start time), Run (0x100306c0, each game frame
/// while the entity thinks) and CleanUp (0x100301a0, when it's killed). Engine-free: what it makes goes through an
/// <see cref="IFxWorld"/>.
/// </summary>
/// <remarks>
/// <para>Run, per action, in order (addresses in 0x100306c0):</para>
/// <list type="bullet">
/// <item>Not started (start −1) is skipped. With a delay, it waits until start + delay × 1000 ≤ time (0x10030751); its
/// actual start is start + (int)(delay × 1000).</item>
/// <item>Once (time − actual start) / (duration × 1000) ≥ 1 it ends (start −1, 0x100307de): nothing it made is freed or
/// hidden. With a non-zero restart it starts again from this time with a new delay (random again for a random one), keeping
/// what it made (0x100307fc..0x10030872). A duration of 0 ends it in the first frame after its start (0/0 runs once).</item>
/// <item>While it runs, every action whose name equals its <c>fire</c> gets its delay cleared (0x10030877). Both default to
/// "&lt;none&gt;", so every action without a name loses its delay as soon as any action without <c>fire</c> runs (dhewm3:
/// fx/plasma's second action, delay 0.2, started with the first at age 17).</item>
/// <item>The slot is the sibling's for uselight/useModel, else its own (0x10030902).</item>
/// <item>Light (0) and attachlight (6) (0x1003092e): the slot's light is made if it has none, only for a light action
/// (attachlight never makes one); then its fade. Sound (4, 0x10030ab4), decal (2, 0x10030b46) and shake (5, 0x10030ba6) go
/// once per start of the fx. Particle (1), model (3) and attachentity (7) (0x10030ef4): the slot's model is made if it has
/// none, else a trackorigin one is moved; then its fade. Launch (8, 0x100310b0): once, on the server only. Shockwave (9)
/// isn't in the jump table (0x100311fc, types 0..8) and does nothing; in Resurrection of Evil, whose fx alone have any, it
/// goes as a launch does (d3xp 0x10034e6c).</item>
/// </list>
/// <para>The fade (0x1002fe30): with fadeIn or fadeOut (fadeIn wins), frac = (time − actual start) / (that × 1000), at most
/// 1; the model's parms 0 to 2 become frac (fade in) or 1 − frac, the light's colour that times the action's colour.</para>
/// </remarks>
public sealed class FxRun
{
	sealed class State
	{
		public int Start = -1;
		public float Delay;
		public bool HasLight, HasModel;
		public bool SoundStarted, ShakeStarted, DecalDropped, Launched;
	}

	public FxDecl Decl { get; }
	readonly State[] states;

	/// <summary>The last game time each action ran at (for timelines), and the start each was last seen running from.</summary>
	readonly int[] lastRun, startSeen;

	/// <summary>The game time the fx started at (idEntityFx +0x27C), or −1 when it isn't running.</summary>
	public int Started { get; private set; } = -1;

	public FxRun( FxDecl decl )
	{
		Decl = decl;
		states = new State[decl.Actions.Count];
		for ( int i = 0; i < states.Length; i++ )
			states[i] = new State();
		lastRun = Enumerable.Repeat( int.MinValue, states.Length ).ToArray();
		startSeen = Enumerable.Repeat( int.MinValue, states.Length ).ToArray();
	}

	/// <summary>Everything one action's state holds, for a save.</summary>
	public readonly record struct ActionState( int Start, float Delay, bool HasLight, bool HasModel, bool SoundStarted, bool ShakeStarted, bool DecalDropped, bool Launched );

	/// <summary>Each action's state, in the decl's order.</summary>
	public IEnumerable<ActionState> States =>
		states.Select( x => new ActionState( x.Start, x.Delay, x.HasLight, x.HasModel, x.SoundStarted, x.ShakeStarted, x.DecalDropped, x.Launched ) );

	/// <summary>Takes a saved state, one for each action. What its lights and models are is the caller's to make again.</summary>
	public void Restore( int started, IReadOnlyList<ActionState> saved )
	{
		Started = started;
		for ( int i = 0; i < states.Length; i++ )
		{
			var (s, from) = (states[i], saved[i]);
			(s.Start, s.Delay, s.HasLight, s.HasModel) = (from.Start, from.Delay, from.HasLight, from.HasModel);
			(s.SoundStarted, s.ShakeStarted, s.DecalDropped, s.Launched) = (from.SoundStarted, from.ShakeStarted, from.DecalDropped, from.Launched);
			// Already running, so it isn't reported as starting again.
			startSeen[i] = from.Start;
		}
	}

	/// <summary>The actions' delays as Setup rolled them, which a client is sent so that it runs the host's.</summary>
	public float[] Delays => states.Select( x => x.Delay ).ToArray();

	/// <summary>
	/// Setup's delays (0x10031cb0): the decl's, or for an action with <c>random</c> min + random × (max − min). Every slot
	/// emptied. Call before <see cref="Start"/> (the game does this only when the fx isn't set up yet, see the component).
	/// </summary>
	public void Setup( ref FxRandom random )
	{
		for ( int i = 0; i < states.Length; i++ )
		{
			var a = Decl.Actions[i];
			states[i].Delay = RollDelay( a, ref random );
			states[i].Start = -1;
			states[i].HasLight = states[i].HasModel = false;
			states[i].ShakeStarted = states[i].DecalDropped = states[i].Launched = false;
		}
	}

	/// <summary>Setup with delays given (a client takes the host's).</summary>
	public void Setup( float[] delays )
	{
		for ( int i = 0; i < states.Length; i++ )
		{
			states[i].Delay = delays is not null && i < delays.Length ? delays[i] : Decl.Actions[i].Delay;
			states[i].Start = -1;
			states[i].HasLight = states[i].HasModel = false;
			states[i].ShakeStarted = states[i].DecalDropped = states[i].Launched = false;
		}
	}

	static float RollDelay( FxAction a, ref FxRandom random )
	{
		if ( a.Random1 == 0 && a.Random2 == 0 )
			return a.Delay;
		float r = random.RandomFloat();
		return (float)((a.Random2 - a.Random1) * r + a.Random1);
	}

	/// <summary>Start (0x10030200): every action starts waiting out its delay at <paramref name="timeMs"/>; what they did once is forgotten, what they made is kept.</summary>
	public void Start( int timeMs )
	{
		Started = timeMs;
		foreach ( var s in states )
		{
			s.Start = timeMs;
			s.SoundStarted = s.ShakeStarted = s.DecalDropped = s.Launched = false;
		}
	}

	/// <summary>
	/// One game frame at <paramref name="timeMs"/>. One-time actions whose actual start is more than
	/// <paramref name="staleAfterMs"/> before <paramref name="nowMs"/> are reported stale (a late joiner catching up runs every
	/// frame since the start without replaying old sounds or shakes); pass a negative value for none.
	/// <paramref name="isClient"/>: launches are left to the server (0x100310b0).
	/// </summary>
	public void Run( int timeMs, IFxWorld world, ref FxRandom random, bool isClient = false, int nowMs = 0, int staleAfterMs = -1 )
	{
		for ( int i = 0; i < states.Length; i++ )
		{
			var s = states[i];
			var a = Decl.Actions[i];
			if ( s.Start == -1 )
				continue;
			int actualStart = s.Start;
			// Single-precision arithmetic, as dhewm3 does it (the original's x87 code would carry more precision: with a delay of
			// 0.2, 0.2f × 1000 is 200.000003 there, which would start the action a frame later than dhewm3's 200).
			if ( s.Delay != 0 )
			{
				if ( s.Start + s.Delay * 1000f > timeMs )
					continue;
				actualStart = s.Start - (int)(s.Delay * -1000f);
			}
			float frac = (timeMs - actualStart) / (a.Duration * 1000f);
			if ( frac >= 1 )
			{
				s.Start = -1;
				world.ActionEvent( i, a, FxEvent.End, timeMs - Started );
				if ( a.Restart == 0 )
					continue;
				s.Delay = RollDelay( a, ref random );
				s.Start = timeMs;
				continue;
			}
			// A start (or restart, or a new Start of the fx) gives the action a start time it hasn't run from yet; reported
			// once it has run, with what it made.
			bool starting = startSeen[i] != s.Start;
			startSeen[i] = s.Start;
			lastRun[i] = timeMs;
			RunAction( i, a, actualStart, timeMs, world, isClient, nowMs, staleAfterMs );
			if ( starting )
				world.ActionEvent( i, a, FxEvent.Start, timeMs - Started );
		}
	}

	/// <summary>One running action's work in a frame (the body of Run's loop past its timing, 0x10030877..0x100311c7).</summary>
	void RunAction( int i, FxAction a, int actualStart, int timeMs, IFxWorld world, bool isClient, int nowMs, int staleAfterMs )
	{
		if ( a.Fire.Length > 0 )
			for ( int j = 0; j < states.Length; j++ )
				if ( string.Equals( Decl.Actions[j].Name, a.Fire, StringComparison.OrdinalIgnoreCase ) )
					states[j].Delay = 0;

		int slot = a.HasSibling ? a.Sibling : i;
		var held = states[slot];
		bool stale = staleAfterMs >= 0 && nowMs - actualStart > staleAfterMs;
		switch ( a.Type )
		{
			case FxActionType.Light or FxActionType.AttachLight:
				if ( !held.HasLight && a.Type == FxActionType.Light )
				{
					held.HasLight = true;
					world.MakeLight( slot, a, timeMs );
					if ( a.NoShadows )
						world.ModelsCastNoShadows();
				}
				Fade( a, held, slot, world, timeMs, actualStart );
				break;
			case FxActionType.Sound:
				if ( !held.SoundStarted )
				{
					held.SoundStarted = true;
					world.OneShot( i, a, stale );
				}
				break;
			case FxActionType.Decal:
				if ( !held.DecalDropped )
				{
					held.DecalDropped = true;
					world.OneShot( i, a, stale );
				}
				break;
			case FxActionType.Shake:
				if ( !held.ShakeStarted )
				{
					held.ShakeStarted = true;
					world.OneShot( i, a, stale );
				}
				break;
			case FxActionType.Particle or FxActionType.Model or FxActionType.AttachEntity:
				if ( !held.HasModel )
				{
					held.HasModel = true;
					world.MakeModel( slot, a, timeMs );
				}
				else if ( a.TrackOrigin )
					world.PlaceModel( slot, a );
				Fade( a, held, slot, world, timeMs, actualStart );
				break;
			case FxActionType.Launch or FxActionType.Shockwave:
				if ( isClient )
					held.Launched = true;
				else if ( !held.Launched )
				{
					held.Launched = true;
					world.OneShot( i, a, stale );
				}
				break;
		}
	}

	static void Fade( FxAction a, State held, int slot, IFxWorld world, int timeMs, int actualStart )
	{
		if ( a.FadeIn == 0 && a.FadeOut == 0 )
			return;
		float fadeTime = a.FadeIn != 0 ? a.FadeIn : a.FadeOut;
		float frac = (timeMs - actualStart) / (fadeTime * 1000f);
		if ( frac > 1 )
			frac = 1;
		float value = a.FadeIn != 0 ? frac : 1 - frac;
		if ( held.HasModel )
			world.SetModelColor( slot, value );
		if ( held.HasLight )
			world.SetLightColor( slot, a.LightColor * value );
	}

	/// <summary>
	/// CleanUp (0x100301a0, CleanUpSingleAction 0x1002fdc0): every action's own light and model is freed (not an
	/// attachlight's or attachentity's, nor a sibling's through the action that uses it), and every action stops.
	/// </summary>
	public void CleanUp( IFxWorld world, int timeMs )
	{
		int age = Started < 0 ? 0 : timeMs - Started;
		for ( int i = 0; i < states.Length; i++ )
		{
			var s = states[i];
			var a = Decl.Actions[i];
			bool freed = false;
			if ( s.HasLight && !a.HasSibling && a.Type != FxActionType.AttachLight )
			{
				s.HasLight = false;
				world.FreeLight( i );
				freed = true;
			}
			if ( s.HasModel && !a.HasSibling && a.Type != FxActionType.AttachEntity )
			{
				s.HasModel = false;
				world.FreeModel( i );
				freed = true;
			}
			if ( freed )
				world.ActionEvent( i, a, FxEvent.Free, age );
			s.Start = -1;
		}
	}

	/// <summary>The fx stops (idEntityFx's kill, 0x100302d0: CleanUp, started −1).</summary>
	public void Stop( IFxWorld world, int timeMs )
	{
		CleanUp( world, timeMs );
		Started = -1;
	}

	/// <summary>Whether an action holds a light or a model now (the game's handles), for timelines.</summary>
	public bool HasLight( int slot ) => states[slot].HasLight;
	public bool HasModel( int slot ) => states[slot].HasModel;

	/// <summary>Whether an action is running now (started, its delay over, not ended), for timelines.</summary>
	public bool IsRunning( int index, int timeMs ) => states[index].Start != -1 && lastRun is not null && lastRun[index] == timeMs;
}
