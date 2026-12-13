namespace IdTech4.Gui;

/// <summary>
/// The text of a GUI's windows, drawn into one texture and drawn from it. The UI costs a few microseconds a glyph each
/// frame, and a monitor can show hundreds, but text seldom changes, so it's only drawn again when some of it does. One
/// texture a GUI, as render targets each take one of the GPU's few thousand storage slots.
/// Each window's clip rect (for text its window doesn't clip, where its glyphs are) gets a region (white text, but for
/// <c>^</c> colours, tinted with its colour when it's drawn), as many texture pixels to a GUI unit as fit (two at most,
/// as world panels draw).
/// Only text that has stayed the same for <see cref="SteadyTime"/> goes in: drawing into a texture starts a new
/// painter each time, which allocates, so text that keeps changing (counters, rects that grow) would have it drawn
/// again every tick. That, and text that doesn't fit even at half a pixel a unit, are drawn glyph by glyph.
/// </summary>
public sealed class GuiTextAtlas : IDisposable
{
	const int MaxSize = 2048, Padding = 2;
	const float MaxDensity = 2, MinDensity = 0.5f;

	/// <summary>The most times text is halved (<see cref="Halvings"/>): a sixteenth of two pixels a unit.</summary>
	public const int MaxHalvings = 5;

	/// <summary>How long text has to stay the same, in seconds, before it's drawn into the texture.</summary>
	const float SteadyTime = 0.5f;

	Texture texture;
	readonly List<(GuiPanel Panel, GuiTextLayout Layout)> packed = [];
	readonly List<(GuiPanel Panel, GuiTextLayout Layout)> steady = [];

	/// <summary>Each window's text when it last changed, and when that was. Two, swapped each update, so it only holds windows still shown.</summary>
	Dictionary<GuiPanel, (GuiTextLayout Layout, float Since)> history = [], nextHistory = [];

	Rect[] regions = [];
	int[] order = [];
	float[] heights = [];

	/// <summary>The textures the text is halved into, in turn (see <see cref="Halvings"/>), made as needed and kept.</summary>
	readonly List<Texture> halves = [];

	/// <summary>
	/// How many times the text is halved across and down after it's drawn, each time into a texture half as wide or high,
	/// for a GUI whose host knows how small it's drawn. The texture has one mip, and the UI samples it with no more than a
	/// bilinear filter, so where many texels fall in one screen pixel the pixel takes the few nearest its middle: the
	/// machinegun's reserve count, whose strokes are under a pixel thick at 960x540, lost its top or bottom stroke on most
	/// frames, as the gun's bob moved it. Drawing it at fewer texels a unit instead only made the fonts' own texels too few
	/// for the same filter; halving averages each two texels into one, as the game's mipmapped fonts do.
	/// </summary>
	public (int Across, int Down) Halvings { get; set; }

	/// <summary>
	/// How long text has to stay the same, in seconds, before it's drawn into the texture (<see cref="SteadyTime"/> unless
	/// its host says otherwise). A weapon screen puts its counters in at once: drawn glyph by glyph they were sampled
	/// without the halvings while the count changed, then drawn from the texture half a second after the last shot, a
	/// visible change of the text each time firing stopped.
	/// </summary>
	public float SteadySeconds { get; set; } = SteadyTime;

	/// <summary>The <see cref="Halvings"/> the texture was drawn with.</summary>
	(int Across, int Down) packedHalvings = (-1, -1);

	/// <summary>The texture, if it's been made (for counting what's used).</summary>
	public Texture Texture => texture;

	/// <summary>Profiler scope for drawing the text into the texture again, under Doom3Gui's GuiTextAtlas.Update.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeRepaint = new( "GuiTextAtlas.Repaint" );

	/// <summary>Profiler scope for halving it (<see cref="Halvings"/>), under the repaint.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeHalve = new( "GuiTextAtlas.Halve" );

