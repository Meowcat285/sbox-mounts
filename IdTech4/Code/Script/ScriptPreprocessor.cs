namespace IdTech4.Scripting;

/// <summary>
/// Reads a script with what it includes into one list of tokens, applying <c>#define</c> (with parameters too),
/// <c>#undef</c>, <c>#ifdef</c>, <c>#ifndef</c>, <c>#if</c>, <c>#else</c> and <c>#endif</c>. The game's scripts use
/// <c>#include</c>, <c>#define</c> and an include guard; the rest was checked to compile in the game.
/// </summary>
public sealed class ScriptPreprocessor
{
	sealed record Macro( string Name, string[] Parameters, List<ScriptToken> Body );

	readonly Func<string, string> readFile;
	readonly Dictionary<string, Macro> macros = new( StringComparer.Ordinal );
	readonly List<ScriptToken> output = [];

	/// <param name="readFile">The text of a file by its path in the game, or null if there's no such file.</param>
	public ScriptPreprocessor( Func<string, string> readFile ) => this.readFile = readFile;

	/// <summary>Add a file and what it includes to what's been read.</summary>
	public void Add( string path ) => Include( path, null, 0 );

	/// <summary>Add a file's text that isn't in the game's files.</summary>
	public void AddText( string text, string name ) => Process( ScriptLexer.Read( text, name ), 0 );

	public List<ScriptToken> Tokens => output;

	/// <summary>
	/// What's been read so far, leaving the defines in place for what's read next: the game's later scripts (a map's,
	/// d3xp_main) use what doom_defs defines without including it.
	/// </summary>
	public List<ScriptToken> TakeTokens()
	{
		var tokens = output.ToList();
		output.Clear();
		return tokens;
	}

	public bool IsDefined( string name ) => macros.ContainsKey( name );

	void Include( string path, ScriptToken from, int depth )
	{
		if ( depth > 32 )
			throw new ScriptCompileException( from?.File ?? path, from?.Line ?? 0, "#include nested too deep" );
		var text = readFile( path );
		if ( text is null )
			throw new ScriptCompileException( from?.File ?? path, from?.Line ?? 0, $"file not found: {path}" );
		var name = ShortName( path );
		Paths.TryAdd( name, path );
		Process( ScriptLexer.Read( text, name ), depth );
	}

	/// <summary>
	/// The path of each file read, by the name without its folder that its tokens carry, so its text can be found again.
	/// </summary>
	public Dictionary<string, string> Paths { get; } = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The game names files in its errors without their folders.</summary>
	static string ShortName( string path ) => path[(path.LastIndexOf( '/' ) + 1)..];

	void Process( List<ScriptToken> tokens, int depth )
	{
		// What each open #if is: whether its tokens are kept, and whether an earlier branch of it was.
		var conditions = new Stack<(bool Active, bool Taken)>();
		bool active = true;
		for ( int i = 0; i < tokens.Count; )
		{
			var token = tokens[i];
			if ( token.StartsLine && token.Is( "#" ) )
			{
				int end = i + 1;
				while ( end < tokens.Count && !tokens[end].StartsLine ) end++;
				var line = tokens.GetRange( i + 1, end - i - 1 );
				i = end;
				Directive( token, line, conditions, ref active, depth );
				continue;
			}
			i++;
			if ( active )
				Expand( token, tokens, ref i, output, [] );
		}
		if ( conditions.Count > 0 )
			throw new ScriptCompileException( tokens[^1].File, tokens[^1].Line, "missing #endif" );
	}

