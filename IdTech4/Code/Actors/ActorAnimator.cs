using IdTech4.Formats;

namespace IdTech4.Actors;

/// <summary>An animation of an actor's model, with how long it is and where its root joint goes.</summary>
public sealed class ActorClip
{
	public ActorAnimation Animation { get; }
	public string Name => Animation.Name;
	public int Frames { get; }
	public float Rate { get; }

	/// <summary>How long it plays, in milliseconds (idMD5Anim's length, gamex86.dll 0x100cafc9).</summary>
	public int Length { get; }

	/// <summary>Where the root joint is in each frame. The model is drawn without it: it's how far the animation takes who plays it.</summary>
	public IReadOnlyList<Vector3> Origins { get; }

	public ActorClip( ActorAnimation animation, int frames, float rate, IReadOnlyList<Vector3> origins )
	{
		Animation = animation;
		Frames = frames;
		Rate = rate;
		Length = Weapons.TorsoScript.Length( frames, rate );
		Origins = origins;
	}

	/// <summary>How far the root joint has turned in each frame of one that turns, in degrees, and in those of its second file; null for others.</summary>
	public float[] Turn { get; init; }
	public float[] FarTurn { get; init; }

	/// <summary>How far one that turns has turned who plays it, so long after its start (ms), with so much of the second file in it.</summary>
	public float TurnAt( int elapsed, float far )
	{
		return At( Turn ) * (1 - far) + At( FarTurn ?? Turn ) * far;

		float At( float[] turn )
		{
			if ( turn is not { Length: > 1 } || elapsed <= 0 )
				return 0;
			float at = MathF.Min( elapsed * Rate / 1000, turn.Length - 1 );
			int frame = Math.Min( (int)at, turn.Length - 2 );
			return turn[frame] + (turn[frame + 1] - turn[frame]) * (at - frame);
		}
	}

	/// <summary>How far the root joint gets from the first frame to the last.</summary>
	public Vector3 Movement => Origins.Count > 1 ? Origins[^1] - Origins[0] : Vector3.Zero;

	/// <summary>
	/// Where the root joint is so long after the start (ms), with how far each time round takes it. The difference of two
	/// times is how far the animation moves whoever plays it between them.
	/// </summary>
	public Vector3 OriginAt( int elapsed, bool cycles )
	{
		if ( Origins.Count < 2 || elapsed <= 0 )
			return Origins.Count > 0 ? Origins[0] : Vector3.Zero;
		float at = elapsed * Rate / 1000;
		int last = Origins.Count - 1, rounds = (int)(at / last);
		if ( rounds > 0 && !cycles )
			return Origins[last];
		at -= rounds * last;
		int frame = Math.Min( (int)at, last - 1 );
		return Origins[frame].LerpTo( Origins[frame + 1], at - frame ) + Movement * rounds;
	}

	/// <summary>
	/// How far into it is so long after its start (ms), from 0 to 1. A cycle's last frame is its first again (the frame is
	/// taken modulo one less than there are, 0x100c8950).
	/// </summary>
	public float FractionAt( int elapsed, bool cycles )
	{
		if ( Frames < 2 || elapsed <= 0 )
			return 0;
		float at = elapsed * Rate / 1000 / (Frames - 1);
		return cycles ? at - MathF.Floor( at ) : MathF.Min( at, 1 );
	}

	/// <summary>The frame it's in so long after its start (ms), from 0 (0x100c8950).</summary>
	public int FrameAt( int elapsed, bool cycles )
	{
		if ( Frames < 2 || elapsed <= 0 )
			return 0;
		int frame = elapsed * (int)Rate / 1000;
		return frame >= Frames - 1 && !cycles ? Frames - 1 : frame % (Frames - 1);
	}
}

/// <summary>
/// An animation on a channel, as the game keeps it (idAnimBlend): which, from when to when, and its weight, which goes from
/// one value to another over a time. Plain values: with the game's time they give the same pose on every machine.
/// </summary>
public record struct ActorBlend
{
	/// <summary>Which of the model's animations, counted from 1; 0 for none.</summary>
	public int Clip { get; set; }

	/// <summary>When it started, and when it ends: -1 for one that goes round.</summary>
	public int Start { get; set; }
	public int End { get; set; }

	public int FadeStart { get; set; }
	public int FadeTime { get; set; }
	public float From { get; set; }
	public float To { get; set; }

	/// <summary>A copy of another channel's, whose frame commands are left to that one.</summary>
	public bool IsCopy { get; set; }

	/// <summary>
	/// How much of another of the animation's files is mixed into its first: of the second as it is, of the third below 0.
	/// Scripts only ever mix one of them in at a time.
	/// </summary>
	public float Side { get; set; }

	public readonly float WeightAt( int now )
	{
		int since = now - FadeStart;
		return since <= 0 ? From : since >= FadeTime ? To : From + (To - From) * since / FadeTime;
	}
}

