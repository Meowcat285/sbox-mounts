using IdTech4.Formats;
using Sandbox.Rendering;

namespace IdTech4;

/// <summary>
/// Draws the map's fog and blend lights (<see cref="Doom3Light.IsVolume"/>) over what each camera drew, once the translucent
/// pass is done, as Doom3.exe draws them after every shader pass but the post-process ones (RB_STD_DrawView 0x4be5e4 →
/// RB_STD_FogAllLights 0x4be220). The game redraws the surfaces in the light with depth EQUAL, so it's the opaque surface at
/// each pixel that's fogged or blended; here a pass of the mount's own shader (<c>shaders/idtech4/foglight.shader</c>) finds
/// that surface from the depth buffer instead, so everything in the light's box is reached, whatever drew it.
/// </summary>
/// <remarks>
/// <para>
/// Fog (RB_FogPass 0x4bdef0): the light's stage colour (r, g, b, a), alpha the colour's clamped alpha times <c>_fog</c> at
/// <c>s = 0.5 + 0.5 depth / distance</c>, <c>t = 0.5</c> (distance the stage alpha when over 1, else 500; depth along the
/// view) times <c>_fogEnter</c> at the view's and the point's distance above the box's top face (×0.001 + 0.5078125),
/// blended over by that alpha. Geometry past the box is fogged at the box's far side, which the game draws as well.
/// </para>
/// <para>
/// Blend (RB_BlendLight 0x4bdbd0): the stage colour times its image at the light's projection and its falloff image,
/// blended by the stage's own blend; only inside the light's box.
/// </para>
/// <para>
/// Everything's done in gamma space, as the game's framebuffer was. Each frame the lights' state goes into one record
/// texture (<see cref="Texels"/> texels a light); the pass loops over them in entity order. On a map without such lights
/// the list only draws what's drawn last (<see cref="DrawnLastTag"/>), and on one without that either no camera gets it.
/// </para>
/// </remarks>
[Title( "Doom 3 Fog Lights" ), Category( "Doom 3" ), Icon( "foggy" )]
public sealed class Doom3FogLights : Component
{
	/// <summary>Names the shader reads. Keep in step with <c>foglight.shader</c>.</summary>
	public const string FrameAttribute = "Doom3FogFrame";
	const string RecordsAttribute = "Doom3FogRecords";
	const string FogAttribute = "Doom3FogImage";
	const string EnterAttribute = "Doom3FogEnterImage";

	/// <summary>A light's record: its box's S, T and falloff planes, its colour, then two texels of what it is.</summary>
	public const int Texels = 6;

	/// <summary>The most lights drawn at once (the campaign's most on one map is 37, phobos1).</summary>
	public const int MaxLights = 128;

	/// <summary>
	/// What the map draws after everything else (heat haze and other surfaces that read the screen, see
	/// <c>MapBatches.BuildPostProcess</c>) is tagged so. The game draws those after the fog and blend lights (RB_STD_DrawView
	/// 0x4be5e4: RB_STD_FogAllLights, then the post-process shader passes), so cameras leave them out and the list draws them
	/// itself, after the fog if there is any, with the frame copied for them to bend (fog included, as the game's
	/// <c>_currentRender</c> is taken for the first of them). It's done in one list because the engine drops what a list binds
	/// when its stage ends: a copy taken in an earlier stage never reaches the scene's models. The engine's own copy
	/// (<c>bWantsFBCopyTexture</c>) does, but it's taken for the first reader in the translucent pass, and smoke that the
	/// camera is inside can be drawn after that, so haze cuts holes in it (Mars City 2's vents).
	/// </summary>
	public const string DrawnLastTag = "doom3_drawn_last";

	/// <summary>What the copy that heat haze bends is bound as. Keep in step with <c>surface.shader</c>.</summary>
	public const string ScreenAttribute = "Doom3FrameCopy";

	CommandList list;
	Material material;
	Texture records;
	float[] data;
	readonly HashSet<CameraComponent> cameras = [];
	readonly List<Doom3Light> lights = [];
	readonly List<Doom3Light> volumeLights = [];
	int volumeLightsAt = -1;
	Scene volumeLightsScene;

	/// <summary>The renderers of what's drawn last that the list draws, looked for now and then (they can be made and removed).</summary>
	readonly List<Renderer> drawnLast = [];
	RealTimeSince sinceScan;
	bool scanned;
	/// <summary>Whether the list, as it's recorded, has the fog pass in it.</summary>
	bool recordedFog;

