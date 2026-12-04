namespace IdTech4.Scripting;

public sealed partial class ScriptCompiler
{
	enum OperandKind
	{
		/// <summary>On the stack.</summary>
		Value,
		/// <summary>Not on the stack yet, so that it can be folded with another.</summary>
		Constant,
		Local,
		Global,
		/// <summary>A field of the entity that's on the stack.</summary>
		Field,
		Function,
		Event,
		/// <summary>The <c>sys</c> that system events are called on.</summary>
		System,
	}

	/// <summary>The result of an expression, which isn't pushed until it's known how it's used.</summary>
	sealed record Operand
	{
		public OperandKind Kind;
		public ScriptType Type;
		public ScriptValue Constant;
		public int Index;
		public int Component = -1;
		public ScriptFunction Function;
		public ScriptEvent Event;

		/// <summary>For functions and events: whether they're called on an entity that's already on the stack.</summary>
		public bool HasTarget;

		/// <summary>For functions and events named on their own in a method: called on the method's entity.</summary>
		public bool OnSelf;

		/// <summary>For events: called through <c>sys.</c>.</summary>
		public bool IsSystem;

		/// <summary>For constants: where in the code they'd have been pushed.</summary>
		public int Mark = -1;

		public static Operand Value( ScriptType type ) => new() { Kind = OperandKind.Value, Type = type };
	}

	Operand ConstantOperand( ScriptValue value, ScriptType type ) => new() { Kind = OperandKind.Constant, Type = type, Constant = value, Mark = code?.Count ?? -1 };

	static Operand Variable( VariableSymbol variable ) => new()
	{
		Kind = variable.Storage == Storage.Local ? OperandKind.Local : OperandKind.Global,
		Type = variable.Type,
		Index = variable.Index,
		Component = variable.Component,
	};

	bool IsStorable( Operand operand ) => operand.Kind is OperandKind.Local or OperandKind.Global or OperandKind.Field;

	/// <summary>Push an operand's value.</summary>
	void Materialize( Operand operand )
	{
		switch ( operand.Kind )
		{
			case OperandKind.Value:
				return;
			case OperandKind.Constant:
				Emit( ScriptOp.Constant, ConstantIndex( operand.Constant, operand.Type ) );
				break;
			case OperandKind.Local:
				Emit( ScriptOp.Local, operand.Index, operand.Component );
				break;
			case OperandKind.Global:
				Emit( ScriptOp.Global, operand.Index, operand.Component );
				break;
			case OperandKind.Field:
				Emit( ScriptOp.Field, operand.Index, operand.Component );
				break;
			default:
				throw Error( $"'{(operand.Function?.ShortName ?? operand.Event?.Name ?? "sys")}' is not a value" );
		}
		operand.Kind = OperandKind.Value;
	}

	/// <summary>Leave the stack as it was before an expression whose value isn't used.</summary>
	void Discard( Operand operand )
	{
		switch ( operand.Kind )
		{
			case OperandKind.Value when operand.Type != ScriptType.Void:
			case OperandKind.Field:
				Emit( ScriptOp.Pop );
				break;
			case OperandKind.Function or OperandKind.Event when operand.HasTarget:
				// A function named without calling it compiles in the game and does nothing.
				Emit( ScriptOp.Pop );
				break;
		}
	}

	void EmitConversion( ScriptOp? conversion, ScriptType to )
	{
		if ( conversion is ScriptOp.EntityToObject )
			Emit( ScriptOp.EntityToObject, ObjectId( to.Object ) );
		else if ( conversion is { } op )
			Emit( op );
	}

	int ObjectId( ScriptObjectType type ) => ConstantIndex( new ScriptValue { Ref = type }, ScriptType.Entity );

	Operand ParseExpression( int priority )
	{
		if ( priority == 0 )
			return ParsePostfix( ParseTerm() );

		var left = ParseExpression( priority - 1 );
		while ( true )
		{
			var token = Peek;
			if ( token.Type != ScriptTokenType.Punctuation )
				return left;

			if ( priority == ScriptOperators.AssignPriority && ScriptOperators.IsAssignment( token.Text ) )
			{
				position++;
				left = ParseAssignment( token, left );
				continue;
			}
			if ( !ScriptOperators.IsBinary( token.Text, priority ) )
				return left;
			position++;

			if ( left.Kind != OperandKind.Constant )
				Materialize( left );
			int mark = code?.Count ?? 0;
			var right = ParseExpression( priority - 1 );
			left = Binary( token, left, right, mark );
		}
	}

