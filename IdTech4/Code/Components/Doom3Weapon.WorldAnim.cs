using IdTech4.Formats;
using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// The world model (the one held in third person) plays what the weapon's script plays, on every machine.
/// </summary>
/// <remarks>
/// <para>The game (base gamex86.dll): playAnim and playCycle (0x100a2c30 / 0x100a2df0) start the animation on the view model,
/// then look the same name up on the world model's animator (0x100a2d65..0x100a2dcd) and, if it has one, start it there too on
/// the same channel, at the same game time and with the same blend; a name the world model lacks leaves it as it was
/// (CycleAnim 0x100d2540 does nothing for anim 0). Nothing else animates the world model: setting it up (0x100a0b90) binds it
/// to <c>joint_attach</c> and plays nothing. Its animations' frame commands run too (dhewm3: the plasma gun's
/// <c>plasma_fire</c> starts on both <c>player1_weapon</c> and <c>player1_weapon_worldmodel</c> on the same tic); the mount
/// leaves those out (see <see cref="WorldAnim"/>). Scripts turn its joints with <c>setJointAngle</c> (the chaingun's
/// <c>toob</c>, by <c>ang_y</c>).</para>
/// <para>Multiplayer in the game: a weapon's snapshot (WriteToSnapshot 0x100a2790) carries only its clip, its world model's
/// entity, one reload toggle bit and isFiring, plus reload and skin events (0x100a2900); every client runs every player's
/// weapon script itself from those (ReadFromSnapshot 0x100a27f0 sets <c>WEAPON_NETFIRING</c> and the Fire/Idle state), and
/// so animates their world models. Here only the owner runs the script (2a), so what it plays is synced instead:
/// <see cref="WorldAnim"/> for each animation started, <see cref="WorldSpin"/> for the barrels.</para>
/// </remarks>
public sealed partial class Doom3Weapon
{
	/// <summary>
	/// The animation the owner's script last played (or an NPC's shot), for every machine's world model: a count (so the
	/// same one played again is seen), the name the script asked for, the blend in milliseconds, whether it cycles, and
	/// whether the world model goes back to idle when it ends (NPCs, which have no script), as
	/// <c>count|name|blend|cycle|idle</c>. The name is looked up on the world model's declaration on each machine, as the
	/// game looks it up on the world model.
	/// </summary>
	[Sync] public string WorldAnim { get; set; }

	/// <summary>
	/// A spinning joint of the world model (<c>setJointAngle</c>), as <c>joint|axis</c> (axis 0 pitch, 1 yaw, 2 roll), and how
	/// fast it turns, in degrees a second, rounded to <see cref="SpinStep"/>: sent when the rate changes, not every frame, and
	/// turned on by each machine on its own clock. The angle itself isn't synced (each machine's barrels are at their own
	/// angle).
	/// </summary>
	[Sync] public string WorldSpinJoint { get; set; }

	/// <inheritdoc cref="WorldSpinJoint"/>
	[Sync] public float WorldSpin { get; set; }

	/// <summary>What the spin's rate is rounded to (degrees a second): the chaingun's top speed is 514.</summary>
	const float SpinStep = 15;

	int worldAnimSerial;

	/// <summary>The synced animation this machine last started on its world model.</summary>
	string worldAnimApplied;

	/// <summary>The spin's angle here, and on the owner the angle the script last set and the weapon frame it was set in.</summary>
	float spinAngle, spinLastAngle;
	int spinLastMs = -1;
	bool spunThisFrame;

	bool worldIdleAfter;

	/// <summary>
	/// The world model's sound frame commands for the animation playing on other players' copies, by when they're due
	/// (seconds from its start), and the next one due.
	/// </summary>
	List<(float At, string Shader, int Channel)> worldSounds;
	int worldSoundNext;
	double worldSoundStart;

	/// <summary>
	/// The sounds the owner's view model doesn't send to the others for the animation playing, because their copies of the
	/// world model play them (<see cref="PlaySound"/>).
	/// </summary>
	HashSet<string> worldSoundsReplaced;

	/// <summary>When <see cref="PredictRaise"/> started the raise here (-1 if it didn't), so the owner's raise, when it arrives, isn't started again.</summary>
	double raisePredictedAt = -1;

	/// <summary>How long after a predicted raise the owner's is taken to be the same one.</summary>
	const double RaisePredictionSeconds = 1;

	static readonly ProfileScope ScopeWorldAnim = new( "Doom3Weapon.WorldAnim" );

	Doom3WeaponWorldPose WorldPose => WorldModel.IsValid() ? WorldModel.GetComponent<Doom3WeaponWorldPose>() : null;

