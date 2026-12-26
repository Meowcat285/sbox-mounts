using IdTech4.Formats;
using IdTech4.Scripting;

namespace IdTech4.Actors;

/// <summary>
/// The scripts of a monster or character as the game runs them: its script object's state on a thread of its own, and a
/// state thread for each of its torso, legs and head, whose functions play its animations (idActor's script and
/// idAnimStates). Every rule names where in base gamex86.dll it was found; which of them run in which order within a tic,
/// and how a thread that changes its own state waits for the next, is as dhewm3's traces have it.
/// </summary>
/// <remarks>
/// <para>The script's thread (UpdateScript, 0x1000fb50): a state asked for with <c>setState</c> ends the thread's run and
/// starts in the same tic, up to 20 times; <c>setNextState</c> doesn't end the run.</para>
/// <para>The channels' threads (UpdateAnimState, 0x10010780) run after it, torso, legs, head, each unless it's disabled.
/// <c>animState</c> (0x100105f0) sets a thread's function anew, with the blend for its first animation: one that sets its
/// own runs it from the next tic.</para>
/// <para>A channel that's idle follows one that isn't (the handlers of playAnim, playCycle, idleAnim, overrideAnim and
/// enableAnim below).</para>
/// </remarks>
public sealed class ActorScript
{
	/// <summary>How often a state may be changed in one tic (0x1000fb50).</summary>
	const int MaxStateChanges = 20;

	/// <summary>Blends are given in frames, 24 a second.</summary>
	static int Ms( int frames ) => frames * 1000 / 24;

	/// <summary>A thread of its own, made when it first has something to run.</summary>
	public class OwnThread( ScriptRuntime runtime )
	{
		ScriptThread thread;
		int saved;

		public ScriptThread Thread
		{
			get
			{
				if ( saved > 0 )
				{
					thread = runtime.FindThread( saved );
					saved = 0;
				}
				return thread;
			}
			set => (thread, saved) = (value, 0);
		}

		/// <summary>
		/// The number of the thread while it has something to run, else 0. Set from a save, it's looked for when it's next
		/// asked for: the runtime's threads are put back after the map's entities.
		/// </summary>
		public int Number
		{
			get => Thread is { IsDone: false } running ? running.Number : 0;
			set => (thread, saved) = (null, value);
		}
	}

	/// <summary>A channel's state (idAnimState).</summary>
	public sealed class ChannelState( ScriptRuntime runtime ) : OwnThread( runtime )
	{
		public string State = "";

		/// <summary>Both from the start (0x10013180), so one that never gets a state of its own follows the others.</summary>
		public bool Idle = true, Disabled = true;

		/// <summary>The blend for its next animation in frames, and the one it was given last.</summary>
		public int Blend, LastBlend;

		public bool IsIdle => Disabled || Idle;
	}

	readonly ScriptRuntime runtime;
	readonly object owner;
	readonly Action<string> warn;
	readonly ActorAnimator body;

	/// <summary>The animations of its head, if it's a model of its own; they're on the head's channel <see cref="ActorAnimator.All"/>.</summary>
	readonly ActorAnimator head;

	public ScriptEntity Entity { get; }
	public ChannelState[] Channels { get; } = new ChannelState[ActorAnimator.Head + 1];
	public OwnThread Main { get; }
	ScriptThread Thread => Main.Thread;

	/// <summary>The script state it's in, and the one asked for (null for none).</summary>
	public string State { get; set; } = "";
	public string IdealState { get; set; }

	/// <summary>What a <c>finishAction</c> is awaited of (<c>waitAction</c>, <c>setWaitState</c>), or empty.</summary>
	public string WaitsFor { get; set; } = "";

	/// <summary>Whether its thread stands still until then, which it only does for a <c>waitAction</c> of its own.</summary>
	public bool IsHeld { get; set; }

	/// <summary>Goes before animations' names, if there's one called that (0x10010860).</summary>
	public string Prefix { get; set; } = "";
	public string PainAnimation { get; set; } = "";
	public bool AllowPain { get; set; } = true;