	Operand Binary( ScriptToken token, Operand left, Operand right, int mark )
	{
		if ( right.Type == ScriptType.Void || left.Type == ScriptType.Void )
			throw ErrorAt( token, $"type mismatch for '{token.Text}'" );
		var form = ScriptOperators.FindBinary( token.Text, left.Type, right.Type ) ?? throw ErrorAt( token, $"type mismatch for '{token.Text}'" );
		var result = ResultType( form.Result );

		if ( left.Kind == OperandKind.Constant && right.Kind == OperandKind.Constant && ScriptMath.CanFold( form.Op ) )
		{
			if ( form.Op is ScriptOp.DivF or ScriptOp.ModF && right.Constant.X == 0 )
				throw ErrorAt( token, "Divide by zero" );
			var value = ScriptMath.Binary( form.Op, left.Constant, right.Constant, (int)left.Type.Kind, (int)right.Type.Kind );
			return ConstantOperand( value, result ) with { Mark = left.Mark };
		}

		if ( left.Kind == OperandKind.Constant )
		{
			// The left side has to be pushed before the right one's code.
			code.Insert( mark, new ScriptInstruction( ScriptOp.Constant, ConstantIndex( left.Constant, left.Type ) ) );
			lines.Insert( mark, token.Line );
			left.Kind = OperandKind.Value;
		}
		Materialize( right );
		Emit( form.Op, (int)left.Type.Kind, (int)right.Type.Kind );
		return Operand.Value( result );
	}

	static ScriptType ResultType( ScriptTypeKind kind ) => kind switch
	{
		ScriptTypeKind.Float => ScriptType.Float,
		ScriptTypeKind.Vector => ScriptType.Vector,
		ScriptTypeKind.String => ScriptType.String,
		_ => ScriptType.Float,
	};

	Operand ParseAssignment( ScriptToken op, Operand left )
	{
		if ( op.Text == "=" )
		{
			if ( left.Kind == OperandKind.Constant )
				Materialize( left );
			var value = ParseExpression( ScriptOperators.AssignPriority );
			return Assign( left, value, op );
		}

		if ( !IsStorable( left ) )
			throw ErrorAt( op, $"type mismatch for '{op.Text}'" );
		// Read the variable before the value's code.
		LoadForUpdate( left );
		var right = ParseExpression( ScriptOperators.AssignPriority );
		var form = ScriptOperators.FindCompound( op.Text, left.Type, right.Type ) ?? throw ErrorAt( op, $"type mismatch for '{op.Text}'" );
		Materialize( right );
		Emit( form.Op, (int)left.Type.Kind, (int)right.Type.Kind );
		Store( left );
		return Operand.Value( left.Type );
	}

	/// <summary>Push a variable's value for <c>+=</c> and the like, keeping what's needed to store it after.</summary>
	void LoadForUpdate( Operand variable )
	{
		switch ( variable.Kind )
		{
			case OperandKind.Local: Emit( ScriptOp.Local, variable.Index, variable.Component ); break;
			case OperandKind.Global: Emit( ScriptOp.Global, variable.Index, variable.Component ); break;
			case OperandKind.Field:
				Emit( ScriptOp.Dup );
				Emit( ScriptOp.Field, variable.Index, variable.Component );
				break;
		}
	}

	void Store( Operand variable )
	{
		switch ( variable.Kind )
		{
			case OperandKind.Local: Emit( ScriptOp.StoreLocal, variable.Index, variable.Component ); break;
			case OperandKind.Global: Emit( ScriptOp.StoreGlobal, variable.Index, variable.Component ); break;
			case OperandKind.Field: Emit( ScriptOp.StoreField, variable.Index, variable.Component ); break;
		}
	}

