namespace IdTech4.Formats;

/// <summary>
/// What a skin has in place of a model's own materials.
/// </summary>
public sealed record SkinDecl( string Name, IReadOnlyList<string> Models, IReadOnlyDictionary<string, string> Materials )
{
	public static SkinDecl Parse( string name, Lexer lexer )
	{
		var models = new List<string>();
		var materials = new Dictionary<string, string>();
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			if ( lexer.TryTake( "model" ) )
			{
				models.Add( GameFiles.Normalize( lexer.Next().Text ) );
				continue;
			}
			var from = DeclName.Normalize( lexer.Next().Text );
			materials.TryAdd( from, DeclName.Normalize( lexer.Next().Text ) );
		}
		return new SkinDecl( name, models, materials );
	}
}

/// <summary>
/// A model with a skeleton, along with what it's animated by.
/// </summary>
public sealed class ModelDecl
{
	public string Name { get; init; }

	/// <summary>The one that it's based on, if there is one.</summary>
	public string Parent { get; private set; }
	public string Mesh { get; private set; }
	public string Skin { get; private set; }
	public Vector3 Offset { get; private set; }

	/// <summary>Paths of animations by name. Names can have several, out of which one is chosen at random.</summary>
	public readonly List<(string Name, IReadOnlyList<string> Paths)> Animations = [];

	/// <summary>What happens on frames of animations, by their names.</summary>
	public readonly Dictionary<string, List<FrameCommand>> FrameCommands = new( StringComparer.OrdinalIgnoreCase );

	public static ModelDecl Parse( string name, Lexer lexer )
	{
		var model = new ModelDecl { Name = name };
		string last = null;
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			switch ( token.Text.ToLowerInvariant() )
			{
				case "inherit": model.Parent = DeclName.Normalize( lexer.Next().Text ); break;
				case "mesh": model.Mesh = GameFiles.Normalize( lexer.Next().Text ); break;
				case "skin": model.Skin = DeclName.Normalize( lexer.Next().Text ); break;
				case "offset": model.Offset = lexer.ReadVector3(); break;
				case "channel":
					lexer.Next();
					lexer.Expect( "(" );
					while ( !lexer.TryTake( ")" ) ) lexer.Next();
					break;
				case "anim":
				{
					var animation = lexer.Next().Text;
					var paths = new List<string> { GameFiles.Normalize( lexer.Next().Text ) };
					while ( lexer.TryTake( "," ) )
						paths.Add( GameFiles.Normalize( lexer.Next().Text ) );
					model.Animations.Add( (animation, paths) );
					last = animation;
					break;
				}
				// What happens on the frames of the animation before it.
				case "{":
					if ( last is null )
						lexer.SkipBlock();
					else
						model.FrameCommands[last] = FrameCommand.ParseBlock( lexer );
					break;
			}
		}
		return model;
	}
}

/// <summary>
/// Something that happens when an animation reaches a frame, such as <c>frame 1 sound_weapon player_pistol_fire</c>.
/// </summary>
/// <param name="Frame">Counted from 1.</param>
/// <param name="Command">Such as <c>sound_weapon</c>.</param>
/// <param name="Arguments">What's after the command on its line.</param>
public sealed record FrameCommand( int Frame, string Command, IReadOnlyList<string> Arguments )
{
	/// <summary>Read the commands of a block whose brace has been read, up to its end. Other settings in it are skipped.</summary>
	public static List<FrameCommand> ParseBlock( Lexer lexer )
	{
		var commands = new List<FrameCommand>();
		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			if ( token.Is( "{" ) )
			{
				lexer.SkipBlock();
				continue;
			}
			if ( !token.Is( "frame" ) )
			{
				lexer.SkipLine();
				continue;
			}
			int frame = lexer.ReadInt();
			var command = lexer.IsSameLine ? lexer.Next().Text.ToLowerInvariant() : "";
			var arguments = new List<string>();
			while ( lexer.IsSameLine && !lexer.Peek.Is( "}" ) && !lexer.Peek.Is( "{" ) )
				arguments.Add( lexer.Next().Text );
			commands.Add( new FrameCommand( frame, command, arguments ) );
		}
		return commands;
	}
}

/// <summary>
/// A sound shader of <c>sound/*.sndshd</c>: the files that a sound is one of, and how it's played.
/// </summary>
public sealed record SoundShaderDecl( string Name, IReadOnlyList<string> Files )
{
	/// <summary>In decibels.</summary>
	public float Volume { get; init; }

