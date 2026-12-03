namespace IdTech4.Formats;

/// <summary>
/// The numbers that a game's scripts <c>#define</c>, such as how often a weapon fires. Weapons' timings are only in
/// their scripts, so they're read from there rather than written down here.
/// </summary>
public sealed class ScriptDefines
{
	readonly Dictionary<string, string> text = new( StringComparer.Ordinal );
	readonly Dictionary<string, float?> values = new( StringComparer.Ordinal );

	/// <param name="scripts">The text of each script, in the order that they're included.</param>
	public ScriptDefines( IEnumerable<string> scripts )
	{
		foreach ( var script in scripts )
		{
			foreach ( var raw in script.Split( '\n' ) )
			{
				var line = raw.Trim();
				if ( !line.StartsWith( "#define", StringComparison.Ordinal ) )
					continue;
				int comment = line.IndexOf( "//", StringComparison.Ordinal );
				if ( comment >= 0 )
					line = line[..comment];
				var parts = line["#define".Length..].Trim().Split( (char[])[' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries );
				if ( parts.Length == 2 )
					text[parts[0]] = parts[1].Trim();
			}
		}
	}

	/// <summary>A number that's defined, or null if it isn't or isn't a number.</summary>
	public float? this[string name] => Evaluate( name, 0 );

	public float Get( string name, float fallback ) => this[name] ?? fallback;

	float? Evaluate( string name, int depth )
	{
		if ( values.TryGetValue( name, out var known ) )
			return known;
		if ( depth > 16 || !text.TryGetValue( name, out var expression ) )
			return null;
		float? value;
		try
		{
			var tokens = new Lexer( expression );
			value = ReadSum( tokens, depth );
			if ( !tokens.AtEnd )
				value = null;
		}
		catch ( InvalidDataException )
		{
			value = null;
		}
		values[name] = value;
		return value;
	}

	float? ReadSum( Lexer tokens, int depth )
	{
		var value = ReadProduct( tokens, depth );
		while ( value is not null && !tokens.AtEnd && (tokens.Peek.Is( "+" ) || tokens.Peek.Is( "-" )) )
		{
			bool add = tokens.Next().Is( "+" );
			var right = ReadProduct( tokens, depth );
			value = right is null ? null : add ? value + right : value - right;
		}
		return value;
	}

	float? ReadProduct( Lexer tokens, int depth )
	{
		var value = ReadTerm( tokens, depth );
		while ( value is not null && !tokens.AtEnd && (tokens.Peek.Is( "*" ) || tokens.Peek.Is( "/" )) )
		{
			bool multiply = tokens.Next().Is( "*" );
			var right = ReadTerm( tokens, depth );
			value = right is null ? null : multiply ? value * right : value / right;
		}
		return value;
	}

	float? ReadTerm( Lexer tokens, int depth )
	{
		var token = tokens.Next();
		if ( token.Is( "-" ) )
			return -ReadTerm( tokens, depth );
		if ( token.Is( "(" ) )
		{
			var value = ReadSum( tokens, depth );
			tokens.Expect( ")" );
			return value;
		}
		if ( Lexer.TryParse( token.Text, out float number ) )
			return number;
		return Evaluate( token.Text, depth + 1 );
	}
}
