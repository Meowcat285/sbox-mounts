namespace IdTech4.Formats;

/// <summary>
/// What an idEntityFx entity (<c>func_fx</c>, and the entities StartFx spawns) does with its fx, without the engine: its
/// spawn keys, activation, its posted events (activate, kill, remove) and its <see cref="FxRun"/>. Facts from base
/// gamex86.dll; addresses are with each. A game frame is <see cref="Think"/> (the entity's think) followed by
/// <see cref="Service"/> (its events), as the game runs every entity's think before it services events.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Spawn (0x10031da0): <c>fx</c> (default ""); with <c>triggered</c> nothing more. Otherwise Setup, and with
/// <c>test</c>, <c>start</c> or a non-zero <c>restart</c> an activate is posted for now (serviced at the end of this frame,
/// so its first Run is a frame later: dhewm3, age 17).</item>
/// <item>Activate (0x10031ee0): ignored before the time <c>fxActionDelay</c> allows. If the entity has an <c>fx</c> key: Setup
/// (only if it isn't set up), Start now, a kill posted after the decl's duration (an earlier kill stays posted: triggered
/// twice a second apart, dhewm3 stopped it at the first one's time), and it thinks from now on (an activation before the
/// frame's think runs in the same frame: dhewm3, age 0). The next activation is allowed from now + fxActionDelay × 1000
/// (rounded), or now + 1 without it. It posts EV_Fx_Action after fxActionDelay, which only idTeleporter handles.</item>
/// <item>Kill (0x100302d0): CleanUp, not started, stops thinking. Then with <c>test</c> an activate now; else with a non-zero
/// restart an activate after random × restart seconds; else, not triggered, it's removed 0.1 s later (EV_ImmediateRemove,
/// event def 0x104dda08 "&lt;immediateremove&gt;"); a triggered one stays for the next trigger.</item>
/// </list>
/// A missing decl: Setup finds none, Start does nothing, its duration is 0, so the kill comes at once.
/// </remarks>
public sealed class FxEntity
{
	public enum EventKind { Activate, Kill, Remove }

	public readonly record struct Posted( int Due, long Order, EventKind Kind );

	readonly List<Posted> posted = [];
	long order;

	public FxDecl Decl { get; }

	/// <summary>The fx key is there (Activate does nothing without one, 0x10031f19).</summary>
	public bool HasFxKey { get; init; }
	public bool Triggered { get; init; }
	public bool StartKey { get; init; }
	public bool Test { get; init; }
	public float Restart { get; init; }
	public float ActionDelay { get; init; }

	/// <summary>Null when the decl wasn't found.</summary>
	public FxRun Run { get; }

	/// <summary>Whether Setup has run since the last kill (the game's started ≥ 0, which Setup sets to 0).</summary>
	public bool IsSetUp { get; private set; }

	/// <summary>Whether it thinks (runs its fx each frame): from an activation to its kill.</summary>
	public bool Thinking { get; private set; }

	int nextTriggerTime;

	/// <summary>Called whenever it starts or stops, for what tells clients.</summary>
	public Action Changed { get; set; }

	/// <summary>The time of the earliest kill posted, or null: when a client cleans up without waiting for the host.</summary>
	public int? NextKill
	{
		get
		{
			// A loop, not a query: it's read whenever an fx's state is written for clients (sparks start and stop all the time)
			int? next = null;
			foreach ( var x in posted )
				if ( x.Kind == EventKind.Kill && (next is null || x.Due < next) )
					next = x.Due;
			return next;
		}
	}

	public FxEntity( FxDecl decl )
	{
		Decl = decl;
		Run = decl is null ? null : new FxRun( decl );
	}

	public IReadOnlyList<Posted> Pending => posted;

	/// <summary>When it can next be activated, for a save.</summary>
	public int NextTriggerTime => nextTriggerTime;

	/// <summary>Takes a saved state, with its <see cref="Run"/>'s taken separately (<see cref="FxRun.Restore"/>).</summary>
	public void Restore( bool isSetUp, bool thinking, int nextTrigger, IEnumerable<Posted> pending )
	{
		(IsSetUp, Thinking, nextTriggerTime) = (isSetUp, thinking, nextTrigger);
		posted.Clear();
		posted.AddRange( pending );
		order = posted.Count == 0 ? 0 : posted.Max( x => x.Order ) + 1;
	}

	void Post( EventKind kind, int due ) => posted.Add( new Posted( due, order++, kind ) );