	/// <summary>How far away it's as loud as it gets. In the game's units for distances in sound shaders.</summary>
	public float MinDistance { get; init; }

	/// <summary>How far away it can be heard at most.</summary>
	public float MaxDistance { get; init; }
	public bool IsLooping { get; init; }

	/// <summary>Whether it's heard at the same volume wherever it is.</summary>
	public bool IsGlobal { get; init; }

	public static SoundShaderDecl Parse( string name, Lexer lexer )
	{
		var files = new List<string>();
		float volume = 0, min = 0, max = 0;
		bool looping = false, global = false;
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			if ( token.Is( "{" ) )
			{
				lexer.SkipBlock();
				continue;
			}
			var text = token.Text.ToLowerInvariant();
			switch ( text )
			{
				case "volume": volume = lexer.ReadFloat(); break;
				case "mindistance": min = lexer.ReadFloat(); break;
				case "maxdistance": max = lexer.ReadFloat(); break;
				case "looping": looping = true; break;
				case "global": global = true; break;
				case "description": lexer.Next(); break;
				default:
					// Files are paths, which sound shaders list one to a line.
					if ( text.Contains( '/' ) && (text.EndsWith( ".wav" ) || text.EndsWith( ".ogg" )) )
						files.Add( GameFiles.Normalize( text ) );
					else
						lexer.SkipLine();
					break;
			}
		}
		return new SoundShaderDecl( name, files ) { Volume = volume, MinDistance = min, MaxDistance = max, IsLooping = looping, IsGlobal = global };
	}
}

/// <summary>
/// The settings of a kind of entity.
/// </summary>
public sealed record EntityDecl( string Name, IReadOnlyDictionary<string, string> Values )
{
	public static EntityDecl Parse( string name, Lexer lexer )
	{
		var values = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var key = lexer.Next();
			if ( !lexer.IsSameLine )
				continue;
			values[key.Text] = lexer.Next().Text;
		}
		return new EntityDecl( name, values );
	}
}

public static class DeclName
{
	/// <summary>Names of declarations can have extensions, which make no difference.</summary>
	public static string Normalize( string name ) => GameFiles.WithoutExtension( GameFiles.Normalize( name ) );
}

/// <summary>
/// Everything that a game declares, which is parsed once it's needed.
/// </summary>
public sealed class Decls
{
	readonly GameFiles files;
	readonly Dictionary<string, (string Path, int Start, int Length)> materialText = [];
	readonly Dictionary<string, MaterialDecl> materials = [];
	readonly Dictionary<string, Table> tables = [];
	readonly Dictionary<string, SkinDecl> skins = [];
	readonly Dictionary<string, ModelDecl> models = [];
	readonly Dictionary<string, EntityDecl> entities = [];
	readonly Dictionary<string, ArticulatedFigure> figures = [];
	readonly Dictionary<string, EntityDecl> maps = [];
	readonly Dictionary<string, SoundShaderDecl> sounds = [];
	readonly List<string> errors = [];

	/// <summary>Sound shaders by name, in lower case.</summary>
	public IReadOnlyDictionary<string, SoundShaderDecl> Sounds => sounds;

	/// <summary>What the game says of its maps, by their paths without <c>maps/</c> or an extension.</summary>
	public IReadOnlyDictionary<string, EntityDecl> Maps => maps;

	public IReadOnlyDictionary<string, SkinDecl> Skins => skins;
	public IReadOnlyDictionary<string, ModelDecl> Models => models;
	public IReadOnlyDictionary<string, EntityDecl> Entities => entities;
	public IReadOnlyDictionary<string, ArticulatedFigure> Figures => figures;
	public IReadOnlyDictionary<string, MaterialDecl> Materials => materials;

	/// <summary>What couldn't be read.</summary>
	public IReadOnlyList<string> Errors => errors;

	/// <summary>How many were declared more than once.</summary>
	public int Duplicates { get; private set; }

