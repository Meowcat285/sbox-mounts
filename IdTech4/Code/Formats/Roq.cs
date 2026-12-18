namespace IdTech4.Formats;

/// <summary>
/// A RoQ video: the game's <c>videoMap</c> files. The format is the publicly documented one: chunks of an id, a size
/// and an argument; codebooks of 2×2 and 4×4 cells in YUV; frames of 8×8 blocks that are kept, moved from the frame
/// before, or drawn from the codebooks; and DPCM sound.
/// </summary>
/// <remarks>
/// How Doom 3 plays them is taken from Doom3.exe:
/// <list type="bullet">
/// <item>The header's argument is the frame rate, of which only the low byte counts, and 32 is played as 31.25
/// (0x475265).</item>
/// <item>The codebook's argument has the number of 2×2 cells in its high byte and of 4×4 cells in its low byte; 0
/// means 256 of each, a high byte of 0 means 256 2×2 cells (0x473d10).</item>
/// <item>Colours come from tables in 1/64ths, for k = 0…255 and v = 2k − 255: blue from U by v·57.204 + 32, red from V
/// by v·45.364 + 32, green by v·−11.51248 from U and v·−23.35248 + 32 from V, Y by k·64 + k/4; each truncated, the sums
/// shifted down by 6 and clamped (0x473230, 0x473c70).</item>
/// <item>A moved block comes from the frame before at 8 − (b &gt;&gt; 4) − mx across and 8 − (b &amp; 15) − my down,
/// where mx and my are the signed high and low bytes of the frame's argument (0x474cc0).</item>
/// <item>Frames are decoded into two buffers in turn; the first frame is copied into both, and a block that's kept
/// keeps what its buffer had, which is the frame before last (0x475412).</item>
/// <item>Sound chunks are skipped (0x4753f0's switch sends 0x1020 and 0x1021 straight to the next chunk): Doom 3 never
/// plays them. They're decoded here all the same (<see cref="Audio"/>).</item>
/// </list>
/// </remarks>
public sealed class RoqFile
{
	public const int Header = 0x1084, Info = 0x1001, Codebook = 0x1002, Frame = 0x1011, SoundMono = 0x1020, SoundStereo = 0x1021;

	public byte[] Data { get; }
	public int Width { get; }
	public int Height { get; }
	public float FramesPerSecond { get; }
	public int FrameCount { get; }

	/// <summary>The sound, its channels one after another for each sample, or null if it has none.</summary>
	public short[] Audio { get; }
	public int AudioChannels { get; }

	/// <summary>
	/// The sound's samples per second. The format has no field for it and the public documents say 22,050, which makes
	/// id's logo exactly as long as its video, but Nerve's logo (RoE) is twice as long at that rate and as long at 44,100.
	/// So it's whichever of 11,025, 22,050 and 44,100 makes the sound as long as the video (an assumption: Doom 3 never
	/// plays it).
	/// </summary>
	public int AudioRate { get; }

	RoqFile( byte[] data, int width, int height, float fps, int frames, short[] audio, int channels, int rate )
	{
		Data = data;
		Width = width;
		Height = height;
		FramesPerSecond = fps;
		FrameCount = frames;
		Audio = audio;
		AudioChannels = channels;
		AudioRate = rate;
	}

	public float Duration => FrameCount / FramesPerSecond;

	/// <summary>Reads a RoQ file's header, size and sound. Throws <see cref="InvalidDataException"/> if it isn't one.</summary>
	public static RoqFile Read( byte[] data )
	{
		if ( data.Length < 8 || U16( data, 0 ) != Header )
			throw new InvalidDataException( "Not a RoQ file" );
		float fps = data[6];
		if ( fps == 32 )
			fps = 31.25f;
		if ( fps <= 0 )
			throw new InvalidDataException( "RoQ file with no frame rate" );

		int width = 0, height = 0, frames = 0, channels = 0;
		var audio = new List<short>();
		foreach ( var chunk in Chunks( data, 8 ) )
		{
			switch ( chunk.Id )
			{
				case Info when chunk.Size >= 4 && width == 0:
					width = U16( data, chunk.Start );
					height = U16( data, chunk.Start + 2 );
					break;
				case Frame:
					frames++;
					break;
				case SoundMono or SoundStereo:
					int count = chunk.Id == SoundStereo ? 2 : 1;
					if ( channels != 0 && channels != count )
						continue;
					channels = count;
					DecodeSound( data, chunk, audio );
					break;
			}
		}
		if ( width <= 0 || height <= 0 || width % 16 != 0 || height % 16 != 0 )
			throw new InvalidDataException( $"RoQ file of {width} by {height}" );

		int rate = 0;
		if ( channels > 0 && frames > 0 )
		{
			float seconds = frames / fps, perChannel = audio.Count / channels;
			rate = new[] { 11025, 22050, 44100 }.MinBy( x => MathF.Abs( perChannel / x - seconds ) );
		}
		return new RoqFile( data, width, height, fps, frames, channels > 0 ? audio.ToArray() : null, channels, rate );
	}

