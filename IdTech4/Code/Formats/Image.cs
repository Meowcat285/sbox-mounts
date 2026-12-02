using System.Buffers.Binary;

namespace IdTech4.Formats;

/// <summary>
/// An image's pixels, from the top left, with a byte for each of red, green, blue and alpha.
/// </summary>
public sealed record Image( int Width, int Height, byte[] Pixels )
{
	public bool HasAlpha
	{
		get
		{
			for ( int i = 3; i < Pixels.Length; i += 4 )
			{
				if ( Pixels[i] != 255 ) return true;
			}
			return false;
		}
	}

	public Image Resize( int width, int height )
	{
		if ( width == Width && height == Height )
			return this;

		var pixels = new byte[width * height * 4];
		float scaleX = (float)Width / width, scaleY = (float)Height / height;
		for ( int y = 0; y < height; y++ )
		{
			var (y0, y1, fy) = Sample( y, scaleY, Height );
			for ( int x = 0; x < width; x++ )
			{
				var (x0, x1, fx) = Sample( x, scaleX, Width );
				for ( int c = 0; c < 4; c++ )
				{
					float top = MathX.Lerp( Pixels[(y0 * Width + x0) * 4 + c], Pixels[(y0 * Width + x1) * 4 + c], fx );
					float bottom = MathX.Lerp( Pixels[(y1 * Width + x0) * 4 + c], Pixels[(y1 * Width + x1) * 4 + c], fx );
					pixels[(y * width + x) * 4 + c] = (byte)MathF.Round( MathX.Lerp( top, bottom, fy ) );
				}
			}
		}
		return new Image( width, height, pixels );

		// Textures mostly wrap around.
		static (int, int, float) Sample( int i, float scale, int size )
		{
			float position = (i + 0.5f) * scale - 0.5f;
			int floor = (int)MathF.Floor( position );
			return ((floor % size + size) % size, ((floor + 1) % size + size) % size, position - floor);
		}
	}

	/// <summary>Half as big, or the same in directions that can't be halved.</summary>
	public Image Shrink()
	{
		int width = Math.Max( Width / 2, 1 ), height = Math.Max( Height / 2, 1 );
		int stepX = Width > 1 ? 1 : 0, stepY = Height > 1 ? 1 : 0;
		var pixels = new byte[width * height * 4];
		for ( int y = 0; y < height; y++ )
		{
			for ( int x = 0; x < width; x++ )
			{
				int from = ((y << stepY) * Width + (x << stepX)) * 4;
				int right = from + stepX * 4, below = from + stepY * Width * 4, across = below + stepX * 4;
				int to = (y * width + x) * 4;
				for ( int c = 0; c < 4; c++ )
					pixels[to + c] = (byte)((Pixels[from + c] + Pixels[right + c] + Pixels[below + c] + Pixels[across + c] + 2) / 4);
			}
		}
		return new Image( width, height, pixels );
	}

	/// <summary>The image and all of its mips down to a single pixel, from the smallest, as textures are made.</summary>
	public (byte[] Pixels, int Count) BuildMips()
	{
		var mips = new List<Image> { this };
		while ( mips[^1].Width > 1 || mips[^1].Height > 1 )
			mips.Add( mips[^1].Shrink() );
		mips.Reverse();

		var pixels = new byte[mips.Sum( x => x.Pixels.Length )];
		int offset = 0;
		foreach ( var mip in mips )
		{
			mip.Pixels.CopyTo( pixels, offset );
			offset += mip.Pixels.Length;
		}
		return (pixels, mips.Count);
	}
}

/// <summary>
/// The compressed images that games come with. Only the largest of their mips is read.
/// </summary>
public static class Dds
{
	const int HeaderSize = 128;
	const uint FourCCDxt1 = 0x31545844, FourCCDxt3 = 0x33545844, FourCCDxt5 = 0x35545844;

	/// <summary>DXT5 with red and alpha swapped, for normals.</summary>
	const uint FourCCNormal = 0x42475852;

