namespace IdTech4.Scripting;

/// <summary>
/// Compiles the game's scripts into a <see cref="ScriptProgram"/>, in one pass as the game does, so names have to be
/// declared before they're used. What it accepts and rejects follows the game's compiler, which was checked by
/// compiling test scripts in the game (see the IdTech4 plan) and from gamex86.dll where noted.
/// </summary>
public sealed partial class ScriptCompiler
{
	abstract class Symbol
	{
		public string Name;
	}

	enum Storage { Local, Global }

	sealed class VariableSymbol : Symbol
	{
		public ScriptType Type;
		public Storage Storage;
		public int Index;
		/// <summary>Which component of a vector it is, for the <c>v_x</c> names that come with each vector.</summary>
		public int Component = -1;
	}

	sealed class FunctionSymbol : Symbol
	{
		public ScriptFunction Function;
	}

	sealed class EventSymbol : Symbol
	{
		public ScriptEvent Event;
	}

	sealed class NamespaceSymbol : Symbol
	{
		public Scope Scope;
	}

	sealed class ObjectSymbol : Symbol
	{
		public ScriptObjectType Type;
	}

	sealed class Scope
	{
		public readonly Scope Parent;
		/// <summary>What names declared in it start with, such as <c>map_admin1::</c>.</summary>
		public readonly string Prefix;
		public readonly Dictionary<string, Symbol> Symbols = new( StringComparer.Ordinal );

		public Scope( Scope parent, string prefix )
		{
			Parent = parent;
			Prefix = prefix;
		}

		public Symbol Find( string name )
		{
			for ( var scope = this; scope is not null; scope = scope.Parent )
				if ( scope.Symbols.TryGetValue( name, out var symbol ) )
					return symbol;
			return null;
		}
	}

	static readonly HashSet<string> knownPunctuation =
	[
		"+=", "-=", "*=", "/=", "%=", "&=", "|=", "++", "--", "&&", "||", "<=", ">=", "==", "!=", "::", ";", ",", "~", "!",
		"*", "/", "%", "(", ")", "-", "+", "=", "[", "]", ".", "<", ">", "&", "|", ":", "{", "}", "$",
	];

	readonly ScriptProgram program;
	readonly Scope globals = new( null, "" );
	readonly Dictionary<(ScriptTypeKind, float, float, float, string), int> constants = [];

	/// <summary>The fields of each object type by name, with the <c>_x</c>, <c>_y</c> and <c>_z</c> of vectors.</summary>
	readonly Dictionary<ScriptObjectType, Dictionary<string, (ScriptField Field, int Component)>> fieldNames = [];

	List<ScriptToken> tokens;
	int position;
	Scope scope;

	// The function being compiled.
	ScriptFunction function;
	Scope functionScope;
	List<ScriptInstruction> code;
	List<int> lines;
	List<int> destroyReturns;
	readonly List<Loop> loops = [];
	bool pendingThread;

	sealed class Loop
	{
		public readonly List<int> Breaks = [];
		public readonly List<int> Continues = [];
	}

	public ScriptCompiler( ScriptProgram program = null )
	{
		this.program = program ?? new ScriptProgram();
		scope = globals;
	}

	public ScriptProgram Program => program;

	/// <summary>Compile what a preprocessor read. Can be called again to add more, as a map's script is added to the game's.</summary>
	public void Compile( List<ScriptToken> input )
	{
		tokens = input;
		position = 0;
		scope = globals;

		// The compiler's own table of punctuation (gamex86.dll 0x101e7c00) hasn't got << >> ^ ? and the like.
		foreach ( var token in input )
			if ( token.Type == ScriptTokenType.Punctuation && !knownPunctuation.Contains( token.Text ) )
				throw ErrorAt( token, $"Unknown punctuation '{token.Text}'" );
		while ( !AtEnd )
			ParseDefinition();

		foreach ( var f in program.Functions )
			if ( !f.IsDefined )
				throw new ScriptCompileException( f.DeclaredFile, f.DeclaredLine, $"function {f.Name} was not defined" );
		program.Link();
	}

	#region Tokens

	bool AtEnd => position >= tokens.Count;