	/// <summary>No pain is felt until then (<c>preventPain</c>, 0x1000e3f0).</summary>
	public int NoPainUntil { get; set; }

	/// <summary>The game time of the frame being run, in milliseconds.</summary>
	public int Now { get; set; }

	/// <summary>Whether its script object was constructed.</summary>
	public bool Started { get; set; }

	public ActorScript( ScriptRuntime runtime, ScriptEntity entity, object owner, ActorAnimator body, ActorAnimator head, Action<string> warn )
	{
		this.runtime = runtime;
		this.owner = owner;
		this.warn = warn;
		this.body = body;
		this.head = head;
		Entity = entity;
		for ( int i = ActorAnimator.Torso; i <= ActorAnimator.Head; i++ )
			Channels[i] = new ChannelState( runtime );
		Main = new OwnThread( runtime );
	}

	ScriptThread MakeThread() => runtime.CreateHostThread( Entity.Name, owner );

	/// <summary>
	/// Its script object's constructor on the script's thread, run with the next <see cref="UpdateState"/>. The object is
	/// usually there already, with what other scripts have put in it.
	/// </summary>
	public void Construct( ScriptObjectType type )
	{
		if ( Entity.ObjectType != type )
			Entity.SetObject( type );
		Started = true;
		if ( type.FindMethod( "init" ) is { } init )
			runtime.SetFunction( Main.Thread ??= MakeThread(), init, Entity );
	}

	/// <summary>
	/// The state it's to go to from the next run of its script (0x1000fb00): the one it's in too, from its beginning. Gives
	/// whether there's a function of that name.
	/// </summary>
	public bool SetState( string name )
	{
		if ( Entity.ObjectType?.FindMethod( name ) is null )
		{
			warn( $"Unknown function '{name}' in '{Entity.ObjectType?.Name}'" );
			return false;
		}
		IdealState = name;
		return true;
	}

	/// <summary>One tic of its channels, after its script's.</summary>
	public void UpdateChannels()
	{
		for ( int i = ActorAnimator.Torso; i <= ActorAnimator.Head; i++ )
			if ( Channels[i] is { Disabled: false, Thread: { } thread } )
				runtime.RunHostThread( thread );
	}

	/// <summary>One tic of its script.</summary>
	public void UpdateState()
	{
		if ( !Started )
			return;
		int changes = 0;
		do
		{
			if ( IdealState is { } next )
			{
				IdealState = null;
				State = next;
				WaitsFor = "";
				runtime.SetFunction( Main.Thread ??= MakeThread(), Entity.ObjectType.FindMethod( next ), Entity );
			}
			if ( IsHeld && WaitsFor.Length > 0 )
				return;
			IsHeld = false;
			runtime.RunHostThread( Thread );
		}
		while ( IdealState is not null && ++changes < MaxStateChanges );
		if ( IdealState is not null )
			warn( $"{Entity.Name} changed its state {MaxStateChanges} times in a tic" );
	}

	/// <summary>Ends all of its threads.</summary>
	public void Stop()
	{
		runtime.Kill( Thread );
		foreach ( var channel in Channels )
			runtime.Kill( channel?.Thread );
	}

	// ---- Channels

	/// <summary>Whether a channel is given, else the game's error for any other.</summary>
	bool IsChannel( int channel )
	{
		if ( channel is >= ActorAnimator.Torso and <= ActorAnimator.Head )
			return true;
		warn( $"Unknown anim group {channel}" );
		return false;
	}

	void StartState( ChannelState channel, string name, int blend )
	{
		if ( Entity.ObjectType?.FindMethod( name ) is not { } function )
		{
			warn( $"Can't find function '{name}' in object '{Entity.ObjectType?.Name}'" );
			return;
		}
		channel.State = name;
		channel.Disabled = channel.Idle = false;
		channel.Blend = channel.LastBlend = blend;
		runtime.SetFunction( channel.Thread ??= MakeThread(), function, Entity );
	}

