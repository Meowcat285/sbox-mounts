using IdTech4.Formats;
using Sandbox.Diagnostics;
using Sandbox.UI;

namespace IdTech4.Gui;

/// <summary>
/// A panel for each window of a GUI, in the same tree, so that the UI lays them out and clips them. Which window is
/// under the cursor is worked out on the windows (<see cref="GuiWindow.MouseButton"/>), not here. Each that can draw
/// anything draws its own window (<see cref="DrawWindow"/>), as Doom3.exe's Redraw (0x54fe40) does: its back colour and
/// background material, then its border, then its text clipped to it.
/// Its children are clipped to it unless it's <c>noclip</c>. Windows that only hold others are plain panels, as the
/// UI calls every panel's own drawing each frame, which costs even when it draws nothing.
/// </summary>
public class GuiPanel : Panel
{
	public GuiWindow Window { get; }
	readonly GuiResources resources;
	readonly List<GuiPanel> children = [];

	/// <summary>How far the window's children are moved in by its border, which the UI doesn't know about.</summary>
	float inset;
	bool flipX, flipY;

	/// <summary>The scale its own drawing is done at (<c>forceaspectwidth</c> and <c>forceaspectheight</c>), about the GUI's corner, which is at <see cref="aspectCorner"/> from it.</summary>
	Vector2 aspect = Vector2.One;
	Vector2 aspectCorner;
	(float Rotate, float ShearX, float ShearY) transform;

	/// <summary>The panel for a window: one that draws, if the window ever can.</summary>
	public static GuiPanel Create( GuiWindow window, GuiResources resources ) =>
		window.Gui.CanDraw( window ) ? new DrawingPanel( window, resources ) : new GuiPanel( window, resources );

	sealed class DrawingPanel( GuiWindow window, GuiResources resources ) : GuiPanel( window, resources )
	{
		public override void OnDraw( Painter painter ) => DrawWindow( painter );
	}

	protected GuiPanel( GuiWindow window, GuiResources resources )
	{
		Window = window;
		this.resources = resources;
		Style.Position = PositionMode.Absolute;
		// Clicks and hovers go to the windows (GuiInstance), so the panels take no pointer events.
		Style.PointerEvents = PointerEvents.None;
		Style.TransformOriginX = Length.Percent( 50 );
		Style.TransformOriginY = Length.Percent( 50 );
		bool clips = window.Get( "noclip" ) is not { } noclip || noclip[0] == 0;
		Style.OverflowX = Style.OverflowY = clips ? OverflowMode.Clip : OverflowMode.Visible;
		foreach ( var child in window.Children )
		{
			var panel = Create( child, resources );
			children.Add( panel );
			AddChild( panel );
		}
	}

	/// <summary>Nothing's left out: for what's turned or sheared, whose visible part isn't a rect in its own coordinates.</summary>
	static readonly Rect Everywhere = new( -1e6f, -1e6f, 2e6f, 2e6f );

	/// <summary>
	/// The part of the window that the windows around it don't clip away, in its own coordinates, or
	/// <see cref="Everywhere"/>. Scrolling text is mostly clipped by its parents, and the UI draws each glyph even when
	/// it's clipped, so what isn't in here isn't drawn.
	/// </summary>
	Rect visibleRect = Everywhere;

	/// <summary>What of it the windows round it don't clip away, before its own rect: what clips a simple window's text.</summary>
	Rect parentsVisible = Everywhere;