	static readonly ScriptToken endToken = new() { Type = ScriptTokenType.End, Text = "" };

	ScriptToken Peek => AtEnd ? endToken : tokens[position];

	ScriptToken PeekAt( int offset ) => position + offset < tokens.Count ? tokens[position + offset] : endToken;

	ScriptToken Last => position > 0 ? tokens[Math.Min( position, tokens.Count ) - 1] : endToken;

	ScriptToken Next()
	{
		if ( AtEnd )
			throw Error( "Unexpected end of file" );
		return tokens[position++];
	}

	bool Check( string text )
	{
		if ( !Peek.Is( text ) )
			return false;
		position++;
		return true;
	}

	void Expect( string text )
	{
		if ( !Check( text ) )
			throw Error( $"expected '{text}', found '{Peek.Text}'" );
	}

	string ExpectName()
	{
		var token = Peek;
		if ( token.Type != ScriptTokenType.Name )
			throw Error( $"'{token.Text}' is not a name" );
		position++;
		return token.Text;
	}

	ScriptCompileException Error( string message )
	{
		var token = AtEnd ? Last : Peek;
		return new ScriptCompileException( token.File, token.Line, message );
	}

	ScriptCompileException ErrorAt( ScriptToken token, string message ) => new( token.File, token.Line, message );

	#endregion

	#region Definitions

	void ParseDefinition()
	{
		if ( Check( ";" ) )
			return;
		if ( Check( "namespace" ) )
		{
			ParseNamespace();
			return;
		}
		if ( Check( "scriptEvent" ) )
		{
			ParseEvent();
			return;
		}
		if ( Check( "object" ) )
		{
			ParseObject();
			return;
		}

		var type = ParseType();
		var nameToken = Peek;
		var name = ExpectName();

		// A method of an object, defined outside of it.
		if ( Check( "::" ) )
		{
			var owner = scope.Find( name ) as ObjectSymbol ?? throw ErrorAt( nameToken, $"\"{name}\" is not a type" );
			var methodName = ExpectName();
			Expect( "(" );
			var (types, names) = ParseParameters();
			// A method doesn't have to be in its object's declaration (weapon_chaingun::destroy isn't).
			var method = owner.Type.Methods.GetValueOrDefault( methodName ) ?? DeclareMethod( owner.Type, type, methodName, types, nameToken );
			if ( method.ReturnType != type || !SameTypes( method.Parameters, types ) )
				throw ErrorAt( nameToken, $"Type mismatch on redeclaration of {method.Name}" );
			if ( Check( ";" ) )
				return;
			ParseFunctionBody( method, names );
			return;
		}

		if ( Check( "(" ) )
		{
			ParseFunction( type, name, nameToken );
			return;
		}

		ParseGlobalVariables( type, name, nameToken );
	}

	void ParseNamespace()
	{
		var name = ExpectName();
		if ( scope.Symbols.GetValueOrDefault( name ) is not NamespaceSymbol ns )
		{
			if ( scope.Find( name ) is not null )
				throw Error( $"{name} redeclared" );
			ns = new NamespaceSymbol { Name = name, Scope = new Scope( scope, scope.Prefix + name + "::" ) };
			scope.Symbols[name] = ns;
		}
		Expect( "{" );
		var outer = scope;
		scope = ns.Scope;
		while ( !Check( "}" ) )
		{
			if ( AtEnd )
				throw Error( "Unexpected end of file" );
			ParseDefinition();
		}
		scope = outer;
	}

	ScriptType ParseType()
	{
		var token = Peek;
		if ( token.Type == ScriptTokenType.Name )
		{
			if ( ScriptType.Builtin( token.Text ) is { } builtin )
			{
				position++;
				return builtin;
			}
			if ( scope.Find( token.Text ) is ObjectSymbol type )
			{
				position++;
				return type.Type.Type;
			}
		}
		throw Error( $"\"{token.Text}\" is not a type" );
	}

	bool IsTypeAhead()
	{
		var token = Peek;
		return token.Type == ScriptTokenType.Name && (ScriptType.Builtin( token.Text ) is not null || scope.Find( token.Text ) is ObjectSymbol);
	}

