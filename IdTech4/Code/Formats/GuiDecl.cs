namespace IdTech4.Formats;

/// <summary>
/// A property's value as it's written: its parts, each an expression (<c>rect 0, 0, 640, 480</c>), and the text, when
/// it's one quoted string (<c>background "guis/assets/x"</c>, <c>text "gui::gui_parm1"</c>).
/// </summary>
public sealed record GuiValue( GuiExpression[] Parts, string Text )
{
	public bool IsDynamic => Parts.Any( x => x.IsDynamic );
}

/// <summary>A command in one of a window's scripts.</summary>
public abstract record GuiCommand
{
	/// <summary><c>set "Window::variable" "value"</c>; the value may be more than one word.</summary>
	public sealed record Set( GuiRef Target, string Value ) : GuiCommand
	{
		/// <summary>The value's words as they're written, each of which may name a variable (<c>set "cmd" "changefloor" "gui::gui_parm1"</c>).</summary>
		public string[] Parts { get; init; } = [];
	}

	/// <summary><c>transition "variable" "from" "to" "milliseconds" ["accel" "decel"]</c>.</summary>
	public sealed record Transition( GuiRef Target, string From, string To, int Duration, float Accel, float Decel ) : GuiCommand;

	/// <summary><c>resetTime ["window"] "milliseconds"</c>.</summary>
	public sealed record ResetTime( string Window, int Time ) : GuiCommand;

	public sealed record If( GuiExpression Condition, GuiCommand[] Then, GuiCommand[] Else ) : GuiCommand;

	/// <summary>Any other (<c>runScript</c>, <c>showCursor</c>, <c>localSound</c>, <c>resetCinematics</c> …).</summary>
	public sealed record Other( string Name, string[] Arguments ) : GuiCommand;
}

/// <summary>
/// A window of a GUI (<c>windowDef</c>, or one of the other kinds, which are read the same way): its properties
/// and variables in the order they're given, its scripts and the windows inside it.
/// </summary>
public sealed class GuiWindowDecl
{
	public required string Kind { get; init; }
	public required string Name { get; init; }
	/// <summary>Properties and declared variables (<c>float</c>, <c>definefloat</c>, <c>definevec4</c>), by lowercase name.</summary>
	public List<(string Name, GuiValue Value)> Properties { get; } = [];
	/// <summary>Names of the variables declared with <c>float</c>, <c>definefloat</c> or <c>definevec4</c>, and how many parts they have.</summary>
	public Dictionary<string, int> Declared { get; } = [];
	public List<GuiWindowDecl> Children { get; } = [];
	/// <summary><c>onTime</c> scripts, in the order they're given.</summary>
	public List<(int Time, GuiCommand[] Script)> Timeline { get; } = [];
	/// <summary>The other scripts by lowercase event name (<c>onevent</c>, <c>onaction</c>, <c>onmouseenter</c> …).</summary>
	public Dictionary<string, GuiCommand[]> Events { get; } = [];
	/// <summary><c>onNamedEvent</c> scripts by lowercase name.</summary>
	public Dictionary<string, GuiCommand[]> NamedEvents { get; } = [];

	public GuiValue Get( string name ) => Properties.LastOrDefault( x => x.Name == name ).Value;

	public IEnumerable<GuiWindowDecl> All => Children.SelectMany( x => x.All ).Prepend( this );
}

/// <summary>
/// A <c>.gui</c> file: a tree of windows, whose root is usually 640 by 480. Read from the game's files only; nothing
/// is taken from the engine's source.
/// </summary>
public sealed class GuiDecl
{
	public required string Path { get; init; }
	public required GuiWindowDecl Desktop { get; init; }

	static readonly HashSet<string> WindowKinds = new( StringComparer.OrdinalIgnoreCase )
	{
		"windowDef", "editDef", "choiceDef", "sliderDef", "markerDef", "bindDef", "listDef", "fieldDef", "renderDef",
		"gameSSDDef", "gameBearShootDef", "gameBustOutDef"
	};