	/// <summary>
	/// A channel's state from its beginning (0x100105f0). With the torso's, legs that something overrode are given back their
	/// own state, and the other way round.
	/// </summary>
	public void SetAnimState( int channel, string name, int blend )
	{
		StartState( Channels[channel], name, blend );
		if ( channel == ActorAnimator.Head )
			return;
		AllowPain = true;
		var other = Channels[channel == ActorAnimator.Torso ? ActorAnimator.Legs : ActorAnimator.Torso];
		if ( !other.Disabled )
			return;
		other.Disabled = false;
		other.Blend = other.LastBlend = blend;
		if ( other.State.Length > 0 )
			StartState( other, other.State, blend );
	}

	/// <summary>An animation of a channel by name, with the prefix first (0x10010860); 0 for none.</summary>
	int FindAnimation( int channel, string name, out ActorAnimator animator )
	{
		animator = channel == ActorAnimator.Head ? head : body;
		if ( animator is null )
			return 0;
		if ( Prefix.Length > 0 && animator.Find( $"{Prefix}_{name}" ) is > 0 and var prefixed )
			return prefixed;
		return animator.Find( name );
	}

	public bool HasAnimation( int channel, string name ) => FindAnimation( channel, name, out _ ) > 0;

	/// <summary>Has one channel play what another does. The head's model has animations of its own, found by name (0x10010920).</summary>
	void Follow( int channel, int from, int blendMs )
	{
		if ( channel != ActorAnimator.Head && from != ActorAnimator.Head )
		{
			body.Sync( channel, from, Now, blendMs );
			return;
		}
		if ( head is null )
			return;
		var (source, sourceChannel) = from == ActorAnimator.Head ? (head, ActorAnimator.All) : (body, from);
		var (target, targetChannel) = channel == ActorAnimator.Head ? (head, ActorAnimator.All) : (body, channel);
		var playing = source.Channels[sourceChannel].Newest;
		int found = 0;
		if ( source.ClipOf( playing ) is { } clip )
		{
			for ( int i = 0; i < target.Clips.Count && found == 0; i++ )
				if ( target.Clips[i].Name.Equals( clip.Name, StringComparison.OrdinalIgnoreCase ) )
					found = i + 1;
			if ( found == 0 )
				found = target.Find( clip.Animation.BaseName );
		}
		if ( found == 0 )
		{
			// The head then plays nothing; the body goes on with what it plays (0x10010a3b, 0x10010ad4)
			if ( target == head )
				target.Clear( targetChannel, Now, blendMs );
			return;
		}
		if ( playing.End < 0 )
			target.Cycle( targetChannel, found, Now, blendMs );
		else
			target.Play( targetChannel, found, Now, blendMs );
		target.Channels[targetChannel].Newest = target.Channels[targetChannel].Newest with { Start = playing.Start };
	}

	void Start( int channel, int clip, bool cycle, ActorAnimator animator )
	{
		var state = Channels[channel];
		state.Idle = cycle && state.Idle;
		int at = channel == ActorAnimator.Head ? ActorAnimator.All : channel;
		if ( cycle )
			animator.Cycle( at, clip, Now, Ms( state.Blend ) );
		else
			animator.Play( at, clip, Now, Ms( state.Blend ) );
	}

	bool KeepsOthers( int channel ) =>
		body.ClipOf( body.Channels[channel].Newest )?.Animation.Flags.HasFlag( AnimationFlags.PreventIdleOverride ) == true;