	Operand Assign( Operand left, Operand value, ScriptToken op = null )
	{
		op ??= Last;
		if ( value.Type == ScriptType.Void )
			throw ErrorAt( op, "type mismatch for '='" );
		var conversion = ScriptOperators.StoreConversion( left.Type, value.Type, out bool allowed );
		if ( !allowed )
			throw ErrorAt( op, "type mismatch for '='" );
		Materialize( value );
		EmitConversion( conversion, left.Type );
		if ( IsStorable( left ) )
		{
			Store( left );
		}
		else if ( left.Kind == OperandKind.Value )
		{
			// The game lets anything be assigned to, such as (x + y) = 5, which gives the value and changes nothing.
			Emit( ScriptOp.PopBelow );
		}
		else
		{
			throw ErrorAt( op, "type mismatch for '='" );
		}
		return Operand.Value( left.Type );
	}

	Operand ParseTerm()
	{
		var token = Next();
		switch ( token.Type )
		{
			case ScriptTokenType.Number:
				return ConstantOperand( ScriptValue.FromFloat( token.Number ), ScriptType.Float );
			case ScriptTokenType.Vector:
				return ConstantOperand( ScriptValue.FromVector( token.Vector ), ScriptType.Vector );
			case ScriptTokenType.String:
			{
				// Strings next to each other are one string.
				var text = token.Text;
				while ( Peek.Type == ScriptTokenType.String )
					text += Next().Text;
				return ConstantOperand( ScriptValue.FromString( text ), ScriptType.String );
			}
			case ScriptTokenType.Name:
				return ParseName( token );
		}

		switch ( token.Text )
		{
			case "(":
			{
				var inner = ParseExpression( ScriptOperators.TopPriority );
				Expect( ")" );
				return inner;
			}
			case "$":
			{
				var name = ExpectName();
				if ( name == "null_entity" )
					return ConstantOperand( default, ScriptType.Entity );
				Emit( ScriptOp.EntityByName, ConstantIndex( ScriptValue.FromString( name ), ScriptType.String ) );
				return Operand.Value( ScriptType.Entity );
			}
			case "-":
			{
				// A number right after a minus is a negative number; anything else is negated.
				if ( Peek.Type == ScriptTokenType.Number )
					return ConstantOperand( ScriptValue.FromFloat( -Next().Number ), ScriptType.Float );
				if ( Peek.Type == ScriptTokenType.Vector )
					return ConstantOperand( ScriptValue.FromVector( -Next().Vector ), ScriptType.Vector );
				var operand = ParseExpression( 5 );
				var op = operand.Type.Kind switch
				{
					ScriptTypeKind.Float => ScriptOp.NegF,
					ScriptTypeKind.Vector => ScriptOp.NegV,
					_ => throw ErrorAt( token, "type mismatch for -" ),
				};
				return Unary( op, operand, operand.Type );
			}
			case "!":
			{
				var operand = ParseExpression( 5 );
				var op = operand.Type.Kind switch
				{
					ScriptTypeKind.Float or ScriptTypeKind.Boolean => ScriptOp.NotF,
					ScriptTypeKind.Vector => ScriptOp.NotV,
					ScriptTypeKind.String => ScriptOp.NotS,
					ScriptTypeKind.Entity or ScriptTypeKind.Object => ScriptOp.NotE,
					_ => throw ErrorAt( token, "type mismatch for !" ),
				};
				return Unary( op, operand, ScriptType.Float );
			}
			case "~":
			{
				var operand = ParseExpression( 5 );
				if ( operand.Type != ScriptType.Float )
					throw ErrorAt( token, "type mismatch for ~" );
				return Unary( ScriptOp.Complement, operand, ScriptType.Float );
			}
		}

		if ( token.Type == ScriptTokenType.Punctuation && token.Text is "<<" or ">>" or "^" or "?" or "<<=" or ">>=" or "^=" or "->" or "..." or "[" or "]" )
			throw ErrorAt( token, $"Unknown punctuation '{token.Text}'" );
		throw ErrorAt( token, $"'{token.Text}' is not a name" );
	}

	Operand Unary( ScriptOp op, Operand operand, ScriptType result )
	{
		if ( operand.Kind == OperandKind.Constant && ScriptMath.CanFold( op ) )
			return ConstantOperand( ScriptMath.Unary( op, operand.Constant ), result ) with { Mark = operand.Mark };
		Materialize( operand );
		Emit( op );
		return Operand.Value( result );
	}

