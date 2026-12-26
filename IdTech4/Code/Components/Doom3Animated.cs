using IdTech4.Actors;
using IdTech4.Formats;
using System.Globalization;

namespace IdTech4;

/// <summary>
/// A map entity that plays animations when it's activated (spawn class idAnimated): cabinets and airlock doors, and what
/// scripted scenes are made of besides characters. The host decides what plays and runs its frames' commands; every machine
/// draws it by the game's clock.
/// </summary>
/// <remarks>
/// From base gamex86.dll:
/// <list type="bullet">
/// <item>Its spawn (0x10055e36..0x10056088): one with <c>start_anim</c> plays that round and round, any other stands in the
/// first frame of <c>anim</c>, or of <c>anim1</c> if it has <c>num_anims</c>. With a <c>wait</c> that isn't below 0 it's
/// activated by itself after that.</item>
/// <item>Activated (0x100523f0, 0x10052490) it's shown and plays <c>anim</c>, <c>cycle</c> times (once if it doesn't say,
/// without end below 0); until that's done nothing activates it again. With <c>num_anims</c> each activation plays the next
/// of <c>anim1</c>, <c>anim2</c>... (0x10052060), the last without end with <c>loop_last_anim</c>, and one more hides it, or
/// removes it with <c>remove</c>.</item>
/// <item>Done (0x100522d0), after the last one it's hidden and removed with <c>remove</c>, else goes on to the next with
/// <c>auto_advance</c>. Its targets are activated either way.</item>
/// </list>
/// Not done: <c>blend_in</c>, <c>ragdoll</c> and launchMissiles.
/// </remarks>
[Title( "Doom 3 Animated" ), Category( "Doom 3" ), Icon( "movie" )]
public sealed class Doom3Animated : Component, IDoom3Activatable, IDoom3Animated, IDoom3Saved
{
	/// <summary>
	/// The entity's key that holds what plays, once something has: keys that are set reach the clients, those who join and
	/// saves. No key of the game's looks like it.
	/// </summary>
	internal const string StateKey = "<animation>";

	static readonly Sandbox.Diagnostics.ProfileScope ScopePose = new( "Doom3Animated.Pose" );

	ActorAnimator animator;
	IReadOnlyDictionary<string, string> sequences;
	readonly List<FrameCommand> commands = [];

	/// <summary>Its place among <c>num_anims</c>, and whether it was activated and isn't done.</summary>
	int index;
	bool isActivated;
	GameObject activator;

	/// <summary>Up to when the commands of its frames were run.</summary>
	int commandsTo;

	string skin = "";

	Doom3Entity Entity => Components.Get<Doom3Entity>( FindMode.EverythingInSelf );
	Doom3ScriptSystem Scripts => Doom3ScriptSystem.Get( Scene );
	SkinnedModelRenderer Renderer => Components.Get<SkinnedModelRenderer>( FindMode.EverythingInSelf );

	string Key( string name ) => Doom3EntityEvents.Value( Entity, name );
	int Whole( string name ) => (int)Doom3EntityEvents.LeadingNumber( Key( name ), true );

	protected override void OnStart()
	{
		if ( !SetUp() )
			return;
		if ( Entity.Keys?.ContainsKey( StateKey ) == true )
			return;
		Rest();
		if ( Doom3EntitySync.IsAuthority && Key( "wait" ) is { Length: > 0 } wait && Doom3EntityEvents.LeadingNumber( wait, false ) is >= 0 and var after )
			Scripts?.Post( Entity, after, Doom3PostedEvents.ActivateSelf );
	}

