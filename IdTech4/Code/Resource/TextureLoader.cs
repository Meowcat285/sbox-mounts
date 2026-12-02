using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Loads an image.
/// </summary>
/// <param name="path">Its path without an extension.</param>
sealed class TextureLoader( string path ) : WeakLoader<Texture>
{
	protected override Texture Create() => Host.FindTexture( ImageProgram.Of( path ) );
}

/// <summary>
/// Loads the sky that's on the faces of a cube.
/// </summary>
/// <param name="cube">What the paths of the faces start with.</param>
sealed class SkyLoader( string cube ) : WeakLoader<Material>
{
	protected override Material Create()
	{
		var texture = Host.FindCube( cube, true );
		if ( texture is null )
			return null;

		var material = Material.Create( Path, "sky" );
		material.Set( "SkyTexture", texture );
		Dependencies.Keep( material, [texture] );
		return material;
	}
}

static class TextureBuilder
{
	const int Faces = 6;

	/// <summary>The faces of a cube, and how many quarters of a turn those seen by a camera are from them.</summary>
	static readonly (string Axis, string Camera, int Turns)[] faces =
	[
		("_px", "_forward", 3),
		("_nx", "_back", 1),
		("_py", "_left", 2),
		("_ny", "_right", 0),
		("_pz", "_up", 3),
		("_nz", "_down", 3),
	];

	public static Image Read( GameFiles files, string name )
	{
		if ( ImageProgram.FindFile( files, name ) is not { } path )
			return null;

		var data = files.Read( path );
		if ( path.EndsWith( ".dds" ) )
			return Dds.Read( data );

		using var bitmap = Bitmap.CreateFromTgaBytes( data ) ?? throw new InvalidDataException( $"Unsupported TGA: {path}" );
		var colors = bitmap.GetPixels32();
		var pixels = new byte[colors.Length * 4];
		for ( int i = 0; i < colors.Length; i++ )
			(pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (colors[i].r, colors[i].g, colors[i].b, colors[i].a);
		return new Image( bitmap.Width, bitmap.Height, pixels );
	}

	/// <summary>A texture with all of its mips, which aren't made for it otherwise.</summary>
	public static Texture Create( string name, Image image )
	{
		var (pixels, mips) = image.BuildMips();
		return Texture.Create( image.Width, image.Height, ImageFormat.RGBA8888 ).WithName( name ).WithMips( mips ).WithData( pixels ).Finish();
	}

	/// <summary>A cube out of images that its faces are called after, or null if any of them is missing.</summary>
	public static Texture CreateCube( string name, Func<string, Image> read, string path, bool isCamera )
	{
		var images = faces.Select( x => read( path + (isCamera ? x.Camera : x.Axis) ) ).ToArray();
		if ( images.Any( x => x is null ) )
			return null;

		int size = images.Max( x => Math.Max( x.Width, x.Height ) );
		int length = size * size * 4;
		var pixels = new byte[length * Faces];
		for ( int face = 0; face < Faces; face++ )
			Turn( images[face].Resize( size, size ).Pixels, size, isCamera ? faces[face].Turns : 0 ).CopyTo( pixels, face * length );
		return Texture.CreateCube( size, size, ImageFormat.RGBA8888 ).WithName( name ).WithStaticUsage().WithData( pixels ).Finish();
	}

	/// <summary>Turn a square image clockwise.</summary>
	static byte[] Turn( byte[] source, int size, int turns )
	{
		if ( turns == 0 )
			return source;

		var pixels = new byte[source.Length];
		for ( int y = 0; y < size; y++ )
		{
			for ( int x = 0; x < size; x++ )
			{
				var (fromX, fromY) = turns switch
				{
					1 => (y, size - 1 - x),
					2 => (size - 1 - x, size - 1 - y),
					_ => (size - 1 - y, x)
				};
				source.AsSpan( (fromY * size + fromX) * 4, 4 ).CopyTo( pixels.AsSpan( (y * size + x) * 4 ) );
			}
		}
		return pixels;
	}
}
