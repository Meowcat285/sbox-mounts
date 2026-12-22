using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// One stage of a GUI's background material, as GUIs draw it: a texture (or a video, whose texture changes), how it's
/// blended, its colour and how its coordinates move.
/// </summary>
public sealed record GuiLayer( Texture Texture, BlendMode Blend, Expression[] Color, TextureMatrix Matrix, Expression Condition, bool Clamps, bool IgnoresAlpha = false, GuiVideo Video = null, GuiMasked Masked = null )
{
	/// <summary>The picture at a time in the GUI's milliseconds, or null if there's none to draw.</summary>
	public Texture TextureAt( float time ) => Video is { } video ? video.Frame( time ) : Texture;
}

/// <summary>
/// A <c>maskcolor</c> stage and the stages after it that blend by the destination's alpha it wrote
/// (<c>blend GL_DST_ALPHA, …</c>), drawn as one layer (see <see cref="GuiMaskBaker"/>). Seen in dhewm3 with test
/// materials (F4b): the mask stage sets the destination's alpha to its image's alpha times its own alpha, replacing
/// what was there; a masked stage's colour is its image's colour times its own, by that alpha, whatever its image's
/// alpha; and each masked stage also blends the alpha by the same factors, so the next one sees
/// <c>a·(1 + srcA − a)</c> after <c>GL_ONE_MINUS_DST_ALPHA</c> and <c>a·(1 + srcA)</c> after <c>GL_ONE</c>.
/// </summary>
public sealed record GuiMasked( GuiMaskImage Mask, GuiMaskImage[] Stages )
{
	/// <summary>One masked stage blended over what's there: drawn through a painter layer. Otherwise worked out on the CPU.</summary>
	public bool IsSimple => Stages.Length == 1 && Stages[0].Dest == BlendFactor.InverseDestAlpha;
}