	(ScriptType[] Types, string[] Names) ParseParameters()
	{
		var types = new List<ScriptType>();
		var names = new List<string>();
		if ( !Check( ")" ) )
		{
			do
			{
				var type = ParseType();
				if ( type == ScriptType.Void )
					throw Error( "')' is not a name" );
				types.Add( type );
				names.Add( ExpectName() );
			}
			while ( Check( "," ) );
			Expect( ")" );
		}
		return (types.ToArray(), names.ToArray());
	}

	static bool SameTypes( ScriptType[] a, ScriptType[] b ) => a.Length == b.Length && a.Zip( b ).All( x => x.First == x.Second );

	void ParseEvent()
	{
		var returnType = ParseType();
		var nameToken = Peek;
		var name = ExpectName();
		Expect( "(" );
		var (types, _) = ParseParameters();
		Expect( ";" );

		if ( program.eventsByName.TryGetValue( name, out var existing ) )
		{
			if ( existing.ReturnType != returnType )
				throw ErrorAt( nameToken, $"Return type doesn't match internal return type '{existing.ReturnType}'" );
			if ( !SameTypes( existing.Parameters, types ) )
				throw ErrorAt( nameToken, $"Type mismatch on redeclaration of {name}" );
			return;
		}
		if ( globals.Symbols.ContainsKey( name ) )
			throw ErrorAt( nameToken, $"{name} redeclared" );

		var e = new ScriptEvent { Name = name, ReturnType = returnType, Parameters = types, Index = program.Events.Count };
		program.Events.Add( e );
		program.eventsByName[name] = e;
		globals.Symbols[name] = new EventSymbol { Name = name, Event = e };
	}

	void ParseObject()
	{
		var nameToken = Peek;
		var name = ExpectName();
		ScriptObjectType baseType = null;
		if ( Check( ":" ) )
		{
			var baseToken = Peek;
			var baseName = ExpectName();
			baseType = (scope.Find( baseName ) as ObjectSymbol)?.Type ?? throw ErrorAt( baseToken, $"\"{baseName}\" is not a type" );
		}
		if ( scope.Find( name ) is not null )
			throw ErrorAt( nameToken, $"{name} redeclared" );

		var type = new ScriptObjectType( scope.Prefix + name, baseType );
		scope.Symbols[name] = new ObjectSymbol { Name = name, Type = type };
		program.Objects[type.Name] = type;
		var names = new Dictionary<string, (ScriptField, int)>( StringComparer.Ordinal );
		if ( baseType is not null )
			foreach ( var (key, value) in fieldNames[baseType] )
				names[key] = value;
		fieldNames[type] = names;

		Expect( "{" );
		while ( !Check( "}" ) )
		{
			var memberType = ParseType();
			var memberToken = Peek;
			var memberName = ExpectName();
			if ( Check( "(" ) )
			{
				var (types, parameterNames) = ParseParameters();
				// The same method can be declared twice (monster_demon_cherub::path_jump).
				var method = type.Methods.GetValueOrDefault( memberName );
				if ( method is not null && (method.ReturnType != memberType || !SameTypes( method.Parameters, types )) )
					throw ErrorAt( memberToken, $"Type mismatch on redeclaration of {method.Name}" );
				method ??= DeclareMethod( type, memberType, memberName, types, memberToken );
				// A method can be defined where it's declared (seeker_base::isAlive).
				if ( Peek.Is( "{" ) )
				{
					ParseFunctionBody( method, parameterNames );
					continue;
				}
			}
			else
			{
				if ( names.ContainsKey( memberName ) )
					throw ErrorAt( memberToken, $"{memberName} redeclared" );
				var field = new ScriptField { Name = memberName, Type = memberType, Index = type.FieldCount++ };
				type.Fields.Add( field );
				names[memberName] = (field, -1);
				if ( memberType == ScriptType.Vector )
					for ( int c = 0; c < 3; c++ )
						names[$"{memberName}_{"xyz"[c]}"] = (field, c);
			}
			Expect( ";" );
		}
		Expect( ";" );
	}

