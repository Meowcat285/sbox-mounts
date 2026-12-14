using System.Globalization;
using System.Text;

namespace IdTech4.Scripting;

public enum ScriptTokenType : byte
{
	End,
	Name,
	Number,
	String,
	/// <summary>A vector in single quotes, such as <c>'1 2 3'</c>.</summary>
	Vector,
	Punctuation,
}

public sealed class ScriptToken
{
	public ScriptTokenType Type { get; init; }
	public string Text { get; init; }
	public float Number { get; init; }
	public Vector3 Vector { get; init; }
	public string File { get; init; }
	public int Line { get; init; }

	/// <summary>Whether it's the first thing on its line, which is where preprocessor directives have to start.</summary>
	public bool StartsLine { get; init; }

	/// <summary>Whether there's space between it and what came before.</summary>
	public bool SpaceBefore { get; init; }

	public bool Is( string text ) => Type is ScriptTokenType.Name or ScriptTokenType.Punctuation && Text == text;

	public ScriptToken At( string file, int line ) => new()
	{
		Type = Type, Text = Text, Number = Number, Vector = Vector, File = file, Line = line, StartsLine = false, SpaceBefore = true,
	};

	public override string ToString() => Type == ScriptTokenType.String ? $"\"{Text}\"" : Text;
}

/// <summary>An error in a script, with where it is, as the game reports them.</summary>
public sealed class ScriptCompileException : Exception
{
	public string File { get; }
	public int Line { get; }
	public string Reason { get; }

	public ScriptCompileException( string file, int line, string message ) : base( $"Error: file {file}, line {line}: {message}" )
	{
		File = file;
		Line = line;
		Reason = message;
	}
}

/// <summary>
/// Splits a script file into tokens. What it accepts was checked against the game's compiler: numbers without a
/// point or exponent are read as unsigned 32-bit integers that wrap (<c>10000000000</c> is 1410065408), hex and an
/// <c>f</c> suffix are fine, strings know <c>\n</c>, <c>\t</c> and <c>\\</c> but end at <c>\"</c>, and a vector needs
/// three numbers, any after those being ignored.
/// </summary>
public static class ScriptLexer
{
	static readonly string[] Punctuation =
	[
		">>=", "<<=", "...",
		"&&", "||", ">=", "<=", "==", "!=", "*=", "/=", "%=", "+=", "-=", "++", "--", "&=", "|=", "^=", ">>", "<<", "->", "::",
		"*", "/", "%", "+", "-", "=", "&", "|", "^", "~", "!", ">", "<", ".", ",", ";", ":", "?", "(", ")", "{", "}", "[", "]", "$", "#", "\\",
	];

	public static List<ScriptToken> Read( string text, string file )
	{
		var tokens = new List<ScriptToken>();
		int line = 1;
		bool startsLine = true, space = true;
		for ( int i = 0; i < text.Length; )
		{
			char c = text[i];
			char next = i + 1 < text.Length ? text[i + 1] : '\0';
			if ( c == '\n' )
			{
				line++;
				i++;
				startsLine = space = true;
				continue;
			}
			if ( c <= ' ' )
			{
				i++;
				space = true;
				continue;
			}
			if ( c == '/' && next == '/' )
			{
				while ( i < text.Length && text[i] != '\n' ) i++;
				continue;
			}
			if ( c == '/' && next == '*' )
			{
				int end = text.IndexOf( "*/", i + 2, StringComparison.Ordinal );
				end = end < 0 ? text.Length : end + 2;
				int lines = text.AsSpan( i, end - i ).Count( '\n' );
				line += lines;
				i = end;
				space = true;
				// What follows a comment over lines starts a line: dhewm3 (`review2\probes\preif`) took a #define right
				// after such a comment's end as a directive.
				if ( lines > 0 )
					startsLine = true;
				continue;
			}
			// A backslash at the end of a line carries it on into the next (dhewm3, `preif`: "#define CONT 1 + \" with "2"
			// on the next line gave 1 + 2).
			if ( c == '\\' )
			{
				int k = i + 1;
				while ( k < text.Length && text[k] != '\n' && text[k] <= ' ' )
					k++;
				if ( k >= text.Length || text[k] == '\n' )
				{
					if ( k < text.Length )
						line++;
					i = k + 1;
					space = true;
					continue;
				}
			}

			int start = line;
			ScriptToken token;
			if ( c == '"' )
			{
				token = ReadString( text, ref i, ref line, file );
			}
			else if ( c == '\'' )
			{
				int end = text.IndexOf( '\'', i + 1 );
				if ( end < 0 )
					throw new ScriptCompileException( file, line, "missing closing '" );
				var inside = text[(i + 1)..end];
				line += inside.Count( x => x == '\n' );
				i = end + 1;
				token = new ScriptToken { Type = ScriptTokenType.Vector, Text = inside, Vector = ReadVector( inside, file, start ) };
			}
			else if ( char.IsAsciiDigit( c ) || c == '.' && char.IsAsciiDigit( next ) )
			{
				token = ReadNumber( text, ref i, file, line );
			}
			else if ( char.IsAsciiLetter( c ) || c == '_' || c >= 128 )
			{
				int from = i;
				while ( i < text.Length && (char.IsAsciiLetterOrDigit( text[i] ) || text[i] == '_' || text[i] >= 128) ) i++;
				token = new ScriptToken { Type = ScriptTokenType.Name, Text = text[from..i] };
			}
			else
			{
				var op = Punctuation.FirstOrDefault( x => string.CompareOrdinal( text, i, x, 0, x.Length ) == 0 ) ?? c.ToString();
				i += op.Length;
				token = new ScriptToken { Type = ScriptTokenType.Punctuation, Text = op };
			}
			tokens.Add( new ScriptToken
			{
				Type = token.Type, Text = token.Text, Number = token.Number, Vector = token.Vector,
				File = file, Line = start, StartsLine = startsLine, SpaceBefore = space,
			} );
			startsLine = space = false;
		}
		return tokens;
	}

