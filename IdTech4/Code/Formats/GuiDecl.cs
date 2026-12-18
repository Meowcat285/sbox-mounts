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
	/// <summary>
	/// The window's variables that Doom3.exe sets to 0 as it reads an expression naming them, each with how many of
	/// <see cref="Properties"/> come before that; what the file gives them after that still counts.
	/// </summary>
	/// <remarks>
	/// Checked with dhewm3 on test GUIs: an expression's name (in an <c>if</c> of any script, a declaration's or a
	/// property's value, quoted or not) does it when it's a bare name of the window's own (<c>"runonce"</c>; a child's
	/// bare name makes the child its own variable), or names another window (<c>"T::x"</c>, any case) that is already
	/// read whole and is a child of the desktop or inside one that is. It doesn't when the window comes later in the
	/// file or is still being read (its own name, a parent's, the desktop's), nor for <c>"$x"</c>, <c>gui::</c> or a
	/// <c>set</c>'s target. A variable bound to an expression is worked out again each frame, so it isn't seen.
	/// Checked on test windows that were both simple and not (<see cref="Gui.GuiInstance.Find"/>).
	/// </remarks>
	public List<(int Before, string Name)> Resets { get; } = [];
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
				var window = ParseWindow( token.Text, lexer, findTable, [], 0 );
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

	/// <param name="kind">The keyword it was declared with (<c>windowDef</c>, <c>listDef</c> …).</param>
	/// <param name="lexer">The file, at the window's name.</param>
	/// <param name="findTable">Finds a table decl by name.</param>
	/// <param name="found">
	/// The windows the game's parser can find by name so far (in the order it looks): those read whole that are the
	/// desktop's children or inside one.
	/// </param>
	/// <param name="depth">0 for the desktop, 1 for its children …</param>
	static GuiWindowDecl ParseWindow( string kind, Lexer lexer, Func<string, Table> findTable, List<GuiWindowDecl> found, int depth )
	{
		var name = lexer.Next().Text;
		var window = new GuiWindowDecl { Kind = kind.ToLowerInvariant(), Name = name };
		var names = new List<GuiRef>();
		ExpectBrace( lexer, "{" );
		while ( !TakeBrace( lexer, "}" ) )
		{
			int before = window.Properties.Count;
			var token = lexer.Next();
			var key = NameOf( token );
			if ( !token.IsString && WindowKinds.Contains( key ) )
			{
				var child = ParseWindow( key, lexer, findTable, found, depth + 1 );
				window.Children.Add( child );
				if ( depth == 0 )
					found.AddRange( child.All );
			}
			else if ( key == "ontime" )
			{
				int time = (int)lexer.ReadFloat();
				window.Timeline.Add( (time, ParseScript( lexer, findTable, names )) );
			}
			else if ( key == "onnamedevent" )
			{
				var eventName = NameOf( lexer.Next() );
				window.NamedEvents[eventName] = ParseScript( lexer, findTable, names );
			}
			else if ( EventNames.Contains( key ) )
			{
				window.Events[key] = ParseScript( lexer, findTable, names );
			}
			else if ( key is "float" or "definefloat" or "definevec4" or "vec4" or "vec2" or "vec3" or "int" or "bool" or "string" )
			{
				var variable = GuiRef.Parse( lexer.Next().Text ).Name;
				int parts = key switch { "definevec4" or "vec4" => 4, "vec3" => 3, "vec2" => 2, _ => 1 };
				window.Declared[variable] = parts;
				window.Properties.Add( (variable, ParseValue( lexer, findTable, key == "string" ? null : names )) );
			}
			else if ( token.IsString || char.IsAsciiLetter( key[0] ) || key[0] == '_' )
			{
				// Only the window variables the game reads as expressions; the rest it reads as a number or text.
				window.Properties.Add( (key, ParseValue( lexer, findTable, ExpressionProperties.Contains( key ) ? names : null )) );
			}
			else if ( token.Text is "*" or "/" or ";" or "," )
			{
				// Left over from comments that don't pair up (mainmenu.gui has a lone */), which the game gets past.
			}
			else
			{
				throw new InvalidDataException( $"Unexpected {token.Text} on line {token.Line} in window {name}" );
			}

			// A property's own expression is read before it's given its value, so its names count before it.
			foreach ( var variable in names )
			{
				if ( variable.Window is null )
					window.Resets.Add( (before, variable.Name) );
				else if ( found.Find( x => x.Name.Equals( variable.Window, StringComparison.OrdinalIgnoreCase ) ) is { } other )
					other.Resets.Add( (other.Properties.Count, variable.Name) );
			}
			names.Clear();
		}
		return window;
	}

	/// <summary>The window variables whose values Doom3.exe reads as expressions (with the declared ones).</summary>
	static readonly HashSet<string> ExpressionProperties = ["visible", "rect", "backcolor", "matcolor", "forecolor", "hovercolor",
		"bordercolor", "textscale", "rotate", "noevents", "shear"];

	/// <summary>One or more expressions, split by commas.</summary>
	static GuiValue ParseValue( Lexer lexer, Func<string, Table> findTable, List<GuiRef> names )
	{
		var first = lexer.Peek;
		var parts = new List<GuiExpression> { GuiExpression.Parse( lexer, findTable, 0, names: names ) };
		while ( lexer.TryTake( "," ) )
			parts.Add( GuiExpression.Parse( lexer, findTable, parts.Count, names: names ) );
		var text = first.IsString && parts.Count == 1 && parts[0] is GuiExpression.Variable or GuiExpression.Constant ? first.Text : null;
		return new GuiValue( parts.ToArray(), text );
	}

	/// <summary>A block of commands, or one command.</summary>
	static GuiCommand[] ParseScript( Lexer lexer, Func<string, Table> findTable, List<GuiRef> names )
	{
		var commands = new List<GuiCommand>();
		if ( !TakeBrace( lexer, "{" ) )
		{
			if ( ParseCommand( lexer, findTable, names ) is { } single )
				commands.Add( single );
			return commands.ToArray();
		}
		while ( !TakeBrace( lexer, "}" ) )
		{
			if ( lexer.TryTake( ";" ) )
				continue;
			if ( ParseCommand( lexer, findTable, names ) is { } command )
				commands.Add( command );
		}
		return commands.ToArray();
	}

	static GuiCommand ParseCommand( Lexer lexer, Func<string, Table> findTable, List<GuiRef> names )
	{
		var token = lexer.Next();
		var name = NameOf( token );
		if ( name == "if" && !token.IsString )
		{
			lexer.Expect( "(" );
			var condition = GuiExpression.Parse( lexer, findTable, names: names );
			lexer.Expect( ")" );
			var then = ParseScript( lexer, findTable, names );
			var otherwise = lexer.TryTake( "else" ) ? ParseScript( lexer, findTable, names ) : [];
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
