using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// A material's <c>videoMap</c> as it plays: one for each stage of each material, shared by everything that draws it, as
/// Doom 3 keeps one cinematic in each stage. It's read from the game's files the first time it's drawn. Timing is
/// Doom3.exe's (ImageForTime, 0x475830):
/// <list type="bullet">
/// <item>It starts when it's first drawn, or first drawn after <see cref="Reset"/> (0x4733a0).</item>
/// <item>The frame shown is (time − start) × frame rate / 1000, truncated; it decodes on to it, so frames between draws
/// are decoded but not shown, and a time before the frame shown starts it again from the beginning.</item>
/// <item>At its end a <c>loop</c> video starts again from that time; any other closes and has nothing to show until it's
/// reset. What the game draws then wasn't found; nothing is drawn here.</item>
/// </list>
/// </summary>
public sealed class GuiVideo( string path, bool loops, Func<string, byte[]> read )
{
	public string Path => path;
	public bool Loops => loops;

	RoqFile file;
	RoqDecoder decoder;
	bool failed;
	Texture texture;
	int uploaded = -1;

	/// <summary>When it started, in the GUI's milliseconds, or NaN until it's next drawn.</summary>
	float start = float.NaN;
	bool closed;
	float lastTime;

	/// <summary>Goes up each time it starts from the beginning, so that its sound can start again with it.</summary>
	public int Generation { get; private set; }

	/// <summary>The file, once it's been read, or null.</summary>
	public RoqFile File => file;

	/// <summary>Whether it's showing a frame, as of the last <see cref="Frame"/>.</summary>
	public bool IsPlaying => file is not null && !closed && !float.IsNaN( start );

	/// <summary>How far into it the last frame asked for was, in seconds.</summary>
	public float Position => IsPlaying ? MathF.Max( (int)(lastTime - start), 0 ) / 1000f : 0;

	/// <summary>Starts it again from the next time it's drawn (<c>resetCinematics</c>).</summary>
	public void Reset()
	{
		start = float.NaN;
		closed = false;
	}

	/// <summary>Profiler scope for decoding and uploading a video's frames.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeFrame = new( "GuiVideo.Frame" );

	/// <summary>The picture at a time in the GUI's milliseconds, or null if there's none.</summary>
	public Texture Frame( float time )
	{
		if ( closed || !Load() )
			return null;
		lastTime = time;
		if ( float.IsNaN( start ) )
		{
			start = time;
			Restart();
		}

		int wanted = Math.Max( 0, (int)((int)(time - start) * file.FramesPerSecond * 0.001f) );
		using var profile = ScopeFrame.Start();
		if ( wanted + 1 < decoder.Decoded )
			Restart();
		// Past the end (a GUI seen again long after its video started), it goes straight to what decoding on would end in:
		// decoding every frame to the end only to start again at this time, or close, gives the same picture after up to
		// a whole video's decoding in one frame (940 ms seen on Mars City 1).
		if ( wanted >= file.FrameCount && file.FrameCount > 0 )
		{
			if ( !loops )
			{
				closed = true;
				return null;
			}
			start = time;
			Restart();
			return decoder.Next() ? Upload() : null;
		}
		while ( decoder.Decoded < wanted + 1 )
		{
			if ( decoder.Next() )
				continue;
			if ( !loops )
			{
				closed = true;
				return null;
			}
			start = time;
			Restart();
			if ( !decoder.Next() )
				return null;
			break;
		}
		return Upload();
	}

	void Restart()
	{
		decoder.Rewind();
		uploaded = -1;
		Generation++;
	}

	Texture Upload()
	{
		if ( decoder.Decoded == 0 )
			return null;
		texture ??= Texture.Create( file.Width, file.Height, ImageFormat.RGBA8888 ).WithName( $"doom3 video {path}" ).WithDynamicUsage().Finish();
		if ( uploaded != decoder.Decoded )
		{
			texture.Update( decoder.Pixels );
			uploaded = decoder.Decoded;
		}
		return texture;
	}

	bool Load()
	{
		if ( file is not null )
			return true;
		if ( failed )
			return false;
		try
		{
			file = RoqFile.Read( read( path ) );
			decoder = new RoqDecoder( file );
			return true;
		}
		catch ( Exception ex ) when ( ex is FileNotFoundException or InvalidDataException )
		{
			// The game has materials for videos it doesn't ship (video/intro.roq, bloopers, ...), which show nothing.
			Log.Info( $"Doom 3 video {path} can't be played: {ex.Message}" );
			failed = true;
			return false;
		}
	}
}
