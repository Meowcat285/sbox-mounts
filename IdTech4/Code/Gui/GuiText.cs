using System.Text;
using IdTech4.Formats;
using Sandbox.UI;

namespace IdTech4.Gui;

/// <summary>How a window's text is drawn: its font, <c>textscale</c>, <c>textalign</c> (0 left, 1 centre, 2 right) and <c>nowrap</c>.</summary>
public readonly record struct GuiTextStyle( GuiFont Font, float Scale, int Align, bool NoWrap );

/// <summary>A line of text and where it's drawn: from its left at the baseline.</summary>
public readonly record struct GuiTextLine( string Text, float X, float Baseline );

/// <summary>
/// Text in the game's bitmap fonts, laid out as Doom3.exe's DrawText (0x522990) and drawn glyph by glyph as its
/// line drawing (0x522700) does.
/// </summary>
public static class GuiText
{
	/// <summary>From Doom3.exe (0x8befa0): the colours of <c>^1</c> to <c>^9</c>; <c>^0</c> goes back to the text's own.</summary>
	static readonly Color[] Codes =
	[
		new( 0, 0, 0 ), new( 1, 0, 0 ), new( 0, 1, 0 ), new( 1, 1, 0 ), new( 0, 0, 1 ), new( 0, 1, 1 ), new( 1, 0, 1 ), new( 1, 1, 1 ),
		new( 0.5f, 0.5f, 0.5f ), new( 0, 0, 0 ), new( 0, 0, 0 ), new( 0, 0, 0 ), new( 0, 0, 0 ), new( 0, 0, 0 ), new( 0, 0, 0 ), new( 0, 0, 0 ),
	];

	static bool HasWidth( char c ) => c is >= ' ' and <= '~' or >= '¡' and <= 'ÿ';

	/// <summary>
	/// Lays text out in a rect. The first baseline is a line's height below the top (the font's tallest glyph at this
	/// scale), and lines are 5 more than that apart. Lines start below the rect stop it. Wrapping text breaks at
	/// the last space or tab before it's too wide, or where it got too wide if there's none; <c>nowrap</c> text has
	/// only its first line, cut where it's too wide. <c>^</c> and the character after it take no room.
	/// </summary>
	public static List<GuiTextLine> Layout( string text, Rect rect, GuiTextStyle style )
	{
		var lines = new List<GuiTextLine>();
		var size = style.Font.For( style.Scale );
		float scale = style.Scale * size.GlyphScale;
		int lineHeight = (int)(scale * size.MaxHeight);
		float y = rect.Top + lineHeight;
		bool wraps = !style.NoWrap;

		var line = new StringBuilder();
		int i = 0;
		while ( true )
		{
			line.Clear();
			float width = 0;
			int breakLength = 0, resume = -1;
			float breakWidth = 0;
			bool ended = false;
			while ( true )
			{
				char c = i < text.Length ? text[i] : '\0';
				if ( c is '\n' or '\r' or '\0' )
				{
					if ( c == '\0' )
						ended = true;
					else if ( i + 1 < text.Length && text[i + 1] == (c == '\n' ? '\r' : '\n') )
						i++;
					breakLength = line.Length;
					breakWidth = (int)width;
					resume = i + 1;
					break;
				}
				if ( width > rect.Width && line.Length > 0 )
				{
					if ( breakLength == 0 )
					{
						breakLength = line.Length;
						breakWidth = (int)width;
						resume = i;
					}
					break;
				}
				if ( wraps && c is ' ' or '\t' )
				{
					breakLength = line.Length;
					breakWidth = (int)width;
					resume = i + 1;
				}
				line.Append( c );
				i++;
				bool isCode = c == '^' || line.Length > 1 && line[^2] == '^';
				if ( !isCode && HasWidth( c ) )
					width += size.Glyphs[c & 0xff].Advance * scale;
			}

			float x = style.Align switch
			{
				2 => rect.Left + rect.Width - breakWidth,
				1 => rect.Left + (rect.Width - breakWidth) * 0.5f,
				_ => rect.Left
			};
			lines.Add( new GuiTextLine( line.ToString( 0, Math.Min( breakLength, line.Length ) ), x, y ) );

			if ( !wraps || ended || resume < 0 )
				break;
			y += lineHeight + 5;
			if ( rect.Top + rect.Height < y )
				break;
			// A line always has a character at least, so this always gets further.
			i = resume;
			if ( i >= text.Length )
				break;
		}
		return lines;
	}