	bool SetUp()
	{
		if ( animator is not null )
			return true;
		if ( Entity?.Game is not { Decls: { } decls } game || Renderer is not { Model.IsError: false } renderer
			|| decls.Models.GetValueOrDefault( Key( "model" )?.ToLowerInvariant() ?? "" ) is not { } decl )
			return false;
		sequences = game.SequencesOf( decls.Resolve( decl ).Mesh );
		if ( sequences is null )
			return false;
		var clips = new List<ActorClip>();
		foreach ( var animation in decls.ResolveActor( decl ).Animations )
			if ( sequences.ContainsKey( animation.Path ) && game.AnimationLength( animation.Path ) is { Frames: > 0 } length )
				clips.Add( new ActorClip( animation, length.Frames, length.Rate, [] ) );
		animator = new ActorAnimator( clips, new Random() );
		renderer.PlaybackRate = 0;
		return true;
	}

	/// <summary>As it spawns. Every machine does this for itself.</summary>
	void Rest()
	{
		int looped = animator.Find( Key( "start_anim" ) );
		bool loops = looped > 0 && !Entity.StartHidden;
		int clip = loops ? looped : animator.Find( Key( Whole( "num_anims" ) > 0 ? "anim1" : "anim" ) );
		// One that rests is in a frame whose time never comes
		Playing = clip == 0 ? default : new ActorBlend { Clip = clip, Start = loops ? 0 : int.MaxValue, End = loops ? -1 : 0 };
		commandsTo = Scripts?.GameTime ?? 0;
		Scripts?.Animate( this );
	}

	ActorBlend Playing
	{
		get => animator.Channels[ActorAnimator.All].Newest;
		set => animator.Channels[ActorAnimator.All] = new ActorChannel { Newest = value };
	}

	// ---- On the host

	void IDoom3Activatable.Activate( GameObject by )
	{
		if ( !SetUp() )
			return;
		if ( Whole( "num_anims" ) > 0 )
		{
			PlayNext();
			activator = by;
			return;
		}
		if ( isActivated )
			return;
		(isActivated, activator) = (true, by);
		Doom3EntitySync.Hide( Entity, false );
		Play( Key( "anim" ), Cycles, 1 );
	}

	int Cycles => Key( "cycle" ) is { Length: > 0 } count ? (int)Doom3EntityEvents.LeadingNumber( count, true ) : 1;

	void PlayNext()
	{
		int count = Whole( "num_anims" );
		if ( index >= count )
		{
			Doom3EntitySync.Hide( Entity, true );
			if ( Whole( "remove" ) != 0 )
				Scripts?.Post( Entity, 0, Doom3PostedEvents.ImmediateRemove );
			else
				index = 0;
			return;
		}
		Doom3EntitySync.Hide( Entity, false );
		index++;
		Play( Key( $"anim{index}" ), index == count && Whole( "loop_last_anim" ) != 0 ? -1 : Cycles, index );
	}

	void Play( string name, int cycles, int place )
	{
		if ( Scripts is not { } scripts )
			return;
		int now = scripts.EventTime;
		int clip = animator.Find( name );
		if ( clip == 0 )
		{
			if ( !string.IsNullOrEmpty( name ) )
				Log.Warning( $"Doom 3: missing anim '{name}' on {Entity.EntityName}" );
			return;
		}
		int length = animator.Clips[clip - 1].Length * Math.Max( cycles, 1 );
		Playing = new ActorBlend { Clip = clip, Start = now, End = cycles < 0 ? -1 : now + length };
		commandsTo = now;
		// Its materials' time starts over with it (0x1005227f)
		Doom3ShaderParms.For( Entity )?.SetParm( 4, now * -0.001f );
		Send();
		scripts.Animate( this );
		if ( cycles >= 0 )
			scripts.Post( this, length * 0.001, Doom3PostedEvents.AnimationDone, place );
	}

	internal void Done( int place )
	{
		if ( place >= Whole( "num_anims" ) && Whole( "remove" ) != 0 )
		{
			Doom3EntitySync.Hide( Entity, true );
			Scripts?.Post( Entity, 0, Doom3PostedEvents.ImmediateRemove );
		}
		else if ( Whole( "auto_advance" ) != 0 )
			PlayNext();
		else
			isActivated = false;
		Entity.ActivateTargets( activator.IsValid() ? activator : null );
	}

