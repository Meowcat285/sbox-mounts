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

	/// <summary>The texture, if it's been made (for counting what's used).</summary>
	public Texture Texture => texture;

	/// <summary>Profiler scope for drawing the text into the texture again, under Doom3Gui's GuiTextAtlas.Update.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeRepaint = new( "GuiTextAtlas.Repaint" );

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
			if ( now - since >= SteadyTime )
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

		float density = MaxDensity;
		int width, height;
		while ( !TryPack( density, out width, out height ) )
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
		using var painter = Painter.Begin( texture );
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
			panel.Atlas = (texture, regions[i], density, layout);
			packed.Add( steady[i] );
		}
	}

	static int RoundUp( int size ) => Math.Min( (size + 255) / 256 * 256, MaxSize );

	/// <summary>Whether the steady text is what's in the texture.</summary>
	bool IsSame()
	{
		if ( steady.Count != packed.Count || (steady.Count > 0 && texture is null) )
			return false;
		for ( int i = 0; i < steady.Count; i++ )
		{
			if ( steady[i] != packed[i] )
				return false;
		}
		return true;
	}

	/// <summary>Shelves, tallest first, in a texture of at most <see cref="MaxSize"/> square.</summary>
	bool TryPack( float density, out int width, out int height )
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
		int x = 0, y = 0, shelf = 0;
		for ( int n = 0; n < steady.Count; n++ )
		{
			int i = order[n];
			int w = (int)MathF.Ceiling( steady[i].Layout.Clip.Width * density ) + Padding;
			int h = (int)MathF.Ceiling( steady[i].Layout.Clip.Height * density ) + Padding;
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
			regions[i] = new Rect( x, y, w - Padding, h - Padding );
			x += w;
			shelf = Math.Max( shelf, h );
			width = Math.Max( width, x );
			height = Math.Max( height, y + h );
		}
		return true;
	}

	public void Dispose()
	{
		foreach ( var (panel, _) in packed )
			panel.Atlas = null;
		packed.Clear();
		steady.Clear();
		history.Clear();
		texture?.Dispose();
		texture = null;
	}
}