	/// <summary>
	/// Where the glyphs of lines laid out before land, moved by <paramref name="offset"/> (for a shadow), or an empty rect
	/// if none has a picture. For text that its window doesn't clip, which can reach past the window's rect.
	/// </summary>
	public static Rect Bounds( List<GuiTextLine> lines, GuiTextStyle style, float offset )
	{
		var size = style.Font.For( style.Scale );
		float scale = style.Scale * size.GlyphScale;
		float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
		foreach ( var line in lines )
		{
			float x = line.X;
			var s = line.Text;
			for ( int i = 0; i < s.Length; i++ )
			{
				char c = s[i];
				if ( c > 'ÿ' )
					continue;
				if ( c == '^' && i + 1 < s.Length && s[i + 1] != ' ' )
				{
					i++;
					continue;
				}
				var glyph = size.Glyphs[c];
				if ( glyph.Width > 0 && glyph.ImageHeight > 0 )
				{
					float glyphTop = line.Baseline - glyph.Top * scale;
					left = MathF.Min( left, x );
					right = MathF.Max( right, x + glyph.Width * scale );
					top = MathF.Min( top, glyphTop );
					bottom = MathF.Max( bottom, glyphTop + glyph.ImageHeight * scale );
				}
				x += glyph.Advance * scale;
			}
		}
		if ( left > right )
			return default;
		// A pixel round it for filtering, and the shadow.
		return new Rect( left - 1, top - 1, right - left + 2 + MathF.Max( offset, 0 ), bottom - top + 2 + MathF.Max( offset, 0 ) );
	}

	/// <param name="codes">Whether <c>^</c> codes change the colour (not for shadows, which stay their own colour).</param>
	/// <param name="visible">What can be seen, in the same coordinates: glyphs outside it aren't drawn.</param>
	public static void Draw( Painter painter, GuiResources resources, string text, Rect rect, GuiTextStyle style, Color color, bool codes, Rect visible ) =>
		Draw( painter, resources, Layout( text, rect, style ), Vector2.Zero, style, color, codes, visible );

	/// <summary>Draws lines laid out before (see <see cref="Layout"/>), moved by <paramref name="offset"/>.</summary>
	public static void Draw( Painter painter, GuiResources resources, List<GuiTextLine> lines, Vector2 offset, GuiTextStyle style, Color color, bool codes, Rect visible )
	{
		var size = style.Font.For( style.Scale );
		float scale = style.Scale * size.GlyphScale;
		float lineHeight = size.MaxHeight * scale;
		foreach ( var laid in lines )
		{
			var line = laid with { X = laid.X + offset.x, Baseline = laid.Baseline + offset.y };
			if ( line.Baseline - lineHeight > visible.Bottom || line.Baseline + lineHeight < visible.Top )
				continue;
			float x = line.X;
			var current = color;
			var s = line.Text;
			for ( int i = 0; i < s.Length; i++ )
			{
				char c = s[i];
				if ( c > 'ÿ' )
					continue;
				if ( c == '^' && i + 1 < s.Length && s[i + 1] != ' ' )
				{
					if ( codes )
						current = s[i + 1] == '0' ? color : Codes[s[i + 1] & 0xf].WithAlpha( color.a );
					i++;
					continue;
				}
				var glyph = size.Glyphs[c];
				if ( x > visible.Right )
					break;
				if ( x + glyph.Width * scale >= visible.Left && glyph.Width > 0 && glyph.ImageHeight > 0 && glyph.S2 > glyph.S && glyph.T2 > glyph.T && resources.GlyphImage( glyph.Image ) is { } image )
				{
					var target = new Rect( x, line.Baseline - glyph.Top * scale, glyph.Width * scale, glyph.ImageHeight * scale );
					float tileWidth = target.Width / (glyph.S2 - glyph.S), tileHeight = target.Height / (glyph.T2 - glyph.T);
					painter.Fill = Fill.Image( image, current, Length.Pixels( tileWidth ), Length.Pixels( tileHeight ),
						Length.Pixels( -glyph.S * tileWidth ), Length.Pixels( -glyph.T * tileHeight ) );
					painter.Rect( target );
				}
				x += glyph.Advance * scale;
			}
		}
	}
}
