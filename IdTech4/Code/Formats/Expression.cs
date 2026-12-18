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
/// A number that a material works out, which can change over time. It can read the parms of what it's drawn on, which
/// are bound in before it's used (see <see cref="Bind"/>); everything else that it can depend on is as it is for things
/// that haven't been given any of their own.
/// </summary>
public abstract record Expression
{
	public sealed record Constant( float Value ) : Expression;
	public sealed record Time : Expression;
	public sealed record Binary( Operation Operation, Expression A, Expression B ) : Expression;
	public sealed record Lookup( Table Table, Expression Index ) : Expression;
	/// <summary>One of the shader parms of what it's drawn on (<c>parm0</c> to <c>parm11</c>).</summary>
	public sealed record Parm( int Index ) : Expression;
	/// <summary>
	/// The loudness of the sound that what it's drawn on plays (<c>sound</c>), which the mount hasn't got: 0, except where
	/// <see cref="WithSound"/> gives it a value (lights, see <c>Doom3Light</c>).
	/// </summary>
	public sealed record Sound : Expression;
	/// <summary>
	/// One of the global shader parms (<c>global0</c> to <c>global7</c>), which <c>sys.setShaderParm</c> sets for everything
	/// drawn: Doom3.exe's EvaluateRegisters (0x485ae0) puts the view's 8 shader parms in registers 13 to 20, after the
	/// entity's 12. Surface materials are written again with them when they change (<c>IdTech4Mount.ApplyGlobals</c> for
	/// shared materials, <c>LiveMaterial.ApplyGlobals</c> for live ones), and lights work them out with the scene's values
	/// (<c>Doom3Light</c>). Worked out without globals, they're 0, as when a map starts.
	/// </summary>
	public sealed record Global( int Index ) : Expression;

	/// <summary>The same with <c>sound</c> at a value, worked out again where that makes it simpler.</summary>
	public Expression WithSound( float value ) => this switch
	{
		Sound => value,
		Binary x => Of( x.Operation, x.A.WithSound( value ), x.B.WithSound( value ) ),
		Lookup x => Find( x.Table, x.Index.WithSound( value ) ),
		_ => this
	};

	/// <summary>How many shader parms there are.</summary>
	public const int ParmCount = 12;

	/// <summary>How many global parms materials can read (Doom3.exe 0x485ae0 copies 8 into the registers).</summary>
	public const int GlobalCount = 8;

	public static readonly Expression Zero = new Constant( 0 );
	public static readonly Expression One = new Constant( 1 );
	public static readonly Expression Half = new Constant( 0.5f );

	public static implicit operator Expression( float value ) => new Constant( value );

	public bool IsConstant => this is Constant;

	/// <summary>The value, as it is at first if it changes.</summary>
	public float Initial => Evaluate( 0 );

	public bool Is( float value ) => this is Constant constant && constant.Value == value;

	/// <summary>
	/// A parm of what hasn't been given any: the colour and alpha (0 to 3) are white, the rest nothing.
	/// </summary>
	public static float DefaultParm( int index ) => index < 4 ? 1 : 0;

	public float Evaluate( float time ) => this switch
	{
		Constant x => x.Value,
		Time => time,
		Binary x => Apply( x.Operation, x.A.Evaluate( time ), x.B.Evaluate( time ) ),
		Lookup x => x.Table.Lookup( x.Index.Evaluate( time ) ),
		Parm x => DefaultParm( x.Index ),
		Sound => 0,
		Global => 0,
		_ => throw new InvalidOperationException()
	};

	/// <summary>
	/// Worked out with parms of its own, without binding them in (for what changes them every frame), and the global
	/// parms if they're given (else 0, as they are when a map starts).
	/// </summary>
	public float Evaluate( float time, IReadOnlyList<float> parms, IReadOnlyList<float> globals = null, float sound = 0 ) => this switch
	{
		Constant x => x.Value,
		Time => time,
		Binary x => Apply( x.Operation, x.A.Evaluate( time, parms, globals, sound ), x.B.Evaluate( time, parms, globals, sound ) ),
		Lookup x => x.Table.Lookup( x.Index.Evaluate( time, parms, globals, sound ) ),
		Parm x => x.Index < parms.Count ? parms[x.Index] : DefaultParm( x.Index ),
		Sound => sound,
		Global x => globals is not null && x.Index < globals.Count ? globals[x.Index] : 0,
		_ => throw new InvalidOperationException()
	};

	/// <summary>Which parms it reads, a bit each (parm 0 is bit 0).</summary>
	public ulong ParmsRead => this switch
	{
		Parm x => x.Index is >= 0 and < 64 ? 1UL << x.Index : 0,
		Binary x => x.A.ParmsRead | x.B.ParmsRead,
		Lookup x => x.Index.ParmsRead,
		_ => 0
	};

	/// <summary>Whether it reads <c>sound</c>.</summary>
	public bool HasSound => this switch
	{
		Sound => true,
		Binary x => x.A.HasSound || x.B.HasSound,
		Lookup x => x.Index.HasSound,
		_ => false
	};

	/// <summary>Whether it reads a global parm.</summary>
	public bool HasGlobals => this switch
	{
		Global => true,
		Binary x => x.A.HasGlobals || x.B.HasGlobals,
		Lookup x => x.Index.HasGlobals,
		_ => false
	};

	/// <summary>Whether it reads any parm.</summary>
	public bool HasParms => this switch
	{
		Parm => true,
		Binary x => x.A.HasParms || x.B.HasParms,
		Lookup x => x.Index.HasParms,
		_ => false
	};

	/// <summary>Whether it reads the time.</summary>
	public bool HasTime => this switch
	{
		Time => true,
		Binary x => x.A.HasTime || x.B.HasTime,
		Lookup x => x.Index.HasTime,
		_ => false
	};

	/// <summary>
	/// With its parms as given, worked out again where that makes it simpler. A <paramref name="timeOffset"/> is added to
	/// the time it reads, for a clock that's that far behind the one it should read.
	/// </summary>
	public Expression Bind( IReadOnlyList<float> parms, float timeOffset = 0 ) => this switch
	{
		Parm x => x.Index < parms.Count ? parms[x.Index] : DefaultParm( x.Index ),
		Time when timeOffset != 0 => new Binary( Operation.Add, this, new Constant( timeOffset ) ),
		Binary x when HasParms || timeOffset != 0 && HasTime => Of( x.Operation, x.A.Bind( parms, timeOffset ), x.B.Bind( parms, timeOffset ) ),
		Lookup x when HasParms || timeOffset != 0 && HasTime => Find( x.Table, x.Index.Bind( parms, timeOffset ) ),
		_ => this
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
			case "fragmentprograms":
				return One;
			case "sound":
				return new Sound();
		}
		if ( name.StartsWith( "parm" ) && int.TryParse( name[4..], out int parm ) )
			return parm is >= 0 and < ParmCount ? new Parm( parm ) : Zero;
		if ( name.StartsWith( "global" ) && int.TryParse( name[6..], out int global ) )
			return global is >= 0 and < GlobalCount ? new Global( global ) : Zero;

		if ( findTable( name ) is not { } table )
			throw new InvalidDataException( $"Unknown term {token.Text} on line {token.Line}" );
		lexer.Expect( "[" );
		var index = Parse( lexer, findTable );
		lexer.Expect( "]" );
		return Find( table, index );
	}
}