/// <summary>A stage of a <see cref="GuiMasked"/>: its picture (opaque, for masked stages drawn on the GPU), its pixels for the CPU, and how it moves.</summary>
public sealed record GuiMaskImage( Texture Texture, Image Pixels, BlendFactor Dest, Expression[] Color, TextureMatrix Matrix, Expression Condition, bool Clamps );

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
			var stages = decl.Stages;
			for ( int s = 0; s < stages.Count; s++ )
			{
				var stage = stages[s];
				if ( IsMaskStage( stage ) && s + 1 < stages.Count && IsMaskedStage( stages[s + 1] ) )
				{
					int end = s + 1;
					while ( end < stages.Count && IsMaskedStage( stages[end] ) )
						end++;
					if ( Masked( decl, stage, stages.Skip( s + 1 ).Take( end - s - 1 ) ) is { } masked )
						layers.Add( new GuiLayer( null, BlendMode.Normal, stage.Color, stage.Matrix, stage.Condition, false, Masked: masked ) );
					s = end - 1;
					continue;
				}
				if ( stage.IsVideo && stage.Video is not null && stage.Kind == StageKind.Ambient && !stage.IsOff )
				{
					var video = new GuiVideo( stage.Video, stage.VideoLoops, path => mount.Files.Read( GameFiles.Normalize( path ) ) );
					layers.Add( new GuiLayer( null, BlendOf( stage.Source, stage.Dest ), stage.Color, stage.Matrix, stage.Condition,
						(stage.Repeat ?? decl.Repeat) is not TextureRepeat.Wrap, stage.Source == BlendFactor.One && stage.Dest == BlendFactor.One, video ) );
					continue;
				}
				if ( stage.Kind != StageKind.Ambient || stage.Image is null || stage.IsVideo || stage.IsRenderMap || stage.Cube is not null
					|| stage.TexGen != TexGen.Explicit || stage.IsOff
					// maskcolor stages write only alpha; with stages after them that blend by it they're drawn above.
					|| stage.Mask.HasFlag( ColorMask.Color )
					// DstColor, One makes what's under it brighter (dest × (1 + source)) and adds nothing where it's black; the UI
					// can't read what's under it, and drawn any other way it shows where the game shows nothing (the weapon
					// screens' "88" digit masks, gui/weapons/machinegun/num, over their numbers), so it's left out.
					|| (stage.Source == BlendFactor.DestColor && stage.Dest == BlendFactor.One) )
					continue;
				// blend add is One, One: neither the stage's alpha nor the image's counts. The UI adds by alpha, so it's
				// given the image with its alpha made 255 (the additive overlays of the game's screens have alpha that
				// isn't, and added by it they draw too faintly next to dhewm3's).
				bool ignoresAlpha = stage.Source == BlendFactor.One && stage.Dest == BlendFactor.One;
				var image = ignoresAlpha ? Opaque( stage.Image ) : stage.Image;
				if ( mount.FindTexture( image ) is not { } texture )
					continue;
				layers.Add( new GuiLayer( texture, BlendOf( stage.Source, stage.Dest ), stage.Color, stage.Matrix, stage.Condition,
					(stage.Repeat ?? decl.Repeat) is not TextureRepeat.Wrap, ignoresAlpha ) );
			}
		}
		else if ( mount.FindTexture( ImageProgram.Of( name ) ) is { } texture )
			layers.Add( Undeclared( texture, false ) );
		return materials[name] = layers.Count == 0 ? null : new GuiMaterial( name, layers.ToArray() );
	}

	static GuiLayer Undeclared( Texture texture, bool ignoresAlpha )
	{
		Expression[] colored = [new Expression.Parm( 0 ), new Expression.Parm( 1 ), new Expression.Parm( 2 ), new Expression.Parm( 3 )];
		return new GuiLayer( texture, BlendMode.Normal, colored, TextureMatrix.Identity, Expression.One, true, ignoresAlpha );
	}

	/// <summary>Gives a name that has no image file a picture made while the game runs, or takes it away again (null).</summary>
	internal void SetPicture( string name, Texture texture )
	{
		name = DeclName.Normalize( name );
		if ( texture is null )
			materials.Remove( name );
		else
			materials[name] = new GuiMaterial( name, [Undeclared( texture, true )] );
	}

	/// <summary>A plain image stage that GUIs can draw.</summary>
	static bool IsPlain( MaterialStage stage ) => stage.Kind == StageKind.Ambient && stage.Image is not null && !stage.IsVideo && !stage.IsRenderMap
		&& stage.Cube is null && stage.TexGen == TexGen.Explicit && !stage.IsOff;

	/// <summary>A <c>maskcolor</c> stage: writes only the destination's alpha.</summary>
	static bool IsMaskStage( MaterialStage stage ) => IsPlain( stage ) && stage.Mask.HasFlag( ColorMask.Color ) && !stage.Mask.HasFlag( ColorMask.Alpha );

	/// <summary>A stage drawn by the destination's alpha: <c>blend GL_DST_ALPHA, GL_ONE_MINUS_DST_ALPHA</c> or <c>GL_DST_ALPHA, GL_ONE</c>.</summary>
	static bool IsMaskedStage( MaterialStage stage ) => IsPlain( stage ) && stage.Mask == ColorMask.None
		&& stage.Source == BlendFactor.DestAlpha && stage.Dest is BlendFactor.InverseDestAlpha or BlendFactor.One;

	/// <summary>
	/// A mask stage and the stages masked by it, or null if a picture is missing. The GPU draws the one masked stage
	/// of a simple group from its picture made opaque (its alpha doesn't reach the colour); otherwise the CPU works
	/// the group out from the pixels.
	/// </summary>
	GuiMasked Masked( MaterialDecl decl, MaterialStage mask, IEnumerable<MaterialStage> masked )
	{
		var list = masked.ToList();
		bool simple = list.Count == 1 && list[0].Dest == BlendFactor.InverseDestAlpha;
		GuiMaskImage Make( MaterialStage stage, bool isMask )
		{
			bool clamps = (stage.Repeat ?? decl.Repeat) is not TextureRepeat.Wrap;
			if ( simple )
			{
				var texture = mount.FindTexture( isMask ? stage.Image : Opaque( stage.Image ) );
				return texture is null ? null : new GuiMaskImage( texture, null, stage.Dest, stage.Color, stage.Matrix, stage.Condition, clamps );
			}
			var pixels = mount.FindImage( stage.Image );
			return pixels is null ? null : new GuiMaskImage( null, pixels, stage.Dest, stage.Color, stage.Matrix, stage.Condition, clamps );
		}
		var maskImage = Make( mask, true );
		var stages = list.Select( x => Make( x, false ) ).ToArray();
		return maskImage is null || stages.Any( x => x is null ) ? null : new GuiMasked( maskImage, stages );
	}

	/// <summary>Draws the GUIs' masked stages; keeps the pictures of those worked out on the CPU, shared by every GUI.</summary>
	public GuiMaskBaker MaskBaker { get; } = new();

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