	ScriptFunction DeclareMethod( ScriptObjectType type, ScriptType returnType, string name, ScriptType[] parameters, ScriptToken token )
	{
		var method = new ScriptFunction
		{
			Name = $"{type.Name}::{name}", ShortName = name, ReturnType = returnType, Parameters = parameters, Object = type,
			Index = program.Functions.Count, DeclaredFile = token.File, DeclaredLine = token.Line,
		};
		program.Functions.Add( method );
		program.functionsByName[method.Name] = method;
		type.Methods[name] = method;
		program.MethodId( ScriptProgram.MethodKey( method ) );
		return method;
	}

	void ParseFunction( ScriptType returnType, string name, ScriptToken nameToken )
	{
		var (types, names) = ParseParameters();
		var function = scope.Find( name ) switch
		{
			null => null,
			FunctionSymbol f when f.Function.ReturnType == returnType && SameTypes( f.Function.Parameters, types ) => f.Function,
			FunctionSymbol or VariableSymbol => throw ErrorAt( nameToken, $"Type mismatch on redeclaration of {name}" ),
			_ => throw ErrorAt( nameToken, $"{name} redeclared" ),
		};
		if ( function is null )
		{
			function = new ScriptFunction
			{
				Name = scope.Prefix + name, ShortName = name, ReturnType = returnType, Parameters = types,
				Index = program.Functions.Count, DeclaredFile = nameToken.File, DeclaredLine = nameToken.Line,
			};
			program.Functions.Add( function );
			program.functionsByName[function.Name] = function;
			scope.Symbols[name] = new FunctionSymbol { Name = name, Function = function };
		}
		if ( Check( ";" ) )
			return;
		if ( function.IsDefined )
			throw ErrorAt( nameToken, $"{name} redeclared" );
		ParseFunctionBody( function, names );
	}

	void ParseGlobalVariables( ScriptType type, string name, ScriptToken nameToken )
	{
		while ( true )
		{
			if ( type == ScriptType.Void )
				throw ErrorAt( nameToken, $"'{name}' can't be void" );
			var variable = DeclareGlobal( type, name, nameToken );
			if ( Check( "=" ) )
				program.InitialGlobals[variable.Index] = ReadImmediate( type, name );
			if ( !Check( "," ) )
				break;
			nameToken = Peek;
			name = ExpectName();
		}
		Expect( ";" );
	}

	/// <summary>A global's value, which can only be written out: <c>float b = a;</c> doesn't compile in the game.</summary>
	ScriptValue ReadImmediate( ScriptType type, string name )
	{
		var token = Next();
		bool negative = false;
		if ( token.Is( "-" ) )
		{
			negative = true;
			token = Next();
		}
		switch ( type.Kind )
		{
			case ScriptTypeKind.Float when token.Type == ScriptTokenType.Number:
			case ScriptTypeKind.Boolean when token.Type == ScriptTokenType.Number:
				var number = negative ? -token.Number : token.Number;
				return ScriptValue.FromFloat( type.Kind == ScriptTypeKind.Boolean ? (number != 0 ? 1 : 0) : number );
			case ScriptTypeKind.Vector when token.Type == ScriptTokenType.Vector:
				return ScriptValue.FromVector( negative ? -token.Vector : token.Vector );
			case ScriptTypeKind.String when token.Type == ScriptTokenType.String && !negative:
				return ScriptValue.FromString( token.Text );
			case ScriptTypeKind.Entity or ScriptTypeKind.Object when token.Is( "$" ):
				// The game takes an entity name here, though nothing it ships does it. It can't be looked up until the
				// map is there, so it stays empty.
				ExpectName();
				return default;
		}
		throw ErrorAt( token, $"wrong immediate type for '{name}'" );
	}