	public Decls( GameFiles files )
	{
		this.files = files;

		// Those in other files can be used before they're declared.
		foreach ( var path in files.In( "materials", ".mtr" ) )
			ReadFile( path, "material", ( type, name, lexer ) =>
			{
				if ( type == "table" && !tables.ContainsKey( name ) ) tables[name] = Table.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "materials", ".mtr" ) )
			ReadFile( path, "material", ( type, name, lexer ) =>
			{
				if ( type == "material" && !Has( materials, name ) ) AddMaterial( MaterialDecl.Parse( name, lexer, x => tables.GetValueOrDefault( x ) ) );
				else if ( type == "skin" && !Has( skins, name ) ) skins[name] = SkinDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "skins", ".skin" ) )
			ReadFile( path, "skin", ( type, name, lexer ) =>
			{
				if ( type == "skin" && !Has( skins, name ) ) skins[name] = SkinDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "def", ".def" ) )
			ReadFile( path, "entitydef", ( type, name, lexer ) =>
			{
				if ( type == "model" && !Has( models, name ) ) models[name] = ModelDecl.Parse( name, lexer );
				else if ( type == "entitydef" && !Has( entities, name ) ) entities[name] = EntityDecl.Parse( name, lexer );
				else if ( type == "mapdef" && !Has( maps, name ) ) maps[name] = EntityDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "sound", ".sndshd" ) )
			ReadFile( path, "sound", ( type, name, lexer ) =>
			{
				if ( type == "sound" && !Has( sounds, name ) ) sounds[name] = SoundShaderDecl.Parse( name, lexer );
				else Skip( lexer );
			} );
		foreach ( var path in files.In( "af", ".af" ) )
			ReadFile( path, "articulatedfigure", ( type, name, lexer ) =>
			{
				if ( type == "articulatedfigure" && !Has( figures, name ) ) figures[name] = ArticulatedFigure.Parse( name, lexer );
				else Skip( lexer );
			} );
	}

	bool Has<T>( Dictionary<string, T> declared, string name )
	{
		if ( !declared.ContainsKey( name ) )
			return false;
		Duplicates++;
		return true;
	}

	static void Skip( Lexer lexer )
	{
		lexer.Expect( "{" );
		lexer.SkipBlock();
	}

	/// <summary>Read the declarations of a file. Those that don't say what they are have the file's own type.</summary>
	void ReadFile( string path, string defaultType, Action<string, string, Lexer> read )
	{
		var text = files.ReadText( path ).TrimEnd( '\0' );
		foreach ( var (header, body) in SplitDecls( text ) )
		{
			var type = header.Length > 1 ? header[0].ToLowerInvariant() : defaultType;
			if ( header.Length == 0 )
				continue;
			var name = header[^1];
			try
			{
				read( type, type is "material" or "table" or "skin" ? DeclName.Normalize( name ) : name.ToLowerInvariant(), new Lexer( body ) );
			}
			catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
			{
				errors.Add( $"{path}: {name}: {ex.Message}" );
			}
		}
	}

	/// <summary>Splits text up by its outermost braces, so that those that can't be read only affect themselves.</summary>
	static IEnumerable<(string[] Header, string Body)> SplitDecls( string text )
	{
		int headerStart = 0, bodyStart = 0, depth = 0;
		for ( int i = 0; i < text.Length; i++ )
		{
			char c = text[i];
			if ( c == '/' && i + 1 < text.Length && text[i + 1] == '/' )
			{
				while ( i < text.Length && text[i] != '\n' ) i++;
			}
			else if ( c == '/' && i + 1 < text.Length && text[i + 1] == '*' )
			{
				int end = text.IndexOf( "*/", i + 2, StringComparison.Ordinal );
				i = end < 0 ? text.Length : end + 1;
			}
			else if ( c == '"' )
			{
				for ( i++; i < text.Length && text[i] != '"'; i++ ) { }
			}
			else if ( c == '{' )
			{
				if ( depth++ == 0 ) bodyStart = i;
			}
			else if ( c == '}' && depth > 0 && --depth == 0 )
			{
				var header = new Lexer( text[headerStart..bodyStart] );
				var words = new List<string>();
				while ( !header.AtEnd ) words.Add( header.Next().Text );
				yield return (words.ToArray(), text[bodyStart..(i + 1)]);
				headerStart = i + 1;
			}
		}
	}

	public Table FindTable( string name ) => tables.GetValueOrDefault( name );

	/// <summary>
	/// What separates a material's name from the parms it's bound with, in the name of one that's bound with parms other
	/// than the defaults (see <see cref="WithParms"/>).
	/// </summary>
	const char ParmsMark = '@';
	const int ParmScale = 10000;

