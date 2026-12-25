using System.Text.Json.Nodes;
using IdTech4.Formats;
using IdTech4.Scripting;
using IdTech4.Sounds;

namespace IdTech4;

/// <summary>
/// An entity's sound emitter (the sound keys every entity parses, gamex86.dll 0x1001d2a0, and Doom3.exe's emitter): what plays on its eight slots, as
/// <see cref="SoundEmitterState"/> keeps it, and on each machine the engine's sounds that play that state. Made on first use,
/// or with the map for an entity whose <c>s_shader</c> plays when it spawns.
/// <para>
/// Who decides what plays (the sync rule): the host does every start, stop and fade (scripts, triggers, doors, movers,
/// lights, GUIs, speakers and their timers all run there), and <see cref="Doom3EntitySync"/> sends the emitter's whole state by
/// entity number when it changes, with the file it picked, so every machine plays the same file from the same game time. A
/// sound that ends needs nothing sent, as every machine works that out from the game time. What an entity plays when it spawns
/// (idEntity::Spawn starts <c>s_shader</c> unless <c>s_waitfortrigger</c>, gamex86.dll 0x10023fbd) every machine starts
/// itself, from its map's spawn time on the host (<see cref="Doom3Entity.SpawnTime"/>), with the file chosen by the entity's number: nothing can observe it before the host changes it,
/// and from then on the host's state replaces it. Clients that join are sent every emitter the host has changed.
/// </para>
/// <para>
/// Playing: only on machines with audio, only sounds within their max distance of the listener, started and stopped as the
/// listener moves, at the place in the file that the game time gives. That's to save time, not voices: the engine gives the 64
/// loudest sounds of a mixer a voice (MixingThread.cs), so near ones are heard either way, but the rest still cost their
/// updates (Mars City 2 without it: 260 sounds for 45, 0.2 to 0.3 ms more a frame on the main thread). Nothing plays in the
/// editor's scene when it isn't playing, and nothing acts before <see cref="OnStart"/>: the engine builds a mount map in a scene
/// of its own and saves it.
/// </para>
/// </summary>
[Title( "Doom 3 Sound Emitter" ), Category( "Doom 3" ), Icon( "volume_up" )]
public sealed class Doom3SoundEmitter : Component, IDoom3Animated, IDoom3Saved
{
	const float UnitsPerMeter = 39.37f;

	/// <summary>How much further than its max distance a sound keeps playing once it does, so that one at the edge doesn't start and stop every frame.</summary>
	const float KeepMargin = 128;

	/// <summary>How far from where the game time says a sound may drift before it's put back there, in seconds.</summary>
	const float SeekTolerance = 0.15f;

	/// <summary>
	/// What a sound that isn't placed gets on each speaker in Doom3.exe's own mixer (s_useOpenAL defaults to 0): its volume
	/// times s_globalFraction, 0.8 (0x4f7a05).
	/// </summary>
	const float GlobalFraction = 0.8f;

	/// <summary>
	/// Whether sounds out of earshot are left without an engine sound. Always on; kept internal so that a test can turn it
	/// off to measure what it saves. Nothing else sets it.
	/// </summary>
	internal static bool CullByDistance { get; set; } = true;

	/// <summary>Profiler scope for an emitter's update while something plays (under Doom3Scripts.Animate per frame).</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeAnimate = new( "Doom3SoundEmitter.Animate" );

	readonly SoundEmitterState state = new();

	/// <summary>The engine's sound for each slot that's heard here.</summary>
	readonly Dictionary<SoundSlot, Playback> playing = [];
	readonly List<SoundSlot> goneScratch = [];

	/// <summary>For tests: whether sounds may run ahead of a slow game time (see <see cref="UpdatePlayback"/>), and how many seeks were made.</summary>
	internal static bool LetSoundsRunAhead { get; set; } = true;
	internal static int Seeks { get; set; }

	sealed class Playback
	{
		public SoundHandle Handle;
		public string Sample;
		public bool Loop;
		public float Volume = -1;
		public float Length;
		public bool Unplaced;

		/// <summary>
		/// How far the engine's sound is let run ahead of the game time's offset (see <see cref="UpdatePlayback"/>), and the
		/// offset and real time it was last brought up to date at.
		/// </summary>
		public float Skew, LastOffset = -1;
		public double LastReal;
	}

	bool started, reportedFailure, warnedUnsynced;

	/// <summary>
	/// Updates left to skip while the listener is further than <see cref="FarMargin"/> units beyond everything it plays: at
	/// walking or running speed the listener can't cover that in <see cref="FarSkip"/> updates.
	/// </summary>
	int farUpdates;
	const int FarSkip = 7;
	const float FarMargin = 512;

