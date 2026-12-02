namespace IdTech4.Formats;

/// <summary>
/// What an image is made out of: a file, or a function of other images.
/// </summary>
/// <param name="Name">The path of a file without its extension, or what the function's called.</param>
/// <param name="Arguments">The images that a function is given.</param>
/// <param name="Values">The numbers that a function is given.</param>
public sealed record ImageProgram( string Name, IReadOnlyList<ImageProgram> Arguments, IReadOnlyList<float> Values )
{
	/// <summary>How many images each function takes, and how many numbers.</summary>
	static readonly Dictionary<string, (int Images, int Values)> functions = new()
	{
		["heightmap"] = (1, 1),
		["addnormals"] = (2, 0),
		["smoothnormals"] = (1, 0),
		["add"] = (2, 0),
		["scale"] = (1, 4),
		["invertalpha"] = (1, 0),
		["invertcolor"] = (1, 0),
		["makeintensity"] = (1, 0),
		["makealpha"] = (1, 0),
	};

	public static ImageProgram Of( string path ) => new( ToPath( path ), [], [] );

	/// <summary>Whether it's only a file.</summary>
	public bool IsFile => Arguments.Count == 0;

	/// <summary>Whether it's one of the engine's own images.</summary>
	public bool IsBuiltIn => IsFile && Name.StartsWith( '_' );

	public override string ToString() => IsFile ? Name : $"{Name}( {string.Join( ", ", Arguments.Select( x => x.ToString() ).Concat( Values.Select( x => x.ToString( System.Globalization.CultureInfo.InvariantCulture ) ) ) )} )";

	public bool Equals( ImageProgram other ) => other is not null && ToString() == other.ToString();
	public override int GetHashCode() => ToString().GetHashCode();

	/// <summary>The path of an image without its extension, which is left out by some of what refers to them.</summary>
	static string ToPath( string path )
	{
		path = GameFiles.Normalize( path );
		return path.EndsWith( ".tga" ) || path.EndsWith( ".dds" ) ? path[..^4] : path;
	}

	public static ImageProgram Parse( Lexer lexer )
	{
		var name = lexer.Next().Text;
		if ( !functions.TryGetValue( name.ToLowerInvariant(), out var function ) || !lexer.TryTake( "(" ) )
			return Of( name );

		var arguments = new List<ImageProgram>();
		for ( int i = 0; i < function.Images; i++ )
		{
			if ( i > 0 ) lexer.Expect( "," );
			arguments.Add( Parse( lexer ) );
		}
		var values = new List<float>();
		for ( int i = 0; i < function.Values; i++ )
		{
			lexer.Expect( "," );
			values.Add( lexer.ReadFloat() );
		}
		lexer.Expect( ")" );
		return new ImageProgram( name.ToLowerInvariant(), arguments, values );
	}

	/// <summary>The path of the file that an image without an extension is in, or null if there is none.</summary>
	public static string FindFile( GameFiles files, string path )
	{
		// The compressed images are only for what's missing.
		var tga = $"{path}.tga";
		if ( files.Has( tga ) )
			return tga;
		var dds = $"dds/{path}.dds";
		return files.Has( dds ) ? dds : null;
	}

	/// <summary>Run the program, or give null if it's missing any of the images that it needs.</summary>
	/// <param name="read">Reads an image by its path without an extension, or gives null.</param>
	public Image Run( Func<string, Image> read )
	{
		if ( IsFile )
			return read( Name );

		if ( Arguments[0].Run( read ) is not { } image )
			return null;
		switch ( Name )
		{
			case "heightmap":
				return HeightToNormals( image, Values[0] );
			case "addnormals":
				return Arguments[1].Run( read ) is { } details ? AddNormals( image, details.Resize( image.Width, image.Height ) ) : null;
			case "smoothnormals":
				return SmoothNormals( image );
			case "add":
				return Arguments[1].Run( read ) is { } other ? Combine( image, other.Resize( image.Width, image.Height ) ) : null;
			case "scale":
				return Map( image, ( value, channel ) => value * Values[channel] );
			case "invertalpha":
				return Map( image, ( value, channel ) => channel == 3 ? 255 - value : value );
			case "invertcolor":
				return Map( image, ( value, channel ) => channel < 3 ? 255 - value : value );
			case "makeintensity":
				return MakeIntensity( image );
			case "makealpha":
				return MakeAlpha( image );
			default:
				return null;
		}
	}