	public static Image Read( byte[] data )
	{
		if ( data.Length < HeaderSize || !data.AsSpan( 0, 4 ).SequenceEqual( "DDS "u8 ) )
			throw new InvalidDataException( "Not a DDS" );

		int height = (int)Field( 12 ), width = (int)Field( 16 );
		uint code = Field( 84 );
		var pixels = new byte[width * height * 4];

		if ( code == 0 )
		{
			int bytes = (int)Field( 88 ) / 8;
			if ( bytes is not (3 or 4) || data.Length < HeaderSize + width * height * bytes )
				throw new InvalidDataException( "Unsupported DDS" );
			for ( int i = 0, from = HeaderSize; i < pixels.Length; i += 4, from += bytes )
			{
				(pixels[i], pixels[i + 1], pixels[i + 2]) = (data[from + 2], data[from + 1], data[from]);
				pixels[i + 3] = bytes == 4 ? data[from + 3] : (byte)255;
			}
			return new Image( width, height, pixels );
		}

		if ( code is not (FourCCDxt1 or FourCCDxt3 or FourCCDxt5 or FourCCNormal) )
			throw new InvalidDataException( $"Unsupported DDS format {code:x8}" );

		int blockSize = code == FourCCDxt1 ? 8 : 16;
		int offset = HeaderSize;
		Span<byte> colors = stackalloc byte[16];
		Span<byte> alphas = stackalloc byte[16];
		for ( int top = 0; top < height; top += 4 )
		{
			for ( int left = 0; left < width; left += 4, offset += blockSize )
			{
				if ( offset + blockSize > data.Length )
					throw new InvalidDataException( "DDS is truncated" );

				var block = data.AsSpan( offset, blockSize );
				ReadColors( block[(blockSize - 8)..], code == FourCCDxt1, colors );
				uint indices = BinaryPrimitives.ReadUInt32LittleEndian( block[(blockSize - 4)..] );
				if ( code == FourCCDxt3 ) ReadExplicitAlphas( block, alphas );
				else if ( code != FourCCDxt1 ) ReadAlphas( block, alphas );

				for ( int i = 0; i < 16; i++ )
				{
					int x = left + i % 4, y = top + i / 4;
					if ( x >= width || y >= height )
						continue;
					int to = (y * width + x) * 4, color = (int)(indices >> i * 2 & 3) * 4;
					pixels[to] = colors[color];
					pixels[to + 1] = colors[color + 1];
					pixels[to + 2] = colors[color + 2];
					pixels[to + 3] = code == FourCCDxt1 ? colors[color + 3] : alphas[i];
					if ( code == FourCCNormal )
						(pixels[to], pixels[to + 3]) = (pixels[to + 3], 255);
				}
			}
		}
		return new Image( width, height, pixels );

		uint Field( int at ) => BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( at ) );
	}

	static void ReadColors( ReadOnlySpan<byte> block, bool canBeClear, Span<byte> colors )
	{
		int a = BinaryPrimitives.ReadUInt16LittleEndian( block ), b = BinaryPrimitives.ReadUInt16LittleEndian( block[2..] );
		Unpack( a, colors );
		Unpack( b, colors[4..] );
		for ( int c = 0; c < 4; c++ )
		{
			int from = colors[c], to = colors[4 + c];
			bool hasThree = canBeClear && a <= b;
			colors[8 + c] = (byte)(hasThree ? (from + to) / 2 : (2 * from + to) / 3);
			colors[12 + c] = (byte)(hasThree ? 0 : (from + 2 * to) / 3);
		}

		static void Unpack( int value, Span<byte> color )
		{
			color[0] = (byte)((value >> 11 & 31) * 255 / 31);
			color[1] = (byte)((value >> 5 & 63) * 255 / 63);
			color[2] = (byte)((value & 31) * 255 / 31);
			color[3] = 255;
		}
	}

	static void ReadExplicitAlphas( ReadOnlySpan<byte> block, Span<byte> alphas )
	{
		for ( int i = 0; i < 16; i++ )
			alphas[i] = (byte)((block[i / 2] >> i % 2 * 4 & 15) * 17);
	}

	static void ReadAlphas( ReadOnlySpan<byte> block, Span<byte> alphas )
	{
		int a = block[0], b = block[1];
		ulong indices = 0;
		for ( int i = 0; i < 6; i++ )
			indices |= (ulong)block[2 + i] << i * 8;

		for ( int i = 0; i < 16; i++ )
		{
			int index = (int)(indices >> i * 3 & 7);
			alphas[i] = (byte)(index switch
			{
				0 => a,
				1 => b,
				_ when a > b => ((8 - index) * a + (index - 1) * b) / 7,
				6 => 0,
				7 => 255,
				_ => ((6 - index) * a + (index - 1) * b) / 5
			});
		}
	}
}
