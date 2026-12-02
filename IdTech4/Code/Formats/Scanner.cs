using System.Text;

namespace IdTech4.Formats;

/// <summary>
/// Reads the text that maps are compiled to, which is too large to split into tokens up front the way that
/// declarations are.
/// </summary>
public sealed class Scanner( byte[] text )
{
	int position;

	/// <summary>The line that the next token is on, for errors.</summary>
	public int Line
	{
		get
		{
			int line = 1;
			for ( int i = 0; i < Math.Min( position, text.Length ); i++ )
				if ( text[i] == '\n' ) line++;
			return line;
		}
	}

	public bool AtEnd
	{
		get
		{
			SkipSpace();
			return position >= text.Length;
		}
	}

	void SkipSpace()
	{
		while ( position < text.Length )
		{
			byte c = text[position];
			if ( c <= ' ' )
			{
				position++;
			}
			else if ( c == '/' && position + 1 < text.Length && text[position + 1] == '/' )
			{
				while ( position < text.Length && text[position] != '\n' ) position++;
			}
			else if ( c == '/' && position + 1 < text.Length && text[position + 1] == '*' )
			{
				int end = text.AsSpan( position + 2 ).IndexOf( "*/"u8 );
				position = end < 0 ? text.Length : position + 2 + end + 2;
			}
			else
			{
				return;
			}
		}
	}

	static bool IsPunctuation( byte c ) => c is (byte)'{' or (byte)'}' or (byte)'(' or (byte)')';

	/// <summary>The first character of what comes next, or zero at the end.</summary>
	public char Peek()
	{
		SkipSpace();
		return position < text.Length ? (char)text[position] : '\0';
	}

	/// <summary>A word, a quoted string without its quotes, or a single brace or parenthesis.</summary>
	public string Next()
	{
		SkipSpace();
		if ( position >= text.Length )
			throw new InvalidDataException( "Unexpected end of text" );

		byte c = text[position];
		if ( c == '"' )
		{
			int start = ++position;
			while ( position < text.Length && text[position] != '"' ) position++;
			var value = Encoding.Latin1.GetString( text, start, position - start );
			position = Math.Min( position + 1, text.Length );
			return value;
		}
		if ( IsPunctuation( c ) )
		{
			position++;
			return ((char)c).ToString();
		}

		int from = position;
		while ( position < text.Length && text[position] > ' ' && !IsPunctuation( text[position] ) && text[position] != '"' ) position++;
		return Encoding.Latin1.GetString( text, from, position - from );
	}

	public bool TryTake( char c )
	{
		if ( Peek() != c )
			return false;
		position++;
		return true;
	}

	public void Expect( char c )
	{
		if ( !TryTake( c ) )
			throw new InvalidDataException( $"Expected {c} but found {Peek()} on line {Line}" );
	}

	public void Expect( string word )
	{
		var found = Next();
		if ( !found.Equals( word, StringComparison.OrdinalIgnoreCase ) )
			throw new InvalidDataException( $"Expected {word} but found {found} on line {Line}" );
	}

	public int ReadInt()
	{
		double value = ReadNumber();
		return (int)value;
	}

	public float ReadFloat() => (float)ReadNumber();

	/// <summary>Numbers inside parentheses.</summary>
	public Vector3 ReadVector3()
	{
		Expect( '(' );
		var value = new Vector3( ReadFloat(), ReadFloat(), ReadFloat() );
		Expect( ')' );
		return value;
	}

	double ReadNumber()
	{
		SkipSpace();
		int start = position;
		double sign = 1;
		if ( position < text.Length && text[position] is (byte)'-' or (byte)'+' )
			sign = text[position++] == '-' ? -1 : 1;

		double value = 0;
		int digits = 0;
		while ( position < text.Length && text[position] - '0' is >= 0 and <= 9 )
		{
			value = value * 10 + (text[position++] - '0');
			digits++;
		}
		if ( position < text.Length && text[position] == '.' )
		{
			position++;
			double scale = 0.1;
			while ( position < text.Length && text[position] - '0' is >= 0 and <= 9 )
			{
				value += (text[position++] - '0') * scale;
				scale *= 0.1;
				digits++;
			}
		}
		if ( digits == 0 )
		{
			position = start;
			throw new InvalidDataException( $"Expected a number but found {Next()} on line {Line}" );
		}
		if ( position < text.Length && text[position] is (byte)'e' or (byte)'E' )
		{
			position++;
			int exponentSign = 1;
			if ( position < text.Length && text[position] is (byte)'-' or (byte)'+' )
				exponentSign = text[position++] == '-' ? -1 : 1;
			int exponent = 0;
			while ( position < text.Length && text[position] - '0' is >= 0 and <= 9 )
				exponent = exponent * 10 + (text[position++] - '0');
			value *= Math.Pow( 10, exponent * exponentSign );
		}
		// Some writers spell out what's wrong with a number, like 1.#QNAN.
		while ( position < text.Length && text[position] > ' ' && !IsPunctuation( text[position] ) ) position++;
		return value * sign;
	}

	/// <summary>Skip everything up to the end of a block whose start has been read.</summary>
	public void SkipBlock()
	{
		for ( int depth = 1; depth > 0; )
		{
			// Braces in strings don't count.
			if ( Peek() == '"' )
			{
				Next();
				continue;
			}
			var token = Next();
			if ( token == "{" ) depth++;
			else if ( token == "}" ) depth--;
		}
	}
}