/// <summary>What a channel plays: the newest animation, and up to two that are still fading out.</summary>
[Library] // Synced types have to be in the type library
public record struct ActorChannel
{
	public ActorBlend Newest { get; set; }
	public ActorBlend Older { get; set; }
	public ActorBlend Oldest { get; set; }

	public const int Count = 3;

	public ActorBlend this[int index]
	{
		readonly get => index switch { 0 => Newest, 1 => Older, _ => Oldest };
		set
		{
			switch ( index )
			{
				case 0: Newest = value; break;
				case 1: Older = value; break;
				default: Oldest = value; break;
			}
		}
	}
}

/// <summary>
/// The animations of an actor's channels, played as the game's idAnimator does: which follow and how they blend. Every
/// rule names where in base gamex86.dll it was found. Times are the game's, in milliseconds.
/// </summary>
public sealed class ActorAnimator
{
	public const int All = 0, Torso = 1, Legs = 2, Head = 3, Eyelids = 4, ChannelCount = 5;

	public IReadOnlyList<ActorClip> Clips { get; }
	public ActorChannel[] Channels { get; } = new ActorChannel[ChannelCount];

	readonly Random random;

	public ActorAnimator( IReadOnlyList<ActorClip> clips, Random random )
	{
		Clips = clips;
		this.random = random;
	}

	public ActorClip ClipOf( in ActorBlend blend ) => blend.Clip > 0 && blend.Clip <= Clips.Count ? Clips[blend.Clip - 1] : null;

	/// <summary>
	/// The animation that a name stands for, counted from 1, or 0: with a number at its end the one called that, else any
	/// of those that are called that and a number (0x100cbf90).
	/// </summary>
	public int Find( string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return 0;
		bool isFull = char.IsAsciiDigit( name[^1] );
		int found = 0;
		for ( int i = 0; i < Clips.Count; i++ )
		{
			if ( !(isFull ? Clips[i].Name : Clips[i].Animation.BaseName).Equals( name, StringComparison.OrdinalIgnoreCase ) )
				continue;
			if ( isFull )
				return i + 1;
			found++;
		}
		if ( found == 0 )
			return 0;
		int chosen = found == 1 ? 0 : random.Next( found );
		for ( int i = 0; i < Clips.Count; i++ )
			if ( Clips[i].Animation.BaseName.Equals( name, StringComparison.OrdinalIgnoreCase ) && chosen-- == 0 )
				return i + 1;
		return 0;
	}

	/// <summary>Whether there's any animation of a name without a number (0x100cbe90).</summary>
	public bool Has( string name )
	{
		for ( int i = 0; i < Clips.Count; i++ )
			if ( Clips[i].Animation.BaseName.Equals( name, StringComparison.OrdinalIgnoreCase ) )
				return true;
		return false;
	}

	static void SetWeight( ref ActorBlend blend, float weight, int now, int blendMs )
	{
		blend.From = blend.WeightAt( now );
		blend.To = weight;
		blend.FadeStart = now - 1;
		blend.FadeTime = blendMs;
		if ( weight == 0 )
			blend.End = now + blendMs;
	}

	/// <summary>
	/// Makes room for an animation (0x100cc3d0): what plays fades out behind it, unless it isn't seen yet or was started at
	/// this very time, when it's replaced.
	/// </summary>
	void Push( int channel, int now, int blendMs )
	{
		ref var c = ref Channels[channel];
		var newest = c.Newest;
		if ( newest.WeightAt( now ) == 0 || newest.Start == now )
			return;
		c.Oldest = c.Older;
		if ( blendMs == 0 )
			newest = default;
		else
			SetWeight( ref newest, 0, now, blendMs );
		c.Older = newest;
		c.Newest = default;
	}

	/// <summary>Plays an animation once (0x100d04d0).</summary>
	public void Play( int channel, int clip, int now, int blendMs )
	{
		Push( channel, now, blendMs );
		Channels[channel].Newest = new ActorBlend { Clip = clip, Start = now, End = now + Clips[clip - 1].Length, FadeStart = now - 1, FadeTime = blendMs, To = 1 };
	}

	/// <summary>Plays an animation round and round (0x100d0340), from anywhere in it if it's one that asks for that.</summary>
	public void Cycle( int channel, int clip, int now, int blendMs )
	{
		Push( channel, now, blendMs );
		int start = Clips[clip - 1].Animation.Flags.HasFlag( AnimationFlags.RandomCycleStart ) ? now - (int)(random.NextSingle() * Clips[clip - 1].Length) : now;
		Channels[channel].Newest = new ActorBlend { Clip = clip, Start = start, End = -1, FadeStart = now - 1, FadeTime = blendMs, To = 1 };
	}

	/// <summary>Lets go of all that a channel plays, over a time (0x100cc540).</summary>
	public void Clear( int channel, int now, int blendMs )
	{
		if ( blendMs == 0 )
		{
			Channels[channel] = default;
			return;
		}
		for ( int i = 0; i < ActorChannel.Count; i++ )
		{
			var blend = Channels[channel][i];
			if ( blend.Clip == 0 )
				continue;
			SetWeight( ref blend, 0, now, blendMs );
			Channels[channel][i] = blend;
		}
	}