	static Texture fogImage, fogEnterImage;

	// Profiler scopes, under the engine's IdTech4.Doom3FogLights.PreRender.
	static readonly Sandbox.Diagnostics.ProfileScope ScopeCollect = new( "Doom3FogLights.Collect" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeScan = new( "Doom3FogLights.ScanDrawnLast" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeWrite = new( "Doom3FogLights.Write" );

	protected override void OnPreRender()
	{
		lights.Clear();
		using ( ScopeCollect.Start() )
		{
			// The volume lights, looked for again only when lights start, are enabled or disabled, or go away; whether each is
			// active is read every frame.
			if ( volumeLightsAt != Doom3Light.SetChanges || volumeLightsScene != Scene )
			{
				(volumeLightsAt, volumeLightsScene) = (Doom3Light.SetChanges, Scene);
				volumeLights.Clear();
				foreach ( var light in Scene.GetAllComponents<Doom3Light>() )
				{
					if ( light.IsVolume )
						volumeLights.Add( light );
				}
			}
			foreach ( var light in volumeLights )
			{
				if ( light.IsValid() && light.IsVolume && light.Active )
					lights.Add( light );
			}
		}
		bool changed;
		using ( ScopeScan.Start() )
			changed = ScanDrawnLast();
		bool fog = lights.Count > 0 && MakeFog();
		if ( !fog && drawnLast.Count == 0 )
		{
			Detach();
			return;
		}
		if ( list is null || changed || fog != recordedFog )
			Record( fog );

		if ( fog )
		{
			using var profile = ScopeWrite.Start();
			lights.Sort( ( a, b ) => a.EntityNumber.CompareTo( b.EntityNumber ) );
			int count = Math.Min( lights.Count, MaxLights );
			Array.Clear( data );
			for ( int i = 0; i < count; i++ )
				lights[i].WriteVolume( data, i * Texels * 4 );
			// How many: the row after the last light's (a list's attributes are recorded with it, not set per frame)
			data[Texels * MaxLights * 4] = count;
			records.Update<float>( data );
		}

		// Cameras come and go (the player's is made after the map), so each is given the list when it's first seen
		foreach ( var camera in Scene.GetAllComponents<CameraComponent>() )
		{
			if ( cameras.Add( camera ) )
			{
				camera.AddCommandList( list, Stage.AfterTransparent, 0 );
				camera.RenderExcludeTags.Add( DrawnLastTag );
			}
		}
		cameras.RemoveWhere( x => !x.IsValid() );
	}

	/// <summary>What the fog pass needs, made the first time there's a light for it. Gives whether it's there.</summary>
	bool MakeFog()
	{
		if ( records is not null )
			return true;
		material ??= Material.FromShader( "shaders/idtech4/foglight.shader" );
		if ( material is null )
			return false;
		data = new float[Texels * (MaxLights + 1) * 4];
		records = Texture.Create( Texels, MaxLights + 1, ImageFormat.RGBA32323232F ).WithName( "doom3 fog light records" ).WithData( data ).Finish();
		fogImage ??= FogImages.Fog();
		fogEnterImage ??= FogImages.FogEnter();
		return true;
	}

	/// <summary>What the list does: with fog, copy the frame and the blit; then what's drawn last over a new copy.</summary>
	void Record( bool fog )
	{
		list ??= new CommandList( "Doom 3 fog lights and heat haze" );
		list.Reset();
		recordedFog = fog;
		if ( fog )
		{
			list.Attributes.GrabFrameTexture( FrameAttribute );
			list.Attributes.Set( RecordsAttribute, records );
			list.Attributes.Set( FogAttribute, fogImage );
			list.Attributes.Set( EnterAttribute, fogEnterImage );
			list.Blit( material );
		}
		if ( drawnLast.Count == 0 )
			return;
		list.Attributes.GrabFrameTexture( ScreenAttribute );
		foreach ( var renderer in drawnLast )
			list.DrawRenderer( renderer );
	}

	/// <summary>Looks for what's drawn last (every half second, or at once if one went). Gives whether that changed.</summary>
	bool ScanDrawnLast()
	{
		bool gone = drawnLast.Any( x => !x.IsValid() || !x.Active );
		if ( scanned && !gone && sinceScan < 0.5f )
			return false;
		scanned = true;
		sinceScan = 0;
		var found = Scene.FindAllWithTag( DrawnLastTag )
			.Select( x => x.Components.Get<Renderer>() )
			.Where( x => x.IsValid() && x.Active )
			.ToList();
		if ( found.SequenceEqual( drawnLast ) )
			return false;
		drawnLast.Clear();
		drawnLast.AddRange( found );
		return true;
	}

	void Detach()
	{
		foreach ( var camera in cameras )
		{
			if ( !camera.IsValid() )
				continue;
			if ( list is not null )
				camera.RemoveCommandList( list );
			camera.RenderExcludeTags.Remove( DrawnLastTag );
		}
		cameras.Clear();
	}

	protected override void OnDisabled()
	{
		Detach();
		list = null;
		drawnLast.Clear();
		scanned = false;
		records?.Dispose();
		records = null;
	}
}

/// <summary>
/// The two images Doom3.exe makes for fog lights, byte for byte as its generators make them (RGBA, 255 in colour).
/// </summary>
public static class FogImages
{
	/// <summary>
	/// <c>_fog</c> (generator 0x479C30): 128 by 128; a table falls from 1 by ×0.982 a step over 256 steps, and a texel's alpha
	/// is 1 minus the table at its distance from the middle (texel 64, 64) over 63, times 255; the outermost rows and columns
	/// are 255.
	/// </summary>
	public static byte[] FogPixels()
	{
		// The game keeps the product on the FPU at extended precision and stores each step as a float
		var table = new float[256];
		double value = 1;
		for ( int i = 0; i < 256; i++ )
		{
			table[i] = (float)value;
			value *= 0.982f;
		}
		var pixels = new byte[128 * 128 * 4];
		for ( int x = 0; x < 128; x++ )
		{
			for ( int y = 0; y < 128; y++ )
			{
				int d2 = (x - 64) * (x - 64) + (y - 64) * (y - 64);
				int index = Math.Clamp( (int)(MathF.Sqrt( d2 ) * (1f / 63f) * 255f), 0, 255 );
				int alpha = (int)((1.0 - table[index]) * 255.0);
				if ( x == 0 || x == 127 || y == 0 || y == 127 )
					alpha = 255;
				int o = (y * 128 + x) * 4;
				pixels[o] = pixels[o + 1] = pixels[o + 2] = 255;
				pixels[o + 3] = (byte)alpha;
			}
		}
		return pixels;
	}

	/// <summary><c>_fogEnter</c> (generator 0x479F60): 64 by 64, alpha <see cref="Fraction"/>( x − 32, y − 32 ) × 255.</summary>
	public static byte[] FogEnterPixels()
	{
		var pixels = new byte[64 * 64 * 4];
		for ( int x = 0; x < 64; x++ )
		{
			for ( int y = 0; y < 64; y++ )
			{
				int alpha = Math.Clamp( (int)(Fraction( x - 32, y - 32 ) * 255f), 0, 255 );
				int o = (y * 64 + x) * 4;
				pixels[o] = pixels[o + 1] = pixels[o + 2] = 255;
				pixels[o + 3] = (byte)alpha;
			}
		}
		return pixels;
	}

	/// <summary>
	/// How much of the fog shows between a view at height <paramref name="a"/> and a point at height <paramref name="b"/> above
	/// the fog's top, in texels (Doom3.exe 0x479DB0, taken over operation by operation).
	/// </summary>
	public static float Fraction( float a, float b )
	{
		float d = MathF.Abs( b - a );
		if ( b > 0 && a > 0 )
			return 0;
		if ( b < -8 && a < -8 )
			return 1;
		float top = b > 0 ? b : a > 0 ? a : 0;
		float hi = a > b ? a : b, lo = a > b ? b : a;
		if ( hi > 0 )
			hi = 0;
		if ( lo < -8 )
			lo = -8;
		if ( d == 0 )
			return -(0.125f * a);
		float r = (d - top - (hi - lo) * (1 - (lo + hi) * 0.125f * -0.5f)) / d;
		float q = (a < b ? a : b) / -30f;
		if ( q >= 1 )
			return 1;
		return q + r * (1 - q);
	}

	internal static Texture Fog() => Texture.Create( 128, 128 ).WithName( "doom3 _fog" ).WithData( FogPixels() ).Finish();

	internal static Texture FogEnter() => Texture.Create( 64, 64 ).WithName( "doom3 _fogEnter" ).WithData( FogEnterPixels() ).Finish();
}