	/// <summary>
	/// Brings the panel up to date with its window's position, size, visibility and transform.
	/// <paramref name="parentVisible"/> is what's visible of the parent, in the coordinates the window's rect is in
	/// (the parent's, before its border).
	/// </summary>
	/// <param name="origin">Where the parent's client rect starts, in the parent panel's coordinates.</param>
	/// <param name="withText">Where the windows that are shown with text go, for the GUI's <see cref="GuiTextAtlas"/>.</param>
	/// <param name="videos">Where the videos of the windows that are shown go, for their sound.</param>
	public void Sync( Vector2 origin, Rect parentVisible, List<GuiPanel> withText, List<GuiVideo> videos )
	{
		bool visible = Window.Visible[0] != 0;

		// From 0x5419d0: the rect is relative to the parent's client rect. A negative width or height draws the
		// window mirrored over the same place, from the same corner: checked against dhewm3, where the game's many
		// full-screen overlays written as "0, 0, -640, 480" cover the screen, and frames built of mirrored corners
		// (uac_doorparm.gui's TopBox) close up.
		var rect = Window.RectVar;
		float x = rect[0] + origin.x, y = rect[1] + origin.y, w = rect[2], h = rect[3];
		flipX = w < 0;
		flipY = h < 0;
		if ( flipX ) w = -w;
		if ( flipY ) h = -h;

		// A window that clips and is wholly clipped away by its parents is left out, with everything in it.
		bool clips = Window.Get( "noclip" ) is not { } noclip || noclip[0] == 0;
		var now = (Window.Rotate[0], Window.Shear[0], Window.Shear[1]);
		bool transformed = now != default || parentVisible == Everywhere;
		if ( !transformed && clips && !Overlaps( parentVisible, new Rect( x, y, w, h ) ) )
			visible = false;

		Style.Display = visible ? DisplayMode.Flex : DisplayMode.None;
		if ( !visible )
			return;

		Style.Left = Length.Pixels( x );
		Style.Top = Length.Pixels( y );
		Style.Width = Length.Pixels( w );
		Style.Height = Length.Pixels( h );

		visibleRect = transformed ? Everywhere : new Rect( parentVisible.Left - x, parentVisible.Top - y, parentVisible.Width, parentVisible.Height );
		parentsVisible = visibleRect;
		if ( !transformed && clips )
			visibleRect = Intersect( visibleRect, new Rect( 0, 0, w, h ) );

		// From 0x544980: rotated about the middle of its rect, then sheared; what's inside goes with it. A positive
		// rotate turns it anticlockwise on the screen, the UI's clockwise: seen in dhewm3, where machine1.gui's charts
		// (rotate 90, a picture scrolling to its right) move up the screen.
		if ( now != transform )
		{
			transform = now;
			if ( now == default )
			{
				Style.Transform = null;
			}
			else
			{
				var built = new PanelTransform();
				// The shear matrix (0x544b6e..0x544be5) has shear's x at row 0, column 1 and its y at row 1, column 0, and
				// points are row vectors: x' = x + shear.y * y, y' = y + shear.x * x. So shear.y slants the window across (as
				// hud.gui's "shear 0, -0.33" italics), the UI's skew x, and shear.x slants it down, the UI's skew y. Seen in
				// dhewm3: the HUD's air and radio text lean like italics and stay level (package 4d).
				if ( now.Item2 != 0 || now.Item3 != 0 )
					built.AddSkew( MathF.Atan( now.Item3 ).RadianToDegree(), MathF.Atan( now.Item2 ).RadianToDegree(), 0 );
				if ( now.Item1 != 0 )
					built.AddRotation( 0, 0, -now.Item1 );
				Style.Transform = built;
			}
		}

		// From Redraw (0x5500cd) and the device context's SetSize (0x51f960): a window that isn't simple sets the scale
		// its own drawing is done at, 640 / forceaspectwidth across and 480 / forceaspectheight down (none if either is
		// 0), and the context scales every rect it draws by it about the GUI's corner, after clipping it (0x5220a0 and
		// those after it). Seen in dhewm3 with a test GUI: a full window's back colour, border and text are scaled and
		// clipped where they'd be unscaled; its children aren't (each sets its own), nor is a simple window after it, and
		// a simple window's own forceaspect does nothing (0x53d490 never sets it). That's why the game's files give
		// text windows that use it an empty window inside.
		aspect = Vector2.One;
		if ( !Window.IsSimple )
		{
			float aspectWidth = Window.Get( "forceaspectwidth" )?[0] ?? 640, aspectHeight = Window.Get( "forceaspectheight" )?[0] ?? 480;
			if ( aspectWidth != 640 || aspectHeight != 480 )
			{
				aspect = aspectWidth == 0 || aspectHeight == 0 ? Vector2.Zero : new Vector2( 640 / aspectWidth, 480 / aspectHeight );
				aspectCorner = Window.ScreenRect.Position;
			}
		}

		// From 0x5419d0: with a border, the client rect is moved in by its size.
		var border = Window.Get( "bordersize" );
		inset = border is not null && border[0] > 0 && Window.BorderColor[3] > 0 ? border[0] : 0;
		// A mirrored window's children start from its corner as it's written, which is where it's drawn too, and
		// aren't left out, which wouldn't be worth working out for so few (not checked against the game).
		var childOrigin = new Vector2( inset, inset );
		var forChildren = flipX || flipY ? Everywhere : visibleRect;
		PrepareText( w, h );
		PrepareDrawing();
		if ( Text is not null )
			withText.Add( this );
		if ( material is { Videos.Length: > 0 } && Window.MatColor[3] > 0 && w > 0 && h > 0 )
			videos.AddRange( material.Videos );
		foreach ( var child in children )
			child.Sync( childOrigin, forChildren, withText, videos );
	}