	VariableSymbol DeclareGlobal( ScriptType type, string name, ScriptToken nameToken )
	{
		CheckUndeclared( name, nameToken );
		var global = new ScriptGlobal { Name = scope.Prefix + name, Type = type, Index = program.Globals.Count };
		program.Globals.Add( global );
		program.InitialGlobals.Add( ScriptValue.Default( type ) );
		var variable = new VariableSymbol { Name = name, Type = type, Storage = Storage.Global, Index = global.Index };
		scope.Symbols[name] = variable;
		if ( type == ScriptType.Vector )
			for ( int c = 0; c < 3; c++ )
				scope.Symbols[$"{name}_{"xyz"[c]}"] = new VariableSymbol { Name = $"{name}_{"xyz"[c]}", Type = ScriptType.Float, Storage = Storage.Global, Index = global.Index, Component = c };
		return variable;
	}

	/// <summary>
	/// A variable can't have the name of anything that can be seen from where it's declared, which takes in globals and
	/// functions outside its namespace (checked in the game: a local or namespace variable named like a global is
	/// "redeclared", one named like a function is a "type mismatch on redeclaration").
	/// </summary>
	void CheckUndeclared( string name, ScriptToken token )
	{
		switch ( scope.Find( name ) )
		{
			case null:
				return;
			case FunctionSymbol:
				throw ErrorAt( token, $"Type mismatch on redeclaration of {name}" );
			default:
				throw ErrorAt( token, $"{name} redeclared" );
		}
	}

	#endregion

	#region Functions

	void ParseFunctionBody( ScriptFunction target, string[] parameterNames )
	{
		var outer = scope;
		function = target;
		function.File = Peek.File;
		functionScope = new Scope( scope, scope.Prefix );
		scope = functionScope;
		code = [];
		lines = [];
		destroyReturns = null;
		loops.Clear();
		function.Locals.Clear();
		function.LocalNames.Clear();

		for ( int i = 0; i < parameterNames.Length; i++ )
		{
			var name = parameterNames[i];
			if ( functionScope.Symbols.ContainsKey( name ) || outer.Find( name ) is not null )
				throw Error( $"'{name}' defined more than once in function parameters" );
			DeclareLocal( target.Parameters[i], name );
		}

		Expect( "{" );

		// A constructor runs the one of the type it's based on first, and a destructor runs it last, as the
		// game's compiler makes them do (gamex86.dll 0x10136589 "%s::init", 0x10136678 "%s::destroy").
		ScriptFunction baseDestroy = null;
		if ( target.Object?.Base is { } baseType )
		{
			if ( target.ShortName == "init" && baseType.FindMethod( "init" ) is { } baseInit )
				Emit( ScriptOp.CallSelf, baseInit.Index, 0 );
			if ( target.ShortName == "destroy" && baseType.FindMethod( "destroy" ) is { } destroy )
			{
				baseDestroy = destroy;
				destroyReturns = [];
			}
		}

		while ( !Check( "}" ) )
		{
			if ( AtEnd )
				throw Error( "Unexpected end of file" );
			ParseStatement();
		}

		if ( baseDestroy is not null )
		{
			foreach ( var jump in destroyReturns )
				code[jump] = code[jump] with { A = code.Count };
			Emit( ScriptOp.CallSelf, baseDestroy.Index, 0 );
		}
		if ( target.ReturnType == ScriptType.Void )
		{
			Emit( ScriptOp.Return );
		}
		else
		{
			Emit( ScriptOp.Constant, ConstantIndex( ScriptValue.Default( target.ReturnType ), target.ReturnType ) );
			Emit( ScriptOp.ReturnValue );
		}

		target.Code = code.ToArray();
		target.Lines = lines.ToArray();
		target.IsDefined = true;
		scope = outer;
		function = null;
		functionScope = null;
		code = null;
	}

	VariableSymbol DeclareLocal( ScriptType type, string name )
	{
		var variable = new VariableSymbol { Name = name, Type = type, Storage = Storage.Local, Index = function.Locals.Count };
		function.Locals.Add( type );
		function.LocalNames.Add( name );
		functionScope.Symbols[name] = variable;
		if ( type == ScriptType.Vector )
			for ( int c = 0; c < 3; c++ )
				functionScope.Symbols[$"{name}_{"xyz"[c]}"] = new VariableSymbol { Name = $"{name}_{"xyz"[c]}", Type = ScriptType.Float, Storage = Storage.Local, Index = variable.Index, Component = c };
		return variable;
	}