	/// <summary>The host's state (on a client) or a save's has been read, so what the entity plays when it spawns isn't started here.</summary>
	bool given;

	/// <summary>What the entity plays when it spawns is waiting for its map's spawn time (on a client, the host's).</summary>
	bool spawnPending;

	/// <summary>Whether the host changed what plays since the map spawned, so that clients that join are sent it.</summary>
	internal bool Changed { get; private set; }

	/// <summary>A light was turned off while its sound played (idLight's flag at +0x3ec, gamex86.dll 0x1004e36b), so turning it on starts it again.</summary>
	internal bool SoundWasPlaying { get; set; }

	/// <summary>The mount whose sounds an emitter that isn't a map entity's plays, by its ident.</summary>
	[Property] public string Mount { get; set; }

	Doom3Entity Entity => Components.Get<Doom3Entity>();

	IdTech4Mount Game => Entity?.Game ?? Sandbox.Mounting.Directory.Get( Mount ?? "" ) as IdTech4Mount;

	Doom3ScriptSystem Scripts => Doom3ScriptSystem.Get( Scene );

	/// <summary>An entity's emitter, made if it hasn't one.</summary>
	public static Doom3SoundEmitter For( Doom3Entity entity )
	{
		if ( !entity.IsValid() )
			return null;
		return entity.Components.Get<Doom3SoundEmitter>() ?? entity.GameObject.AddComponent<Doom3SoundEmitter>();
	}

	/// <summary>What plays now, for <c>doom3_sounds</c>.</summary>
	public IReadOnlyList<SoundSlot> Slots => state.Slots;

	protected override void OnStart()
	{
		started = true;
		if ( Scene.IsEditor )
			return;
		if ( !given )
		{
			spawnPending = PrepareSpawned();
			TryStartSpawned();
		}
		Watch();
	}

	protected override void OnEnabled()
	{
		if ( started )
			Watch();
	}

	protected override void OnDisabled() => StopAll();

	protected override void OnDestroy() => StopAll();

	void Watch()
	{
		if ( started && (state.Slots.Count > 0 || spawnPending) && !Scene.IsEditor )
			Scripts?.Animate( this );
	}

	// ---- The entity's sound keys