	static bool Overlaps( Rect a, Rect b ) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

	static Rect Intersect( Rect a, Rect b )
	{
		float left = MathF.Max( a.Left, b.Left ), top = MathF.Max( a.Top, b.Top );
		float right = MathF.Min( a.Right, b.Right ), bottom = MathF.Min( a.Bottom, b.Bottom );
		return new Rect( left, top, MathF.Max( right - left, 0 ), MathF.Max( bottom - top, 0 ) );
	}

	/// <summary>The background's material, looked up again only when its name changes.</summary>
	GuiMaterial material;
	string materialName;

	/// <summary>Whether it draws anything itself, as of the last <see cref="Sync"/> (most windows only hold others).</summary>
	bool drawsAnything;

	void PrepareDrawing()
	{
		var name = Window.Background.ReadText( Window.Gui );
		if ( name != materialName )
		{
			materialName = name;
			material = resources.Material( name );
		}
		drawsAnything = Window.IsList || Window.BackColor[3] > 0 || material is not null && Window.MatColor[3] > 0 || Text is not null
			|| (Window.Get( "bordersize" )?[0] ?? 0) > 0 && Window.BorderColor[3] > 0;
	}

	// Profiler scopes: one per drawing window, with its material and text under it.
	static readonly ProfileScope ScopeDrawWindow = new( "GuiPanel.DrawWindow" );
	static readonly ProfileScope ScopeDrawMaterial = new( "GuiPanel.DrawMaterial" );
	static readonly ProfileScope ScopeDrawText = new( "GuiPanel.DrawText" );
	static readonly ProfileScope ScopeDrawList = new( "GuiPanel.DrawList" );
	static readonly ProfileScope ScopeScrollEdit = new( "GuiPanel.ScrollEditText" );

	protected void DrawWindow( Painter painter )
	{
		// A forceaspect of 0 scales all it draws to nothing.
		if ( !drawsAnything || aspect.x == 0 || aspect.y == 0 )
			return;
		using var profile = ScopeDrawWindow.Start();
		// The painter draws in the panel's pixels, which are the GUI's own units times the UI's scale (2 on world panels).
		float scale = ScaleToScreen;
		var size = painter.Bounds.Size / scale;
		if ( size.x <= 0 || size.y <= 0 )
			return;
		using var scope = painter.Scope();
		painter.Scale( scale );
		if ( aspect != Vector2.One )
		{
			// A point p of the GUI is drawn at p * aspect: from the panel's corner c, at (c + q) * aspect - c.
			painter.Translate( aspectCorner * (aspect - Vector2.One) );
			painter.Scale( aspect.x, aspect.y );
		}
		var bounds = new Rect( 0, 0, size.x, size.y );

		painter.Stroke = Stroke.None;
		var back = ColorOf( Window.BackColor );
		if ( back.a > 0 )
		{
			painter.Fill = back;
			painter.Rect( bounds );
		}

		if ( Window.MatColor[3] > 0 && material is not null )
			using ( ScopeDrawMaterial.Start() )
				DrawMaterial( painter, material, bounds );

		DrawBorder( painter, bounds );
		using ( ScopeDrawText.Start() )
		{
			DrawText( painter );
			if ( Window.IsList )
				DrawList( painter, bounds );
			else if ( Window.IsEdit )
				DrawScroller( painter );
		}
	}