	int Emit( ScriptOp op, int a = 0, int b = 0 )
	{
		code.Add( new ScriptInstruction( op, a, b ) );
		lines.Add( Last.Line );
		return code.Count - 1;
	}

	int ConstantIndex( ScriptValue value, ScriptType type )
	{
		var kind = type.Kind is ScriptTypeKind.Boolean ? ScriptTypeKind.Float : type.Kind;
		var key = (kind, value.X, value.Y, value.Z, value.Ref as string);
		if ( value.Ref is not null and not string )
		{
			program.Constants.Add( value );
			program.ConstantTypes.Add( type );
			return program.Constants.Count - 1;
		}
		if ( !constants.TryGetValue( key, out int index ) )
		{
			index = program.Constants.Count;
			program.Constants.Add( value );
			program.ConstantTypes.Add( type.Kind is ScriptTypeKind.Boolean ? ScriptType.Float : type );
			constants[key] = index;
		}
		return index;
	}

	#endregion

	#region Statements

	void ParseStatement()
	{
		var token = Peek;
		if ( token.Type == ScriptTokenType.Punctuation )
		{
			if ( Check( ";" ) )
				return;
			if ( Check( "{" ) )
			{
				// The game reads at least one statement in a block, so an empty one doesn't compile.
				do ParseStatement();
				while ( !Check( "}" ) );
				return;
			}
		}
		else if ( token.Type == ScriptTokenType.Name )
		{
			switch ( token.Text )
			{
				case "return": position++; ParseReturn(); return;
				case "while": position++; ParseWhile(); return;
				case "for": position++; ParseFor(); return;
				case "do": position++; ParseDo(); return;
				case "if": position++; ParseIf(); return;
				case "break":
					position++;
					if ( loops.Count == 0 )
						throw Error( "cannot break outside of a loop" );
					loops[^1].Breaks.Add( Emit( ScriptOp.Jump ) );
					Expect( ";" );
					return;
				case "continue":
					position++;
					if ( loops.Count == 0 )
						throw Error( "cannot contine outside of a loop" );
					loops[^1].Continues.Add( Emit( ScriptOp.Jump ) );
					Expect( ";" );
					return;
			}
			if ( IsTypeAhead() && PeekAt( 1 ).Type == ScriptTokenType.Name )
			{
				ParseLocals();
				return;
			}
		}

		Discard( ParseExpression( ScriptOperators.TopPriority ) );
		Expect( ";" );
	}

	void ParseLocals()
	{
		var type = ParseType();
		while ( true )
		{
			var nameToken = Peek;
			var name = ExpectName();
			if ( Peek.Is( "(" ) )
				throw Error( "Functions may not be defined within other functions" );
			if ( type == ScriptType.Void )
				throw ErrorAt( nameToken, $"'{name}' can't be void" );
			CheckUndeclared( name, nameToken );
			var variable = DeclareLocal( type, name );
			if ( Check( "=" ) )
			{
				// A whole expression, && and || too (boolean canMelee = testMeleeAttack() && AI_ENEMY_IN_FOV).
				var value = ParseExpression( ScriptOperators.TopPriority );
				Discard( Assign( Variable( variable ), value ) );
			}
			if ( !Check( "," ) )
				break;
		}
		Expect( ";" );
	}

	void ParseReturn()
	{
		if ( Check( ";" ) )
		{
			if ( function.ReturnType != ScriptType.Void )
				throw Error( "expecting return value" );
			EmitReturn( false );
			return;
		}
		var value = ParseExpression( ScriptOperators.TopPriority );
		Expect( ";" );
		if ( value.Type == ScriptType.Void || function.ReturnType == ScriptType.Void )
		{
			// The game lets a void function return what a void call gives.
			if ( value.Type != function.ReturnType )
				throw Error( "type mismatch for return value" );
			Discard( value );
			EmitReturn( false );
			return;
		}
		Materialize( value );
		var conversion = ScriptOperators.StoreConversion( function.ReturnType, value.Type, out bool allowed );
		if ( !allowed )
			throw Error( "type mismatch for return value" );
		EmitConversion( conversion, function.ReturnType );
		EmitReturn( true );
	}

