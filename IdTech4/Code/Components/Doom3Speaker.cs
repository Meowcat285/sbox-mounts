using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// A speaker (spawn class idSound, base gamex86.dll event table 0x101e39f0): plays its entity's <c>s_shader</c> through its
/// <see cref="Doom3SoundEmitter"/> on SND_CHANNEL_ANY, toggled by activation and the <c>On</c>/<c>Off</c> events, or again and
/// again with <c>wait</c> seconds (give or take <c>random</c>) between. What it plays when it spawns is the emitter's, as for
/// every entity (idEntity::Spawn). All of it runs on the host: its timer's random waits and its toggles are what the map's
/// scripts and triggers act on, so they're the host's, and each start reaches clients as the emitter's state. Hiding it changes
/// nothing (idSound has idEntity's Hide, which doesn't touch the sound); removing it stops the sound with the emitter.
/// </summary>
[Title( "Doom 3 Speaker" ), Category( "Doom 3" ), Icon( "speaker" )]
public sealed class Doom3Speaker : Component, IDoom3Activatable, IDoom3ScriptEvents, IDoom3Saved
{
	string IDoom3Saved.StateName => "speaker";

	void IDoom3Saved.KeepState( Doom3StateFields state ) => timerOn = state.Value( "timerOn", timerOn );

	/// <summary>Seconds between plays of a timer speaker; 0 for one that toggles.</summary>
	[Property] public float Wait { get; set; }

	/// <summary>How many seconds a timer's wait varies by, either way.</summary>
	[Property] public float Random { get; set; }

	bool timerOn;
	bool started;

	Doom3Entity Entity => Components.Get<Doom3Entity>();

	Doom3SoundEmitter Emitter => Doom3SoundEmitter.For( Entity );

	Doom3ScriptSystem Scripts => Doom3ScriptSystem.Get( Scene );

	/// <summary>
	/// idSound::Spawn (0x10096320): a timer speaker that doesn't wait for a trigger starts its timer (its first play was its
	/// spawn's). The map clamps <c>random</c> below <c>wait</c> as Spawn does.
	/// </summary>
	protected override void OnStart()
	{
		started = true;
		if ( Scene.IsEditor || !Doom3EntitySync.IsAuthority )
			return;
		if ( Wait > 0 && Emitter is { WaitsForTrigger: false } )
		{
			timerOn = true;
			PostTimer();
		}
	}

	/// <summary>The next timer play: wait + random × (a random number from -1 to 1), as PostEventSec at 0x100964c5.</summary>
	void PostTimer() => Scripts?.Post( this, Wait + Random * (System.Random.Shared.NextSingle() * 2 - 1), Doom3PostedEvents.Timer );

	/// <summary>The timer (0x10096660): plays, and goes again.</summary>
	internal void Timer()
	{
		if ( !timerOn )
			return;
		Play();
		PostTimer();
	}

	void Play() => Emitter?.StartShader( Emitter.SpawnShader, 0 );

	void StopTimer()
	{
		timerOn = false;
		Scripts?.CancelPosted( this, Doom3PostedEvents.Timer );
	}

	/// <summary>
	/// Activation (0x100964f0). A timer speaker turns its timer off if it's on, or on (playing at once) if it's off. Any other
	/// toggles: stops if its emitter plays, plays if not. That's the game's single-player rule (the emitter's playing flag,
	/// 0x10096624); its multiplayer branch asks the same of the time the sound started plus its length, which the mount's
	/// emitter keeps by game time either way. On the host.
	/// </summary>
	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || !started )
			return;
		if ( Wait > 0 )
		{
			if ( timerOn )
			{
				StopTimer();
				return;
			}
			timerOn = true;
			Play();
			PostTimer();
			return;
		}
		if ( Emitter is not { } emitter )
			return;
		if ( emitter.IsPlaying )
			emitter.Stop( 0 );
		else
			Play();
	}

	/// <summary>On (0x10096a30) starts a timer speaker's timer and plays; Off (0x10096260) stops the timer and the sound.</summary>
	bool IDoom3ScriptEvents.OnScriptEvent( ref ScriptCall call )
	{
		switch ( call.Name )
		{
			case "On":
				if ( Doom3EntitySync.IsAuthority )
				{
					// The game posts another timer without cancelling one that's pending (so a speaker turned on twice plays twice as
					// often); copied.
					if ( Wait > 0 )
					{
						timerOn = true;
						PostTimer();
					}
					Play();
				}
				return true;
			case "Off":
				if ( Doom3EntitySync.IsAuthority )
				{
					StopTimer();
					Emitter?.Stop( 0 );
				}
				return true;
		}
		return false;
	}
}