	/// <summary>
	/// A <c>listDef</c>'s rows (<see cref="GuiWindow.ListItem"/>) from its top row, each split at tabs into the columns
	/// of its <c>tabstops</c>, the selected one on a bar of its <c>bordercolor</c>, from the list's Draw (0x5374e0): rows
	/// a line apart from the text rect's top, each column's text from its tab stop in the text rect, the bar 3 below its
	/// row's top and a line high, across the text rect less the scroll bar while there is one. Then the scroll bar.
	/// Not done: hover.
	/// </summary>
	void DrawList( Painter painter, Rect bounds )
	{
		using var _ = ScopeDrawList.Start();
		int count = Window.ListCount();
		if ( Window.Font is not { } listFont )
			return;
		var style = new GuiTextStyle( listFont, Window.TextScale[0], 0, true );
		int lineHeight = Window.LineHeight;
		var text = Window.TextRect;
		float width = text.Width - (Window.ScrollRange > 0 ? GuiWindow.ScrollerSize : 0);
		var color = ColorOf( Window.ForeColor );
		var bar = ColorOf( Window.BorderColor );
		int selected = Window.ListSelection;
		var stops = ListStops();
		using ( painter.Scope() )
		{
			painter.Clip( bounds );
			for ( int row = Window.ListTop; row < count; row++ )
			{
				float top = text.Top + (row - Window.ListTop) * lineHeight;
				if ( top > bounds.Bottom )
					break;
				if ( row == selected && bar.a > 0 )
				{
					painter.Fill = bar;
					painter.Rect( new Rect( text.Left, top + 3, width, lineHeight ) );
				}
				var columns = Window.ListItem( row ).Split( '\t' );
				for ( int c = 0; c < columns.Length; c++ )
				{
					float left = c < stops.Length ? stops[c] : c == 0 ? 0 : stops[^1];
					float right = c + 1 < stops.Length ? stops[c + 1] : width;
					var rect = new Rect( text.Left + left, top, MathF.Max( right - left, 1 ), lineHeight );
					GuiText.Draw( painter, resources, columns[c], rect, style, color, true, rect );
				}
			}
		}
		DrawScroller( painter );
	}

	GuiMaterial scrollerBar, scrollerThumb;

	/// <summary>
	/// The scroll bar while it has something to scroll (the slider's Draw, 0x53d8d0 and 0x53e230): its background
	/// (guis/assets/scrollbarv.tga) down the bar, and the 16 by 16 thumb (scrollbar_thumb.tga) along it.
	/// </summary>
	void DrawScroller( Painter painter )
	{
		if ( Window.ScrollRange <= 0 )
			return;
		scrollerBar ??= resources.Material( "guis/assets/scrollbarv.tga" );
		scrollerThumb ??= resources.Material( "guis/assets/scrollbar_thumb.tga" );
		var rect = Window.ScrollerRect;
		DrawPicture( painter, scrollerBar, rect );
		DrawPicture( painter, scrollerThumb, new Rect( rect.Left, Window.ThumbTop, GuiWindow.ScrollerSize, GuiWindow.ScrollerSize ) );
	}

	/// <summary>A material's pictures stretched over a rect, untinted.</summary>
	void DrawPicture( Painter painter, GuiMaterial picture, Rect rect )
	{
		if ( picture is null )
			return;
		foreach ( var layer in picture.Layers )
		{
			if ( layer.TextureAt( Window.Gui.DrawTime ) is not { } texture )
				continue;
			using var scope = painter.Scope();
			painter.BlendMode = layer.Blend;
			// The picture's place is from the corner of the rect it fills.
			painter.Fill = Fill.Image( texture, Color.White, Length.Pixels( rect.Width ), Length.Pixels( rect.Height ),
				Length.Pixels( 0 ), Length.Pixels( 0 ), BackgroundRepeat.Clamp );
			painter.Rect( rect );
		}
	}

	float[] listStops;
	string listStopsText;

	/// <summary>The list's <c>tabstops</c>: where each column starts, in its own units.</summary>
	float[] ListStops()
	{
		var text = Window.Get( "tabstops" )?.ReadText( Window.Gui ) ?? "";
		if ( text != listStopsText || listStops is null )
		{
			listStopsText = text;
			listStops = GuiVariable.ParseNumbers( text );
		}
		return listStops;
	}

	static Color ColorOf( GuiVariable variable ) => new( variable[0], variable[1], variable[2], Math.Clamp( variable[3], 0, 1 ) );

	readonly float[] parms = new float[Expression.ParmCount];