	public void Spawn( int timeMs, ref FxRandom random )
	{
		if ( Triggered )
			return;
		Setup( ref random );
		if ( Test || StartKey || Restart != 0 )
			Post( EventKind.Activate, timeMs );
	}

	void Setup( ref FxRandom random )
	{
		if ( IsSetUp )
			return;
		IsSetUp = true;
		Run?.Setup( ref random );
	}

	/// <summary>Activate (a trigger, or its own posted activation).</summary>
	public void Activate( int timeMs, ref FxRandom random )
	{
		if ( timeMs < nextTriggerTime )
			return;
		if ( HasFxKey )
		{
			Setup( ref random );
			if ( Run is not null )
				Run.Start( timeMs );
			Post( EventKind.Kill, timeMs + (Decl?.DurationMs ?? 0) );
			Thinking = true;
			Changed?.Invoke();
		}
		// 0x10031f9a: fistp of the float product, rounded to nearest.
		nextTriggerTime = ActionDelay != 0 ? timeMs + (int)MathF.Round( 1000f * ActionDelay ) : timeMs + 1;
	}

	/// <summary>The entity's think: its fx's Run while it thinks.</summary>
	public void Think( int timeMs, IFxWorld world, ref FxRandom random, bool isClient = false, int nowMs = 0, int staleAfterMs = -1 )
	{
		// Never before its start: a client whose clock runs a frame ahead of the host's gets starts a little in its future
		// (seen: a late joiner ran actions at age −17).
		if ( Thinking && Run is not null && Run.Started >= 0 && timeMs >= Run.Started )
			Run.Run( timeMs, world, ref random, isClient, nowMs, staleAfterMs );
	}

	/// <summary>Its posted events that are due by <paramref name="timeMs"/>, earliest first. Gives true when it's to be removed.</summary>
	public bool Service( int timeMs, IFxWorld world, ref FxRandom random )
	{
		while ( true )
		{
			int best = -1;
			for ( int i = 0; i < posted.Count; i++ )
				if ( posted[i].Due <= timeMs && (best < 0 || posted[i].Due < posted[best].Due || posted[i].Due == posted[best].Due && posted[i].Order < posted[best].Order) )
					best = i;
			if ( best < 0 )
				return false;
			var e = posted[best];
			posted.RemoveAt( best );
			switch ( e.Kind )
			{
				case EventKind.Activate:
					Activate( timeMs, ref random );
					break;
				case EventKind.Kill:
					Kill( timeMs, world, ref random );
					break;
				case EventKind.Remove:
					return true;
			}
		}
	}

	void Kill( int timeMs, IFxWorld world, ref FxRandom random )
	{
		bool wasRunning = Run is not null && Run.Started >= 0;
		Run?.Stop( world, timeMs );
		IsSetUp = false;
		Thinking = false;
		if ( wasRunning )
			Changed?.Invoke();
		if ( Test )
			Post( EventKind.Activate, timeMs );
		else if ( Restart != 0 )
		{
			// 0x100303fe: random × restart as a float, then PostEventSec's round( 1000 × seconds ).
			float seconds = random.RandomFloat() * Restart;
			Post( EventKind.Activate, timeMs + (int)MathF.Round( 1000f * seconds ) );
		}
		else if ( !Triggered )
			Post( EventKind.Remove, timeMs + 100 );
	}

	/// <summary>On a client: the host's state (started, or −1 when not), with the host's delays.</summary>
	public void Follow( int started, float[] delays, int killAt, IFxWorld world, int timeMs )
	{
		if ( Run is null )
			return;
		posted.RemoveAll( x => x.Kind == EventKind.Kill );
		if ( started < 0 )
		{
			if ( Run.Started >= 0 )
				Run.Stop( world, timeMs );
			IsSetUp = false;
			Thinking = false;
			return;
		}
		if ( !IsSetUp )
		{
			Run.Setup( delays );
			IsSetUp = true;
		}
		Run.Start( started );
		Thinking = true;
		if ( killAt >= 0 )
			Post( EventKind.Kill, killAt );
	}

	/// <summary>On a client: its own copy's kill, at the time the host's comes, without the restart logic (the host sends that).</summary>
	public void ServiceClient( int timeMs, IFxWorld world )
	{
		for ( int i = posted.Count - 1; i >= 0; i-- )
		{
			if ( posted[i].Kind != EventKind.Kill || posted[i].Due > timeMs )
				continue;
			posted.RemoveAt( i );
			Run?.Stop( world, timeMs );
			IsSetUp = false;
			Thinking = false;
		}
	}
}