	/// <summary>One chunk: its id, its argument and where its data is.</summary>
	public readonly record struct Chunk( int Id, int Argument, int Start, int Size )
	{
		public int End => Start + Size;
	}

	/// <summary>The chunk at a place in the file, or null at its end or if it's cut off.</summary>
	public static Chunk? ChunkAt( byte[] data, int at )
	{
		if ( at + 8 > data.Length )
			return null;
		uint size = BitConverter.ToUInt32( data, at + 2 );
		if ( size > data.Length - at - 8 )
			return null;
		return new Chunk( U16( data, at ), U16( data, at + 6 ), at + 8, (int)size );
	}

	public static IEnumerable<Chunk> Chunks( byte[] data, int at )
	{
		while ( ChunkAt( data, at ) is { } chunk )
		{
			yield return chunk;
			at = chunk.End;
		}
	}

	static int U16( byte[] data, int at ) => data[at] | data[at + 1] << 8;

	/// <summary>
	/// A sound chunk, by the public documents: each byte is a step whose size is the square of its low 7 bits, down if its
	/// top bit is set, from a start that's the argument (mono) or its high and low bytes as the high bytes of the left and
	/// right channels' (stereo), which take bytes in turn.
	/// </summary>
	static void DecodeSound( byte[] data, Chunk chunk, List<short> into )
	{
		bool stereo = chunk.Id == SoundStereo;
		int left = stereo ? (short)(chunk.Argument & 0xFF00) : (short)chunk.Argument;
		int right = (short)((chunk.Argument & 0xFF) << 8);
		for ( int i = 0; i < chunk.Size; i++ )
		{
			int b = data[chunk.Start + i];
			int step = (b & 0x7F) * (b & 0x7F);
			if ( (b & 0x80) != 0 )
				step = -step;
			if ( stereo && (i & 1) != 0 )
			{
				right = Math.Clamp( right + step, short.MinValue, short.MaxValue );
				into.Add( (short)right );
			}
			else
			{
				left = Math.Clamp( left + step, short.MinValue, short.MaxValue );
				into.Add( (short)left );
			}
		}
	}
}

/// <summary>
/// Decodes a <see cref="RoqFile"/>'s frames one after another into RGBA pixels (alpha 255), as Doom3.exe does (see
/// <see cref="RoqFile"/>).
/// </summary>
public sealed class RoqDecoder
{
	readonly RoqFile file;
	readonly int width, height;

	/// <summary>The two frames, as RGBA packed little-endian (red in the low byte).</summary>
	readonly uint[][] frames;
	int current;

	readonly uint[] cells2 = new uint[256 * 4];
	readonly uint[] cells4 = new uint[256 * 16];

	int position;

	/// <summary>How many frames have been decoded since the start.</summary>
	public int Decoded { get; private set; }

	/// <summary>Whether the last frame has been decoded.</summary>
	public bool AtEnd { get; private set; }

	public RoqDecoder( RoqFile file )
	{
		this.file = file;
		width = file.Width;
		height = file.Height;
		frames = [new uint[width * height], new uint[width * height]];
		Rewind();
	}

	/// <summary>The last frame decoded, as RGBA (red in the low byte of each), or nothing before the first.</summary>
	public ReadOnlySpan<uint> Pixels => Decoded == 0 ? default : frames[current];

	public void Rewind()
	{
		position = 8;
		Decoded = 0;
		AtEnd = false;
		current = 0;
	}

	/// <summary>Decodes the next frame. Gives false, and leaves the last frame as it is, at the end.</summary>
	public bool Next()
	{
		while ( RoqFile.ChunkAt( file.Data, position ) is { } chunk )
		{
			position = chunk.End;
			switch ( chunk.Id )
			{
				case RoqFile.Codebook:
					ReadCodebook( chunk );
					break;
				case RoqFile.Frame:
					DecodeFrame( chunk );
					return true;
			}
		}
		AtEnd = true;
		return false;
	}

	static readonly int[] Luma = new int[256], BlueFromU = new int[256], GreenFromU = new int[256], RedFromV = new int[256], GreenFromV = new int[256];

	static RoqDecoder()
	{
		for ( int k = 0; k < 256; k++ )
		{
			float v = 2 * k - 255;
			// (int) truncates towards zero, as the game's ftol does.
			BlueFromU[k] = (int)(v * 57.204f + 32);
			RedFromV[k] = (int)(v * 45.364f + 32);
			GreenFromU[k] = (int)(v * -11.51248f);
			GreenFromV[k] = (int)(v * -23.35248f + 32);
			Luma[k] = k << 6 | k >> 2;
		}
	}

	static uint Rgb( int y, int u, int v )
	{
		int luma = Luma[y];
		int r = Math.Clamp( (luma + RedFromV[v]) >> 6, 0, 255 );
		int g = Math.Clamp( (luma + GreenFromU[u] + GreenFromV[v]) >> 6, 0, 255 );
		int b = Math.Clamp( (luma + BlueFromU[u]) >> 6, 0, 255 );
		return (uint)(r | g << 8 | b << 16) | 0xFF000000;
	}

