using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// One stage of a GUI's background material, as GUIs draw it: a texture (or a video, whose texture changes), how it's
/// blended, its colour and how its coordinates move.
/// </summary>
public sealed record GuiLayer( Texture Texture, BlendMode Blend, Expression[] Color, TextureMatrix Matrix, Expression Condition, bool Clamps, bool IgnoresAlpha = false, GuiVideo Video = null )
{
	/// <summary>The picture at a time in the GUI's milliseconds, or null if there's none to draw.</summary>
	public Texture TextureAt( float time ) => Video is { } video ? video.Frame( time ) : Texture;
}

/// <summary>A material that GUIs draw backgrounds with.</summary>
public sealed record GuiMaterial( string Name, GuiLayer[] Layers )
{
	/// <summary>Its videos, if it has any.</summary>
	public GuiVideo[] Videos { get; } = Layers.Select( x => x.Video ).Where( x => x is not null ).ToArray();
}

/// <summary>
/// What a game's GUIs are made of, read once and shared by all that are shown: the files, their fonts and the
/// materials of their backgrounds.
/// </summary>
public sealed class GuiResources
{
	// An ordinary constructor: a primary constructor's captured parameter came back null after a hotload, which made
	// every GUI throw each frame.
	readonly IdTech4Mount mount;

	public GuiResources( IdTech4Mount mount )
	{
		this.mount = mount;
	}

	readonly Dictionary<string, GuiDecl> decls = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, GuiFont> fonts = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, GuiMaterial> materials = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Texture> glyphImages = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>A GUI by its path, or null if it isn't there or can't be read (which is logged once).</summary>
	public GuiDecl Load( string path )
	{
		path = GameFiles.Normalize( path ?? "" );
		if ( decls.TryGetValue( path, out var decl ) )
			return decl;
		try
		{
			decl = mount.Files.Has( path ) ? GuiDecl.Parse( path, mount.Files.ReadText, mount.Decls.FindTable ) : null;
			if ( decl is null )
				Log.Warning( $"Doom 3 GUI {path} isn't there" );
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or FileNotFoundException )
		{
			Log.Warning( $"Can't read Doom 3 GUI {path}: {ex.Message}" );
			decl = null;
		}
		return decls[path] = decl;
	}

	/// <summary>A font by the name GUIs give it, or the default font if that one isn't there.</summary>
	public GuiFont Font( string name )
	{
		var folder = GuiFont.FolderOf( name );
		if ( fonts.TryGetValue( folder, out var font ) )
			return font;
		font = GuiFont.Read( name, mount.Files.Read );
		if ( font is null && folder != GuiFont.FolderOf( null ) )
			font = Font( null );
		return fonts[folder] = font;
	}

	/// <summary>The texture of a page of a font.</summary>
	public Texture GlyphImage( string image )
	{
		if ( image is null )
			return null;
		if ( glyphImages.TryGetValue( image, out var texture ) && texture.IsValid() )
			return texture;
		return glyphImages[image] = mount.FindTexture( ImageProgram.Of( image ) );
	}

	/// <summary>The game's text for a <c>#str_</c> name, or the text itself.</summary>
	public string Localize( string text ) => mount.Localize( text );

	/// <summary>
	/// The material a window's <c>background</c> names. One that's declared is drawn by its stages that have an image or a
	/// video and aren't lit (GUIs have no lights); an image that isn't declared is drawn as Doom3.exe makes such materials:
	/// <c>blend blend; colored; map "image"; clamp</c>. Null if there's nothing to draw.
	/// </summary>
	public GuiMaterial Material( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) )
			return null;
		name = DeclName.Normalize( name );
		if ( materials.TryGetValue( name, out var material ) )
			return material;

		var layers = new List<GuiLayer>();
		if ( mount.Decls.FindDeclaredMaterial( name ) is { } decl )
		{
			foreach ( var stage in decl.Stages )
			{
				if ( stage.IsVideo && stage.Video is not null && stage.Kind == StageKind.Ambient && !stage.IsOff )
				{
					var video = new GuiVideo( stage.Video, stage.VideoLoops, path => mount.Files.Read( GameFiles.Normalize( path ) ) );
					layers.Add( new GuiLayer( null, BlendOf( stage.Source, stage.Dest ), stage.Color, stage.Matrix, stage.Condition,
						(stage.Repeat ?? decl.Repeat) is not TextureRepeat.Wrap, stage.Source == BlendFactor.One && stage.Dest == BlendFactor.One, video ) );
					continue;
				}
				if ( stage.Kind != StageKind.Ambient || stage.Image is null || stage.IsVideo || stage.IsRenderMap || stage.Cube is not null
					|| stage.TexGen != TexGen.Explicit || stage.IsOff
					// maskcolor stages write only alpha, for later stages that blend by it, which the UI can't do.
					|| stage.Mask.HasFlag( ColorMask.Color ) )
					continue;
				// blend add is One, One: neither the stage's alpha nor the image's counts. The UI adds by alpha, so it's
				// given the image with its alpha made 255 (the additive overlays of the game's screens have alpha that
				// isn't, and drew too faintly next to dhewm3's).
				bool ignoresAlpha = stage.Source == BlendFactor.One && stage.Dest == BlendFactor.One;
				var image = ignoresAlpha ? Opaque( stage.Image ) : stage.Image;
				if ( mount.FindTexture( image ) is not { } texture )
					continue;
				layers.Add( new GuiLayer( texture, BlendOf( stage.Source, stage.Dest ), stage.Color, stage.Matrix, stage.Condition,
					(stage.Repeat ?? decl.Repeat) is not TextureRepeat.Wrap, ignoresAlpha ) );
			}
		}
		else if ( mount.FindTexture( ImageProgram.Of( name ) ) is { } texture )
		{
			Expression[] colored = [new Expression.Parm( 0 ), new Expression.Parm( 1 ), new Expression.Parm( 2 ), new Expression.Parm( 3 )];
			layers.Add( new GuiLayer( texture, BlendMode.Normal, colored, TextureMatrix.Identity, Expression.One, true ) );
		}
		return materials[name] = layers.Count == 0 ? null : new GuiMaterial( name, layers.ToArray() );
	}

	/// <summary>An image with its alpha made 255, by the game's own image functions: alpha scaled to 0, then inverted.</summary>
	static ImageProgram Opaque( ImageProgram image ) =>
		new( "invertalpha", [new ImageProgram( "scale", [image], [1, 1, 1, 0] )], [] );

	/// <summary>
	/// The UI's blend that's nearest to a stage's. The UI has alpha blending, multiplying and adding by alpha
	/// (its <c>Lighten</c>), so <c>add</c> is drawn as adding by alpha, which is the same for opaque images.
	/// </summary>
	static BlendMode BlendOf( BlendFactor source, BlendFactor dest ) => (source, dest) switch
	{
		(BlendFactor.One or BlendFactor.SourceAlpha, BlendFactor.One) => BlendMode.Lighten,
		(BlendFactor.DestColor, BlendFactor.Zero) or (BlendFactor.Zero, BlendFactor.SourceColor) => BlendMode.Multiply,
		_ => BlendMode.Normal,
	};
}