	void Directive( ScriptToken hash, List<ScriptToken> line, Stack<(bool Active, bool Taken)> conditions, ref bool active, int depth )
	{
		var name = line.Count > 0 ? line[0].Text : "";
		switch ( name )
		{
			case "ifdef":
			case "ifndef":
			case "if":
			{
				bool parentActive = active;
				bool value = name == "if" ? Evaluate( line.Skip( 1 ).ToList() ) != 0 : macros.ContainsKey( line.ElementAtOrDefault( 1 )?.Text ?? "" ) == (name == "ifdef");
				conditions.Push( (parentActive, value) );
				active = parentActive && value;
				return;
			}
			case "elif":
			case "else":
			{
				if ( conditions.Count == 0 )
					throw new ScriptCompileException( hash.File, hash.Line, $"misplaced #{name}" );
				var (parentActive, taken) = conditions.Pop();
				bool value = !taken && (name == "else" || Evaluate( line.Skip( 1 ).ToList() ) != 0);
				conditions.Push( (parentActive, taken || value) );
				active = parentActive && value;
				return;
			}
			case "endif":
				if ( conditions.Count == 0 )
					throw new ScriptCompileException( hash.File, hash.Line, "misplaced #endif" );
				active = conditions.Pop().Active;
				return;
		}

		if ( !active )
			return;

		switch ( name )
		{
			case "include":
				if ( line.Count < 2 || line[1].Type != ScriptTokenType.String )
					throw new ScriptCompileException( hash.File, hash.Line, "#include without a file name" );
				Include( GameFilesPath( line[1].Text ), hash, depth + 1 );
				return;
			case "define":
				Define( hash, line );
				return;
			case "undef":
				if ( line.Count > 1 )
					macros.Remove( line[1].Text );
				return;
			case "pragma":
			case "line":
				return;
			default:
				throw new ScriptCompileException( hash.File, hash.Line, $"unknown precompiler directive {name}" );
		}
	}

	static string GameFilesPath( string path ) => path.Trim().Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();

	void Define( ScriptToken hash, List<ScriptToken> line )
	{
		if ( line.Count < 2 || line[1].Type != ScriptTokenType.Name )
			throw new ScriptCompileException( hash.File, hash.Line, "expected name after #define" );
		var name = line[1].Text;
		int body = 2;
		string[] parameters = null;
		// A macro has parameters when its parenthesis comes right after its name.
		if ( line.Count > 2 && line[2].Is( "(" ) && !line[2].SpaceBefore )
		{
			var names = new List<string>();
			body = 3;
			while ( body < line.Count && !line[body].Is( ")" ) )
			{
				if ( !line[body].Is( "," ) )
					names.Add( line[body].Text );
				body++;
			}
			body++;
			parameters = names.ToArray();
		}
		macros[name] = new Macro( name, parameters, line.Skip( body ).ToList() );
	}

	/// <summary>Write out a token, or what the macro it names stands for.</summary>
	void Expand( ScriptToken token, List<ScriptToken> source, ref int next, List<ScriptToken> into, HashSet<string> expanding )
	{
		if ( token.Type != ScriptTokenType.Name || !macros.TryGetValue( token.Text, out var macro ) || expanding.Contains( macro.Name ) )
		{
			into.Add( token );
			return;
		}

		List<ScriptToken> body;
		if ( macro.Parameters is null )
		{
			body = macro.Body;
		}
		else
		{
			if ( next >= source.Count || !source[next].Is( "(" ) )
			{
				into.Add( token );
				return;
			}
			var arguments = ReadArguments( token, source, ref next );
			body = [];
			foreach ( var part in macro.Body )
			{
				int index = part.Type == ScriptTokenType.Name ? Array.IndexOf( macro.Parameters, part.Text ) : -1;
				if ( index >= 0 && index < arguments.Count )
					body.AddRange( arguments[index] );
				else
					body.Add( part );
			}
		}

		expanding.Add( macro.Name );
		var placed = body.Select( x => x.At( token.File, token.Line ) ).ToList();
		for ( int k = 0; k < placed.Count; )
		{
			var part = placed[k++];
			Expand( part, placed, ref k, into, expanding );
		}
		expanding.Remove( macro.Name );
	}

	static List<List<ScriptToken>> ReadArguments( ScriptToken macro, List<ScriptToken> source, ref int next )
	{
		var arguments = new List<List<ScriptToken>> { new() };
		int depth = 0;
		for ( next++; ; next++ )
		{
			if ( next >= source.Count )
				throw new ScriptCompileException( macro.File, macro.Line, $"missing ) for macro {macro.Text}" );
			var token = source[next];
			if ( token.Is( "(" ) ) depth++;
			else if ( token.Is( ")" ) && depth-- == 0 ) break;
			else if ( token.Is( "," ) && depth == 0 )
			{
				arguments.Add( [] );
				continue;
			}
			arguments[^1].Add( token );
		}
		next++;
		return arguments;
	}

