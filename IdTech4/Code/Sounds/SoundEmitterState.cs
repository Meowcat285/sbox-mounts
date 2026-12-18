using IdTech4.Formats;

namespace IdTech4.Sounds;

/// <summary>
/// A sound playing on one of an emitter's slots: which shader and which of its files, from when (game time in
/// milliseconds), how loud, how far it carries, and its fade. Enough for any machine to play it at the right place in the
/// file at any time.
/// </summary>
public sealed class SoundSlot
{
	/// <summary>The channel it was started on; 0 (SND_CHANNEL_ANY) for one that no other start replaces.</summary>
	public int Channel { get; set; }
	public string Shader { get; set; }

	/// <summary>Which of the shader's files was picked.</summary>
	public int File { get; set; }

	/// <summary>What plays first: the file, or its lead-in if it has one.</summary>
	public string Sample { get; set; }

	/// <summary>The file that loops after a lead-in, or null.</summary>
	public string LoopSample { get; set; }

	/// <summary>The game time it's heard from, in milliseconds.</summary>
	public int Start { get; set; }

	/// <summary>How long <see cref="Sample"/> plays, in milliseconds: what the script that started it was told.</summary>
	public int Length { get; set; }

	/// <summary>How long <see cref="LoopSample"/> plays.</summary>
	public int LoopLength { get; set; }

	public bool Looping { get; set; }

	/// <summary>The shader's parms with the entity's over them.</summary>
	public SoundParms Parms { get; set; }

	/// <summary>The volume while a lead-in plays (0 for <see cref="SoundParms.Volume"/>).</summary>
	public float LeadinVolume { get; set; }

	/// <summary>A fade, in decibels, linear over game time; from = to = 0 for none.</summary>
	public float FadeFrom { get; set; }
	public float FadeTo { get; set; }
	public int FadeStart { get; set; }
	public int FadeEnd { get; set; }

	/// <summary>It was started when its entity spawned, which every machine does alike (see <see cref="SoundEmitterState.StartSpawned"/>).</summary>
	public bool Spawned { get; set; }

	/// <summary>The fade at a time (Doom3.exe 0x4ed8e0): the end value from its end on, the start value up to its start, a straight line between.</summary>
	public float FadeAt( int time )
	{
		if ( time >= FadeEnd )
			return FadeTo;
		if ( time <= FadeStart )
			return FadeFrom;
		return FadeFrom + (FadeTo - FadeFrom) * (time - FadeStart) / (float)(FadeEnd - FadeStart);
	}

	/// <summary>Whether a sound that doesn't loop has played to its end.</summary>
	public bool IsOver( int time ) => !Looping && time >= Start + Math.Max( Length, 1 );

	/// <summary>Whether it fades at a time, or will.</summary>
	public bool IsFading( int time ) => time < FadeEnd;

	/// <summary>Its volume at a time, in decibels: the lead-in's while that plays, if it has one, then the parms'; plus the fade.</summary>
	public float VolumeAt( int time )
	{
		float volume = LoopSample is not null && LeadinVolume != 0 && time < Start + Length ? LeadinVolume : Parms.Volume;
		return volume + FadeAt( time );
	}

	/// <summary>
	/// What plays at a time and how far into it, in seconds; null before it starts and after a sound that doesn't loop ends.
	/// A looping one goes round its file from its start (Doom3.exe starts loops at their start, 0x4ef4a9 only moves a start
	/// for a file of no length); after a lead-in, its file loops from the lead-in's end.
	/// </summary>
	public (string Sample, bool Loop, float Offset)? PlayingAt( int time )
	{
		int elapsed = time - Start;
		if ( elapsed < 0 )
			return null;
		if ( LoopSample is not null && Looping )
		{
			if ( elapsed < Length )
				return (Sample, false, elapsed * 0.001f);
			return (LoopSample, true, LoopLength > 0 ? (elapsed - Length) % LoopLength * 0.001f : 0);
		}
		if ( Looping )
			return (Sample, true, Length > 0 ? elapsed % Length * 0.001f : 0);
		return elapsed < Length ? (Sample, false, elapsed * 0.001f) : null;
	}
}

/// <summary>
/// What an entity's sound emitter plays, by the rules of Doom3.exe's idSoundEmitterLocal (StartSound 0x4eef80, StopSound
/// 0x4ee530, FadeSound 0x4ee620): eight slots; a start on a channel other than 0 replaces what plays on that channel, one on 0
/// (SND_CHANNEL_ANY) takes a free slot; stopping or fading channel 0 does every slot. Times are game milliseconds. Engine-free:
/// the host changes it and every machine plays from it.
/// </summary>
public sealed class SoundEmitterState
{
	/// <summary>The emitter's slots (idSoundEmitterLocal's channels, 8).</summary>
	public const int SlotCount = 8;

	/// <summary>
	/// How far ahead of now a start or a fade takes effect: Doom3.exe starts both at the sound clock plus 4096 samples at 44.1
	/// kHz (0x4ef0a8, 0x4ee6eb), 92.9 ms.
	/// </summary>
	public const int MixAhead = 93;

	public List<SoundSlot> Slots { get; } = [];

	/// <summary>Drops sounds that don't loop once they've played (the game frees their slots as they end).</summary>
	public bool Expire( int time )
	{
		// A loop rather than RemoveAll with a lambda: this runs for every playing emitter every frame, and the lambda's
		// closure over the time would allocate each call.
		bool any = false;
		for ( int i = Slots.Count - 1; i >= 0; i-- )
		{
			if ( !Slots[i].IsOver( time ) )
				continue;
			Slots.RemoveAt( i );
			any = true;
		}
		return any;
	}

