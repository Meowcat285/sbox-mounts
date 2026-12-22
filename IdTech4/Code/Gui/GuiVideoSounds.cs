using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// The sound inside the videos a GUI shows, each in a stream that's kept a little ahead of where its video is. So it
/// follows the GUI's time: it pauses when the GUI isn't drawn, starts again when the video does, and doesn't drift.
/// </summary>
public sealed class GuiVideoSounds
{
	/// <summary>How far ahead of the video the stream is kept, in seconds.</summary>
	const float Lead = 0.1f;

	/// <summary>How far ahead it may get (when the GUI's time slows) before it's started again from where the video is.</summary>
	const float MaxAhead = 0.5f;

	sealed class Playing
	{
		public SoundStream Stream;
		public SoundHandle Handle;
		public long Written;
		public int Generation;
		public bool Seen;
		public bool Closed;

		public void Stop()
		{
			Closed = false;
			Handle?.Stop();
			Handle = null;
			Stream?.Dispose();
			Stream = null;
		}
	}

	readonly Dictionary<GuiVideo, Playing> playing = [];
	readonly List<GuiVideo> gone = [];

	/// <summary>Plays the sound of the videos that are shown, from a place, and stops that of those that aren't.</summary>
	public void Update( List<GuiVideo> videos, Vector3 position, float volume )
	{
		foreach ( var sound in playing.Values )
			sound.Seen = false;

		foreach ( var video in videos )
		{
			if ( video.File is not { Audio: not null } file || !video.IsPlaying )
				continue;
			if ( !playing.TryGetValue( video, out var sound ) )
				playing[video] = sound = new Playing();
			if ( sound.Seen )
				continue;
			sound.Seen = true;
			Feed( sound, video, file );
			if ( sound.Handle is { } handle )
			{
				handle.Position = position;
				handle.Volume = volume;
				// None in the game (see SoundShaderLoader), and it would run out of step with the picture.
				handle.DopplerScale = 0;
			}
		}

		gone.Clear();
		foreach ( var (video, sound) in playing )
			if ( !sound.Seen )
				gone.Add( video );
		foreach ( var video in gone )
		{
			playing[video].Stop();
			playing.Remove( video );
		}
	}

	static void Feed( Playing sound, GuiVideo video, RoqFile file )
	{
		int channels = file.AudioChannels, rate = file.AudioRate;
		long total = file.Audio.Length / channels;
		long now = (long)(video.Position * rate);

		if ( sound.Stream is null || sound.Generation != video.Generation || sound.Written - now > MaxAhead * rate )
		{
			sound.Stop();
			if ( now >= total )
				return;
			sound.Stream = new SoundStream( rate, channels );
			sound.Generation = video.Generation;
			sound.Written = now;
		}
		// Behind (the stream ran dry, or the GUI's time jumped): skip to where the video is.
		if ( sound.Written < now )
			sound.Written = now;

		long end = Math.Min( now + (long)(Lead * rate), total );
		if ( end > sound.Written )
		{
			sound.Stream.WriteData( file.Audio.AsSpan( (int)(sound.Written * channels), (int)((end - sound.Written) * channels) ) );
			sound.Written = end;
		}
		// Started once there's something in it, so that it doesn't begin by playing nothing.
		if ( sound.Handle is null )
			sound.Handle = sound.Stream.Play();
		if ( sound.Written >= total && !sound.Closed )
		{
			sound.Stream.Close();
			sound.Closed = true;
		}
	}

	public void Stop()
	{
		foreach ( var sound in playing.Values )
			sound.Stop();
		playing.Clear();
	}
}