	void DrawMaterial( Painter painter, GuiMaterial material, Rect bounds )
	{
		var matColor = Window.MatColor;
		for ( int i = 0; i < 4; i++ )
			parms[i] = matColor[i];
		float time = Window.Gui.DrawTime / 1000;
		float scaleX = Window.Get( "matscalex" )?[0] ?? 1, scaleY = Window.Get( "matscaley" )?[0] ?? 1;

		foreach ( var layer in material.Layers )
		{
			if ( layer.Condition.Evaluate( time, parms ) == 0 )
				continue;
			var tint = new Color( layer.Color[0].Evaluate( time, parms ), layer.Color[1].Evaluate( time, parms ),
				layer.Color[2].Evaluate( time, parms ), Math.Clamp( layer.Color[3].Evaluate( time, parms ), 0, 1 ) );
			if ( layer.Blend == BlendMode.Lighten && layer.IgnoresAlpha )
				tint = tint.WithAlpha( 1 );
			if ( tint.a <= 0 && layer.Blend != BlendMode.Multiply )
				continue;

			if ( layer.Masked is { } masked )
			{
				using var maskedScope = painter.Scope();
				if ( flipX || flipY )
				{
					painter.Translate( bounds.Width * 0.5f, bounds.Height * 0.5f );
					painter.Scale( flipX ? -1 : 1, flipY ? -1 : 1 );
					painter.Translate( -bounds.Width * 0.5f, -bounds.Height * 0.5f );
				}
				resources.MaskBaker.Draw( painter, masked, bounds, time, parms, tint.a, scaleX, scaleY );
				continue;
			}

			// The picture's coordinates are 0 to matscale across the window, then moved by the stage.
			var m = layer.Matrix;
			float m00 = m.M00.Evaluate( time, parms ) * scaleX, m01 = m.M01.Evaluate( time, parms ) * scaleY, m02 = m.M02.Evaluate( time, parms );
			float m10 = m.M10.Evaluate( time, parms ) * scaleX, m11 = m.M11.Evaluate( time, parms ) * scaleY, m12 = m.M12.Evaluate( time, parms );

			using var scope = painter.Scope();
			painter.BlendMode = layer.Blend;
			if ( flipX || flipY )
			{
				painter.Translate( bounds.Width * 0.5f, bounds.Height * 0.5f );
				painter.Scale( flipX ? -1 : 1, flipY ? -1 : 1 );
				painter.Translate( -bounds.Width * 0.5f, -bounds.Height * 0.5f );
			}
			if ( Tile( bounds, m00, m01, m02, m10, m11, m12 ) is not { } tile )
				continue;
			if ( layer.TextureAt( Window.Gui.DrawTime ) is not { } texture )
				continue;
			var fill = Fill.Image( texture, tint, Length.Pixels( tile.Size.x ), Length.Pixels( tile.Size.y ),
				Length.Pixels( tile.Position.x ), Length.Pixels( tile.Position.y ), layer.Clamps ? BackgroundRepeat.Clamp : BackgroundRepeat.Repeat );
			if ( tile.Angle != 0 )
				fill = fill.WithRotation( tile.Angle );
			painter.Fill = fill;
			painter.Rect( bounds );
		}
	}

	/// <summary>
	/// Where one repeat of the picture is in the window, and how it's turned, for coordinates
	/// <c>(m00·u + m01·v + m02, m10·u + m11·v + m12)</c> with u and v from 0 to 1 across the window. The UI can only
	/// scale, move and turn pictures, so a matrix that shears is drawn by its nearest such transform.
	/// </summary>
	internal static (Vector2 Position, Vector2 Size, float Angle)? Tile( Rect bounds, float m00, float m01, float m02, float m10, float m11, float m12 )
	{
		float scaleX = MathF.Sqrt( m00 * m00 + m10 * m10 ), scaleY = MathF.Sqrt( m01 * m01 + m11 * m11 );
		if ( scaleX < 1e-5f || scaleY < 1e-5f )
			return null;
		float angle = MathF.Atan2( m10, m00 );
		// Where the middle of a repeat (0.5, 0.5 in the picture) is in the window's coordinates.
		float det = m00 * m11 - m01 * m10;
		if ( MathF.Abs( det ) < 1e-8f )
			return null;
		float px = 0.5f - m02, py = 0.5f - m12;
		float u = (m11 * px - m01 * py) / det, v = (-m10 * px + m00 * py) / det;
		var size = new Vector2( bounds.Width / scaleX, bounds.Height / scaleY );
		var middle = new Vector2( u * bounds.Width, v * bounds.Height );
		// The UI's rotation of a picture turns the coordinates it's sampled at (RotateTexCoord in ui_cssbox_batched.shader:
		// the same matrix as TextureMatrix.Rotate), so it's the coordinates' own angle. Seen in dhewm3: cpu_two.gui's
		// spinner (rotate time * 1) turns anticlockwise.
		return (middle - size * 0.5f, size, angle.RadianToDegree());
	}

