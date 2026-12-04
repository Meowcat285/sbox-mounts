using System.Text;

namespace IdTech4.Formats;

/// <summary>One character of a font: its size and offsets in pixels at the font's size, and where it is in its image.</summary>
public readonly record struct Glyph( int Height, int Top, int Bottom, int Pitch, int Advance, int Width, int ImageHeight,
	float S, float T, float S2, float T2, string Image );

/// <summary>
/// One size of a font, from <c>fontImage_{12,24,48}.dat</c>: 256 glyphs of 80 bytes (seven ints, four floats, an int
/// handle and a 32-character image name), then a float scale and a 64-character name.
/// </summary>
public sealed class FontSize
{
	const int GlyphSize = 80;

	public required Glyph[] Glyphs { get; init; }
	/// <summary>How much bigger the glyphs are drawn than they're stored: 48 divided by the size (4, 2 or 1).</summary>
	public required float GlyphScale { get; init; }
	/// <summary>The tallest glyph's height, which is how far apart lines are.</summary>
	public required int MaxHeight { get; init; }
	/// <summary>The widest advance.</summary>
	public required int MaxAdvance { get; init; }

	/// <param name="data">The <c>.dat</c> file.</param>
	/// <param name="folder">The folder it's in: the images it names are there, by their file names.</param>
	public static FontSize Read( byte[] data, string folder )
	{
		if ( data.Length < 256 * GlyphSize + 4 )
			throw new InvalidDataException( "Font data is too short" );

		var glyphs = new Glyph[256];
		int maxHeight = 0, maxAdvance = 0;
		for ( int i = 0; i < 256; i++ )
		{
			int start = i * GlyphSize;
			int Int( int at ) => BitConverter.ToInt32( data, start + at );
			float Float( int at ) => BitConverter.ToSingle( data, start + at );
			var name = Encoding.ASCII.GetString( data, start + 48, 32 );
			int end = name.IndexOf( '\0' );
			name = end < 0 ? name : name[..end];
			var image = name.Length == 0 ? null : GameFiles.Normalize( $"{folder}/{System.IO.Path.GetFileName( name )}" );
			glyphs[i] = new Glyph( Int( 0 ), Int( 4 ), Int( 8 ), Int( 12 ), Int( 16 ), Int( 20 ), Int( 24 ),
				Float( 28 ), Float( 32 ), Float( 36 ), Float( 40 ), image );
			// From Doom3.exe's font loader (0x4c6ee2): the largest height and advance of the glyphs below 255.
			if ( i < 255 )
			{
				maxHeight = Math.Max( maxHeight, glyphs[i].Height );
				maxAdvance = Math.Max( maxAdvance, glyphs[i].Advance );
			}
		}
		float scale = BitConverter.ToSingle( data, 256 * GlyphSize );
		return new FontSize { Glyphs = glyphs, GlyphScale = scale, MaxHeight = maxHeight, MaxAdvance = maxAdvance };
	}
}

/// <summary>
/// A font that GUIs name (<c>font "fonts/an"</c>), in its three sizes. Its files are in
/// <c>fonts/english/&lt;name&gt;/</c>; the default font, <c>fonts</c>, is in <c>fonts/english/</c> itself.
/// </summary>
public sealed class GuiFont
{
	/// <summary>
	/// From Doom3.exe (0x520cd0): text with a scale up to <c>gui_smallFontLimit</c> (0.30) uses the 12 point size, up
	/// to <c>gui_mediumFontLimit</c> (0.60) the 24 point size, and the 48 point size above that.
	/// </summary>
	public const float SmallLimit = 0.30f, MediumLimit = 0.60f;

	public required string Name { get; init; }
	public required FontSize Small { get; init; }
	public required FontSize Medium { get; init; }
	public required FontSize Large { get; init; }

	public FontSize For( float scale ) => scale <= SmallLimit ? Small : scale <= MediumLimit ? Medium : Large;

	/// <summary>The folder a font's files are in.</summary>
	public static string FolderOf( string name )
	{
		name = GameFiles.Normalize( string.IsNullOrWhiteSpace( name ) ? "fonts" : name ).TrimEnd( '/' );
		var rest = name.StartsWith( "fonts/" ) ? name[6..] : name == "fonts" ? "" : name;
		return rest.Length == 0 ? "fonts/english" : $"fonts/english/{rest}";
	}

	/// <summary>Reads a font, or null if its files aren't there.</summary>
	public static GuiFont Read( string name, Func<string, byte[]> read )
	{
		var folder = FolderOf( name );
		FontSize Size( int points ) => FontSize.Read( read( $"{folder}/fontimage_{points}.dat" ), folder );
		try
		{
			return new GuiFont { Name = folder, Small = Size( 12 ), Medium = Size( 24 ), Large = Size( 48 ) };
		}
		catch ( FileNotFoundException )
		{
			return null;
		}
	}
}