	/// <summary>Materials that read parms as they were declared, before any were bound in.</summary>
	readonly Dictionary<string, MaterialDecl> unbound = [];

	/// <summary>Materials bound with parms of their own, by their names with those parms.</summary>
	readonly Dictionary<string, MaterialDecl> bound = [];

	/// <summary>Keep a material, with the default parms bound in if it reads any.</summary>
	void AddMaterial( MaterialDecl material )
	{
		if ( material.HasParms )
		{
			unbound[material.Name] = material;
			material = material.Bind( material.Name, [] );
		}
		materials[material.Name] = material;
	}

	/// <summary>
	/// The name of a material as it is on something with these parms: its own if it reads none or they're the defaults,
	/// else its name with the parms after it, which <see cref="FindMaterial"/> binds them from.
	/// </summary>
	public string WithParms( string name, IReadOnlyList<float> parms )
	{
		var normal = DeclName.Normalize( name );
		if ( !unbound.ContainsKey( normal ) || parms.Select( ( x, i ) => x == Expression.DefaultParm( i ) ).All( x => x ) )
			return name;
		// In ten thousandths: names lose what's after a dot, as if it were an extension
		var text = string.Join( "_", parms.Select( x => ((int)MathF.Round( x * ParmScale )).ToString( System.Globalization.CultureInfo.InvariantCulture ) ) );
		return $"{normal}{ParmsMark}{text}";
	}

	/// <summary>
	/// A material by name, which can be that of an image if it wasn't declared, or one bound with parms of its own (see
	/// <see cref="WithParms"/>). Gives null if it's none of those.
	/// </summary>
	public MaterialDecl FindMaterial( string name )
	{
		int mark = name.IndexOf( ParmsMark );
		if ( mark >= 0 )
		{
			if ( bound.TryGetValue( name, out var known ) )
				return known;
			if ( !unbound.TryGetValue( DeclName.Normalize( name[..mark] ), out var declared ) )
				return FindMaterial( name[..mark] );
			var parms = name[(mark + 1)..].Split( '_' ).Select( x => int.Parse( x, System.Globalization.CultureInfo.InvariantCulture ) / (float)ParmScale ).ToArray();
			return bound[name] = declared.Bind( name, parms );
		}

		name = DeclName.Normalize( name );
		if ( materials.TryGetValue( name, out var material ) )
			return material;
		return ImageProgram.FindFile( files, name ) is null ? null : MaterialDecl.Implicit( name );
	}

	/// <summary>
	/// A material as it was declared, still reading its parms (which GUIs give each frame), or null if it wasn't
	/// declared.
	/// </summary>
	public MaterialDecl FindDeclaredMaterial( string name )
	{
		name = DeclName.Normalize( name );
		return unbound.GetValueOrDefault( name ) ?? materials.GetValueOrDefault( name );
	}

	/// <summary>What a model has, including what it gets from those that it's based on.</summary>
	public (string Mesh, string Skin, Vector3 Offset, IReadOnlyList<(string Name, IReadOnlyList<string> Paths)> Animations) Resolve( ModelDecl model )
	{
		var chain = new List<ModelDecl>();
		for ( var next = model; next is not null && !chain.Contains( next ); next = next.Parent is null ? null : models.GetValueOrDefault( next.Parent ) )
			chain.Add( next );

		var animations = new Dictionary<string, (string, IReadOnlyList<string>)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var animation in Enumerable.Reverse( chain ).SelectMany( x => x.Animations ) )
			animations[animation.Name] = animation;
		return (chain.Select( x => x.Mesh ).FirstOrDefault( x => x is not null ),
			chain.Select( x => x.Skin ).FirstOrDefault( x => x is not null ),
			chain.Select( x => x.Offset ).FirstOrDefault( x => x != default ),
			animations.Values.ToArray());
	}

	/// <summary>One of an entity's settings, which can come from what it's based on. Gives null if it has none.</summary>
	public string ValueOf( EntityDecl entity, string key )
	{
		for ( int depth = 0; entity is not null && depth < 32; depth++ )
		{
			if ( entity.Values.TryGetValue( key, out var value ) )
				return value;
			entity = entity.Values.TryGetValue( "inherit", out var parent ) ? entities.GetValueOrDefault( parent.ToLowerInvariant() ) : null;
		}
		return null;
	}
}