	/// <summary><c>playAnim</c> (0x10010e60) and <c>playCycle</c> (0x10011160): the idle channels follow.</summary>
	public bool Play( int channel, string name, bool cycle )
	{
		var torso = Channels[ActorAnimator.Torso];
		var legs = Channels[ActorAnimator.Legs];
		var headState = Channels[ActorAnimator.Head];
		int clip = FindAnimation( channel, name, out var animator );
		if ( clip == 0 )
		{
			warn( $"missing '{name}' animation on '{Entity.Name}'" );
			return false;
		}
		var state = Channels[channel];
		state.Idle = false;
		Start( channel, clip, cycle, animator );
		state.Blend = 0;
		if ( animator.Clips[clip - 1].Animation.Flags.HasFlag( AnimationFlags.PreventIdleOverride ) )
			return true;
		switch ( channel )
		{
			case ActorAnimator.Torso:
				if ( headState.IsIdle )
					FollowBlending( ActorAnimator.Head, ActorAnimator.Torso );
				if ( legs.IsIdle )
					FollowBlending( ActorAnimator.Legs, ActorAnimator.Torso );
				break;
			case ActorAnimator.Legs:
				if ( !torso.IsIdle )
					break;
				FollowBlending( ActorAnimator.Torso, ActorAnimator.Legs );
				if ( headState.IsIdle )
					FollowBlending( ActorAnimator.Head, ActorAnimator.Legs );
				break;
			case ActorAnimator.Head:
				if ( !torso.IsIdle )
					break;
				FollowBlending( ActorAnimator.Torso, ActorAnimator.Head );
				if ( legs.IsIdle )
					FollowBlending( ActorAnimator.Legs, ActorAnimator.Head );
				break;
		}
		return true;
	}

	/// <summary>A channel follows another over that one's last blend, which is then its own for what it plays next.</summary>
	void FollowBlending( int channel, int from )
	{
		Channels[channel].Blend = Channels[from].LastBlend;
		Follow( channel, from, Ms( Channels[from].LastBlend ) );
	}

	/// <summary><c>idleAnim</c> (0x10011430): played round only if the other channels are idle too, else it follows them.</summary>
	bool Idle( int channel, string name )
	{
		var torso = Channels[ActorAnimator.Torso];
		var legs = Channels[ActorAnimator.Legs];
		var headState = Channels[ActorAnimator.Head];
		var state = Channels[channel];
		int clip = FindAnimation( channel, name, out var animator );
		state.Idle = true;
		if ( clip == 0 )
		{
			warn( $"missing '{name}' animation on '{Entity.Name}'" );
			return false;
		}
		switch ( channel )
		{
			case ActorAnimator.Head:
				if ( KeepsOthers( ActorAnimator.Torso ) )
					Start( channel, clip, true, animator );
				else if ( torso.IsIdle && legs.IsIdle )
				{
					Start( channel, clip, true, animator );
					FollowBlending( ActorAnimator.Torso, ActorAnimator.Head );
					FollowBlending( ActorAnimator.Legs, ActorAnimator.Head );
				}
				else if ( torso.IsIdle )
				{
					Follow( ActorAnimator.Head, ActorAnimator.Legs, Ms( state.Blend ) );
					// The legs too, not the head, which may have no animation like theirs (0x10011643)
					torso.Blend = state.LastBlend;
					Follow( ActorAnimator.Torso, ActorAnimator.Legs, Ms( state.LastBlend ) );
				}
				else
					Follow( ActorAnimator.Head, ActorAnimator.Torso, Ms( state.Blend ) );
				break;
			case ActorAnimator.Legs:
				if ( KeepsOthers( ActorAnimator.Torso ) )
					Start( channel, clip, true, animator );
				else if ( torso.IsIdle )
				{
					Start( channel, clip, true, animator );
					FollowBlending( ActorAnimator.Torso, ActorAnimator.Legs );
					if ( headState.IsIdle )
						FollowBlending( ActorAnimator.Head, ActorAnimator.Legs );
				}
				else
					Follow( ActorAnimator.Legs, ActorAnimator.Torso, Ms( state.Blend ) );
				break;
			case ActorAnimator.Torso:
				if ( KeepsOthers( ActorAnimator.Legs ) )
					Start( channel, clip, true, animator );
				else if ( legs.IsIdle )
				{
					Start( channel, clip, true, animator );
					FollowBlending( ActorAnimator.Legs, ActorAnimator.Torso );
				}
				else
					Follow( ActorAnimator.Torso, ActorAnimator.Legs, Ms( state.Blend ) );
				if ( headState.IsIdle )
					FollowBlending( ActorAnimator.Head, ActorAnimator.Torso );
				break;
		}
		state.Blend = 0;
		return true;
	}

