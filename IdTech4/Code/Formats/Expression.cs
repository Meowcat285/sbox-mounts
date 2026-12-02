namespace IdTech4.Formats;

/// <summary>
/// A list of numbers that expressions look things up in.
/// </summary>
public sealed record Table( string Name, float[] Values, bool IsClamped, bool IsSnapped )
{
	public static Table Parse( string name, Lexer lexer )
	{
		bool clamps = false, snaps = false;
		lexer.Expect( "{" );
		while ( !lexer.Peek.Is( "{" ) )
		{
			var token = lexer.Next();
			if ( token.Is( "clamp" ) ) clamps = true;
			else if ( token.Is( "snap" ) ) snaps = true;
			else throw new InvalidDataException( $"Unexpected {token.Text} in table {name}" );
		}

		lexer.Next();
		var values = new List<float>();
		while ( !lexer.TryTake( "}" ) )
		{
			values.Add( lexer.ReadFloat() );
			lexer.TryTake( "," );
		}
		lexer.Expect( "}" );
		return new Table( name, values.ToArray(), clamps, snaps );
	}

	public float Lookup( float index )
	{
		int count = Values.Length;
		if ( count <= 1 )
			return count == 1 ? Values[0] : 1;

		float position = index * (IsClamped ? count - 1 : count);
		position = IsClamped ? Math.Clamp( position, 0, count - 1 ) : position - MathF.Floor( position / count ) * count;
		int floor = Math.Min( (int)position, count - 1 );
		if ( IsSnapped )
			return Values[floor];
		float next = Values[IsClamped ? Math.Min( floor + 1, count - 1 ) : (floor + 1) % count];
		return MathX.Lerp( Values[floor], next, position - floor );
	}
}

public enum Operation { Add, Subtract, Multiply, Divide, Remainder, Greater, GreaterEqual, Less, LessEqual, Equal, NotEqual, And, Or }

/// <summary>
/// A number that a material works out, which can change over time. Everything else that it can depend on is as it is for
/// things that haven't been given any of their own.
/// </summary>
public abstract record Expression
{
	public sealed record Constant( float Value ) : Expression;
	public sealed record Time : Expression;
	public sealed record Binary( Operation Operation, Expression A, Expression B ) : Expression;
	public sealed record Lookup( Table Table, Expression Index ) : Expression;

	public static readonly Expression Zero = new Constant( 0 );
	public static readonly Expression One = new Constant( 1 );
	public static readonly Expression Half = new Constant( 0.5f );

	public static implicit operator Expression( float value ) => new Constant( value );

	public bool IsConstant => this is Constant;

	/// <summary>The value, as it is at first if it changes.</summary>
	public float Initial => Evaluate( 0 );

	public bool Is( float value ) => this is Constant constant && constant.Value == value;

	public float Evaluate( float time ) => this switch
	{
		Constant x => x.Value,
		Time => time,
		Binary x => Apply( x.Operation, x.A.Evaluate( time ), x.B.Evaluate( time ) ),
		Lookup x => x.Table.Lookup( x.Index.Evaluate( time ) ),
		_ => throw new InvalidOperationException()
	};

	static float Apply( Operation operation, float a, float b ) => operation switch
	{
		Operation.Add => a + b,
		Operation.Subtract => a - b,
		Operation.Multiply => a * b,
		Operation.Divide => b == 0 ? 0 : a / b,
		Operation.Remainder => (int)b == 0 ? 0 : (int)a % (int)b,
		Operation.Greater => a > b ? 1 : 0,
		Operation.GreaterEqual => a >= b ? 1 : 0,
		Operation.Less => a < b ? 1 : 0,
		Operation.LessEqual => a <= b ? 1 : 0,
		Operation.Equal => a == b ? 1 : 0,
		Operation.NotEqual => a != b ? 1 : 0,
		Operation.And => a != 0 && b != 0 ? 1 : 0,
		Operation.Or => a != 0 || b != 0 ? 1 : 0,
		_ => throw new InvalidOperationException()
	};

	public static Expression Of( Operation operation, Expression a, Expression b )
	{
		if ( a.IsConstant && b.IsConstant )
			return Apply( operation, a.Initial, b.Initial );
		switch ( operation )
		{
			case Operation.Add when a.Is( 0 ): return b;
			case Operation.Add or Operation.Subtract when b.Is( 0 ): return a;
			case Operation.Multiply or Operation.And when a.Is( 0 ) || b.Is( 0 ): return Zero;
			case Operation.Multiply when a.Is( 1 ): return b;
			case Operation.Multiply or Operation.Divide when b.Is( 1 ): return a;
			default: return new Binary( operation, a, b );
		}
	}

	public static Expression operator +( Expression a, Expression b ) => Of( Operation.Add, a, b );
	public static Expression operator -( Expression a, Expression b ) => Of( Operation.Subtract, a, b );
	public static Expression operator *( Expression a, Expression b ) => Of( Operation.Multiply, a, b );

	public static Expression Find( Table table, Expression index ) => index.IsConstant ? table.Lookup( index.Initial ) : new Lookup( table, index );

	const int LowestPriority = 4;

	static (Operation Operation, int Priority)? OperatorOf( Token token ) => token.IsString ? null : token.Text switch
	{
		"*" => (Operation.Multiply, 1),
		"/" => (Operation.Divide, 1),
		"%" => (Operation.Remainder, 1),
		"+" => (Operation.Add, 2),
		"-" => (Operation.Subtract, 2),
		">" => (Operation.Greater, 3),
		">=" => (Operation.GreaterEqual, 3),
		"<" => (Operation.Less, 3),
		"<=" => (Operation.LessEqual, 3),
		"==" => (Operation.Equal, 3),
		"!=" => (Operation.NotEqual, 3),
		"&&" => (Operation.And, 4),
		"||" => (Operation.Or, 4),
		_ => null
	};

	public static Expression Parse( Lexer lexer, Func<string, Table> findTable, int priority = LowestPriority )
	{
		if ( priority == 0 )
			return ParseTerm( lexer, findTable );

		var a = Parse( lexer, findTable, priority - 1 );
		if ( lexer.AtEnd || OperatorOf( lexer.Peek ) is not { } found || found.Priority != priority )
			return a;

		// What comes after is grouped first, even if it has the same priority.
		lexer.Next();
		return Of( found.Operation, a, Parse( lexer, findTable, priority ) );
	}

	static Expression ParseTerm( Lexer lexer, Func<string, Table> findTable )
	{
		if ( lexer.TryTake( "(" ) )
		{
			var inner = Parse( lexer, findTable );
			lexer.Expect( ")" );
			return inner;
		}
		if ( lexer.TryTake( "-" ) )
			return Zero - ParseTerm( lexer, findTable );

		var token = lexer.Next();
		if ( Lexer.TryParse( token.Text, out float number ) )
			return number;

		var name = token.Text.ToLowerInvariant();
		switch ( name )
		{
			case "time":
				return new Time();
			case "parm0" or "parm1" or "parm2" or "parm3" or "fragmentprograms":
				return One;
			case "sound":
				return Zero;
		}
		if ( name.StartsWith( "parm" ) && int.TryParse( name[4..], out _ ) || name.StartsWith( "global" ) && int.TryParse( name[6..], out _ ) )
			return Zero;

		if ( findTable( name ) is not { } table )
			throw new InvalidDataException( $"Unknown term {token.Text} on line {token.Line}" );
		lexer.Expect( "[" );
		var index = Parse( lexer, findTable );
		lexer.Expect( "]" );
		return Find( table, index );
	}
}