	void DrawBorder( Painter painter, Rect bounds )
	{
		float width = Window.Get( "bordersize" )?[0] ?? 0;
		var color = ColorOf( Window.BorderColor );
		if ( width <= 0 || color.a <= 0 )
			return;
		painter.Fill = color;
		painter.Rect( new Rect( 0, 0, bounds.Width, width ) );
		painter.Rect( new Rect( 0, bounds.Height - width, bounds.Width, width ) );
		painter.Rect( new Rect( 0, width, width, bounds.Height - width * 2 ) );
		painter.Rect( new Rect( bounds.Width - width, width, width, bounds.Height - width * 2 ) );
	}

	/// <summary>The text as of the last <see cref="Sync"/>, or null if there's none.</summary>
	internal GuiTextLayout? Text { get; private set; }

	/// <summary>Where its text is in the GUI's <see cref="GuiTextAtlas"/>, and as what (drawn glyph by glyph if that isn't its text now).</summary>
	internal (Texture Texture, Rect Region, Vector2 Density, GuiTextLayout Layout)? Atlas { get; set; }

	string fontName;
	GuiFont font;

	/// <summary>Whether its text is clipped to its client rect, as of the last <see cref="Sync"/>.</summary>
	bool textClipsToRect;

	/// <summary>Works out the window's text.</summary>
	void PrepareText( float width, float height )
	{
		Text = null;
		var written = Window.Text.ReadText( Window.Gui );
		if ( string.IsNullOrEmpty( written ) )
			return;
		written = resources.Localize( written );
		if ( written.Contains( '\\' ) )
			written = written.Replace( "\\n", "\n" ).Replace( "\\t", "\t" );
		// Looked up again only when the name changes: finding a font by name makes strings.
		var fontName = Window.Get( "font" )?.ReadText( Window.Gui );
		if ( fontName != this.fontName || font is null )
		{
			this.fontName = fontName;
			font = resources.Font( fontName );
		}
		if ( font is null )
			return;

		// From 0x5419d0: the text's rect is the client rect moved in 2 and by textalignx and textaligny.
		float alignX = Window.Get( "textalignx" )?[0] ?? 0, alignY = Window.Get( "textaligny" )?[0] ?? 0;
		var rect = new Rect( inset + 2 + alignX, inset + 2 + alignY, width - inset - 2, height - inset - 2 );
		var style = new GuiTextStyle( font, Window.TextScale[0], (int)(Window.Get( "textalign" )?[0] ?? 0), Window.Get( "nowrap" ) is { } nowrap && nowrap[0] != 0 );
		float shadow = Window.Get( "shadow" )?[0] ?? 0;
		if ( Window.IsEdit && !style.NoWrap )
			rect = ScrollEditText( written, rect, style );

		// What it's clipped to. A full window pushes its client rect before its text (Redraw, 0x5501a4) unless it's
		// noclip, which turns clipping off while it draws (0x54ffa2). A simple window pushes nothing (0x53d490), so
		// only the windows round it clip its text: seen in dhewm3, where a simple window's text hangs out of its rect
		// (laptop.gui's "STATION LOCKED") and a full window's is cut off. Text that its own rect doesn't clip is given
		// where its glyphs are, so that it can go into the atlas like the rest, less what the windows round it clip.
		bool noClip = Window.Get( "noclip" ) is { } noclip && noclip[0] != 0;
		Rect clip;
		textClipsToRect = !noClip && !Window.IsSimple;
		if ( textClipsToRect )
			clip = new Rect( inset, inset, width - inset, height - inset );
		else
		{
			clip = GuiText.Bounds( Lines( written, rect, style ), style, shadow );
			if ( !noClip && parentsVisible != Everywhere )
				clip = Intersect( clip, parentsVisible );
		}
		Text = new GuiTextLayout( written, style, rect, clip, shadow );
	}

