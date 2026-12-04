using System.Globalization;
using System.Text;

namespace IdTech4.Formats;

public readonly record struct Token( string Text, int Line, bool IsString )
{
	public bool Is( string text ) => !IsString && Text.Equals( text, StringComparison.OrdinalIgnoreCase );
}

/// <summary>
/// Splits up the text that all of the engine's declarations are in.
/// </summary>
public sealed class Lexer
{
	static readonly string[] Operators = ["==", "!=", "<=", ">=", "&&", "||"];

	readonly List<Token> tokens;
	readonly bool hasPaths;
	int position;

	/// <param name="text">What to split up.</param>
	/// <param name="hasPaths">Whether names can be paths, with <c>/</c> and <c>-</c> in them. GUIs' expressions
	/// divide with <c>/</c> right after a name (<c>x/2</c>), so they're read without.</param>
	public Lexer( string text, bool hasPaths = true )
	{
		this.hasPaths = hasPaths;
		tokens = Split( text );
	}

	public bool AtEnd => position >= tokens.Count;

	/// <summary>What comes next, which is nothing at the end.</summary>
	public Token Peek => AtEnd ? default : tokens[position];

	/// <summary>Whether what comes next is on the same line as what came before.</summary>
	public bool IsSameLine => !AtEnd && position > 0 && tokens[position].Line == tokens[position - 1].Line;

	public Token Next() => AtEnd ? throw new InvalidDataException( "Unexpected end of text" ) : tokens[position++];

	public bool TryTake( string text )
	{
		if ( AtEnd || !tokens[position].Is( text ) )
			return false;
		position++;
		return true;
	}

	public void Expect( string text )
	{
		var token = Next();
		if ( !token.Is( text ) )
			throw new InvalidDataException( $"Expected {text} but found {token.Text} on line {token.Line}" );
	}

	public float ReadFloat()
	{
		float sign = TryTake( "-" ) ? -1 : 1;
		var token = Next();
		return TryParse( token.Text, out float value ) ? value * sign : throw new InvalidDataException( $"Expected a number but found {token.Text} on line {token.Line}" );
	}

	public int ReadInt() => (int)ReadFloat();

	/// <summary>Numbers inside parentheses.</summary>
	public float[] ReadVector( int count )
	{
		Expect( "(" );
		var values = new float[count];
		for ( int i = 0; i < count; i++ )
		{
			values[i] = ReadFloat();
			TryTake( "," );
		}
		Expect( ")" );
		return values;
	}

	public Vector3 ReadVector3()
	{
		var values = ReadVector( 3 );
		return new Vector3( values[0], values[1], values[2] );
	}

	/// <summary>Skip what's left of a line, but for braces.</summary>
	public void SkipLine()
	{
		while ( IsSameLine && !Peek.Is( "{" ) && !Peek.Is( "}" ) )
			position++;
	}

	/// <summary>Skip everything up to the end of a block whose start has been read.</summary>
	public void SkipBlock()
	{
		for ( int depth = 1; depth > 0; )
		{
			var token = Next();
			if ( token.Is( "{" ) ) depth++;
			else if ( token.Is( "}" ) ) depth--;
		}
	}

	public static bool TryParse( string text, out float value ) =>
		float.TryParse( text.EndsWith( 'f' ) ? text[..^1] : text, NumberStyles.Float, CultureInfo.InvariantCulture, out value ) && float.IsFinite( value );

	List<Token> Split( string text )
	{
		var tokens = new List<Token>();
		int line = 1;
		for ( int i = 0; i < text.Length; )
		{
			char c = text[i];
			char next = i + 1 < text.Length ? text[i + 1] : '\0';
			if ( c == '\n' )
			{
				line++;
				i++;
			}
			else if ( c <= ' ' )
			{
				i++;
			}
			else if ( c == '/' && next == '/' )
			{
				while ( i < text.Length && text[i] != '\n' ) i++;
			}
			else if ( c == '/' && next == '*' )
			{
				int end = text.IndexOf( "*/", i + 2, StringComparison.Ordinal );
				end = end < 0 ? text.Length : end + 2;
				line += text.AsSpan( i, end - i ).Count( '\n' );
				i = end;
			}
			else if ( c == '"' )
			{
				var value = new StringBuilder();
				int start = line;
				for ( i++; i < text.Length && text[i] != '"'; i++ )
				{
					if ( text[i] == '\n' ) line++;
					value.Append( text[i] );
				}
				i++;
				tokens.Add( new Token( value.ToString(), start, true ) );
			}
			else if ( char.IsAsciiDigit( c ) || c == '.' && char.IsAsciiDigit( next ) )
			{
				int start = i;
				while ( i < text.Length && (char.IsAsciiLetterOrDigit( text[i] ) || text[i] is '.' or '_' || text[i] is '-' or '+' && text[i - 1] is 'e' or 'E') ) i++;
				// Names can start with digits as well.
				if ( !TryParse( text[start..i], out _ ) )
				{
					while ( i < text.Length && IsName( text, start, i ) ) i++;
				}
				tokens.Add( new Token( text[start..i], line, false ) );
			}
			else if ( IsName( text, i, i ) )
			{
				int start = i;
				while ( i < text.Length && IsName( text, start, i ) ) i++;
				tokens.Add( new Token( text[start..i], line, false ) );
			}
			else
			{
				var op = Operators.FirstOrDefault( x => string.CompareOrdinal( text, i, x, 0, x.Length ) == 0 ) ?? c.ToString();
				tokens.Add( new Token( op, line, false ) );
				i += op.Length;
			}
		}
		return tokens;
	}

	/// <summary>Whether a character is part of a name, which can be a path.</summary>
	bool IsName( string text, int start, int i )
	{
		char c = text[i];
		if ( char.IsAsciiLetterOrDigit( c ) || c is '_' or '.' or '\\' || c >= 128 )
			return true;
		if ( c == ':' )
			return i > start;
		if ( !hasPaths )
			return false;
		if ( c == '/' )
			return i > start;
		// Only paths have hyphens.
		return c == '-' && i > start && text.AsSpan( start, i - start ).IndexOfAny( '/', '\\' ) >= 0;
	}
}