	/// <summary>Events, each followed by a script.</summary>
	static readonly HashSet<string> EventNames = new( StringComparer.OrdinalIgnoreCase )
	{
		"onEvent", "onAction", "onActivate", "onDeactivate", "onEnter", "onExit", "onTrigger", "onActionRelease",
		"onEsc", "onFocus", "onMouseEnter", "onMouseExit", "onFrame", "onEnterRelease"
	};

	/// <param name="path">The file's path.</param>
	/// <param name="readText">Reads one of the game's files, for this one and what it includes.</param>
	/// <param name="findTable">Finds a material table by name, for expressions.</param>
	public static GuiDecl Parse( string path, Func<string, string> readText, Func<string, Table> findTable )
	{
		var text = Preprocess( path, readText, 0 );
		var lexer = new Lexer( text, hasPaths: false );
		GuiWindowDecl desktop = null;
		while ( !lexer.AtEnd )
		{
			var token = lexer.Next();
			if ( !token.IsString && WindowKinds.Contains( token.Text ) )
			{
				var window = ParseWindow( token.Text, lexer, findTable );
				desktop ??= window;
				continue;
			}
			throw new InvalidDataException( $"Unexpected {token.Text} on line {token.Line} of {path}" );
		}
		return desktop is null ? throw new InvalidDataException( $"{path} has no windows" ) : new GuiDecl { Path = path, Desktop = desktop };
	}

	/// <summary>Puts in what <c>#include</c>s name. The base game has no other directives in its GUIs.</summary>
	static string Preprocess( string path, Func<string, string> readText, int depth )
	{
		var text = readText( path );
		if ( depth > 8 || !text.Contains( "#include", StringComparison.OrdinalIgnoreCase ) )
			return text;

		var lines = text.Split( '\n' );
		for ( int i = 0; i < lines.Length; i++ )
		{
			var line = lines[i].TrimStart();
			if ( !line.StartsWith( "#include", StringComparison.OrdinalIgnoreCase ) )
				continue;
			int open = line.IndexOf( '"' ), close = open < 0 ? -1 : line.IndexOf( '"', open + 1 );
			if ( close < 0 )
				continue;
			var included = GameFiles.Normalize( line[(open + 1)..close] );
			try
			{
				lines[i] = Preprocess( included, readText, depth + 1 );
			}
			catch ( FileNotFoundException )
			{
				lines[i] = "";
			}
		}
		return string.Join( '\n', lines );
	}

	static string NameOf( Token token ) => token.Text.ToLowerInvariant();

	/// <summary>Takes a brace, which some of the game's GUIs put in quotes (<c>windowDef Text "{"</c>).</summary>
	static bool TakeBrace( Lexer lexer, string brace )
	{
		if ( lexer.AtEnd || lexer.Peek.Text != brace )
			return false;
		lexer.Next();
		return true;
	}

	static void ExpectBrace( Lexer lexer, string brace )
	{
		if ( !TakeBrace( lexer, brace ) )
			lexer.Expect( brace );
	}

	static GuiWindowDecl ParseWindow( string kind, Lexer lexer, Func<string, Table> findTable )
	{
		var name = lexer.Next().Text;
		var window = new GuiWindowDecl { Kind = kind.ToLowerInvariant(), Name = name };
		ExpectBrace( lexer, "{" );
		while ( !TakeBrace( lexer, "}" ) )
		{
			var token = lexer.Next();
			var key = NameOf( token );
			if ( !token.IsString && WindowKinds.Contains( key ) )
			{
				window.Children.Add( ParseWindow( key, lexer, findTable ) );
			}
			else if ( key == "ontime" )
			{
				int time = (int)lexer.ReadFloat();
				window.Timeline.Add( (time, ParseScript( lexer, findTable )) );
			}
			else if ( key == "onnamedevent" )
			{
				var eventName = NameOf( lexer.Next() );
				window.NamedEvents[eventName] = ParseScript( lexer, findTable );
			}
			else if ( EventNames.Contains( key ) )
			{
				window.Events[key] = ParseScript( lexer, findTable );
			}
			else if ( key is "float" or "definefloat" or "definevec4" or "vec4" or "vec2" or "vec3" or "int" or "bool" or "string" )
			{
				var variable = GuiRef.Parse( lexer.Next().Text ).Name;
				int parts = key switch { "definevec4" or "vec4" => 4, "vec3" => 3, "vec2" => 2, _ => 1 };
				window.Declared[variable] = parts;
				window.Properties.Add( (variable, ParseValue( lexer, findTable )) );
			}
			else if ( token.IsString || char.IsAsciiLetter( key[0] ) || key[0] == '_' )
			{
				window.Properties.Add( (key, ParseValue( lexer, findTable )) );
			}
			else if ( token.Text is "*" or "/" or ";" or "," )
			{
				// Left over from comments that don't pair up (mainmenu.gui has a lone */), which the game gets past.
			}
			else
			{
				throw new InvalidDataException( $"Unexpected {token.Text} on line {token.Line} in window {name}" );
			}
		}
		return window;
	}