	(string Text, float Width, GuiTextStyle Style) editLinesOf;
	int editLines;

	/// <summary>
	/// Where a wrapping edit field's text goes as it's scrolled, from its Draw and UpdateScroller (0x524170, 0x5235f0):
	/// it wraps short of the scroll bar, lines are the font's height plus 5 apart, and it's moved up a line for each
	/// step of the scroll bar. Laid out whole again only when the text, its width or style change.
	/// </summary>
	Rect ScrollEditText( string written, Rect rect, GuiTextStyle style )
	{
		using var _ = ScopeScrollEdit.Start();
		rect = new Rect( rect.Left, rect.Top, rect.Width - GuiWindow.ScrollerSize, rect.Height );
		if ( editLinesOf.Width != rect.Width || editLinesOf.Style != style || !string.Equals( editLinesOf.Text, written, StringComparison.Ordinal ) )
		{
			editLines = GuiText.Layout( written, new Rect( rect.Left, 0, rect.Width, float.MaxValue / 4 ), style ).Count;
			editLinesOf = (written, rect.Width, style);
		}
		float step = Window.LineHeight + 5;
		Window.SetEditLines( editLines, (int)(rect.Height / step), written.Length );
		float moved = Window.Scroll * step;
		return new Rect( rect.Left, rect.Top - moved, rect.Width, rect.Height + moved );
	}

	/// <summary>The lines of the text as last laid out, which is again only when the text, its rect or style change.</summary>
	List<GuiTextLine> lines;
	(string Text, Rect Rect, GuiTextStyle Style) linesOf;

	List<GuiTextLine> Lines( string text, Rect rect, GuiTextStyle style )
	{
		if ( lines is null || linesOf.Rect != rect || linesOf.Style != style || !string.Equals( linesOf.Text, text, StringComparison.Ordinal ) )
		{
			lines = GuiText.Layout( text, rect, style );
			linesOf = (text, rect, style);
		}
		return lines;
	}

	internal void DrawGlyphs( Painter painter, GuiTextLayout layout, Color color, Rect visible )
	{
		var lines = Lines( layout.Text, layout.Rect, layout.Style );
		if ( layout.Shadow != 0 )
			GuiText.Draw( painter, resources, lines, new Vector2( layout.Shadow, layout.Shadow ), layout.Style, Color.Black.WithAlpha( color.a ), false, visible );
		GuiText.Draw( painter, resources, lines, Vector2.Zero, layout.Style, color, true, visible );
	}

	void DrawText( Painter painter )
	{
		if ( Text is not { } layout )
			return;
		var color = ColorOf( Window.ForeColor );
		if ( color.a <= 0 )
			return;

		using var scope = painter.Scope();
		if ( Atlas is { } atlas && atlas.Layout == layout && atlas.Texture.IsValid() )
		{
			// The atlas, placed so that the text's region of it lands on the clip rect.
			var texture = atlas.Texture;
			painter.Fill = Fill.Image( texture, color, Length.Pixels( texture.Width / atlas.Density.x ), Length.Pixels( texture.Height / atlas.Density.y ),
				Length.Pixels( -atlas.Region.Left / atlas.Density.x ), Length.Pixels( -atlas.Region.Top / atlas.Density.y ) );
			painter.Rect( layout.Clip );
			return;
		}
		painter.Clip( layout.Clip );
		// Glyphs that can't be seen aren't drawn: text that its rect clips is also clipped by its parents (as of the
		// last sync), and the clip of text that isn't already leaves out what they clip.
		DrawGlyphs( painter, layout, color, textClipsToRect ? Intersect( layout.Clip, visibleRect ) : layout.Clip );
	}
}

/// <summary>
/// A window's text as it's laid out: what it is, how, where, and what it's clipped to (in the window's coordinates):
/// its client rect, or for text that isn't clipped by it, where its glyphs are.
/// </summary>
internal readonly record struct GuiTextLayout( string Text, GuiTextStyle Style, Rect Rect, Rect Clip, float Shadow );
