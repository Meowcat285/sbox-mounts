using IdTech4.Formats;
using Sandbox.Rendering;

namespace IdTech4;

/// <summary>
/// The artifact powers' screen effect for the local player: d3xp's FullscreenFX "helltime" (gamex86.dll, vtable 0x101DAFE4),
/// which draws a feedback trail around a clear oval (textures/smf/bloodorb3.tga's alpha). Its level is invulnerability (2) over
/// berserk (1) over helltime (0) (FullscreenFX_Helltime::DetermineLevel 0x10099240); the game shows it in single player only and
/// not in a cinematic (0x100992A0). See <c>shaders/idtech4/powerfx.shader</c> for the passes.
/// </summary>
/// <remarks>
/// It fades in and out over 1000 ms (its fader, 0x100985D0: the fade runs on from where it is when the state flips at either end;
/// the fade time is set when the effect is made, 0x1009B8A1), and while it fades out it draws as level 0 (DetermineLevel gives -1,
/// which AccumPass and HighQuality read as 0). Once fully out its accumulation starts over black (0x100992D2). The game's clock
/// for the fader and the materials' time is taken to be real time (doom3-screen-fx-capture names its clock "game"; the same
/// while nothing slows the game, which the mount's helltime doesn't).
/// <para>
/// Drawn on the scene camera after the tonemap (over the view weapon, under the HUD, as the game draws it over its finished
/// framebuffer before its HUD); not on other cameras, so the camera mirror's captures leave it out. Drawn before the exposure
/// and tonemap, on the HDR frame clamped to 1, the trail comes out in another space than the game's, and the auto exposure
/// answers the darkened edges by brightening the frame: berserk's edge came out (168, 40, 28) over a grey of 117 that way,
/// where the game's is a muted red ((113, 40, 40) at 1.5 s, (106, 69, 69) at 2.5 s, doom3-screen-fx-capture); after the
/// tonemap it's (128, 65, 63) and (129, 71, 69) (2026-12-13).
/// </para>
/// </remarks>
sealed class Doom3PowerScreen : IDisposable
{
	const float FadeSeconds = 1;
	const int AccumSize = 512;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeRecord = new( "Doom3PowerScreen.Record" );

	readonly Texture mask;
	readonly Texture[] accum = new Texture[2];
	readonly RenderTarget[] targets = new RenderTarget[2];
	Material material;
	CommandList list;
	CameraComponent camera;
	int current;

	// The fader: 0 off, 1 fading in, 2 fading out, 3 on
	int state;
	double stateEnds;
	float fade;
	bool clearAccum = true;

	/// <summary>The game's frame time at most (Doom 3 runs and draws at 60 Hz).</summary>
	const double StepSeconds = 1.0 / 60;
	double lastStep;

	public Doom3PowerScreen( IdTech4Mount mount )
	{
		mask = mount.FindTexture( ImageProgram.Of( "textures/smf/bloodorb3" ) );
		for ( int i = 0; i < 2; i++ )
		{
			accum[i] = Texture.CreateRenderTarget( $"doom3 power accum {i}", ImageFormat.RGBA8888, new Vector2( AccumSize, AccumSize ) );
			targets[i] = RenderTarget.From( accum[i] );
		}
	}

	/// <summary>Each frame, with the level (-1 off). False once it's faded out and has nothing more to draw.</summary>
	public bool Update( Scene scene, int level )
	{
		Fade( level >= 0 );
		if ( fade <= 0 )
		{
			clearAccum = true;
			Detach();
			return level >= 0;
		}
		material ??= Material.FromShader( "shaders/idtech4/powerfx.shader" );
		if ( material is null || mask is null || scene.Camera is not { } sceneCamera )
			return true;
		if ( camera != sceneCamera )
		{
			Detach();
			camera = sceneCamera;
			list ??= new CommandList( "Doom 3 power screen" );
			camera.AddCommandList( list, Stage.AfterPostProcess, 100 );
		}
		Record( Math.Max( level, 0 ) );
		return true;
	}

	void Fade( bool active )
	{
		double now = RealTime.NowDouble;
		if ( active && state == 0 ) { state = 1; stateEnds = now + FadeSeconds; }
		else if ( !active && state == 3 ) { state = 2; stateEnds = now + FadeSeconds; }
		if ( state == 1 && now >= stateEnds ) state = 3;
		else if ( state == 2 && now >= stateEnds ) state = 0;
		fade = state switch
		{
			1 => 1 - (float)((stateEnds - now) / FadeSeconds),
			2 => (float)((stateEnds - now) / FadeSeconds),
			3 => 1,
			_ => 0,
		};
	}

	void Record( int level )
	{
		using var _ = ScopeRecord.Start();
		var previous = accum[current];
		current ^= 1;
		var next = accum[current];
		var screen = camera.ScreenRect.Size;

		list.Reset();
		list.Attributes.GrabFrameTexture( "Doom3PowerFrame" );
		list.Attributes.Set( "Doom3PowerMask", mask );
		list.Attributes.Set( "Doom3PowerLevel", (float)level );
		list.Attributes.Set( "Doom3PowerTime", (float)RealTime.NowDouble );
		list.Attributes.Set( "Doom3PowerFade", fade );
		list.Attributes.Set( "Doom3PowerScreen", new Vector2( screen.x, screen.y ) );

		// The accumulation moves on once per game frame, which the game draws at most 60 times a second: each pass rotates,
		// scales and tints the trail by a fixed step, so stepping every frame at a higher frame rate smears several times faster
		// than the game (seen against doom3-screen-fx-capture, 2026-12-13). Between steps the last accumulation is drawn again.
		double now = RealTime.NowDouble;
		if ( clearAccum || now - lastStep >= StepSeconds || now < lastStep )
		{
			lastStep = clearAccum ? now : Math.Max( lastStep + StepSeconds, now - StepSeconds );
			list.SetRenderTarget( targets[current] );
			list.Attributes.Set( "Doom3PowerAccum", previous );
			list.Attributes.Set( "Doom3PowerPass", clearAccum ? 0f : 1f );
			list.Blit( material );
			list.ClearRenderTarget();
			clearAccum = false;
		}
		else
		{
			current ^= 1;
			next = previous;
		}

		list.Attributes.Set( "Doom3PowerAccum", next );
		list.Attributes.Set( "Doom3PowerPass", 2f );
		list.Blit( material );
	}

	void Detach()
	{
		if ( camera.IsValid() && list is not null )
			camera.RemoveCommandList( list );
		camera = null;
	}

	public void Dispose()
	{
		Detach();
		foreach ( var texture in accum )
			texture?.Dispose();
	}
}