	/// <summary><c>overrideAnim</c> (0x100119f0): the channel's own state stops, and it follows another.</summary>
	void Override( int channel )
	{
		var state = Channels[channel];
		state.Disabled = true;
		state.Idle = false;
		switch ( channel )
		{
			case ActorAnimator.Head:
				FollowBlending( ActorAnimator.Head, Channels[ActorAnimator.Torso].IsIdle ? ActorAnimator.Legs : ActorAnimator.Torso );
				break;
			case ActorAnimator.Legs:
				FollowBlending( ActorAnimator.Legs, ActorAnimator.Torso );
				break;
			case ActorAnimator.Torso:
				FollowBlending( ActorAnimator.Torso, ActorAnimator.Legs );
				if ( Channels[ActorAnimator.Head].IsIdle )
					FollowBlending( ActorAnimator.Head, ActorAnimator.Torso );
				break;
		}
	}

	/// <summary>
	/// <c>setSyncedAnimWeight</c> (0x10011850): for the channel and those that follow it. Only a body's animations have more
	/// than one file.
	/// </summary>
	void SetSide( int channel, int file, float weight )
	{
		if ( channel == ActorAnimator.Head )
			return;
		body.SetSide( channel, file, weight );
		int other = channel == ActorAnimator.Torso ? ActorAnimator.Legs : ActorAnimator.Torso;
		if ( Channels[other].IsIdle )
			body.SetSide( other, file, weight );
	}

	/// <summary>Whether a channel's animation is done, or will be in so many frames (0x1000e8d0): never while one goes round.</summary>
	public bool IsDone( int channel, int blend )
	{
		var animator = channel == ActorAnimator.Head ? head : body;
		if ( animator is null )
			return true;
		var playing = animator.Channels[channel == ActorAnimator.Head ? ActorAnimator.All : channel].Newest;
		return playing.Clip == 0 || playing.End >= 0 && playing.End - Ms( blend ) <= Now;
	}

