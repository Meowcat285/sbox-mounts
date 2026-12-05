namespace IdTech4.Formats;

/// <summary>
/// How long a sound file plays, read from its header, as the game works it out for the length that
/// <c>startSoundShader</c> and <c>startSound</c> return. Taken from the file rather than from anything playing, so that a
/// host with no audio (a dedicated server, a window in the background) gives scripts the same lengths.
/// </summary>
public static class SoundLength
{
	/// <summary>
	/// The length in milliseconds as Doom3.exe gives it (emitter StartSound, 0x4ef48a..0x4ef4f6): the sample count made
	/// 44.1 kHz by the rate (0x4e9d10: 11025 times 4, 22050 times 2, any other rate taken as it is),
	/// halved for stereo (the count is of samples of every channel), times 0.022675738 and truncated. 0 for what can't be read.
	/// </summary>
	public static int Milliseconds( byte[] data )
	{
		if ( data is null || data.Length < 12 )
			return 0;
		var (frames, rate) = IsOgg( data ) ? Ogg( data ) : Wave( data );
		if ( frames <= 0 )
			return 0;
		long samples44 = rate switch { 11025 => frames * 4, 22050 => frames * 2, _ => frames };
		return (int)(samples44 * (double)0.022675738f);
	}

	/// <summary>How many channels a wave or Ogg Vorbis file has, from its header; 0 if it can't be read.</summary>
	public static int Channels( byte[] data )
	{
		if ( data is null || data.Length < 12 )
			return 0;
		if ( IsOgg( data ) )
		{
			for ( int i = 0; i + 16 < Math.Min( data.Length, 512 ); i++ )
				if ( data[i] == 1 && data[i + 1] == 'v' && data[i + 2] == 'o' && data[i + 3] == 'r' && data[i + 4] == 'b' && data[i + 5] == 'i' && data[i + 6] == 's' )
					return data[i + 11];
			return 0;
		}
		for ( int at = 12; at + 8 <= data.Length; )
		{
			int size = BitConverter.ToInt32( data, at + 4 );
			if ( size < 0 )
				break;
			if ( Is( data, at, "fmt " ) && at + 12 <= data.Length )
				return BitConverter.ToUInt16( data, at + 10 );
			at += 8 + size + (size & 1);
		}
		return 0;
	}

	static bool IsOgg( byte[] data ) => data[0] == 'O' && data[1] == 'g' && data[2] == 'g' && data[3] == 'S';

	/// <summary>Frames (samples per channel) and rate of a wave file: the data chunk's size over the block size, or the fact chunk's count for compressed ones.</summary>
	static (long Frames, int Rate) Wave( byte[] data )
	{
		if ( data[0] != 'R' || data[1] != 'I' || data[2] != 'F' || data[3] != 'F' )
			return (0, 0);
		int rate = 0, blockAlign = 0, format = 0;
		long dataSize = -1, fact = -1;
		for ( int at = 12; at + 8 <= data.Length; )
		{
			int size = BitConverter.ToInt32( data, at + 4 );
			if ( size < 0 )
				break;
			if ( Is( data, at, "fmt " ) && at + 22 <= data.Length )
			{
				format = BitConverter.ToUInt16( data, at + 8 );
				rate = BitConverter.ToInt32( data, at + 12 );
				blockAlign = BitConverter.ToUInt16( data, at + 20 );
			}
			else if ( Is( data, at, "data" ) )
				dataSize = Math.Min( size, data.Length - at - 8 );
			else if ( Is( data, at, "fact" ) && at + 12 <= data.Length )
				fact = BitConverter.ToUInt32( data, at + 8 );
			at += 8 + size + (size & 1);
		}
		if ( format is not (1 or 3 or 0xFFFE) && fact >= 0 )
			return (fact, rate);
		return dataSize < 0 || blockAlign <= 0 ? (0, rate) : (dataSize / blockAlign, rate);
	}

	static bool Is( byte[] data, int at, string tag ) =>
		data[at] == tag[0] && data[at + 1] == tag[1] && data[at + 2] == tag[2] && data[at + 3] == tag[3];

	/// <summary>Frames and rate of an Ogg Vorbis file: the last page's granule position, and the identification header's rate.</summary>
	static (long Frames, int Rate) Ogg( byte[] data )
	{
		int rate = 0;
		// The identification header is the first packet: 1, "vorbis", version (4), channels (1), rate (4).
		for ( int i = 0; i + 16 < Math.Min( data.Length, 512 ); i++ )
		{
			if ( data[i] == 1 && data[i + 1] == 'v' && data[i + 2] == 'o' && data[i + 3] == 'r' && data[i + 4] == 'b' && data[i + 5] == 'i' && data[i + 6] == 's' )
			{
				rate = BitConverter.ToInt32( data, i + 12 );
				break;
			}
		}
		// The last page header ("OggS", version, type, granule position as 8 bytes).
		for ( int i = data.Length - 27; i >= 0; i-- )
		{
			if ( data[i] == 'O' && data[i + 1] == 'g' && data[i + 2] == 'g' && data[i + 3] == 'S' && data[i + 4] == 0 )
			{
				long granule = BitConverter.ToInt64( data, i + 6 );
				if ( granule >= 0 )
					return (granule, rate);
			}
		}
		return (0, rate);
	}
}