	/// <summary>
	/// Stands at the end of <c>anim</c>, for a save that holds a script's setAnimation but not what played: those were made
	/// when the event itself played the animation once.
	/// </summary>
	internal void ShowEnd()
	{
		if ( Scripts is not { } scripts || !SetUp() || animator.Find( Key( "anim" ) ) is not (> 0 and var clip) )
			return;
		commandsTo = scripts.EventTime;
		Playing = new ActorBlend { Clip = clip, Start = commandsTo - animator.Clips[clip - 1].Length, End = commandsTo };
		Send();
		scripts.Animate( this );
	}

	void Send() => Doom3EntitySync.SetKey( Entity, StateKey, string.Create( CultureInfo.InvariantCulture, $"{Playing.Clip} {Playing.Start} {Playing.End} {skin}" ) );

	internal void SetSkin( string name )
	{
		if ( !SetUp() )
			return;
		skin = name;
		ApplySkin();
		Send();
	}

	void RunCommands( int now )
	{
		commands.Clear();
		animator.Commands( commandsTo, now, commands );
		commandsTo = now;
		foreach ( var command in commands )
		{
			if ( Doom3Entity.IsGone( GameObject ) )
				break;
			if ( command.Command == "skin" )
				SetSkin( command.Arguments.Count > 0 && !command.Arguments[0].Equals( "none", StringComparison.OrdinalIgnoreCase ) ? command.Arguments[0] : "" );
			else
				Doom3FrameCommands.Run( Entity, command );
		}
	}

	// ---- On every machine

	/// <summary>Takes what plays from the entity's key, which the host or a save has set.</summary>
	internal void Apply()
	{
		if ( Entity.Key( StateKey ) is not { Length: > 0 } text || !SetUp() )
			return;
		var parts = text.Split( ' ', 4 );
		if ( parts.Length < 4 || !int.TryParse( parts[0], out int clip ) || !int.TryParse( parts[1], out int start ) || !int.TryParse( parts[2], out int end ) )
			return;
		Playing = new ActorBlend { Clip = clip, Start = start, End = end };
		if ( skin != parts[3] )
		{
			skin = parts[3];
			ApplySkin();
		}
		Scripts?.Animate( this );
	}

	void ApplySkin()
	{
		if ( Renderer is not { } renderer )
			return;
		var group = DeclName.Normalize( skin );
		if ( group.StartsWith( "skins/" ) )
			group = group["skins/".Length..];
		renderer.MaterialGroup = group.Length == 0 ? null : group;
		Components.Get<Doom3ShaderParms>()?.SkinChanged();
	}

	bool IDoom3Animated.Animate( int time )
	{
		if ( !this.IsValid() || animator is null || Doom3Entity.IsGone( GameObject ) || animator.ClipOf( Playing ) is not { } clip )
			return false;
		bool rests = Playing.Start == int.MaxValue;
		if ( Doom3EntitySync.IsAuthority && !rests )
			RunCommands( time );
		// Without a scene model there's nothing to pose yet, as while it's hidden
		if ( Renderer is not { SceneModel: { } drawn } renderer || !drawn.IsValid() )
			return true;
		using var profile = ScopePose.Start();
		bool cycles = Playing.End < 0;
		var sequence = sequences[clip.Animation.Path];
		if ( renderer.Sequence.Name != sequence )
			renderer.Sequence.Name = sequence;
		renderer.Sequence.Looping = cycles;
		renderer.Sequence.Time = rests ? 0 : clip.FractionAt( time - Playing.Start, cycles ) * (clip.Frames - 1) / clip.Rate;
		return cycles || !rests && time <= Playing.End;
	}

	// ---- Saves

	internal const string SavedAs = "animated";