	public void ClearAll( int now, int blendMs )
	{
		for ( int channel = 0; channel < ChannelCount; channel++ )
			Clear( channel, now, blendMs );
	}

	/// <summary>Has a channel play what another does, in step with it (0x100d2660).</summary>
	public void Sync( int channel, int from, int now, int blendMs )
	{
		var other = Channels[from].Newest;
		var mine = Channels[channel].Newest;
		if ( mine.Clip != other.Clip || mine.Start != other.Start || mine.End != other.End )
		{
			Push( channel, now, blendMs );
			mine = other with { From = 0, To = 0 };
		}
		SetWeight( ref mine, other.To, now, blendMs );
		mine.IsCopy = true;
		Channels[channel].Newest = mine;
	}

	/// <summary>
	/// How much one of its files counts in a channel's newest animation (0x100d5b60). What the first one's told is left out:
	/// it's what the others leave, as scripts give weights that make 1.
	/// </summary>
	public void SetSide( int channel, int file, float weight )
	{
		ref var c = ref Channels[channel];
		float side = c.Newest.Side;
		if ( file == 1 && (weight > 0 || side > 0) )
			side = Math.Clamp( weight, 0, 1 );
		else if ( file == 2 && (weight > 0 || side < 0) )
			side = -Math.Clamp( weight, 0, 1 );
		c.Newest = c.Newest with { Side = side };
	}

	/// <summary>
	/// How much of a channel's pose each of its animations is, newest first: each is mixed into what's before it by its share
	/// of the weight so far (0x100d08c0). Gives whether there's any.
	/// </summary>
	public static bool Weigh( in ActorChannel channel, int now, out float older, out float oldest )
	{
		older = oldest = 0;
		float sum = 0;
		int shown = -1;
		for ( int i = 0; i < ActorChannel.Count; i++ )
		{
			var blend = channel[i];
			if ( blend.Clip == 0 )
				continue;
			float weight = blend.WeightAt( now );
			// Once there's a pose to mix into, one that has ended or has no weight adds nothing.
			if ( sum > 0 && (blend.End >= 0 && now >= blend.End || weight == 0) )
				continue;
			shown = i;
			sum += weight;
			float share = sum > 0 ? weight / sum : 1;
			if ( i == 1 )
				older = share;
			else if ( i == 2 )
				oldest = share;
		}
		return shown >= 0;
	}

	/// <summary>
	/// How far the animations take who plays them between two times, in the model's space (GetMoveDelta, 0x100b1490 and
	/// 0x100d1020): those of the whole body, then those of the channel with the root joint, each mixed into what's before it
	/// by its share of the weight so far. So one that fades in alone takes it the whole way. A copy of another channel's
	/// counts too: only its frames' commands are left to the other channel (0x100d2660 clears no more than that).
	/// </summary>
	public Vector3 MovementBetween( int from, int to, int rootChannel )
	{
		var by = Vector3.Zero;
		float sum = 0;
		Add( All, ref by, ref sum );
		if ( rootChannel != All )
			Add( rootChannel, ref by, ref sum );
		return by;

		void Add( int channel, ref Vector3 by, ref float sum )
		{
			for ( int i = 0; i < ActorChannel.Count; i++ )
			{
				var blend = Channels[channel][i];
				if ( ClipOf( blend ) is not { } clip || blend.End > 0 && from >= blend.End )
					continue;
				float weight = blend.WeightAt( to );
				if ( weight == 0 )
					continue;
				sum += weight;
				bool cycles = blend.End < 0;
				by = by.LerpTo( clip.OriginAt( to - blend.Start, cycles ) - clip.OriginAt( from - blend.Start, cycles ), weight / sum );
			}
		}
	}

	/// <summary>
	/// Gives the commands of the frames that a channel's animations came to between two times (0x100d07b0, 0x100cf800).
	/// </summary>
	public void Commands( int from, int to, List<FrameCommand> into )
	{
		for ( int channel = 0; channel < ChannelCount; channel++ )
			for ( int i = 0; i < ActorChannel.Count; i++ )
			{
				var blend = Channels[channel][i];
				if ( blend.IsCopy || ClipOf( blend ) is not { } clip || clip.Animation.Commands.Count == 0 || to <= blend.Start || blend.End > 0 && from > blend.End )
					continue;
				bool cycles = blend.End < 0;
				int first = from <= blend.Start ? -1 : clip.FrameAt( from - blend.Start, cycles );
				int last = clip.FrameAt( to - blend.Start, cycles );
				for ( int frame = first; frame != last; )
				{
					if ( ++frame >= clip.Frames )
						frame = 0;
					foreach ( var command in clip.Animation.Commands )
						if ( command.Frame == frame + 1 )
							into.Add( command );
				}
			}
	}
}
