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
/// Loads the sky that's on the faces of a cube. Maps make it before it's loaded by its path, and the engine only finds
/// it by that path once a loader has given it, so this gives it rather than something that stands in for it.
/// </summary>
sealed class SkyLoader( MaterialDecl decl ) : ResourceLoader<IdTech4Mount>
{
	protected override object Load() => Host.BuildSky( decl );
}

static class TextureBuilder
{
	const int Faces = 6;

	/// <summary>
	/// The faces of a cube in the engine's order (+x, -x, +y, -y, +z, -z), and how many quarters of a turn clockwise those
	/// seen by a camera are from them, after which each is mirrored left to right. A camera's images are what a 90 degree
	/// view sees: forward along +x, left along +y, back and right, each upright; up seen with forward at its bottom, down
	/// with forward at its top (their edges match those of the sides they meet, env/cloudy, desert, hellsky4). A cube is
	/// looked up the left-handed way while the world is right-handed, hence the mirror. Checked against dhewm3 looking
	/// along the axes and across the edges from Mars City 1 (package F8).
	/// </summary>
	static readonly (string Axis, string Camera, int Turns)[] faces =
	[
		("_px", "_forward", 1),
		("_nx", "_back", 3),
		("_py", "_left", 2),
		("_ny", "_right", 0),
		("_pz", "_up", 1),
		("_nz", "_down", 1),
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

	/// <summary>
	/// A texture with all of its mips, down to a pixel. Only the largest is given: the engine makes the rest from it. (The
	/// engine of 2026-12-03 reads a whole chain's first bytes as the largest mip and makes the others itself, while its
	/// source says chains come smallest first, so giving one chain in either order would break on one of them.)
	/// </summary>
	public static Texture Create( string name, Image image )
	{
		int mips = 1 + (int)Math.Floor( Math.Log2( Math.Max( image.Width, image.Height ) ) );
		return Texture.Create( image.Width, image.Height, ImageFormat.RGBA8888 ).WithName( name ).WithMips( mips ).WithData( image.Pixels ).Finish();
	}

	/// <summary>
	/// A texture that holds only the mips that materials drawing it ask for, and its smallest (64 KB of them) otherwise. The
	/// engine makes the mips on the CPU from the largest, which it reads again whenever it needs finer ones.
	/// </summary>
	/// <param name="name">What it's called.</param>
	/// <param name="image">The image, which is let go of after the first read.</param>
	/// <param name="reload">Reads the image again, on any thread.</param>
	public static Texture CreateStreamed( string name, Image image, Func<Image> reload )
	{
		Image Read() => System.Threading.Interlocked.Exchange( ref image, null ) ?? reload() ?? throw new InvalidDataException( $"Can't read {name} again" );
		return Texture.Create( image.Width, image.Height, ImageFormat.RGBA8888 ).WithName( name )
			.WithPixelSource( pixels => Read().Pixels.AsSpan().CopyTo( pixels ) ).WithMips().Finish();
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
			Turn( images[face].Resize( size, size ).Pixels, size, isCamera ? faces[face].Turns : 0, isCamera ).CopyTo( pixels, face * length );
		return Texture.CreateCube( size, size, ImageFormat.RGBA8888 ).WithName( name ).WithStaticUsage().WithData( pixels ).Finish();
	}

	/// <summary>Turn a square image clockwise, then mirror it left to right if asked.</summary>
	static byte[] Turn( byte[] source, int size, int turns, bool mirror )
	{
		if ( turns == 0 && !mirror )
			return source;

		var pixels = new byte[source.Length];
		for ( int y = 0; y < size; y++ )
		{
			for ( int x = 0; x < size; x++ )
			{
				// Where this pixel is in the turned image, then where that is in the source
				int tx = mirror ? size - 1 - x : x;
				var (fromX, fromY) = turns switch
				{
					0 => (tx, y),
					1 => (y, size - 1 - tx),
					2 => (size - 1 - tx, size - 1 - y),
					_ => (size - 1 - y, tx)
				};
				source.AsSpan( (fromY * size + fromX) * 4, 4 ).CopyTo( pixels.AsSpan( (y * size + x) * 4 ) );
			}
		}
		return pixels;
	}
}