	void ReadCodebook( RoqFile.Chunk chunk )
	{
		int count2, count4;
		if ( chunk.Argument == 0 )
		{
			count2 = count4 = 256;
		}
		else
		{
			count2 = chunk.Argument >> 8;
			if ( count2 == 0 )
				count2 = 256;
			count4 = chunk.Argument & 0xFF;
		}

		var data = file.Data;
		int at = chunk.Start;
		for ( int i = 0; i < count2 && at + 6 <= chunk.End; i++, at += 6 )
		{
			int u = data[at + 4], v = data[at + 5];
			for ( int p = 0; p < 4; p++ )
				cells2[i * 4 + p] = Rgb( data[at + p], u, v );
		}
		// A 4×4 cell is four 2×2 cells: top left, top right, bottom left, bottom right.
		for ( int i = 0; i < count4 && at + 4 <= chunk.End; i++, at += 4 )
		{
			for ( int q = 0; q < 4; q++ )
			{
				int from = data[at + q] * 4, x = (q & 1) * 2, y = (q >> 1) * 2;
				cells4[i * 16 + y * 4 + x] = cells2[from];
				cells4[i * 16 + y * 4 + x + 1] = cells2[from + 1];
				cells4[i * 16 + (y + 1) * 4 + x] = cells2[from + 2];
				cells4[i * 16 + (y + 1) * 4 + x + 1] = cells2[from + 3];
			}
		}
	}

	// What's in a frame chunk, read as it goes: two bits for each block, from the top of 16-bit words that come
	// between the blocks' bytes when they're needed.
	int at, end, flags, flagsLeft;
	uint[] target;
	int moveX, moveY;

	const int Keep = 0, Move = 1, Cell = 2, Split = 3;

	int NextCode()
	{
		if ( flagsLeft == 0 )
		{
			flags = NextByte() | NextByte() << 8;
			flagsLeft = 8;
		}
		flagsLeft--;
		int code = (flags >> 14) & 3;
		flags <<= 2;
		return code;
	}

	int NextByte() => at < end ? file.Data[at++] : 0;

	void DecodeFrame( RoqFile.Chunk chunk )
	{
		// The other buffer, which has the frame before last (or nothing yet), becomes this frame.
		if ( Decoded > 0 )
			current ^= 1;
		target = frames[current];
		at = chunk.Start;
		end = chunk.End;
		flagsLeft = 0;
		moveX = (sbyte)(chunk.Argument >> 8);
		moveY = (sbyte)chunk.Argument;

		// 16×16 blocks across then down, each four 8×8 blocks: top left, top right, bottom left, bottom right.
		for ( int y = 0; y < height; y += 16 )
		{
			for ( int x = 0; x < width; x += 16 )
			{
				for ( int k = 0; k < 4; k++ )
					Block8( x + (k & 1) * 8, y + (k >> 1) * 8 );
			}
		}

		if ( Decoded == 0 )
			target.CopyTo( frames[current ^ 1], 0 );
		Decoded++;
	}

	void Block8( int x, int y )
	{
		switch ( NextCode() )
		{
			case Move:
				Copy( x, y, 8, NextByte() );
				break;
			case Cell:
				// A 4×4 cell drawn twice the size.
				int cell = NextByte() * 16;
				for ( int row = 0; row < 8; row++ )
				{
					int line = (y + row) * width + x;
					for ( int column = 0; column < 8; column++ )
						target[line + column] = cells4[cell + (row >> 1) * 4 + (column >> 1)];
				}
				break;
			case Split:
				for ( int k = 0; k < 4; k++ )
					Block4( x + (k & 1) * 4, y + (k >> 1) * 4 );
				break;
		}
	}

	void Block4( int x, int y )
	{
		switch ( NextCode() )
		{
			case Move:
				Copy( x, y, 4, NextByte() );
				break;
			case Cell:
				int cell = NextByte() * 16;
				for ( int row = 0; row < 4; row++ )
					cells4.AsSpan( cell + row * 4, 4 ).CopyTo( target.AsSpan( (y + row) * width + x ) );
				break;
			case Split:
				for ( int k = 0; k < 4; k++ )
				{
					int from = NextByte() * 4, cx = x + (k & 1) * 2, cy = y + (k >> 1) * 2;
					target[cy * width + cx] = cells2[from];
					target[cy * width + cx + 1] = cells2[from + 1];
					target[(cy + 1) * width + cx] = cells2[from + 2];
					target[(cy + 1) * width + cx + 1] = cells2[from + 3];
				}
				break;
		}
	}

	/// <summary>A block moved from the frame before. The game doesn't check that it's inside the frame; this keeps it there.</summary>
	void Copy( int x, int y, int size, int motion )
	{
		int fromX = Math.Clamp( x + 8 - (motion >> 4) - moveX, 0, width - size );
		int fromY = Math.Clamp( y + 8 - (motion & 15) - moveY, 0, height - size );
		var source = frames[current ^ 1];
		for ( int row = 0; row < size; row++ )
			source.AsSpan( (fromY + row) * width + fromX, size ).CopyTo( target.AsSpan( (y + row) * width + x ) );
	}
}