	/// <summary>Whether anything plays (the emitter's playing flag, Doom3.exe 0x4edbf0, which idSound's activate asks).</summary>
	public bool IsPlaying( int time )
	{
		foreach ( var slot in Slots )
		{
			if ( !slot.IsOver( time ) )
				return true;
		}
		return false;
	}

	/// <summary>
	/// Starts a shader on a channel, as idSoundEmitterLocal::StartSound does, and gives its length in milliseconds (0 when it
	/// doesn't start): the file is the shader's count times <paramref name="diversity"/> (0 if that's out of range), the next
	/// one with <c>no_dups</c> if the emitter plays it already; <c>playonce</c> doesn't start again while it plays; the same
	/// shader isn't started twice for one time; a channel other than 0 takes over that channel's slot; with no slot free,
	/// nothing starts. <paramref name="lengthOf"/> gives a file's length in milliseconds (see <see cref="SoundLength"/>).
	/// </summary>
	public int Start( SoundShaderDecl shader, int channel, float diversity, SoundParms entity, SoundFlags flags, int now, Func<string, int> lengthOf, bool spawned = false )
	{
		if ( shader is null )
			return 0;
		Expire( now );
		int count = shader.Files.Count;
		if ( count == 0 )
			return 0;
		int choice = (int)(count * diversity);
		if ( choice < 0 || choice >= count )
			choice = 0;
		var parms = shader.Parms.Override( entity );
		parms = parms with { Flags = parms.Flags | flags };
		if ( (parms.Flags & SoundFlags.NoDups) != 0 && Slots.Any( x => x.Sample == SampleOf( shader, choice ) ) )
			choice = (choice + 1) % count;
		if ( (parms.Flags & SoundFlags.PlayOnce) != 0 && Slots.Any( x => x.Shader == shader.Name ) )
			return 0;
		int start = now + MixAhead;
		if ( Slots.Any( x => x.Shader == shader.Name && x.Start == start ) )
			return 0;
		if ( channel != 0 )
			Slots.RemoveAll( x => x.Channel == channel );
		if ( Slots.Count >= SlotCount )
			return 0;

		var sample = SampleOf( shader, choice );
		bool leadin = sample != shader.Files[choice];
		var slot = new SoundSlot
		{
			Channel = channel,
			Shader = shader.Name,
			File = choice,
			Sample = sample,
			LoopSample = leadin ? shader.Files[choice] : null,
			Start = start,
			Length = lengthOf( sample ),
			LoopLength = leadin ? lengthOf( shader.Files[choice] ) : 0,
			Looping = (parms.Flags & SoundFlags.Looping) != 0,
			Parms = parms,
			LeadinVolume = shader.LeadinVolume,
			Spawned = spawned,
		};
		Slots.Add( slot );
		return slot.Length;
	}

	/// <summary>
	/// What an entity's spawn starts (idEntity::Spawn, gamex86.dll 0x10023fbd): the same as <see cref="Start"/>, but heard
	/// from <paramref name="spawnTime"/>, its map's spawn time, so that every machine that builds the map has it at the same
	/// place whenever it does.
	/// </summary>
	public void StartSpawned( SoundShaderDecl shader, float diversity, SoundParms entity, int spawnTime, Func<string, int> lengthOf )
	{
		Start( shader, 0, diversity, entity, SoundFlags.None, spawnTime - MixAhead, lengthOf, spawned: true );
	}

	static string SampleOf( SoundShaderDecl shader, int index ) =>
		index < shader.Leadins.Count && shader.Leadins[index] is { } leadin ? leadin : shader.Files[index];

	/// <summary>Stops a channel, or every slot for channel 0. Gives whether anything stopped.</summary>
	public bool Stop( int channel ) => Slots.RemoveAll( x => channel == 0 || x.Channel == channel ) > 0;

	/// <summary>
	/// Fades a channel (every slot for 0) to <paramref name="to"/> decibels over <paramref name="seconds"/>, from what its fade
	/// gives when the new one starts. One that already fades to the same level over the same time is left as it is.
	/// A slot started later begins without a fade: Doom3.exe keeps a fade in the slot and doesn't clear it when the slot is
	/// used again (0x4ef41a..0x4ef44e leave it), which isn't copied.
	/// </summary>
	public bool Fade( int channel, float to, float seconds, int now )
	{
		bool changed = false;
		int start = now + MixAhead;
		int length = (int)(seconds * 1000);
		foreach ( var slot in Slots )
		{
			if ( channel != 0 && slot.Channel != channel )
				continue;
			if ( slot.FadeTo == to && slot.FadeEnd - slot.FadeStart == length )
				continue;
			slot.FadeFrom = slot.FadeAt( start );
			slot.FadeTo = to;
			slot.FadeStart = start;
			slot.FadeEnd = start + length;
			changed = true;
		}
		return changed;
	}

	/// <summary>
	/// Decibels as a scale (Doom3.exe 0x4f1740): exactly 0 is 1, -60 and below silence, otherwise 2^(dB / 6) (its table, built
	/// at 0x4f2870, holds that in steps of 0.1 dB).
	/// </summary>
	public static float Gain( float decibels )
	{
		if ( decibels == 0 )
			return 1;
		if ( decibels <= -60 )
			return 0;
		return MathF.Pow( 2, decibels / 6 );
	}

	/// <summary>
	/// How much of a sound is heard at a distance in meters (Doom3.exe 0x4f71c4..0x4f7327): all of it within the min distance,
	/// none from the max distance, and between, 1 - (d - min) / (max - min), squared as s_quadraticFalloff (on by default) says.
	/// </summary>
	public static float Attenuation( float meters, float min, float max )
	{
		if ( meters >= max )
			return 0;
		if ( meters <= min )
			return 1;
		float f = Math.Clamp( 1 - (meters - min) / (max - min), 0, 1 );
		return f * f;
	}
}
