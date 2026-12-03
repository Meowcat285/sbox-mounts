using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// A sound file of the game, wav or ogg.
/// </summary>
/// <param name="path">Its path, with its extension.</param>
/// <param name="loop">Whether it's looped, which sound files say of themselves in the engine.</param>
sealed class SoundFileLoader( string path, bool loop ) : ResourceLoader<IdTech4Mount>
{
	/// <summary>Wave formats that are just samples.</summary>
	const int Pcm = 1, Float = 3, Extensible = 0xFFFE;

	protected override object Load()
	{
		byte[] data;
		try
		{
			data = Host.Files.Read( path );
		}
		catch ( FileNotFoundException )
		{
			return null;
		}

		var options = new SoundFile.LoadOptions { Loop = loop };
		if ( path.EndsWith( ".ogg" ) )
			return SoundFile.FromOgg( Path, data, options );

		// What isn't plain samples (ADPCM) is decoded by the engine.
		return WaveFormat( data ) is Pcm or Extensible or Float or null
			? SoundFile.FromWav( Path, data, options )
			: SoundFile.FromPcm( Path, data, new SoundFile.PcmOptions { Loop = loop } );
	}

	/// <summary>The format tag of a wave file's <c>fmt</c> chunk, or null if it has none.</summary>
	static int? WaveFormat( byte[] data )
	{
		for ( int at = 12; at + 8 <= data.Length; )
		{
			int size = BitConverter.ToInt32( data, at + 4 );
			if ( data[at] == 'f' && data[at + 1] == 'm' && data[at + 2] == 't' && at + 10 <= data.Length )
				return BitConverter.ToUInt16( data, at + 8 );
			if ( size < 0 )
				return null;
			at += 8 + size + (size & 1);
		}
		return null;
	}
}

/// <summary>
/// A sound shader as a sound event: one of its files at random, as loud as it says and heard as far away.
/// </summary>
/// <remarks>
/// Its distances are in meters, as the game has them: Doom3.exe turns positions into meters (0.0254 to a unit, an inch)
/// and compares those with them as they're written.
/// </remarks>
sealed class SoundShaderLoader( SoundShaderDecl shader ) : ResourceLoader<IdTech4Mount>
{
	const float UnitsPerMeter = 39.37f;

	protected override object Load()
	{
		var files = shader.Files.Select( x => Host.FindSoundFile( x, shader.IsLooping ) ).Where( x => x is not null ).ToList();
		if ( files.Count == 0 )
			return null;

		var sound = new SoundEvent
		{
			Sounds = files,
			Volume = MathF.Pow( 10, shader.Volume / 20 ),
			UI = shader.IsGlobal,
		};
		if ( shader.MaxDistance > 0 )
		{
			sound.Distance = shader.MaxDistance * UnitsPerMeter;
			sound.MinDistance = MathF.Min( shader.MinDistance, shader.MaxDistance ) * UnitsPerMeter;
		}
		return sound;
	}
}