	/// <summary>One or more expressions, split by commas.</summary>
	static GuiValue ParseValue( Lexer lexer, Func<string, Table> findTable )
	{
		var first = lexer.Peek;
		var parts = new List<GuiExpression> { GuiExpression.Parse( lexer, findTable, 0 ) };
		while ( lexer.TryTake( "," ) )
			parts.Add( GuiExpression.Parse( lexer, findTable, parts.Count ) );
		var text = first.IsString && parts.Count == 1 && parts[0] is GuiExpression.Variable or GuiExpression.Constant ? first.Text : null;
		return new GuiValue( parts.ToArray(), text );
	}

	/// <summary>A block of commands, or one command.</summary>
	static GuiCommand[] ParseScript( Lexer lexer, Func<string, Table> findTable )
	{
		var commands = new List<GuiCommand>();
		if ( !TakeBrace( lexer, "{" ) )
		{
			if ( ParseCommand( lexer, findTable ) is { } single )
				commands.Add( single );
			return commands.ToArray();
		}
		while ( !TakeBrace( lexer, "}" ) )
		{
			if ( lexer.TryTake( ";" ) )
				continue;
			if ( ParseCommand( lexer, findTable ) is { } command )
				commands.Add( command );
		}
		return commands.ToArray();
	}

	static GuiCommand ParseCommand( Lexer lexer, Func<string, Table> findTable )
	{
		var token = lexer.Next();
		var name = NameOf( token );
		if ( name == "if" && !token.IsString )
		{
			lexer.Expect( "(" );
			var condition = GuiExpression.Parse( lexer, findTable );
			lexer.Expect( ")" );
			var then = ParseScript( lexer, findTable );
			var otherwise = lexer.TryTake( "else" ) ? ParseScript( lexer, findTable ) : [];
			return new GuiCommand.If( condition, then, otherwise );
		}

		var arguments = new List<string>();
		while ( !lexer.AtEnd && !lexer.Peek.Is( ";" ) && lexer.Peek.Text != "}" )
			arguments.Add( lexer.Next().Text );
		lexer.TryTake( ";" );

		switch ( name )
		{
			case "set" when arguments.Count >= 1:
				return new GuiCommand.Set( GuiRef.Parse( arguments[0] ), string.Join( ' ', arguments.Skip( 1 ) ) ) { Parts = arguments.Skip( 1 ).ToArray() };
			case "transition" when arguments.Count >= 4:
				return new GuiCommand.Transition( GuiRef.Parse( arguments[0] ), arguments[1], arguments[2], (int)Number( arguments[3] ),
					arguments.Count > 4 ? Number( arguments[4] ) : 0, arguments.Count > 5 ? Number( arguments[5] ) : 0 );
			case "resettime" when arguments.Count == 1:
				return new GuiCommand.ResetTime( null, (int)Number( arguments[0] ) );
			case "resettime" when arguments.Count >= 2:
				return new GuiCommand.ResetTime( arguments[0].ToLowerInvariant(), (int)Number( arguments[1] ) );
			default:
				return new GuiCommand.Other( name, arguments.ToArray() );
		}
	}

	static float Number( string text ) => Lexer.TryParse( text.Trim(), out float value ) ? value : 0;
}