	/// <summary>The events about its state and its animations; false for any other.</summary>
	public bool TryCall( ref ScriptCall c )
	{
		int channel;
		switch ( c.Name )
		{
			// 0x100121f0: the thread's run ends there; the state starts with the next, in this tic for its own thread.
			case "setState":
				if ( SetState( c.String( 0 ) ) && c.Thread == Thread )
					ScriptRuntime.Halt( c.Thread );
				return true;
			// 0x1000e520
			case "setNextState":
				SetState( c.String( 0 ) );
				return true;
			// 0x1000e580
			case "getState":
				c.Return( State );
				return true;
			// 0x100bf2f0
			case "waitAction":
				WaitsFor = c.String( 0 );
				if ( c.Thread == Thread )
				{
					IsHeld = true;
					ScriptRuntime.Halt( c.Thread );
				}
				return true;
			// Resurrection of Evil's (d3xp 0x10010e70, 0x10014d40): whoever asks goes on, and looks itself whether it's over.
			case "setWaitState":
				WaitsFor = c.String( 0 );
				return true;
			case "getWaitState":
				c.Return( WaitsFor );
				return true;
			// 0x10011c50
			case "finishAction":
				if ( WaitsFor.Equals( c.String( 0 ), StringComparison.OrdinalIgnoreCase ) )
					WaitsFor = "";
				return true;
			// 0x10011bc0
			case "animState":
				if ( IsChannel( channel = (int)c.Float( 0 ) ) )
					SetAnimState( channel, c.String( 1 ), (int)c.Float( 2 ) );
				return true;
			// 0x10011bd0
			case "getAnimState":
				c.Return( IsChannel( channel = (int)c.Float( 0 ) ) ? Channels[channel].State : "" );
				return true;
			// 0x10011c30
			case "inAnimState":
				c.Return( IsChannel( channel = (int)c.Float( 0 ) ) && Channels[channel].State.Equals( c.String( 1 ), StringComparison.OrdinalIgnoreCase ) );
				return true;
			case "playAnim":
			case "playCycle":
				c.Return( IsChannel( channel = (int)c.Float( 0 ) ) && Play( channel, c.String( 1 ), c.Name == "playCycle" ) );
				return true;
			case "idleAnim":
				c.Return( IsChannel( channel = (int)c.Float( 0 ) ) && Idle( channel, c.String( 1 ) ) );
				return true;
			// 0x10010e00
			case "stopAnim":
				if ( !IsChannel( channel = (int)c.Float( 0 ) ) )
					return true;
				if ( channel == ActorAnimator.Head )
					head?.Clear( ActorAnimator.All, Now, Ms( (int)c.Float( 1 ) ) );
				else
					body.Clear( channel, Now, Ms( (int)c.Float( 1 ) ) );
				return true;
			// 0x10011c80
			case "animDone":
				c.Return( IsChannel( channel = (int)c.Float( 0 ) ) && IsDone( channel, (int)c.Float( 1 ) ) );
				return true;
			case "overrideAnim":
				if ( IsChannel( channel = (int)c.Float( 0 ) ) )
					Override( channel );
				return true;
			// 0x10011b20
			case "enableAnim":
				if ( IsChannel( channel = (int)c.Float( 0 ) ) && Channels[channel] is { Disabled: true } disabled )
					StartState( disabled, disabled.State, (int)c.Float( 1 ) );
				return true;
			// 0x1000e460
			case "setBlendFrames":
				if ( IsChannel( channel = (int)c.Float( 0 ) ) )
					Channels[channel].Blend = Channels[channel].LastBlend = (int)c.Float( 1 );
				return true;
			// 0x1000e4c0
			case "getBlendFrames":
				c.Return( IsChannel( channel = (int)c.Float( 0 ) ) ? (float)Channels[channel].Blend : 0f );
				return true;
			// 0x1000e450
			case "setAnimPrefix":
				Prefix = c.String( 0 ) ?? "";
				return true;
			// 0x10011d00
			case "hasAnim":
				c.Return( HasAnimation( (int)c.Float( 0 ), c.String( 1 ) ) );
				return true;
			// 0x10011d30: an error that ends the game there.
			case "checkAnim":
				if ( !HasAnimation( (int)c.Float( 0 ), c.String( 1 ) ) )
					warn( $"Can't find anim '{c.String( 1 )}' for '{Entity.Name}'" );
				return true;
			// 0x10011d90, 0x10011e70, 0x10011f50: of whichever of a name's the game chooses.
			case "chooseAnim":
				c.Return( FindAnimation( (int)c.Float( 0 ), c.String( 1 ), out var chooses ) is > 0 and var chosen ? chooses.Clips[chosen - 1].Name : "" );
				return true;
			case "animLength":
				c.Return( FindAnimation( (int)c.Float( 0 ), c.String( 1 ), out var measured ) is > 0 and var timed ? measured.Clips[timed - 1].Length * 0.001f : 0f );
				return true;
			case "animDistance":
				c.Return( FindAnimation( (int)c.Float( 0 ), c.String( 1 ), out var moving ) is > 0 and var far ? moving.Clips[far - 1].Movement.Length : 0f );
				return true;
			case "setSyncedAnimWeight":
				if ( IsChannel( channel = (int)c.Float( 0 ) ) )
					SetSide( channel, (int)c.Float( 1 ), c.Float( 2 ) );
				return true;
			// 0x10010dd0
			case "getPainAnim":
				c.Return( PainAnimation.Length > 0 ? PainAnimation : "pain" );
				return true;
			case "preventPain":
				NoPainUntil = Now + (int)(c.Float( 0 ) * 1000);
				return true;
			case "disablePain":
				AllowPain = false;
				return true;
			case "enablePain":
				AllowPain = true;
				return true;
		}
		return false;
	}
}
