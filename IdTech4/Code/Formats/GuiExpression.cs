namespace IdTech4.Formats;

/// <summary>
/// A variable that a GUI's expression or script names: one of a window's own (<c>"open"</c>), another window's
/// (<c>"Desktop::open"</c>) or the GUI's state, which the game fills in (<c>"gui::gui_parm1"</c>).
/// </summary>
public readonly record struct GuiRef( string Window, string Name )
{
	/// <summary>The window that state variables are said to be in.</summary>
	public const string State = "gui";

	public bool IsState => Window == State;

	/// <summary>
	/// What a script or expression's name means: <c>Window::name</c>, <c>gui::name</c> or a name in the window it's
	/// in. A <c>$</c> in front, which says it's a variable rather than a value, is left out.
	/// </summary>
	public static GuiRef Parse( string text )
	{
		text = text.TrimStart( '$' );
		int split = text.IndexOf( "::", StringComparison.Ordinal );
		if ( split < 0 )
			return new GuiRef( null, text.ToLowerInvariant() );
		var window = text[..split].ToLowerInvariant();
		return new GuiRef( window, text[(split + 2)..].ToLowerInvariant() );
	}

	public override string ToString() => Window is null ? Name : $"{Window}::{Name}";
}

/// <summary>What a GUI's expressions read while they're worked out.</summary>
public interface IGuiScope
{
	/// <summary>The GUI's time, in milliseconds.</summary>
	float Time { get; }

	/// <summary>A part of a variable as a number (a vector's x to w, a string read as a number); 0 if there's none.</summary>
	float Read( GuiRef variable, int part );
}

/// <summary>
/// A number in a GUI, which can be worked out again each frame: a property such as
/// <c>matcolor 0, 1, 0.8, pdinout[ time * 0.001 ]/2.5</c>, or an <c>if</c> in a script. Unlike materials' expressions
/// these read the GUI's time in milliseconds and its variables.
/// </summary>
public abstract record GuiExpression
{
	public sealed record Constant( float Value ) : GuiExpression;
	public sealed record Time : GuiExpression;
	/// <summary>A part of a variable (0 for numbers; 0 to 3 for vectors' x to w).</summary>
	public sealed record Variable( GuiRef Ref, int Part ) : GuiExpression;
	public sealed record Binary( Operation Operation, GuiExpression A, GuiExpression B ) : GuiExpression;
	public sealed record Lookup( Table Table, GuiExpression Index ) : GuiExpression;
	public sealed record Not( GuiExpression A ) : GuiExpression;

	public static readonly GuiExpression Zero = new Constant( 0 );

	public bool IsConstant => this is Constant;

	/// <summary>Whether it changes by itself, which is when it reads the time or a variable.</summary>
	public bool IsDynamic => this switch
	{
		Constant => false,
		Binary x => x.A.IsDynamic || x.B.IsDynamic,
		Lookup x => x.Index.IsDynamic,
		Not x => x.A.IsDynamic,
		_ => true
	};

	public float Evaluate( IGuiScope scope ) => this switch
	{
		Constant x => x.Value,
		Time => scope.Time,
		Variable x => scope.Read( x.Ref, x.Part ),
		Binary x => Apply( x.Operation, x.A.Evaluate( scope ), x.B.Evaluate( scope ) ),
		Lookup x => x.Table.Lookup( x.Index.Evaluate( scope ) ),
		Not x => x.A.Evaluate( scope ) == 0 ? 1 : 0,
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

	static GuiExpression Of( Operation operation, GuiExpression a, GuiExpression b ) =>
		a is Constant x && b is Constant y ? new Constant( Apply( operation, x.Value, y.Value ) ) : new Binary( operation, a, b );

	const int LowestPriority = 4;

	/// <summary>
	/// The same operators and priorities as materials' expressions. Operators can be in quotes (<c>"!="</c>), as
	/// some of the game's GUIs have them.
	/// </summary>
	static (Operation Operation, int Priority)? OperatorOf( Token token ) => token.Text switch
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

	/// <summary>
	/// Reads an expression. <paramref name="part"/> is which part of a vector a bare variable stands for, when it's
	/// one of a vector property's parts. <paramref name="names"/>, if given, gets each window variable it names
	/// without a <c>$</c> (<c>"runonce"</c>, <c>visible</c>, <c>"Window::x"</c>, not <c>gui::</c>), as the game's
	/// parser looks them up while it reads the file (see <see cref="GuiWindowDecl.Resets"/>).
	/// </summary>
	public static GuiExpression Parse( Lexer lexer, Func<string, Table> findTable, int part = 0, int priority = LowestPriority, List<GuiRef> names = null )
	{
		if ( priority == 0 )
			return ParseTerm( lexer, findTable, part, names );

		var a = Parse( lexer, findTable, part, priority - 1, names );
		if ( lexer.AtEnd || OperatorOf( lexer.Peek ) is not { } found || found.Priority != priority )
			return a;

		// What comes after is grouped first, even if it has the same priority, as in materials.
		lexer.Next();
		return Of( found.Operation, a, Parse( lexer, findTable, part, priority, names ) );
	}

	static GuiExpression ParseTerm( Lexer lexer, Func<string, Table> findTable, int part, List<GuiRef> names )
	{
		if ( lexer.TryTake( "(" ) )
		{
			var inner = Parse( lexer, findTable, part, LowestPriority, names );
			lexer.Expect( ")" );
			return inner;
		}
		if ( lexer.TryTake( "-" ) )
			return Of( Operation.Subtract, Zero, ParseTerm( lexer, findTable, part, names ) );
		if ( lexer.TryTake( "!" ) )
			return new Not( ParseTerm( lexer, findTable, part, names ) );

		var token = lexer.Next();
		if ( Lexer.TryParse( token.Text, out float number ) )
			return new Constant( number );
		if ( token.IsString )
			return token.Text.Length == 0 ? Zero : Named( token.Text, part, names );

		var name = token.Text.ToLowerInvariant();
		if ( name == "time" )
			return new Time();
		if ( !lexer.AtEnd && lexer.Peek.Is( "[" ) && findTable( name ) is { } table )
		{
			lexer.Next();
			var index = Parse( lexer, findTable, 0, LowestPriority, names );
			lexer.Expect( "]" );
			return index is Constant x ? new Constant( table.Lookup( x.Value ) ) : new Lookup( table, index );
		}
		if ( !char.IsAsciiLetter( name[0] ) && name[0] is not '_' and not '$' )
			throw new InvalidDataException( $"Unexpected {token.Text} in an expression on line {token.Line}" );
		return Named( name, part, names );
	}

	static GuiExpression Named( string text, int part, List<GuiRef> names )
	{
		var variable = GuiRef.Parse( text );
		if ( !variable.IsState && !text.StartsWith( '$' ) )
			names?.Add( variable );
		return new Variable( variable, part );
	}
}