	/// <summary>
	/// The halvings for text at <paramref name="pixelsPerUnit"/> screen pixels a GUI unit one way, from <paramref name="current"/>:
	/// as many as leave between one and two texels a screen pixel (a halving's average stays thicker than a texel, so a
	/// pixel can't fall between its texels), changed only once that's well past the next one, so a bob across the line
	/// doesn't draw the text again every frame.
	/// </summary>
	public static int HalvingsFor( float pixelsPerUnit, int current )
	{
		if ( !float.IsFinite( pixelsPerUnit ) || pixelsPerUnit <= 0 )
			return current;
		float wanted = MathF.Log2( MaxDensity / pixelsPerUnit );
		if ( wanted > current - 0.1f && wanted < current + 1.1f )
			return current;
		return Math.Clamp( (int)MathF.Floor( wanted ), 0, MaxHalvings );
	}

	/// <summary>Draws the steady text again if any of it, or which windows have it, changed.</summary>
	public void Update( List<GuiPanel> panels )
	{
		float now = RealTime.Now;
		steady.Clear();
		nextHistory.Clear();
		foreach ( var panel in panels )
		{
			if ( panel.Text is not { } layout || layout.Clip.Width <= 0 || layout.Clip.Height <= 0 )
				continue;
			var since = history.TryGetValue( panel, out var known ) && known.Layout == layout ? known.Since : now;
			nextHistory[panel] = (layout, since);
			if ( now - since >= SteadySeconds )
				steady.Add( (panel, layout) );
		}
		(history, nextHistory) = (nextHistory, history);

		if ( IsSame() )
			return;

		foreach ( var (panel, _) in packed )
			panel.Atlas = null;
		packed.Clear();
		if ( regions.Length < steady.Count )
			regions = new Rect[steady.Count * 2];

		var halvings = Halvings;
		packedHalvings = halvings;
		// Regions start and end on whole texels of the last half, with a gap that stays a texel or two in it.
		int step = 1 << Math.Max( halvings.Across, halvings.Down );
		float density = MaxDensity;
		int width, height;
		while ( !TryPack( density, step, out width, out height ) )
		{
			density *= 0.8f;
			if ( density < MinDensity )
				return;
		}
		if ( steady.Count == 0 )
			return;

		using var profile = ScopeRepaint.Start();
		if ( texture is null || texture.Width < width || texture.Height < height )
		{
			int wide = Math.Max( width, texture?.Width ?? 0 ), high = Math.Max( height, texture?.Height ?? 0 );
			texture?.Dispose();
			texture = Texture.CreateRenderTarget().WithSize( RoundUp( wide ), RoundUp( high ) ).WithFormat( ImageFormat.RGBA8888 ).Create( "doom3 gui text" );
		}
		using ( var painter = Painter.Begin( texture ) )
		{
			painter.Clear( Color.Transparent );
			painter.Stroke = Stroke.None;
			for ( int i = 0; i < steady.Count; i++ )
			{
				var (panel, layout) = steady[i];
				using var scope = painter.Scope();
				painter.Translate( regions[i].Left, regions[i].Top );
				painter.Scale( density );
				painter.Translate( -layout.Clip.Left, -layout.Clip.Top );
				painter.Clip( layout.Clip );
				panel.DrawGlyphs( painter, layout, Color.White, layout.Clip );
			}
		}

		var shown = Halve( halvings );
		float across = 1 << halvings.Across, down = 1 << halvings.Down;
		var scale = new Vector2( density / across, density / down );
		for ( int i = 0; i < steady.Count; i++ )
		{
			var r = regions[i];
			steady[i].Panel.Atlas = (shown, new Rect( r.Left / across, r.Top / down, r.Width / across, r.Height / down ), scale, steady[i].Layout);
			packed.Add( steady[i] );
		}
	}