	/// <summary>The owner's script (or an NPC's shot) started an animation: synced, and started on this machine's world model.</summary>
	void WorldAnimStarted( string name, int blendMs, bool cycle, bool idleAfter = false )
	{
		WorldAnim = $"{++worldAnimSerial}|{name}|{blendMs}|{(cycle ? 1 : 0)}|{(idleAfter ? 1 : 0)}";
		StartWorldAnim( WorldAnim );
		worldSoundsReplaced = Holder is PlayerController ? WorldSoundShaders( name ) : null;
	}

	/// <summary>Start a synced animation on this machine's world model, if the world model has one by that name.</summary>
	void StartWorldAnim( string synced, bool withSounds = true )
	{
		worldAnimApplied = synced;
		worldSounds = null;
		if ( synced?.Split( '|' ) is not { Length: 5 } parts || WorldPose is not { } pose || pose.Renderer?.Model is not { } model )
			return;
		if ( FindWorldAnim( parts[1], model ) is not { } found )
			return;
		float blend = int.TryParse( parts[2], out int ms ) ? Math.Max( ms, 0 ) / 1000f : 0;
		pose.Play( found.Sequence, found.Seconds, parts[3] == "1", blend );
		worldIdleAfter = parts[4] == "1";
		// Its sound frame commands, on other players' copies (the owner hears the view model's, which are the same sounds).
		if ( withSounds && !RunsScript && Holder is PlayerController && WorldSoundCommands( found.Name, found.Rate ) is { Count: > 0 } sounds )
		{
			worldSounds = sounds;
			worldSoundNext = 0;
			worldSoundStart = Time.NowDouble;
		}
	}

	/// <summary>The world declaration's sound frame commands of one of its animations, by time.</summary>
	List<(float At, string Shader, int Channel)> WorldSoundCommands( string animation, float rate )
	{
		if ( Weapon is not { } weapon || Game?.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is not { } decl )
			return null;
		List<(float, string, int)> sounds = null;
		foreach ( var command in FrameCommandsOf( decl, animation ) )
		{
			if ( !command.Command.StartsWith( "sound", StringComparison.OrdinalIgnoreCase ) || command.Arguments.Count == 0 )
				continue;
			float at = rate > 0 ? (command.Frame - 1) / rate : 0;
			(sounds ??= []).Add( (at, SoundShader( string.Join( " ", command.Arguments ) ), Weapons.SoundChannel.FromCommand( command.Command )) );
		}
		return sounds;
	}

	/// <summary>
	/// The sounds any world model animation the name finds (the view's digit rule) starts: the ones the owner keeps to itself.
	/// Only the plasma gun's world model has any in Doom 3 and Resurrection of Evil (fire1, reload, noammo: the view model's
	/// own sounds again).
	/// </summary>
	HashSet<string> WorldSoundShaders( string name )
	{
		if ( string.IsNullOrEmpty( name ) || Weapon is not { } weapon || Game?.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is not { } decl )
			return null;
		HashSet<string> shaders = null;
		foreach ( var animation in Game.Decls.Resolve( decl ).Animations )
		{
			bool matches = char.IsAsciiDigit( name[^1] )
				? animation.Name.Equals( name, StringComparison.OrdinalIgnoreCase )
				: animation.Name.TrimEnd( "0123456789".ToCharArray() ).Equals( name, StringComparison.OrdinalIgnoreCase );
			if ( !matches )
				continue;
			foreach ( var command in FrameCommandsOf( decl, animation.Name ) )
			{
				if ( command.Command.StartsWith( "sound", StringComparison.OrdinalIgnoreCase ) && command.Arguments.Count > 0
					&& SoundShader( string.Join( " ", command.Arguments ) ) is { } shader )
					(shaders ??= new( StringComparer.OrdinalIgnoreCase )).Add( shader );
			}
		}
		return shaders;
	}

	/// <summary>Whether a sound the owner starts is one the others' world models play instead.</summary>
	bool WorldModelPlays( string shader ) => worldSoundsReplaced?.Contains( shader ) == true;