	Operand ParseName( ScriptToken token )
	{
		switch ( token.Text )
		{
			case "thread":
				return ParseThread( token );
			case "sys":
				return new Operand { Kind = OperandKind.System, Type = ScriptType.Void };
			case "int":
				if ( Peek.Is( "(" ) )
				{
					position++;
					var operand = ParseExpression( ScriptOperators.TopPriority );
					Expect( ")" );
					if ( operand.Type != ScriptType.Float )
						throw ErrorAt( token, "type mismatch for int()" );
					return Unary( ScriptOp.Int, operand, ScriptType.Float );
				}
				break;
		}

		// Names qualified by namespaces.
		var name = token.Text;
		Symbol symbol;
		if ( Peek.Is( "::" ) )
		{
			symbol = scope.Find( name );
			while ( Check( "::" ) )
			{
				if ( symbol is not NamespaceSymbol ns )
					throw ErrorAt( token, "'::' is not a name" );
				var part = ExpectName();
				symbol = ns.Scope.Symbols.GetValueOrDefault( part ) ?? throw ErrorAt( token, $"Unknown value \"{name}::{part}\"" );
				name = $"{name}::{part}";
			}
		}
		else
		{
			// Locals and parameters come first, then the method's object, then the namespaces around.
			symbol = functionScope?.Symbols.GetValueOrDefault( name );
			if ( symbol is null && function?.Object is { } type )
			{
				if ( fieldNames[type].TryGetValue( name, out var field ) )
				{
					Emit( ScriptOp.Self );
					return new Operand { Kind = OperandKind.Field, Type = field.Component >= 0 ? ScriptType.Float : field.Field.Type, Index = field.Field.Index, Component = field.Component };
				}
				if ( type.FindMethod( name ) is { } method )
					return new Operand { Kind = OperandKind.Function, Type = method.ReturnType, Function = method, OnSelf = true };
				if ( name == "self" )
				{
					Emit( ScriptOp.Self );
					return Operand.Value( type.Type );
				}
			}
			symbol ??= scope.Find( name );
		}

		switch ( symbol )
		{
			case VariableSymbol variable:
				return Variable( variable );
			case FunctionSymbol f:
				return new Operand { Kind = OperandKind.Function, Type = f.Function.ReturnType, Function = f.Function };
			case EventSymbol e:
				return new Operand { Kind = OperandKind.Event, Type = e.Event.ReturnType, Event = e.Event, OnSelf = function?.Object is not null };
			case ObjectSymbol:
			case NamespaceSymbol:
				throw ErrorAt( token, "'::' is not a name" );
		}
		throw ErrorAt( token, $"Unknown value \"{name}\"" );
	}

	Operand ParsePostfix( Operand operand )
	{
		while ( true )
		{
			if ( Peek.Is( "(" ) && operand.Kind is OperandKind.Function or OperandKind.Event )
			{
				position++;
				operand = ParseCall( operand );
				continue;
			}
			if ( Peek.Is( "." ) )
			{
				var dot = Next();
				operand = ParseMember( dot, operand );
				continue;
			}
			if ( Peek.Is( "++" ) || Peek.Is( "--" ) )
			{
				var op = Next();
				operand = Increment( op, operand );
				continue;
			}
			return operand;
		}
	}

	/// <summary>
	/// <c>x++</c> gives the value after it's been added to, not before (checked in the game: <c>y = x++</c> with x at 1
	/// leaves both at 2). On a vector it adds to x.
	/// </summary>
	Operand Increment( ScriptToken op, Operand operand )
	{
		if ( !IsStorable( operand ) || operand.Type.Kind is not (ScriptTypeKind.Float or ScriptTypeKind.Vector) )
			throw ErrorAt( op, $"type mismatch for '{op.Text}'" );
		if ( operand.Type == ScriptType.Vector )
			operand = new Operand { Kind = operand.Kind, Type = ScriptType.Float, Index = operand.Index, Component = 0 };
		LoadForUpdate( operand );
		Emit( ScriptOp.Constant, ConstantIndex( ScriptValue.FromFloat( 1 ), ScriptType.Float ) );
		Emit( op.Text == "++" ? ScriptOp.AddF : ScriptOp.SubF );
		Store( operand );
		return Operand.Value( ScriptType.Float );
	}