	static int Average( byte[] pixels, int i ) => (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;

	static void Put( byte[] pixels, int i, Vector3 normal )
	{
		pixels[i] = (byte)(normal.x * 127 + 128);
		pixels[i + 1] = (byte)(normal.y * 127 + 128);
		pixels[i + 2] = (byte)(normal.z * 127 + 128);
		pixels[i + 3] = 255;
	}

	/// <summary>
	/// The normals of the two triangles at each pixel, between it and those to its right and below.
	/// </summary>
	static Image HeightToNormals( Image image, float strength )
	{
		var (width, height, source) = image;
		var pixels = new byte[source.Length];
		float scale = strength / 256;
		for ( int y = 0; y < height; y++ )
		{
			int below = (y + 1) % height;
			for ( int x = 0; x < width; x++ )
			{
				int right = (x + 1) % width;
				int here = Average( source, (y * width + x) * 4 );
				int underneath = Average( source, (below * width + x) * 4 );
				float down = (here - underneath) * scale;
				var first = new Vector3( (here - Average( source, (y * width + right) * 4 )) * scale, down, 1 ).Normal;
				var second = new Vector3( (underneath - Average( source, (below * width + right) * 4 )) * scale, down, 1 ).Normal;
				Put( pixels, (y * width + x) * 4, (first + second).Normal );
			}
		}
		return new Image( width, height, pixels );
	}

	static Vector3 Normal( byte[] pixels, int i ) => new Vector3( pixels[i] - 128, pixels[i + 1] - 128, pixels[i + 2] - 128 ) / 127;

	static Image AddNormals( Image image, Image details )
	{
		var pixels = new byte[image.Pixels.Length];
		for ( int i = 0; i < pixels.Length; i += 4 )
		{
			var normal = Normal( image.Pixels, i );
			// Those that mips have shortened point further out than they say.
			if ( normal.Length < 1 )
				normal.z = MathF.Sqrt( MathF.Max( 1 - normal.x * normal.x - normal.y * normal.y, 0 ) );
			var detail = Normal( details.Pixels, i );
			Put( pixels, i, new Vector3( normal.x + detail.x, normal.y + detail.y, normal.z ).Normal );
		}
		return image with { Pixels = pixels };
	}

	static Image SmoothNormals( Image image )
	{
		var (width, height, source) = image;
		var pixels = new byte[source.Length];
		for ( int y = 0; y < height; y++ )
		{
			for ( int x = 0; x < width; x++ )
			{
				var sum = Vector3.Zero;
				for ( int dy = -1; dy <= 1; dy++ )
				{
					for ( int dx = -1; dx <= 1; dx++ )
						sum += Normal( source, ((y + dy + height) % height * width + (x + dx + width) % width) * 4 );
				}
				Put( pixels, (y * width + x) * 4, sum.Normal );
			}
		}
		return new Image( width, height, pixels );
	}

	static Image Combine( Image image, Image other )
	{
		var pixels = new byte[image.Pixels.Length];
		for ( int i = 0; i < pixels.Length; i++ )
			pixels[i] = (byte)Math.Min( image.Pixels[i] + other.Pixels[i], 255 );
		return image with { Pixels = pixels };
	}

	static Image Map( Image image, Func<float, int, float> map )
	{
		var pixels = new byte[image.Pixels.Length];
		for ( int i = 0; i < pixels.Length; i++ )
			pixels[i] = (byte)Math.Clamp( map( image.Pixels[i], i % 4 ), 0, 255 );
		return image with { Pixels = pixels };
	}

	static Image MakeIntensity( Image image )
	{
		var pixels = new byte[image.Pixels.Length];
		for ( int i = 0; i < pixels.Length; i++ )
			pixels[i] = image.Pixels[i & ~3];
		return image with { Pixels = pixels };
	}

	static Image MakeAlpha( Image image )
	{
		var pixels = new byte[image.Pixels.Length];
		for ( int i = 0; i < pixels.Length; i += 4 )
		{
			pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
			pixels[i + 3] = (byte)Average( image.Pixels, i );
		}
		return image with { Pixels = pixels };
	}
}