	string IDoom3Saved.StateName => SavedAs;

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		// Always written, so that a save without it is known for one from before there was this state (see ShowEnd)
		state.Value( "kept", true );
		index = state.Value( "index", index );
		isActivated = state.Value( "activated", isActivated );
		commandsTo = state.Value( "commandsTo", commandsTo );
		var by = state.Value( "activator", !activator.IsValid() ? null : activator.Components.Get<Doom3Entity>()?.EntityName ?? "" );
		if ( !state.IsReading )
			return;
		// Whoever has no entity's name is a player
		activator = by is null ? null : by.Length > 0 ? Scripts?.Find( by, GameObject )?.GameObject : Scripts?.LocalPlayer;
		Apply();
	}
}

/// <summary>What the frames of an animation do that's the same for everything that's animated (0x100cf861). On the host.</summary>
static class Doom3FrameCommands
{
	public static void Run( Doom3Entity entity, FrameCommand command )
	{
		var argument = command.Arguments.Count > 0 ? command.Arguments[0] : "";
		switch ( command.Command )
		{
			case "sound": PlaySound( entity, argument, 0 ); break;
			case "sound_voice": PlaySound( entity, argument, 1 ); break;
			case "sound_voice2": PlaySound( entity, argument, 2 ); break;
			case "sound_body": PlaySound( entity, argument, 3 ); break;
			case "sound_body2": PlaySound( entity, argument, 4 ); break;
			case "sound_body3": PlaySound( entity, argument, 5 ); break;
			case "sound_weapon": PlaySound( entity, argument, 6 ); break;
			case "sound_item": PlaySound( entity, argument, 7 ); break;
			case "sound_global": PlaySound( entity, argument, 0, SoundFlags.Global ); break;
			case "fx":
				Doom3Fx.StartFx( entity, argument );
				break;
			// Whoever it's named, activated by this one.
			case "trigger":
				Doom3Entity.Activate( entity.Scene, argument, entity.GameObject, triggerGuis: true, signal: true );
				break;
			// A function of the scripts, given this one as its argument; a method of its script object.
			case "call":
			case "object_call":
				Call( entity, argument, command.Command == "object_call" );
				break;
			case "event":
				CallEvent( entity, argument );
				break;
		}
	}

	static void Call( Doom3Entity entity, string name, bool isMethod )
	{
		if ( Doom3ScriptSystem.Get( entity.Scene ) is not { } scripts || scripts.RuntimeFor( entity ) is not { } runtime )
			return;
		var function = isMethod ? entity.Script.ObjectType?.FindMethod( name ) : runtime.Program.FindFunction( name );
		if ( function is null )
		{
			Log.Warning( $"Doom 3: Function '{name}' not found on entity '{entity.EntityName}' for a frame command" );
			return;
		}
		Scripting.ScriptValue[] arguments = !isMethod && function.Parameters.Length > 0 ? [Scripting.ScriptValue.FromEntity( entity.Script )] : [];
		runtime.Call( function, isMethod ? entity.Script : null, arguments, scripts.WorldOf( entity.GameObject ) );
	}

	static void CallEvent( Doom3Entity entity, string name )
	{
		if ( Doom3ScriptSystem.Get( entity.Scene )?.RuntimeFor( entity ) is not { } runtime || runtime.Program.FindEvent( name ) is not { Parameters.Length: 0 } found )
			return;
		var call = new Scripting.ScriptCall { Runtime = runtime, Event = found, Target = entity.Script };
		((Scripting.IScriptEventHandler)entity).TryCall( ref call );
	}

	/// <summary>A sound shader, or the one that a <c>snd_*</c> key of the entity's names.</summary>
	public static void PlaySound( Doom3Entity entity, string name, int channel, SoundFlags flags = SoundFlags.None )
	{
		if ( name.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( Doom3EntityEvents.Value( entity, name ) is not { Length: > 0 } shader )
				return;
			name = shader;
		}
		Doom3SoundEmitter.For( entity )?.StartShader( name, channel, flags );
	}
}