	static ScriptToken ReadString( string text, ref int i, ref int line, string file )
	{
		var value = new StringBuilder();
		for ( i++; ; i++ )
		{
			if ( i >= text.Length )
				throw new ScriptCompileException( file, line, "missing trailing quote" );
			char c = text[i];
			if ( c == '"' )
				break;
			if ( c == '\n' )
				line++;
			if ( c == '\\' && i + 1 < text.Length )
			{
				char escaped = text[i + 1];
				char? replacement = escaped switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '\\' => '\\', _ => null };
				if ( replacement is { } r )
				{
					value.Append( r );
					i++;
					continue;
				}
			}
			value.Append( c );
		}
		i++;
		return new ScriptToken { Type = ScriptTokenType.String, Text = value.ToString() };
	}

	static ScriptToken ReadNumber( string text, ref int i, string file, int line )
	{
		int from = i;
		if ( text[i] == '0' && i + 1 < text.Length && text[i + 1] is 'x' or 'X' )
		{
			i += 2;
			ulong hex = 0;
			while ( i < text.Length && char.IsAsciiHexDigit( text[i] ) )
				hex = hex * 16 + (ulong)Convert.ToInt32( text[i++].ToString(), 16 );
			return new ScriptToken { Type = ScriptTokenType.Number, Text = text[from..i], Number = (uint)hex };
		}

		bool isFloat = false;
		while ( i < text.Length )
		{
			char c = text[i];
			if ( char.IsAsciiDigit( c ) ) i++;
			else if ( c == '.' ) { isFloat = true; i++; }
			else if ( c is 'e' or 'E' && i + 1 < text.Length && (char.IsAsciiDigit( text[i + 1] ) || text[i + 1] is '-' or '+') ) { isFloat = true; i += 2; }
			else break;
		}
		var digits = text[from..i];
		if ( i < text.Length && text[i] is 'f' or 'F' )
			i++;

		float value;
		if ( isFloat )
		{
			if ( !float.TryParse( digits, NumberStyles.Float, CultureInfo.InvariantCulture, out value ) )
				throw new ScriptCompileException( file, line, $"bad number '{digits}'" );
		}
		else
		{
			ulong whole = 0;
			foreach ( char c in digits )
				whole = unchecked(whole * 10 + (ulong)(c - '0'));
			value = (uint)whole;
		}
		return new ScriptToken { Type = ScriptTokenType.Number, Text = text[from..i], Number = value };
	}

	static Vector3 ReadVector( string text, string file, int line )
	{
		var parts = text.Split( (char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries );
		var values = new float[3];
		for ( int k = 0; k < 3; k++ )
		{
			if ( k >= parts.Length )
				throw new ScriptCompileException( file, line, $"Couldn't read vector. '{text}' is not in the form of 'x y z'" );
			if ( !float.TryParse( parts[k], NumberStyles.Float, CultureInfo.InvariantCulture, out values[k] ) )
				throw new ScriptCompileException( file, line, $"vector '{text}' is not in the form of 'x y z'.  expected float value, found '{parts[k]}'" );
		}
		return new Vector3( values[0], values[1], values[2] );
	}
}