	/// <summary>
	/// The texture halved <paramref name="halvings"/> times, across and down together while both have some left: each
	/// draw is to a texture exactly half the size, so the bilinear filter's sample, between texels, is their average.
	/// </summary>
	Texture Halve( (int Across, int Down) halvings )
	{
		int steps = Math.Max( halvings.Across, halvings.Down );
		if ( steps > 0 )
		{
			using var _ = ScopeHalve.Start();
			var source = texture;
			int wide = texture.Width, high = texture.Height;
			for ( int i = 0; i < steps; i++ )
			{
				if ( i < halvings.Across )
					wide /= 2;
				if ( i < halvings.Down )
					high /= 2;
				if ( halves.Count <= i )
					halves.Add( null );
				if ( halves[i] is not { } target || target.Width != wide || target.Height != high )
				{
					halves[i]?.Dispose();
					halves[i] = target = Texture.CreateRenderTarget().WithSize( wide, high ).WithFormat( ImageFormat.RGBA8888 ).Create( "doom3 gui text half" );
				}
				using ( var painter = Painter.Begin( target ) )
				{
					painter.Clear( Color.Transparent );
					painter.Stroke = Stroke.None;
					painter.Fill = Fill.Image( source, Color.White, Sandbox.UI.Length.Pixels( wide ), Sandbox.UI.Length.Pixels( high ) );
					painter.Rect( new Rect( 0, 0, wide, high ) );
				}
				source = target;
			}
		}
		// Halves no longer needed (fewer halvings than before) are let go.
		while ( halves.Count > steps )
		{
			halves[^1]?.Dispose();
			halves.RemoveAt( halves.Count - 1 );
		}
		return steps > 0 ? halves[steps - 1] : texture;
	}

	static int RoundUp( int size ) => Math.Min( (size + 255) / 256 * 256, MaxSize );

	/// <summary>Whether the steady text is what's in the texture.</summary>
	bool IsSame()
	{
		if ( steady.Count != packed.Count || (steady.Count > 0 && texture is null) || packedHalvings != Halvings )
			return false;
		for ( int i = 0; i < steady.Count; i++ )
		{
			if ( steady[i] != packed[i] )
				return false;
		}
		return true;
	}

	/// <summary>
	/// Shelves, tallest first, in a texture of at most <see cref="MaxSize"/> square, each region starting on a multiple of
	/// <paramref name="step"/> texels, with a gap of <see cref="Padding"/> times that.
	/// </summary>
	bool TryPack( float density, int step, out int width, out int height )
	{
		width = height = 0;
		// Tallest first, without sorting the list itself (its order is what's compared next time) or allocating.
		if ( order.Length < steady.Count )
		{
			order = new int[steady.Count * 2];
			heights = new float[steady.Count * 2];
		}
		for ( int i = 0; i < steady.Count; i++ )
		{
			order[i] = i;
			heights[i] = -steady[i].Layout.Clip.Height;
		}
		Array.Sort( heights, order, 0, steady.Count );
		int pad = Padding * step;
		int x = 0, y = 0, shelf = 0;
		for ( int n = 0; n < steady.Count; n++ )
		{
			int i = order[n];
			int w = RoundTo( (int)MathF.Ceiling( steady[i].Layout.Clip.Width * density ), step ) + pad;
			int h = RoundTo( (int)MathF.Ceiling( steady[i].Layout.Clip.Height * density ), step ) + pad;
			if ( w > MaxSize || h > MaxSize )
				return false;
			if ( x + w > MaxSize )
			{
				y += shelf;
				x = 0;
				shelf = 0;
			}
			if ( y + h > MaxSize )
				return false;
			regions[i] = new Rect( x, y, w - pad, h - pad );
			x += w;
			shelf = Math.Max( shelf, h );
			width = Math.Max( width, x );
			height = Math.Max( height, y + h );
		}
		return true;
	}

	static int RoundTo( int size, int step ) => (size + step - 1) / step * step;

	public void Dispose()
	{
		foreach ( var (panel, _) in packed )
			panel.Atlas = null;
		packed.Clear();
		steady.Clear();
		history.Clear();
		texture?.Dispose();
		texture = null;
		foreach ( var half in halves )
			half?.Dispose();
		halves.Clear();
		packedHalvings = (-1, -1);
	}
}