	/// <summary>The value of an <c>#if</c>: numbers, <c>defined</c>, macros, <c>!</c>, comparisons, <c>&amp;&amp;</c> and <c>||</c>.</summary>
	float Evaluate( List<ScriptToken> line )
	{
		var tokens = new List<ScriptToken>();
		for ( int k = 0; k < line.Count; )
		{
			var token = line[k++];
			if ( token.Is( "defined" ) )
			{
				bool paren = k < line.Count && line[k].Is( "(" );
				if ( paren ) k++;
				var name = k < line.Count ? line[k++].Text : "";
				if ( paren ) k++;
				tokens.Add( new ScriptToken { Type = ScriptTokenType.Number, Text = "", Number = macros.ContainsKey( name ) ? 1 : 0 } );
				continue;
			}
			Expand( token, line, ref k, tokens, [] );
		}
		int position = 0;
		return Or( tokens, ref position );
	}

	static float Or( List<ScriptToken> t, ref int p )
	{
		float value = And( t, ref p );
		while ( p < t.Count && t[p].Is( "||" ) ) { p++; float right = And( t, ref p ); value = value != 0 || right != 0 ? 1 : 0; }
		return value;
	}

	static float And( List<ScriptToken> t, ref int p )
	{
		float value = Compare( t, ref p );
		while ( p < t.Count && t[p].Is( "&&" ) ) { p++; float right = Compare( t, ref p ); value = value != 0 && right != 0 ? 1 : 0; }
		return value;
	}

	static float Compare( List<ScriptToken> t, ref int p )
	{
		float value = Sum( t, ref p );
		while ( p < t.Count && t[p].Type == ScriptTokenType.Punctuation && t[p].Text is "==" or "!=" or "<" or ">" or "<=" or ">=" )
		{
			var op = t[p++].Text;
			float right = Sum( t, ref p );
			value = op switch { "==" => value == right, "!=" => value != right, "<" => value < right, ">" => value > right, "<=" => value <= right, _ => value >= right } ? 1 : 0;
		}
		return value;
	}

	static float Sum( List<ScriptToken> t, ref int p )
	{
		float value = Product( t, ref p );
		while ( p < t.Count && t[p].Type == ScriptTokenType.Punctuation && t[p].Text is "+" or "-" )
		{
			var op = t[p++].Text;
			float right = Product( t, ref p );
			value = op == "+" ? value + right : value - right;
		}
		return value;
	}

	/// <summary>
	/// <c>*</c> and <c>/</c> before <c>+</c> and <c>-</c>: dhewm3 (`review2\probes\preif`) took <c>#if 2 + 3 * 4 == 14</c>
	/// and <c>#if 8 - 4 / 2 == 6</c> as true. They were left to right here (20 and 2).
	/// </summary>
	static float Product( List<ScriptToken> t, ref int p )
	{
		float value = Unary( t, ref p );
		while ( p < t.Count && t[p].Type == ScriptTokenType.Punctuation && t[p].Text is "*" or "/" )
		{
			var op = t[p++].Text;
			float right = Unary( t, ref p );
			value = op == "*" ? value * right : right == 0 ? 0 : value / right;
		}
		return value;
	}

	static float Unary( List<ScriptToken> t, ref int p )
	{
		if ( p >= t.Count ) return 0;
		var token = t[p++];
		if ( token.Is( "!" ) ) return Unary( t, ref p ) == 0 ? 1 : 0;
		if ( token.Is( "-" ) ) return -Unary( t, ref p );
		if ( token.Is( "(" ) )
		{
			float value = Or( t, ref p );
			if ( p < t.Count && t[p].Is( ")" ) ) p++;
			return value;
		}
		return token.Type == ScriptTokenType.Number ? token.Number : 0;
	}
}
