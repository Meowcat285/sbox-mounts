using IdTech4.Formats;
using Sandbox.UI;

namespace IdTech4.Gui;

/// <summary>
/// Draws <see cref="GuiMasked"/> layers: stages that the game blends by the destination's alpha a <c>maskcolor</c>
/// stage wrote. A UI draw has one picture, and the painter's per-fill mask isn't public, so the stage can't be
/// multiplied by the mask's picture in one draw.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One masked stage blended over what's there (33 of the 48 such GUI materials, among them <c>gui/static</c>
/// and <c>gui/mainmenu/star3</c>): the stage is drawn opaque in a painter layer the size of the
/// window, masked by the mask stage's picture where that stage puts it, at the mask stage's alpha. That's
/// src·m + dst·(1 − m), the game's blend. Measured (F4b, Mars City 1, 8 such GUIs in view): about +0.15 ms of GPU and
/// nothing on the CPU or in allocations that the noise shows. A texture painted once a frame and shared by every
/// window (all GUIs share the scene's time) measured costlier: +0.3 to 0.4 ms of CPU and 30 to 85 KiB allocated a
/// frame, as each <c>Painter.Begin( texture )</c> makes a new context whose layers allocate.</item>
/// <item>Several masked stages, or added ones (the other 15): each changes the alpha the next is drawn by, which the
/// painter can't do, so they're worked out on the CPU as the game blends (in gamma space), at most 128 texels each way,
/// for each set of colours, skipping texels the mask leaves out. Of these only <c>gui/alphalabs/fragbgmask</c> is on
/// a GUI in the maps (the frag chamber consoles): that GUI's drawing measured about 1.7 ms of CPU a frame.</item>
/// </list>
/// </remarks>
public sealed class GuiMaskBaker
{
	// Profiler scopes, under GuiPanel.DrawMaterial: the painter-layer path and the CPU path.
	static readonly Sandbox.Diagnostics.ProfileScope ScopeSimple = new( "GuiMaskBaker.DrawLayer" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeWorkedOut = new( "GuiMaskBaker.DrawWorkedOut" );

	/// <summary>
	/// Draws a masked layer over <paramref name="bounds"/>. <paramref name="maskAlpha"/> is the mask stage's alpha; the
	/// matrices get <paramref name="scaleX"/> and <paramref name="scaleY"/> (matscalex, matscaley).
	/// </summary>
	internal void Draw( Painter painter, GuiMasked masked, Rect bounds, float time, float[] parms, float maskAlpha, float scaleX, float scaleY )
	{
		if ( masked.IsSimple )
		{
			using ( ScopeSimple.Start() )
				DrawSimple( painter, masked, bounds, time, parms, maskAlpha, scaleX, scaleY );
		}
		else
		{
			using ( ScopeWorkedOut.Start() )
				DrawWorkedOut( painter, masked, bounds, time, parms, maskAlpha, scaleX, scaleY );
		}
	}

	// ---- One masked stage, through a layer.

	/// <summary>
	/// The stage, opaque (its own alpha only reaches the destination's alpha, which nothing after it reads), in a layer
	/// over the window, through the mask stage's picture placed and turned by that stage's matrix, at its alpha.
	/// </summary>
	static void DrawSimple( Painter painter, GuiMasked masked, Rect bounds, float time, float[] parms, float maskAlpha, float scaleX, float scaleY )
	{
		var stage = masked.Stages[0];
		if ( stage.Condition.Evaluate( time, parms ) == 0 )
			return;
		if ( TileOf( masked.Mask, bounds, time, parms, scaleX, scaleY ) is not { } maskTile
			|| TileOf( stage, bounds, time, parms, scaleX, scaleY ) is not { } stageTile )
			return;
		var mask = new Painter.Mask( masked.Mask.Texture, new Rect( maskTile.Position, maskTile.Size ), MaskMode.Alpha,
			masked.Mask.Clamps ? BackgroundRepeat.Clamp : BackgroundRepeat.Repeat, maskTile.Angle );
		var layer = painter.BeginLayer( bounds, Math.Clamp( maskAlpha, 0, 1 ), null, mask );
		var tint = new Color( Math.Clamp( stage.Color[0].Evaluate( time, parms ), 0, 1 ), Math.Clamp( stage.Color[1].Evaluate( time, parms ), 0, 1 ),
			Math.Clamp( stage.Color[2].Evaluate( time, parms ), 0, 1 ), 1 );
		var fill = Fill.Image( stage.Texture, tint, Length.Pixels( stageTile.Size.x ), Length.Pixels( stageTile.Size.y ),
			Length.Pixels( stageTile.Position.x ), Length.Pixels( stageTile.Position.y ), stage.Clamps ? BackgroundRepeat.Clamp : BackgroundRepeat.Repeat );
		painter.Fill = stageTile.Angle != 0 ? fill.WithRotation( stageTile.Angle ) : fill;
		painter.Rect( bounds );
		layer.Dispose();
	}

	/// <summary>
	/// How many texels a picture worked out on the CPU has: twice as many as the stages' pictures have across a window,
	/// to a power of 2, 64 to <see cref="MaxWorkedOut"/>. It's filtered twice (here, then where it's drawn), so it's
	/// given more texels than the game samples from.
	/// </summary>
	static (int, int) SizeOf( GuiMasked masked, float scaleX, float scaleY, float time, float[] parms )
	{
		float across = 0, down = 0;
		foreach ( var image in masked.Stages.Prepend( masked.Mask ) )
		{
			var m = image.Matrix;
			float m00 = m.M00.Evaluate( time, parms ) * scaleX, m01 = m.M01.Evaluate( time, parms ) * scaleY;
			float m10 = m.M10.Evaluate( time, parms ) * scaleX, m11 = m.M11.Evaluate( time, parms ) * scaleY;
			int w = image.Texture?.Width ?? image.Pixels.Width, h = image.Texture?.Height ?? image.Pixels.Height;
			across = MathF.Max( across, w * MathF.Sqrt( m00 * m00 + m10 * m10 ) );
			down = MathF.Max( down, h * MathF.Sqrt( m01 * m01 + m11 * m11 ) );
		}
		static int Size( float texels )
		{
			int size = 64;
			while ( size < MaxWorkedOut && size < texels * 2 )
				size *= 2;
			return size;
		}
		return (Size( across ), Size( down ));
	}

	static (Vector2 Position, Vector2 Size, float Angle)? TileOf( GuiMaskImage image, Rect bounds, float time, float[] parms, float scaleX, float scaleY )
	{
		var m = image.Matrix;
		return GuiPanel.Tile( bounds, m.M00.Evaluate( time, parms ) * scaleX, m.M01.Evaluate( time, parms ) * scaleY, m.M02.Evaluate( time, parms ),
			m.M10.Evaluate( time, parms ) * scaleX, m.M11.Evaluate( time, parms ) * scaleY, m.M12.Evaluate( time, parms ) );
	}

	// ---- Several masked stages, or added ones, worked out on the CPU.

	sealed class WorkedOut
	{
		public GuiMasked Masked;
		public float ScaleX, ScaleY, Time = float.NaN;
		public float[] Values;
		public int Width, Height, LastUsed;
		public byte[] Over, Added;
		public Texture OverTexture, AddedTexture;
		public bool HasOver, HasAdded;

		/// <summary>The mask's alpha at each texel, kept while its matrix stays the same (the masks of the game's materials don't move).</summary>
		public float[] MaskAlpha;
		public float[] MaskMatrix;
	}

	readonly List<WorkedOut> workedOut = [];
	int frame;
	float frameTime = float.NaN;

	/// <summary>Largest size worked out on the CPU, each way.</summary>
	const int MaxWorkedOut = 128;

	void DrawWorkedOut( Painter painter, GuiMasked masked, Rect bounds, float time, float[] parms, float maskAlpha, float scaleX, float scaleY )
	{
		if ( time != frameTime )
		{
			frameTime = time;
			frame++;
			// Those not drawn for a while are let go.
			for ( int i = workedOut.Count - 1; i >= 0; i-- )
			{
				if ( workedOut[i].LastUsed < frame - 60 )
				{
					workedOut[i].OverTexture?.Dispose();
					workedOut[i].AddedTexture?.Dispose();
					workedOut.RemoveAt( i );
				}
			}
		}

		// What it depends on besides the time: the mask's alpha and each stage's colour (or 0 for a stage that's off).
		int count = 1 + masked.Stages.Length * 4;
		WorkedOut entry = null;
		foreach ( var w in workedOut )
		{
			if ( w.Masked == masked && w.ScaleX == scaleX && w.ScaleY == scaleY && SameValues( w.Values, masked, time, parms, maskAlpha ) )
			{
				entry = w;
				break;
			}
		}
		if ( entry is null )
		{
			// One of the same material and matscale not drawn this frame is reused for these values.
			entry = workedOut.FirstOrDefault( w => w.Masked == masked && w.ScaleX == scaleX && w.ScaleY == scaleY && w.LastUsed < frame );
			if ( entry is null )
			{
				var (width, height) = SizeOf( masked, scaleX, scaleY, time, parms );
				width = Math.Min( width, MaxWorkedOut );
				height = Math.Min( height, MaxWorkedOut );
				entry = new WorkedOut { Masked = masked, ScaleX = scaleX, ScaleY = scaleY, Width = width, Height = height, Values = new float[count] };
				workedOut.Add( entry );
			}
			Values( entry.Values, masked, time, parms, maskAlpha );
			entry.Time = float.NaN;
		}
		entry.LastUsed = frame;
		if ( entry.Time != time )
		{
			Work( entry, time, parms );
			entry.Time = time;
		}

		float kx = bounds.Width / entry.Width, ky = bounds.Height / entry.Height;
		if ( entry.HasOver )
		{
			painter.Fill = Fill.Image( entry.OverTexture, Color.White, Length.Pixels( entry.Width * kx ), Length.Pixels( entry.Height * ky ), null, null, BackgroundRepeat.Clamp );
			painter.Rect( bounds );
		}
		if ( entry.HasAdded )
		{
			painter.BlendMode = BlendMode.Lighten;
			painter.Fill = Fill.Image( entry.AddedTexture, Color.White, Length.Pixels( entry.Width * kx ), Length.Pixels( entry.Height * ky ), null, null, BackgroundRepeat.Clamp );
			painter.Rect( bounds );
			painter.BlendMode = BlendMode.Normal;
		}
	}

	static void Values( float[] values, GuiMasked masked, float time, float[] parms, float maskAlpha )
	{
		values[0] = maskAlpha;
		for ( int s = 0; s < masked.Stages.Length; s++ )
		{
			var stage = masked.Stages[s];
			bool on = stage.Condition.Evaluate( time, parms ) != 0;
			for ( int c = 0; c < 4; c++ )
				values[1 + s * 4 + c] = on ? Math.Clamp( stage.Color[c].Evaluate( time, parms ), 0, 1 ) : 0;
		}
	}

	static bool SameValues( float[] values, GuiMasked masked, float time, float[] parms, float maskAlpha )
	{
		if ( values[0] != maskAlpha )
			return false;
		for ( int s = 0; s < masked.Stages.Length; s++ )
		{
			var stage = masked.Stages[s];
			bool on = stage.Condition.Evaluate( time, parms ) != 0;
			for ( int c = 0; c < 4; c++ )
			{
				if ( values[1 + s * 4 + c] != (on ? Math.Clamp( stage.Color[c].Evaluate( time, parms ), 0, 1 ) : 0) )
					return false;
			}
		}
		return true;
	}

	/// <summary>
	/// The game's blending, per texel, in its (gamma) space. With what was there as D, the colour after each stage is
	/// kept as P + T·D, and the destination's alpha as A (the mask's to start with). Drawn as P / (1 − T) over D by
	/// 1 − T where nothing's added (P is then no more than 1 − T); otherwise as black by 1 − T, then P added.
	/// Where the game clamps the colour between stages (only added stages can go over 1) isn't followed.
	/// </summary>
	static void Work( WorkedOut entry, float time, float[] parms )
	{
		var masked = entry.Masked;
		int width = entry.Width, height = entry.Height, stageCount = masked.Stages.Length;
		var values = entry.Values;
		Span<float> m = stackalloc float[6 * (stageCount + 1)];
		for ( int s = 0; s <= stageCount; s++ )
		{
			var image = s == 0 ? masked.Mask : masked.Stages[s - 1];
			var mat = image.Matrix;
			m[s * 6] = mat.M00.Evaluate( time, parms ) * entry.ScaleX;
			m[s * 6 + 1] = mat.M01.Evaluate( time, parms ) * entry.ScaleY;
			m[s * 6 + 2] = mat.M02.Evaluate( time, parms );
			m[s * 6 + 3] = mat.M10.Evaluate( time, parms ) * entry.ScaleX;
			m[s * 6 + 4] = mat.M11.Evaluate( time, parms ) * entry.ScaleY;
			m[s * 6 + 5] = mat.M12.Evaluate( time, parms );
		}
		bool anyAdded = masked.Stages.Any( x => x.Dest == BlendFactor.One );
		Span<bool> on = stackalloc bool[stageCount];
		for ( int s = 0; s < stageCount; s++ )
			on[s] = masked.Stages[s].Condition.Evaluate( time, parms ) != 0;
		entry.Over ??= new byte[width * height * 4];
		if ( anyAdded )
			entry.Added ??= new byte[width * height * 4];
		bool hasOver = false, hasAdded = false;
		Span<float> sample = stackalloc float[4];

		// The mask's alpha, sampled again only when its matrix changes.
		bool maskMoved = entry.MaskAlpha is null;
		entry.MaskMatrix ??= new float[6];
		for ( int k = 0; k < 6; k++ )
		{
			if ( entry.MaskMatrix[k] != m[k] )
				maskMoved = true;
			entry.MaskMatrix[k] = m[k];
		}
		if ( maskMoved )
		{
			entry.MaskAlpha ??= new float[width * height];
			for ( int y = 0; y < height; y++ )
			{
				float v = (y + 0.5f) / height;
				for ( int x = 0; x < width; x++ )
				{
					float u = (x + 0.5f) / width;
					Sample( masked.Mask, m[0] * u + m[1] * v + m[2], m[3] * u + m[4] * v + m[5], sample );
					entry.MaskAlpha[y * width + x] = sample[3];
				}
			}
		}

		for ( int y = 0; y < height; y++ )
		{
			float v = (y + 0.5f) / height;
			for ( int x = 0; x < width; x++ )
			{
				float u = (x + 0.5f) / width;
				int i = (y * width + x) * 4;
				float a = entry.MaskAlpha[y * width + x] * values[0];
				// Where the mask leaves no alpha, no stage draws anything and none adds to the alpha.
				if ( a <= 0 )
				{
					entry.Over[i] = entry.Over[i + 1] = entry.Over[i + 2] = entry.Over[i + 3] = 0;
					if ( anyAdded )
					{
						entry.Added[i] = entry.Added[i + 1] = entry.Added[i + 2] = 0;
						entry.Added[i + 3] = 255;
					}
					continue;
				}
				float pr = 0, pg = 0, pb = 0, t = 1;
				for ( int s = 0; s < stageCount; s++ )
				{
					if ( !on[s] )
						continue;
					var stage = masked.Stages[s];
					int o = (s + 1) * 6;
					Sample( stage, m[o] * u + m[o + 1] * v + m[o + 2], m[o + 3] * u + m[o + 4] * v + m[o + 5], sample );
					float cr = sample[0] * values[1 + s * 4], cg = sample[1] * values[2 + s * 4], cb = sample[2] * values[3 + s * 4];
					float sa = sample[3] * values[4 + s * 4];
					if ( stage.Dest == BlendFactor.One )
					{
						pr += a * cr; pg += a * cg; pb += a * cb;
						a = MathF.Min( 1, a * (1 + sa) );
					}
					else
					{
						pr = a * cr + (1 - a) * pr; pg = a * cg + (1 - a) * pg; pb = a * cb + (1 - a) * pb;
						t *= 1 - a;
						a = MathF.Min( 1, a * (1 + sa - a) );
					}
				}
				float cover = 1 - t;
				if ( anyAdded )
				{
					entry.Over[i] = entry.Over[i + 1] = entry.Over[i + 2] = 0;
					entry.Over[i + 3] = ToByte( cover );
					entry.Added[i] = ToByte( pr );
					entry.Added[i + 1] = ToByte( pg );
					entry.Added[i + 2] = ToByte( pb );
					entry.Added[i + 3] = 255;
					hasAdded |= pr > 0 || pg > 0 || pb > 0;
				}
				else
				{
					entry.Over[i] = ToByte( cover > 0 ? pr / cover : 0 );
					entry.Over[i + 1] = ToByte( cover > 0 ? pg / cover : 0 );
					entry.Over[i + 2] = ToByte( cover > 0 ? pb / cover : 0 );
					entry.Over[i + 3] = ToByte( cover );
				}
				hasOver |= cover > 0;
			}
		}
		entry.HasOver = hasOver;
		entry.HasAdded = hasAdded;
		if ( hasOver )
			Upload( ref entry.OverTexture, entry.Over, width, height );
		if ( hasAdded )
			Upload( ref entry.AddedTexture, entry.Added, width, height );
	}

	static byte ToByte( float value ) => (byte)Math.Clamp( (int)(value * 255 + 0.5f), 0, 255 );

	static void Upload( ref Texture texture, byte[] pixels, int width, int height )
	{
		if ( texture is null || !texture.IsValid() )
			texture = Texture.Create( width, height ).WithDynamicUsage().WithData( pixels ).WithName( "doom3 gui masked stages" ).Finish();
		else
			texture.Update( pixels );
	}

	/// <summary>A picture's colour at (s, t), filtered between its four nearest texels, repeated or clamped, as 0 to 1.</summary>
	static void Sample( GuiMaskImage image, float s, float t, Span<float> result )
	{
		var pixels = image.Pixels;
		int w = pixels.Width, h = pixels.Height;
		float fx = s * w - 0.5f, fy = t * h - 0.5f;
		int x0 = (int)MathF.Floor( fx ), y0 = (int)MathF.Floor( fy );
		float ax = fx - x0, ay = fy - y0;
		int x1 = x0 + 1, y1 = y0 + 1;
		if ( image.Clamps )
		{
			x0 = Math.Clamp( x0, 0, w - 1 ); x1 = Math.Clamp( x1, 0, w - 1 );
			y0 = Math.Clamp( y0, 0, h - 1 ); y1 = Math.Clamp( y1, 0, h - 1 );
		}
		else
		{
			x0 = ((x0 % w) + w) % w; x1 = ((x1 % w) + w) % w;
			y0 = ((y0 % h) + h) % h; y1 = ((y1 % h) + h) % h;
		}
		var p = pixels.Pixels;
		int i00 = (y0 * w + x0) * 4, i10 = (y0 * w + x1) * 4, i01 = (y1 * w + x0) * 4, i11 = (y1 * w + x1) * 4;
		for ( int c = 0; c < 4; c++ )
		{
			float top = p[i00 + c] + (p[i10 + c] - p[i00 + c]) * ax;
			float bottom = p[i01 + c] + (p[i11 + c] - p[i01 + c]) * ax;
			result[c] = (top + (bottom - top) * ay) / 255f;
		}
	}
}