	Operand ParseMember( ScriptToken dot, Operand target )
	{
		var nameToken = Peek;
		var name = ExpectName();
		if ( target.Kind == OperandKind.System )
		{
			var e = program.FindEvent( name ) ?? throw ErrorAt( nameToken, $"Unknown event '{name}'" );
			return new Operand { Kind = OperandKind.Event, Type = e.ReturnType, Event = e, IsSystem = true };
		}

		if ( !target.Type.HoldsEntity )
			throw ErrorAt( dot, "idTypeDef::FieldType: tried to get field type on non-field type" );
		Materialize( target );

		if ( target.Type.IsObject )
		{
			if ( fieldNames[target.Type.Object].TryGetValue( name, out var field ) )
				return new Operand { Kind = OperandKind.Field, Type = field.Component >= 0 ? ScriptType.Float : field.Field.Type, Index = field.Field.Index, Component = field.Component };
			if ( target.Type.Object.FindMethod( name ) is { } method )
				return new Operand { Kind = OperandKind.Function, Type = method.ReturnType, Function = method, HasTarget = true };
		}
		if ( program.FindEvent( name ) is { } ev )
			return new Operand { Kind = OperandKind.Event, Type = ev.ReturnType, Event = ev, HasTarget = true };
		throw ErrorAt( nameToken, $"Unknown value \"{name}\"" );
	}

	Operand ParseThread( ScriptToken token )
	{
		pendingThread = true;
		var call = ParsePostfix( ParseTerm() );
		if ( pendingThread )
		{
			pendingThread = false;
			throw ErrorAt( token, "Invalid thread call" );
		}
		return call;
	}

	Operand ParseCall( Operand callee )
	{
		bool asThread = pendingThread;
		pendingThread = false;

		ScriptType[] parameters;
		string name;
		if ( callee.Kind == OperandKind.Event )
		{
			if ( asThread )
				throw Error( "Cannot call built-in functions as a thread" );
			parameters = callee.Event.Parameters;
			name = callee.Event.Name;
			if ( callee.OnSelf && !callee.HasTarget )
				Emit( ScriptOp.Self );
			else if ( !callee.HasTarget && !callee.IsSystem )
				throw Error( "Built-in functions cannot be called without an object" );
		}
		else
		{
			parameters = callee.Function.Parameters;
			name = callee.Function.ShortName;
			if ( callee.OnSelf && !callee.HasTarget )
				Emit( ScriptOp.Self );
		}

		int count = 0;
		if ( !Check( ")" ) )
		{
			do
			{
				if ( count >= parameters.Length )
					throw Error( "too many parameters" );
				var argument = ParseExpression( ScriptOperators.TopPriority );
				if ( argument.Type == ScriptType.Void )
					throw Error( $"type mismatch on parm {count + 1} of call to '{name}'" );
				var conversion = ScriptOperators.PushConversion( parameters[count], argument.Type, out bool allowed );
				if ( !allowed )
					throw Error( $"type mismatch on parm {count + 1} of call to '{name}'" );
				Materialize( argument );
				EmitConversion( conversion, parameters[count] );
				count++;
			}
			while ( Check( "," ) );
			Expect( ")" );
		}
		if ( count < parameters.Length )
			throw Error( $"too few parameters for function '{name}'" );

		if ( callee.Kind == OperandKind.Event )
		{
			Emit( callee.IsSystem ? ScriptOp.SysEvent : ScriptOp.Event, callee.Event.Index, count );
			return Operand.Value( callee.Event.ReturnType );
		}

		// Methods are looked up on the entity when they're called; the one named here says what's returned when there's
		// none, so it goes along with the count.
		bool isMethod = callee.Function.Object is not null;
		int methodArguments = count | (callee.Function.Index << 8);
		if ( asThread )
		{
			if ( isMethod )
				Emit( ScriptOp.ThreadMethod, program.MethodId( callee.Function.ShortName ), methodArguments );
			else
				Emit( ScriptOp.Thread, callee.Function.Index, count );
			return Operand.Value( ScriptType.Float );
		}
		if ( isMethod )
			Emit( ScriptOp.CallMethod, program.MethodId( callee.Function.ShortName ), methodArguments );
		else
			Emit( ScriptOp.Call, callee.Function.Index, count );
		return Operand.Value( callee.Function.ReturnType );
	}
}