	/// <summary>
	/// The entity's own sound parms from its <c>s_*</c> spawnArgs (gamex86.dll 0x1001d2a0): s_mindistance, s_maxdistance,
	/// s_volume, s_shakes, s_soundClass, and the flags s_omni, s_looping, s_occlusion (which sets the shader's no_occlusion bit),
	/// s_global and s_unclamped. Read each time, as SetKeyVal can change them.
	/// </summary>
	SoundParms EntityParms()
	{
		if ( Entity is not { } entity )
			return default;
		var flags = SoundFlags.None;
		if ( Flag( entity, "s_omni" ) ) flags |= SoundFlags.Omni;
		if ( Flag( entity, "s_looping" ) ) flags |= SoundFlags.Looping;
		if ( Flag( entity, "s_occlusion" ) ) flags |= SoundFlags.NoOcclusion;
		if ( Flag( entity, "s_global" ) ) flags |= SoundFlags.Global;
		if ( Flag( entity, "s_unclamped" ) ) flags |= SoundFlags.Unclamped;
		return new SoundParms( Number( entity, "s_mindistance" ), Number( entity, "s_maxdistance" ), Number( entity, "s_volume" ), Number( entity, "s_shakes" ), flags,
			(int)Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "s_soundClass" ), true ) );
	}

	static float Number( Doom3Entity entity, string key ) => Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, key ), false );

	static bool Flag( Doom3Entity entity, string key ) => Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, key ), true ) != 0;

	/// <summary>The <c>s_shader</c> spawnArg, or null.</summary>
	internal string SpawnShader => Entity is { } entity && Doom3EntityEvents.Value( entity, "s_shader" ) is { Length: > 0 } shader ? shader : null;

	/// <summary>The <c>s_waitfortrigger</c> spawnArg.</summary>
	internal bool WaitsForTrigger => Entity is { } entity && Flag( entity, "s_waitfortrigger" );

	/// <summary>
	/// Which of a shader's files plays: the entity's <c>s_diversity</c> if it's 0 or more (default -1), else a random number
	/// (gamex86.dll 0x10021844: the game's random number generator at 0x101f6b80). On the host; clients are sent the file.
	/// </summary>
	float Diversity()
	{
		if ( Entity is { } entity && Doom3EntityEvents.Value( entity, "s_diversity" ) is { } text )
		{
			float value = Doom3EntityEvents.LeadingNumber( text, false );
			if ( value >= 0 )
				return value;
		}
		return Random.Shared.NextSingle();
	}

	/// <summary>
	/// Whether the entity plays something when it spawns (see the class): its <c>s_shader</c>, unless it waits for a trigger,
	/// or it's a light that starts off (idLight::Spawn turns <c>start_off</c> lights off at once, 0x1004f856, which stops the
	/// sound and has On start it again).
	/// </summary>
	bool PrepareSpawned()
	{
		if ( Entity is not { } entity || SpawnShader is null || WaitsForTrigger || Game is null )
			return false;
		if ( entity.SpawnClass == "idLight" && Flag( entity, "start_off" ) )
		{
			SoundWasPlaying = true;
			return false;
		}
		return true;
	}

	/// <summary>
	/// Starts what the entity plays when it spawns, from its map's spawn time (<see cref="Doom3Entity.SpawnTime"/>, the host's
	/// on every machine), once that's known; an entity in no map starts it now, here.
	/// </summary>
	void TryStartSpawned()
	{
		if ( !spawnPending || given || Scripts is not { } scripts )
			return;
		int time;
		if ( scripts.WorldOf( GameObject ) is { } world )
		{
			if ( world.SpawnTime is not { } spawned )
				return;
			time = spawned;
		}
		else
			time = scripts.EventTime;
		spawnPending = false;
		StartSpawned( time );
	}

	void StartSpawned( int time )
	{
		if ( Entity is not { } entity || SpawnShader is not { } name || Game is not { } mount )
			return;
		float diversity;
		if ( Doom3EntityEvents.Value( entity, "s_diversity" ) is { } text && Doom3EntityEvents.LeadingNumber( text, false ) >= 0 )
			diversity = Doom3EntityEvents.LeadingNumber( text, false );
		else
		{
			// The same on every machine: from the entity's number, which is the same everywhere.
			uint hash = (uint)(entity.Number < 0 ? GameObject.Id.GetHashCode() : entity.Number) * 2654435761u;
			diversity = (hash >> 8) / (float)(1 << 24);
		}
		state.StartSpawned( mount.FindSoundShader( name ), diversity, EntityParms(), time, mount.SoundLength );
	}

	// ---- What the host does

	int Now => Scripts?.EventTime ?? 0;

	/// <summary>
	/// What startSoundShader and every other entity sound go through (gamex86.dll 0x10021770): starts a shader on a channel and gives its length in milliseconds,
	/// 0 if nothing started. On the host.
	/// </summary>
	public int StartShader( string name, int channel, SoundFlags flags = SoundFlags.None, float? diversity = null )
	{
		if ( !Doom3EntitySync.IsAuthority || Game is not { } mount || mount.FindSoundShader( name ) is not { } shader )
			return 0;
		int length = state.Start( shader, channel, diversity ?? Diversity(), EntityParms(), flags, Now, mount.SoundLength );
		Publish();
		return length;
	}

	/// <summary>
	/// What startSound goes through (gamex86.dll 0x100243e0): the shader a <c>snd_*</c> spawnArg names (the map's key, else the entity
	/// def's), or nothing and 0 when there's none.
	/// </summary>
	public int StartKey( string key, int channel )
	{
		if ( Entity is not { } entity || Doom3EntityEvents.Value( entity, key ) is not { Length: > 0 } shader )
			return 0;
		return StartShader( shader, channel );
	}

	/// <summary>StopSound (Doom3.exe 0x4ee530): a channel, or everything for 0. On the host.</summary>
	public void Stop( int channel )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		if ( state.Stop( channel ) )
			Publish();
	}

	/// <summary>FadeSound (Doom3.exe 0x4ee620): see <see cref="SoundEmitterState.Fade"/>. On the host.</summary>
	public void Fade( int channel, float to, float seconds )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		if ( state.Fade( channel, to, seconds, Now ) )
			Publish();
	}

	/// <summary>
	/// The amplitude of what plays, which materials and lights read as <c>sound</c> (Doom3.exe 0x4eec80, worked out at
	/// 0x4f51f0): with nothing playing, 0; otherwise the 512 samples at 44.1 kHz around where each slot is in its file (from
	/// the file's precomputed peaks), added over the slots without their volume or distance, and their peak to peak range
	/// over full scale (32767) made atan( range ) / (π / 4). A <c>no_flicker</c> slot counts as full range. Worked out from
	/// the file's samples by game time, so it's the same on every machine and for sounds out of earshot. The slots' ranges
	/// are added rather than their waveforms, which is the same for one slot. A file not decoded yet counts as silent.
	/// </summary>
	public float Amplitude( int time )
	{
		if ( Game is not { } mount )
			return 0;
		float range = 0;
		bool any = false;
		foreach ( var slot in state.Slots )
		{
			if ( slot.PlayingAt( time ) is not { } at )
				continue;
			any = true;
			if ( (slot.Parms.Flags & SoundFlags.NoFlicker) != 0 )
			{
				range += 2;
				continue;
			}
			range += mount.SoundRange( at.Sample, at.Offset );
		}
		return any ? MathF.Atan( range ) / (MathF.PI / 4) : 0;
	}

	/// <summary>Whether anything plays (the emitter's flag at +0x40, Doom3.exe 0x4edbf0), by game time.</summary>
	public bool IsPlaying => state.IsPlaying( Scripts?.GameTime ?? 0 );

	/// <summary>The host changed what plays: clients are sent it, and it's played here.</summary>
	void Publish()
	{
		Changed = true;
		Doom3EntitySync.Get( Scene )?.SoundChanged( this );
		// Only map entities have the number the sync goes by. Every caller today reaches an emitter through a map entity's
		// Doom3Entity (only the map loader makes those; a GUI with no entity keeps its own broadcast), so this is for a
		// Doom3Entity put in a scene by hand: say so rather than play for the host alone without a word.
		if ( Networking.IsActive && Entity is not { Number: >= 0 } && !warnedUnsynced )
		{
			warnedUnsynced = true;
			Log.Warning( $"Doom 3: {GameObject.Name}'s sounds play on the host only: it isn't a map entity, which is what clients are sent sounds by" );
		}
		// Nothing plays before it starts (a map's build scene); then it plays what it has.
		if ( !started )
			return;
		Watch();
		Animate( Scripts?.GameTime ?? 0 );
	}

	// ---- Script events that every entity answers (idEntity's table, gamex86.dll 0x101e2510)

	/// <summary>The sound events of every entity. The emitter is made by the first start (fadeSound and stopSound need none).</summary>
	internal static bool TryCall( Doom3Entity entity, ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// 0x10022c20: the shader by name (made if missing) started on the channel, flags 0, not broadcast; the length in
			// seconds (ms times 0.001).
			case "startSoundShader":
				c.Return( For( entity ).StartShader( c.String( 0 ), (int)c.Float( 1 ) ) * 0.001f );
				return true;
			// 0x10025270: StartSound( key, channel, 0, netSync ), the length in seconds; 0 when the key isn't there.
			case "startSound":
			{
				var key = c.String( 0 );
				c.Return( Doom3EntityEvents.Value( entity, key ) is { Length: > 0 } ? For( entity ).StartKey( key, (int)c.Float( 1 ) ) * 0.001f : 0f );
				return true;
			}
			// 0x10022c70 → 0x100218f0: the emitter's StopSound, if it has one.
			case "stopSound":
				entity.Components.Get<Doom3SoundEmitter>()?.Stop( (int)c.Float( 0 ) );
				return true;
			// 0x1001ca80: the emitter's FadeSound( channel, to, over ), if it has one.
			case "fadeSound":
				entity.Components.Get<Doom3SoundEmitter>()?.Fade( (int)c.Float( 0 ), c.Float( 1 ), c.Float( 2 ) );
				return true;
			// 0x10141410: only loads the shader.
			case "cacheSoundShader":
				return true;
		}
		return false;
	}

	// ---- Playing it here

	/// <summary>Each update while something plays: drops what ended and plays what's within earshot. Gives whether anything plays.</summary>
	public bool Animate( int time )
	{
		if ( !this.IsValid() || !Active || Scene.IsEditor )
		{
			StopAll();
			return false;
		}
		using var profile = ScopeAnimate.Start();
		TryStartSpawned();
		state.Expire( time );
		// Far from the listener with nothing heard, it only has to notice the listener coming near, every few updates.
		if ( farUpdates > 0 && playing.Count == 0 )
		{
			farUpdates--;
			return state.Slots.Count > 0 || spawnPending;
		}
		try
		{
			UpdatePlayback( time );
			if ( playing.Count == 0 && CullByDistance && Scene.Camera.IsValid() && state.Slots.Count > 0 )
			{
				// A loop, not Max with a lambda: no enumerator boxed every frame.
				float reach = 0;
				foreach ( var x in state.Slots )
					reach = Math.Max( reach, (x.Parms.Flags & SoundFlags.Global) != 0 ? float.MaxValue : x.Parms.MaxDistance * UnitsPerMeter );
				if ( Scene.Camera.WorldPosition.Distance( WorldPosition ) > reach + FarMargin )
					farUpdates = FarSkip;
			}
		}
		catch ( Exception ex )
		{
			// The state goes on (and stays in step with the host) even if the engine's sound fails here.
			if ( !reportedFailure )
				Log.Warning( $"Doom 3: playing {Entity?.EntityName ?? GameObject.Name}'s sounds failed: {ex.Message}" );
			reportedFailure = true;
		}
		return state.Slots.Count > 0 || spawnPending;
	}

	void UpdatePlayback( int time )
	{
		// Slots that went (stopped, replaced, ended) take their sounds with them.
		if ( playing.Count > 0 )
		{
			// Into a reused list, not Where/ToArray: this runs every frame while anything is heard.
			goneScratch.Clear();
			foreach ( var slot in playing.Keys )
			{
				if ( !state.Slots.Contains( slot ) )
					goneScratch.Add( slot );
			}
			foreach ( var gone in goneScratch )
			{
				playing[gone].Handle?.Stop();
				playing.Remove( gone );
			}
			goneScratch.Clear();
		}
		if ( Application.IsDedicatedServer || Game is not { } mount )
			return;
		var listener = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : (Vector3?)null;
		var position = WorldPosition;
		float shaken = 0;
		foreach ( var slot in state.Slots )
		{
			playing.TryGetValue( slot, out var p );
			var at = slot.PlayingAt( time );
			bool global = (slot.Parms.Flags & SoundFlags.Global) != 0;
			float range = slot.Parms.MaxDistance * UnitsPerMeter + (p?.Handle is not null ? KeepMargin : 0);
			bool heard = at is not null && listener is { } ear && (global || !CullByDistance || ear.Distance( position ) < range);
			if ( !heard )
			{
				if ( p is not null )
				{
					p.Handle?.Stop();
					playing.Remove( slot );
				}
				continue;
			}
			var (sample, loop, offset) = at.Value;
			if ( slot.Parms.Shakes > 0 )
				shaken += mount.SoundRange( sample, offset ) * Shaking( slot.Parms, global ? 0 : listener.Value.Distance( position ) / UnitsPerMeter );
			if ( p is not null && (p.Sample != sample || p.Loop != loop) )
			{
				p.Handle?.Stop();
				playing.Remove( slot );
				p = null;
			}
			if ( p is not null && p.Handle is { IsValid: false } )
			{
				// One that doesn't loop ended a little before the game time says (or as far before as it ran ahead, see Skew): let it be.
				if ( !loop && p.Length - offset - p.Skew < 0.25f )
					continue;
				playing.Remove( slot );
				p = null;
			}
			if ( p is null )
			{
				p = new Playback { Sample = sample, Loop = loop, Unplaced = IsUnplaced( mount, slot, sample ), Handle = Play( mount, slot, sample, loop, offset ) };
				p.Length = (sample == slot.Sample ? slot.Length : slot.LoopLength) * 0.001f;
				playing[slot] = p;
			}
			if ( p.Handle is not { IsValid: true } handle )
				continue;
			float volume = Volume( slot, time, p.Unplaced );
			if ( MathF.Abs( volume - p.Volume ) > 1e-4f )
			{
				handle.Volume = volume;
				p.Volume = volume;
			}
			// Kept where the game time says: the engine's sound may not have been ready for a seek when it was made, and a
			// client's game clock steps to the host's. But game time runs slower than real time while the host is too slow
			// for its physics (Doom3ScriptSystem's droppedTime: 40% of it at 10 frames a second, on its clients too), and the
			// engine's sound plays at real speed, so it runs ahead by the difference; pulled back for that, every sound would be
			// sought back four times a second. What runs ahead smoothly is let be (Skew); a jump is still followed.
			double real = RealTime.NowDouble;
			if ( p.LastOffset >= 0 )
			{
				float gameStep = offset - p.LastOffset;
				if ( loop && p.Length > 0 && gameStep < -p.Length * 0.5f )
					gameStep += p.Length;
				// Real time less game time since the last seek, while game time goes on (not back) and updates come often enough.
				float realStep = (float)(real - p.LastReal);
				if ( gameStep >= 0 && realStep < 0.5f )
					p.Skew = MathF.Max( 0, p.Skew + realStep - gameStep );
			}
			(p.LastOffset, p.LastReal) = (offset, real);
			float expected = offset + p.Skew;
			if ( loop && p.Length > 0 )
				expected %= p.Length;
			float drift = MathF.Abs( handle.Time - expected );
			if ( loop && p.Length > 0 )
				drift = MathF.Min( drift, p.Length - drift );
			if ( !LetSoundsRunAhead )
				drift = loop && p.Length > 0 ? MathF.Min( MathF.Abs( handle.Time - offset ), p.Length - MathF.Abs( handle.Time - offset ) ) : MathF.Abs( handle.Time - offset );
			if ( drift > SeekTolerance )
			{
				handle.Time = offset;
				p.Skew = 0;
				Seeks++;
			}
		}
		// Only in a Doom 3 map: elsewhere anybody could shake everybody's view with something from the spawn menu, over and over.
		if ( shaken > 0 && Scripts is { HasWorld: true } )
			Doom3ViewKick.Shake( Scene, MathF.Atan( shaken ) / (MathF.PI / 4) );
	}

	/// <summary>
	/// How much of a sound shakes the view of who hears it from so far, in meters (Doom3.exe 0x4f51f0 as the sound world's
	/// 0x4f6660 calls it): its <c>shakes</c> times its volume without a fade, full up to its least distance and falling to
	/// nothing at its greatest, by the square (<c>s_quadraticFalloff</c>, on by default).
	/// </summary>
	static float Shaking( SoundParms parms, float distance )
	{
		float falloff = distance <= parms.MinDistance ? 1 : 1 - (distance - parms.MinDistance) / (parms.MaxDistance - parms.MinDistance);
		return falloff <= 0 ? 0 : parms.Shakes * SoundEmitterState.Gain( parms.Volume ) * falloff * falloff;
	}

	/// <summary>
	/// A slot's volume as a scale: its decibels (volume and fade) made a scale as Doom3.exe does, times s_globalFraction for
	/// a sound that isn't placed, clamped to full scale unless it's unclamped (s_clipVolumes, on by default, 0x4f7a84).
	/// Distance is the engine's, by the falloff curve the sound was given.
	/// </summary>
	static float Volume( SoundSlot slot, int time, bool unplaced )
	{
		float volume = SoundEmitterState.Gain( slot.VolumeAt( time ) );
		if ( unplaced )
			volume *= GlobalFraction;
		if ( (slot.Parms.Flags & SoundFlags.Unclamped) == 0 )
			volume = MathF.Min( volume, 1 );
		return volume;
	}

	/// <summary>Global and omnidirectional sounds aren't placed, nor are stereo files (Doom3.exe 0x4f706b).</summary>
	static bool IsUnplaced( IdTech4Mount mount, SoundSlot slot, string sample ) =>
		(slot.Parms.Flags & (SoundFlags.Global | SoundFlags.Omni)) != 0 || mount.SoundChannels( sample ) == 2;

	SoundHandle Play( IdTech4Mount mount, SoundSlot slot, string sample, bool loop, float offset )
	{
		if ( mount.SoundFileFor( sample, loop ) is not { } file )
			return null;
		var handle = Sound.PlayFile( file, 0 );
		if ( !handle.IsValid() )
			return null;
		bool global = (slot.Parms.Flags & SoundFlags.Global) != 0;
		handle.Name = slot.Shader;
		handle.Position = WorldPosition;
		handle.Parent = GameObject;
		handle.FollowParent = true;
		handle.DistanceAttenuation = !global;
		handle.Distance = MathF.Max( slot.Parms.MaxDistance, 0.01f ) * UnitsPerMeter;
		handle.Falloff = Falloff( slot.Parms.MinDistance, slot.Parms.MaxDistance );
		handle.FalloffMode = SoundFalloffMode.Curve;
		handle.SpacialBlend = IsUnplaced( mount, slot, sample ) ? 0 : 1;
		// The game's occlusion is distance through the map's portals (closed doors add s_doorDistanceAdd), which the mount
		// doesn't have; the engine's ray-traced occlusion would muffle the many speakers placed inside walls. Its reverb is
		// EAX, off by default (s_useEAXReverb 0).
		handle.OcclusionEnabled = false;
		handle.ReverbEnabled = false;
		// As SoundShaderLoader's. It would also run the sound faster or slower than the game's clock, which it's kept to.
		handle.DopplerScale = 0;
		handle.Time = offset;
		return handle;
	}

	static readonly Dictionary<int, Curve> falloffs = [];

	/// <summary>
	/// The game's attenuation (<see cref="SoundEmitterState.Attenuation"/>) as the engine's falloff curve, which goes from the
	/// sound (0) to its max distance (1): full up to the min distance, then (1 - t)² over what's left, which a cubic segment
	/// with slopes -2/(1 - m) and 0 at its ends gives exactly.
	/// </summary>
	internal static Curve Falloff( float min, float max )
	{
		float m = max > 0 ? Math.Clamp( min / max, 0, 1 ) : 0;
		int key = (int)MathF.Round( m * 10000 );
		// Sound events are made by the mount's loaders, which may not run on the main thread.
		lock ( falloffs )
			return falloffs.TryGetValue( key, out var cached ) ? cached : falloffs[key] = MakeFalloff( m );
	}

	static Curve MakeFalloff( float m )
	{
		Curve curve;
		if ( m >= 0.9999f )
			curve = new Curve( new Curve.Frame( 0, 1, 0, 0 ), new Curve.Frame( 0.9999f, 1, 0, 0 ), new Curve.Frame( 1, 0, 0, 0 ) );
		else if ( m <= 0 )
			curve = new Curve( new Curve.Frame( 0, 1, 0, -2 ), new Curve.Frame( 1, 0, 0, 0 ) );
		else
			curve = new Curve( new Curve.Frame( 0, 1, 0, 0 ), new Curve.Frame( m, 1, 0, -2 / (1 - m) ), new Curve.Frame( 1, 0, 0, 0 ) );
		return curve;
	}

	void StopAll()
	{
		foreach ( var p in playing.Values )
			p.Handle?.Stop();
		playing.Clear();
	}

	// ---- Sync

	/// <summary>
	/// Its state for clients: per slot its channel, shader, file, start, whether it loops, its parms, its fade and whether it was
	/// a spawn's. What plays and how long is worked out from the shader and the file.
	/// </summary>
	internal void Write( ref ByteStream stream )
	{
		stream.Write( (byte)state.Slots.Count );
		foreach ( var slot in state.Slots )
		{
			stream.Write( slot.Channel );
			stream.Write( slot.Shader ?? "" );
			stream.Write( slot.File );
			stream.Write( slot.Start );
			stream.Write( (byte)((slot.Looping ? 1 : 0) | (slot.Spawned ? 2 : 0)) );
			stream.Write( slot.Parms.MinDistance );
			stream.Write( slot.Parms.MaxDistance );
			stream.Write( slot.Parms.Volume );
			stream.Write( slot.Parms.Shakes );
			stream.Write( (int)slot.Parms.Flags );
			stream.Write( slot.Parms.SoundClass );
			stream.Write( slot.FadeFrom );
			stream.Write( slot.FadeTo );
			stream.Write( slot.FadeStart );
			stream.Write( slot.FadeEnd );
		}
	}

	/// <summary>On a client: the host's state, which replaces what plays here (see <see cref="Write"/>).</summary>
	internal void Read( ref ByteStream stream )
	{
		given = true;
		spawnPending = false;
		var mount = Game;
		// The slots it had are kept for those the host still has: what plays here is keyed by the slot (UpdatePlayback), so
		// new slot objects for unchanged sounds would start every one of them again whenever the host changed any channel.
		previousSlots.Clear();
		previousSlots.AddRange( state.Slots );
		state.Slots.Clear();
		int count = stream.Read<byte>();
		for ( int i = 0; i < count; i++ )
		{
			int channel = stream.Read<int>();
			string shaderName = stream.Read<string>();
			int fileIndex = stream.Read<int>();
			int start = stream.Read<int>();
			var slot = TakePrevious( channel, shaderName, fileIndex, start );
			bool kept = slot is not null;
			slot ??= new SoundSlot { Channel = channel, Shader = shaderName, File = fileIndex, Start = start };
			byte bits = stream.Read<byte>();
			slot.Looping = (bits & 1) != 0;
			slot.Spawned = (bits & 2) != 0;
			slot.Parms = new SoundParms( stream.Read<float>(), stream.Read<float>(), stream.Read<float>(), stream.Read<float>(), (SoundFlags)stream.Read<int>(), stream.Read<int>() );
			slot.FadeFrom = stream.Read<float>();
			slot.FadeTo = stream.Read<float>();
			slot.FadeStart = stream.Read<int>();
			slot.FadeEnd = stream.Read<int>();
			if ( !kept )
				FindSamples( mount, slot );
			state.Slots.Add( slot );
		}
		previousSlots.Clear();
		Changed = true;
		if ( started )
		{
			Watch();
			Animate( Scripts?.GameTime ?? 0 );
		}
	}

	/// <summary>Works out what a slot plays and for how long from its shader and file. Gives false if the mount hasn't got them.</summary>
	static bool FindSamples( IdTech4Mount mount, SoundSlot slot )
	{
		if ( mount?.FindSoundShader( slot.Shader ) is not { } shader || slot.File < 0 || slot.File >= shader.Files.Count )
			return false;
		var file = shader.Files[slot.File];
		slot.Sample = slot.File < shader.Leadins.Count && shader.Leadins[slot.File] is { } leadin ? leadin : file;
		slot.LoopSample = slot.Sample != file ? file : null;
		slot.Length = mount.SoundLength( slot.Sample );
		slot.LoopLength = slot.LoopSample is not null ? mount.SoundLength( file ) : 0;
		slot.LeadinVolume = shader.LeadinVolume;
		return true;
	}

	/// <summary>The slots it had before a <see cref="Read"/>, while it reads; kept to reuse the list.</summary>
	readonly List<SoundSlot> previousSlots = [];

	/// <summary>
	/// The slot it had for the same sound (channel, shader, file and start), taken out of <see cref="previousSlots"/> so that
	/// two alike (two starts on channel 0 in the same frame) each keep one.
	/// </summary>
	SoundSlot TakePrevious( int channel, string shader, int file, int start )
	{
		for ( int i = 0; i < previousSlots.Count; i++ )
		{
			var slot = previousSlots[i];
			if ( slot.Channel == channel && slot.File == file && slot.Start == start && string.Equals( slot.Shader ?? "", shader, StringComparison.Ordinal ) )
			{
				previousSlots.RemoveAt( i );
				return slot;
			}
		}
		return null;
	}

	// ---- Saves

	internal const string SavedAs = "sound";
	string IDoom3Saved.StateName => SavedAs;

	/// <summary>
	/// Once something has started, stopped or faded a sound, all that plays (nothing is written as an empty list, so that
	/// what started as the map did is stopped). A sound goes on from where the game clock has it, as it does for a client
	/// that joins. So does the original with its own mixer, the default: Doom3.exe adds the difference of the two clocks to
	/// each sound's start and fade (0x4f6e74) and reads the file from there (0x4f7246, 0x4f791f; from reading it, not
	/// run). dhewm3, which always plays through OpenAL, starts the file over.
	/// </summary>
	void IDoom3Saved.KeepState( Doom3StateFields fields )
	{
		SoundWasPlaying = fields.Value( "wasPlaying", SoundWasPlaying );
		var saved = fields.List( "slots", Changed ? state.Slots : null, WriteSlot, ReadSlot );
		if ( !fields.IsReading || saved is null )
			return;
		given = true;
		spawnPending = false;
		state.Slots.Clear();
		state.Slots.AddRange( saved );
		Publish();
	}

	static JsonNode WriteSlot( SoundSlot slot )
	{
		var json = new JsonObject { ["shader"] = slot.Shader, ["start"] = slot.Start };
		if ( slot.Channel != 0 )
			json["channel"] = slot.Channel;
		if ( slot.File != 0 )
			json["file"] = slot.File;
		if ( slot.Looping )
			json["loops"] = true;
		if ( slot.Spawned )
			json["spawned"] = true;
		var p = slot.Parms;
		json["parms"] = new JsonArray( p.MinDistance, p.MaxDistance, p.Volume, p.Shakes, (int)p.Flags, p.SoundClass );
		if ( slot.FadeEnd != 0 || slot.FadeTo != 0 )
			json["fade"] = new JsonArray( slot.FadeFrom, slot.FadeTo, slot.FadeStart, slot.FadeEnd );
		return json;
	}

	SoundSlot ReadSlot( JsonNode json )
	{
		var p = json["parms"];
		var slot = new SoundSlot
		{
			Shader = (string)json["shader"],
			Start = (int)json["start"],
			Channel = (int?)json["channel"] ?? 0,
			File = (int?)json["file"] ?? 0,
			Looping = (bool?)json["loops"] ?? false,
			Spawned = (bool?)json["spawned"] ?? false,
			Parms = new SoundParms( (float)p[0], (float)p[1], (float)p[2], (float)p[3], (SoundFlags)(int)p[4], (int)p[5] ),
		};
		if ( json["fade"] is { } fade )
			(slot.FadeFrom, slot.FadeTo, slot.FadeStart, slot.FadeEnd) = ((float)fade[0], (float)fade[1], (int)fade[2], (int)fade[3]);
		if ( !FindSamples( Game, slot ) )
			throw new InvalidOperationException( $"there's no sound {slot.Shader} with a file {slot.File}" );
		return slot;
	}

	// ---- Console

	[ConCmd( "doom3_sounds", Help = "List what Doom 3 entities' sound emitters play: entity, channel, shader, file, volume, offset, looping, heard here" )]
	static void PrintSounds()
	{
		if ( Sandbox.Game.ActiveScene is not { } scene )
			return;
		int time = Doom3ScriptSystem.Get( scene )?.GameTime ?? 0;
		int count = 0;
		foreach ( var emitter in scene.GetAllComponents<Doom3SoundEmitter>().OrderBy( x => x.Entity?.Number ?? -1 ) )
		{
			foreach ( var slot in emitter.state.Slots )
			{
				if ( slot.IsOver( time ) )
					continue;
				var at = slot.PlayingAt( time );
				var entity = emitter.Entity;
				emitter.playing.TryGetValue( slot, out var p );
				Log.Info( $"{entity?.Number ?? -1,5} {entity?.EntityName ?? emitter.GameObject.Name,-28} ch {slot.Channel} {slot.Shader} [{slot.File}] {at?.Sample ?? slot.Sample} " +
					$"{slot.VolumeAt( time ):0.##} dB offset {(at?.Offset ?? 0):0.000} s{(slot.Looping ? " looping" : "")}{(slot.Spawned ? " spawned" : "")}{(p?.Handle is { IsValid: true } ? " heard" : "")}" );
				count++;
			}
		}
		Log.Info( $"{count} sounds playing at game time {time} ms" );
	}
}