	void EmitReturn( bool hasValue )
	{
		if ( destroyReturns is not null )
		{
			if ( hasValue )
				Emit( ScriptOp.Pop );
			destroyReturns.Add( Emit( ScriptOp.Jump ) );
			return;
		}
		Emit( hasValue ? ScriptOp.ReturnValue : ScriptOp.Return );
	}

	void ParseWhile()
	{
		Expect( "(" );
		int top = code.Count;
		int exit = EmitCondition( ParseExpression( ScriptOperators.TopPriority ) );
		Expect( ")" );
		var loop = new Loop();
		loops.Add( loop );
		ParseStatement();
		loops.RemoveAt( loops.Count - 1 );
		Emit( ScriptOp.Jump, top );
		Patch( exit, code.Count );
		PatchLoop( loop, top, code.Count );
	}

	void ParseDo()
	{
		int top = code.Count;
		var loop = new Loop();
		loops.Add( loop );
		ParseStatement();
		loops.RemoveAt( loops.Count - 1 );
		int condition = code.Count;
		if ( !Check( "while" ) )
			throw Error( $"expected 'while', found '{Peek.Text}'" );
		Expect( "(" );
		int exit = EmitCondition( ParseExpression( ScriptOperators.TopPriority ) );
		Expect( ")" );
		Expect( ";" );
		Emit( ScriptOp.Jump, top );
		Patch( exit, code.Count );
		PatchLoop( loop, condition, code.Count );
	}

	void ParseFor()
	{
		Expect( "(" );
		ParseExpressionList();
		Expect( ";" );
		int top = code.Count;
		int exit = EmitCondition( ParseExpression( ScriptOperators.TopPriority ) );
		Expect( ";" );

		// The increment is compiled where it's written, then moved after the body. Expressions have no jumps in them,
		// so it can be moved as it is.
		int incrementStart = code.Count;
		ParseExpressionList();
		var increment = code.GetRange( incrementStart, code.Count - incrementStart );
		var incrementLines = lines.GetRange( incrementStart, code.Count - incrementStart );
		code.RemoveRange( incrementStart, increment.Count );
		lines.RemoveRange( incrementStart, increment.Count );
		Expect( ")" );

		var loop = new Loop();
		loops.Add( loop );
		ParseStatement();
		loops.RemoveAt( loops.Count - 1 );
		int continueAt = code.Count;
		code.AddRange( increment );
		lines.AddRange( incrementLines );
		Emit( ScriptOp.Jump, top );
		Patch( exit, code.Count );
		PatchLoop( loop, continueAt, code.Count );
	}

	void ParseExpressionList()
	{
		do Discard( ParseExpression( ScriptOperators.TopPriority ) );
		while ( Check( "," ) );
	}

	void ParseIf()
	{
		Expect( "(" );
		int skip = EmitCondition( ParseExpression( ScriptOperators.TopPriority ) );
		Expect( ")" );
		ParseStatement();
		if ( Check( "else" ) )
		{
			int end = Emit( ScriptOp.Jump );
			Patch( skip, code.Count );
			ParseStatement();
			Patch( end, code.Count );
		}
		else
		{
			Patch( skip, code.Count );
		}
	}

	/// <summary>
	/// Jump over what follows when a condition is false. Any type can be a condition: a vector is true when its x
	/// isn't 0 (checked in the game: <c>if ( '0 0 1' )</c> is false), a string when it isn't empty, an entity as
	/// <see cref="ScriptMath.IsTrue"/> has it.
	/// </summary>
	int EmitCondition( Operand condition )
	{
		Materialize( condition );
		if ( condition.Type == ScriptType.Void )
			throw Error( "type mismatch for condition" );
		return Emit( ScriptOp.JumpIfFalse, -1, (int)condition.Type.Kind );
	}

	void Patch( int jump, int target ) => code[jump] = code[jump] with { A = target };

	void PatchLoop( Loop loop, int continueTarget, int breakTarget )
	{
		foreach ( var jump in loop.Breaks )
			Patch( jump, breakTarget );
		foreach ( var jump in loop.Continues )
			Patch( jump, continueTarget );
	}

	#endregion
}