	/// <summary>
	/// The world model's sequence for an animation name and its length, as the game finds the name on the world model (the
	/// view model's rule, <see cref="FindAnim"/>: a name ending in a digit is that one alone, any other is it or it with
	/// digits, one chosen at random; the machinegun's "fire" is its world model's "fire1"). The model takes each animation
	/// file once, under the first name its declaration gives it (SkinnedModelLoader), so the sequence is the first name with
	/// the same file. Null if it has none.
	/// </summary>
	(string Sequence, float Seconds, string Name, float Rate)? FindWorldAnim( string name, Model model )
	{
		if ( string.IsNullOrEmpty( name ) || Weapon is not { } weapon || Game is not { } game
			|| game.Decls.Models.GetValueOrDefault( weapon.WorldModel ?? "" ) is not { } decl )
			return null;
		var animations = game.Decls.Resolve( decl ).Animations;
		var found = char.IsAsciiDigit( name[^1] )
			? animations.Where( x => x.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) ).ToArray()
			: animations.Where( x => x.Name.TrimEnd( "0123456789".ToCharArray() ).Equals( name, StringComparison.OrdinalIgnoreCase ) ).ToArray();
		found = found.Where( x => x.Paths.Count > 0 ).ToArray();
		if ( found.Length == 0 )
			return null;
		var chosen = found[System.Random.Shared.Next( found.Length )];
		var path = chosen.Paths[System.Random.Shared.Next( chosen.Paths.Count )];
		var names = model.AnimationNames;
		var sequence = animations.Where( x => x.Paths.Count > 0 && x.Paths[0] == path ).Select( x => x.Name ).FirstOrDefault( names.Contains );
		if ( sequence is null )
			return null;
		var (frames, rate) = game.AnimationLength( path );
		float seconds = rate > 0 && frames > 1 ? (frames - 1) / rate : 0;
		return (sequence, seconds, chosen.Name, rate);
	}

	/// <summary>
	/// The world model is posed by <see cref="Doom3WeaponWorldPose"/>: a player's from the mesh's bind pose until the script
	/// plays something its world model has (the game plays nothing on it when it's set up, 0x100a0b90; dhewm3 in third person
	/// draws the chaingun upright behind the hand while it's raised, `2d4\d3\raise_zoom.png`), anything else's from its idle,
	/// as it has no script. A body without the marine's holds keeps the idle too: how it's turned in the hand comes from that
	/// pose (HandTurn).
	/// </summary>
	void SetUpWorldPose( SkinnedModelRenderer renderer, string idle, bool fromBindPose )
	{
		var pose = renderer.GameObject.AddComponent<Doom3WeaponWorldPose>();
		pose.Renderer = renderer;
		renderer.PlaybackRate = 0;
		raisePredictedAt = -1;
		if ( fromBindPose )
		{
			pose.ShowBindPose();
			PredictRaise( pose, renderer.Model );
		}
		else if ( idle is not null && FindWorldAnim( "idle", renderer.Model ) is { } found )
			pose.Play( found.Sequence, found.Seconds, true, 0 );
		else if ( idle is not null )
			pose.Play( idle, 0, true, 0 );
		pose.Spin = default;
		// A new world model takes what's synced, without its sounds. A late joiner's weapon is disabled and holstered on its
		// way in (which marks what's synced as seen), so a check for "never seen" would leave a late joiner's copy in its bind
		// pose with the owner in idle (2d4 multiplayer run). On a weapon taken out again, what's synced is its lower, which no
		// world model has but the plasma gun's (its idle file): nothing changes until the new raise arrives.
		// The script's own machine starts it from its raise, as the game does.
		if ( !RunsScript && !string.IsNullOrEmpty( WorldAnim ) && raisePredictedAt < 0 )
			StartWorldAnim( WorldAnim, false );
	}

	/// <summary>
	/// On other machines, starts the world model's <c>raise</c> when the weapon is taken out, before the owner's arrives, for
	/// weapons whose raise can be predicted.
	/// </summary>
	/// <remarks>
	/// On other machines, a weapon just taken out still has what was synced last time it was out (its <c>putaway</c>), or
	/// nothing, until the owner's raise arrives, which took 130 to 280 ms on one machine (2026-12-13, host watching a client):
	/// the pistol, plasma gun, BFG and soul cube were drawn in their bind pose meanwhile. The game plays <c>raise</c> on the
	/// world model from the Raise state's first frame (dhewm3 doom3-mp-run, the server's records of a client: world_anim
	/// "raise" frame 1 with the weapon's Raise). The Raise of every base weapon script, the double-barrel's and the grabber's
	/// starts with <c>playAnim( ANIMCHANNEL_ALL, "raise" )</c> (the game's scripts), so it's started here at once for a world
	/// model that has it; one without (the chaingun) stays in its bind pose, as the game draws it. The artifact's Raise starts
	/// with other animations (<c>raise_petrified</c>, <c>passivetoone</c>...) that its world model hasn't, so it isn't
	/// predicted. World model raise animations are idle files with no frame commands (the weapon defs), so nothing is lost by
	/// not starting the owner's again.
	/// </remarks>
	void PredictRaise( Doom3WeaponWorldPose pose, Model model )
	{
		raisePredictedAt = -1;
		if ( RunsScript || Holder is not PlayerController || IsArtifact )
			return;
		var last = WorldAnim?.Split( '|' );
		bool raiseComing = string.IsNullOrEmpty( WorldAnim ) || last is { Length: 5 } && last[1] == "putaway";
		if ( !raiseComing || FindWorldAnim( "raise", model ) is not { } raise )
			return;
		pose.Play( raise.Sequence, raise.Seconds, false, 0 );
		worldAnimApplied = WorldAnim;
		raisePredictedAt = Time.NowDouble;
	}

	/// <summary>The world model let go of the script's animation when the weapon's put away.</summary>
	void ReleaseWorldAnim()
	{
		worldAnimApplied = WorldAnim;
		spinAngle = 0;
		spinLastMs = -1;
		if ( !IsProxy )
			WorldSpin = 0;
	}

	/// <summary>
	/// <c>setJointAngle</c> on the world model (the chaingun's barrels): turned here at once; the rate it turns at is worked out
	/// at the end of the weapon frame (<see cref="EndWorldSpinFrame"/>) and synced for the others.
	/// </summary>
	void SetWorldJointAngle( string joint, Vector3 angles )
	{
		if ( string.IsNullOrEmpty( joint ) )
			return;
		// Which of the angles turns it, as for the view model: pitch about its side, yaw about its up, roll about its forward.
		int axis = angles.z != 0 || angles.x == 0 && angles.y == 0 ? 2 : angles.y != 0 ? 1 : 0;
		float degrees = axis == 2 ? angles.z : axis == 1 ? angles.y : angles.x;
		var key = $"{joint}|{axis}";
		if ( WorldSpinJoint != key )
			WorldSpinJoint = key;
		spinAngle = degrees;
		spunThisFrame = true;
	}

	/// <summary>
	/// After each weapon frame on the owner: how fast the script turned the world model's joint this frame (none if it didn't
	/// turn it: the chaingun only calls it while its barrels turn), rounded, for the others.
	/// </summary>
	void EndWorldSpinFrame( int timeMs )
	{
		float rate = 0;
		if ( spunThisFrame && spinLastMs >= 0 && timeMs > spinLastMs )
			rate = (spinAngle - spinLastAngle) * 1000f / (timeMs - spinLastMs);
		if ( spunThisFrame )
		{
			spinLastAngle = spinAngle;
			spinLastMs = timeMs;
		}
		else
			spinLastMs = -1;
		spunThisFrame = false;
		// Sent when it has changed by more than two steps, or stopped: the weapon frames are 16 and 17 ms by turns and the
		// script's own clock goes with them, so the rate measured at full speed goes 480, 510, 480 (measured), which isn't
		// worth sending each frame.
		float rounded = MathF.Round( rate / SpinStep ) * SpinStep;
		if ( rounded != WorldSpin && (rounded == 0 || MathF.Abs( rounded - WorldSpin ) > 2 * SpinStep) )
			WorldSpin = rounded;
	}

	/// <summary>
	/// Each frame, every machine: a newly synced animation started, an NPC's shot back to idle once it's over, and the spin.
	/// The script's owner turns its own world model by the angle the script gives; the others by the synced rate.
	/// </summary>
	void UpdateWorldAnim()
	{
		if ( WorldPose is not { } pose )
			return;
		using var _ = ScopeWorldAnim.Start();
		if ( WorldAnim != worldAnimApplied )
		{
			// The owner's raise, already playing here since the world model was made (PredictRaise)
			if ( raisePredictedAt >= 0 && Time.NowDouble - raisePredictedAt < RaisePredictionSeconds && WorldAnim?.Split( '|' ) is { Length: 5 } next && next[1] == "raise" )
				worldAnimApplied = WorldAnim;
			else
				StartWorldAnim( WorldAnim );
			raisePredictedAt = -1;
		}
		while ( worldSounds is not null && worldSoundNext < worldSounds.Count && Time.NowDouble - worldSoundStart >= worldSounds[worldSoundNext].At )
		{
			var (_, shader, channel) = worldSounds[worldSoundNext++];
			StartSoundHere( shader, channel );
		}
		if ( worldIdleAfter && pose.IsDone && FindWorldAnim( "idle", pose.Renderer.Model ) is { } idle )
		{
			worldIdleAfter = false;
			pose.Play( idle.Sequence, idle.Seconds, true, 0 );
		}

		if ( string.IsNullOrEmpty( WorldSpinJoint ) || WorldSpinJoint.Split( '|' ) is not { Length: 2 } spin || !int.TryParse( spin[1], out int axisIndex ) )
		{
			pose.Spin = default;
			return;
		}
		if ( !RunsScript )
			spinAngle = (spinAngle + WorldSpin * Time.Delta) % 360;
		var axis = axisIndex == 0 ? Vector3.Right : axisIndex == 1 ? Vector3.Up : Vector3.Forward;
		pose.Spin = (spin[0], axis, spinAngle);
	}
}
