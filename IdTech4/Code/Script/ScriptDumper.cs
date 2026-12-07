using System.Globalization;
using System.Text;

namespace IdTech4.Scripting;

/// <summary>
/// Writes a compiled <see cref="ScriptProgram"/> out as text: its object types, globals and events, then every
/// function's instructions with their operands named (locals, globals, functions, events, constants) and the script's
/// source lines in between. It's for reading, not for loading back.
/// </summary>
public static class ScriptDumper
{
	/// <summary>
	/// The program as text. <paramref name="readFile"/> gives the text of a script file so its lines can be shown next
	/// to their instructions, or null to leave them out. Only functions whose name contains <paramref name="filter"/>
	/// are written, when it's given; the object types, globals and events are left out then.
	/// </summary>
	public static string Dump( ScriptProgram program, Func<string, string> readFile = null, string filter = null )
	{
		var text = new StringBuilder();
		var sources = new Dictionary<string, string[]>( StringComparer.OrdinalIgnoreCase );
		var functions = program.Functions.Where( x => string.IsNullOrEmpty( filter ) || x.Name.Contains( filter, StringComparison.OrdinalIgnoreCase ) ).ToList();

		text.AppendLine( $"// {program.Functions.Count} functions, {program.Objects.Count} object types, {program.Globals.Count} globals, " +
			$"{program.Events.Count} events, {program.Constants.Count} constants, {program.Functions.Sum( x => x.Code.Length )} instructions" );
		if ( !string.IsNullOrEmpty( filter ) )
			text.AppendLine( $"// only the {functions.Count} functions whose name contains '{filter}'" );
		text.AppendLine();

		if ( string.IsNullOrEmpty( filter ) )
		{
			WriteObjects( text, program );
			WriteGlobals( text, program );
			WriteEvents( text, program );
		}

		text.AppendLine( "//// Functions" );
		text.AppendLine();
		foreach ( var function in functions )
			WriteFunction( text, program, function, readFile, sources );
		return text.ToString();
	}

	static void WriteObjects( StringBuilder text, ScriptProgram program )
	{
		text.AppendLine( "//// Object types" );
		text.AppendLine();
		foreach ( var type in program.Objects.Values.OrderBy( x => x.Name, StringComparer.Ordinal ) )
		{
			text.AppendLine( $"object {type.Name}{(type.Base is null ? "" : $" : {type.Base.Name}")}  // {type.FieldCount} fields with its base's" );
			foreach ( var field in type.Fields )
				text.AppendLine( $"\tfield {field.Index,4}  {field.Type,-10} {field.Name}" );
			foreach ( var method in type.Methods.Values.OrderBy( x => x.Index ) )
				text.AppendLine( $"\tmethod #{method.Index,-5} {Signature( method )}" );
			text.AppendLine();
		}
	}

	static void WriteGlobals( StringBuilder text, ScriptProgram program )
	{
		text.AppendLine( "//// Globals" );
		text.AppendLine();
		foreach ( var global in program.Globals )
		{
			var initial = global.Index < program.InitialGlobals.Count ? program.InitialGlobals[global.Index] : default;
			var value = Value( initial, global.Type );
			text.AppendLine( $"global {global.Index,5}  {global.Type,-10} {global.Name}{(value is "" or "0" or "\"\"" ? "" : $" = {value}")}" );
		}
		text.AppendLine();
	}

	static void WriteEvents( StringBuilder text, ScriptProgram program )
	{
		text.AppendLine( "//// Events" );
		text.AppendLine();
		foreach ( var e in program.Events )
			text.AppendLine( $"event {e.Index,4}  {e.ReturnType} {e.Name}( {string.Join( ", ", e.Parameters.Select( x => x.ToString() ) )} )" );
		text.AppendLine();
	}

	static string Signature( ScriptFunction function )
	{
		var names = function.LocalNames;
		var parameters = function.Parameters.Select( ( type, i ) => i < names.Count ? $"{type} {names[i]}" : type.ToString() );
		return $"{function.ReturnType} {function.Name}( {string.Join( ", ", parameters )} )";
	}

	static void WriteFunction( StringBuilder text, ScriptProgram program, ScriptFunction function, Func<string, string> readFile, Dictionary<string, string[]> sources )
	{
		var where = function.IsDefined ? $"{function.File}:{(function.Lines.Length > 0 ? function.Lines[0] : 0)}" : $"{function.DeclaredFile}:{function.DeclaredLine}, never defined";
		text.AppendLine( $"function #{function.Index} {Signature( function )}  // {where}" );
		if ( !function.IsDefined )
		{
			text.AppendLine();
			return;
		}

		if ( function.Locals.Count > function.Parameters.Length )
		{
			var locals = Enumerable.Range( function.Parameters.Length, function.Locals.Count - function.Parameters.Length )
				.Select( i => $"{function.Locals[i]} {LocalName( function, i )}" );
			text.AppendLine( $"\tlocals: {string.Join( ", ", locals )}" );
		}

		var targets = new HashSet<int>();
		foreach ( var instruction in function.Code )
			if ( instruction.Op is ScriptOp.Jump or ScriptOp.JumpIfFalse )
				targets.Add( instruction.A );

		var source = readFile is null || function.File is null ? null : Source( program.SourcePaths.GetValueOrDefault( function.File ) ?? function.File, readFile, sources );
		int lastLine = -1;
		for ( int pc = 0; pc < function.Code.Length; pc++ )
		{
			int line = pc < function.Lines.Length ? function.Lines[pc] : -1;
			if ( line != lastLine && line > 0 )
			{
				var code = source is not null && line <= source.Length ? source[line - 1].Trim() : "";
				text.AppendLine( $"\t\t\t\t\t\t// {line}: {code}" );
				lastLine = line;
			}
			var instruction = function.Code[pc];
			var operands = Operands( program, function, pc );
			text.Append( targets.Contains( pc ) ? "  >" : "   " );
			text.AppendLine( operands.Length == 0 ? $"{pc:D4}  {instruction.Op}" : $"{pc:D4}  {instruction.Op,-15} {operands}" );
		}
		text.AppendLine();
	}

	static string[] Source( string file, Func<string, string> readFile, Dictionary<string, string[]> sources )
	{
		if ( !sources.TryGetValue( file, out var lines ) )
		{
			string content = null;
			try { content = readFile( file ); } catch { }
			lines = content?.Replace( "\r\n", "\n" ).Split( '\n' );
			sources[file] = lines;
		}
		return lines;
	}

	static string LocalName( ScriptFunction function, int index ) =>
		index < function.LocalNames.Count ? function.LocalNames[index] : $"local{index}";

	static string Component( int component ) => component switch { 0 => ".x", 1 => ".y", 2 => ".z", _ => "" };

	/// <summary>The instruction's operands in words.</summary>
	static string Operands( ScriptProgram program, ScriptFunction function, int pc )
	{
		var instruction = function.Code[pc];
		int a = instruction.A, b = instruction.B;
		switch ( instruction.Op )
		{
			case ScriptOp.Constant:
				return Constant( program, a );
			case ScriptOp.EntityByName:
				return $"${(a < program.Constants.Count ? program.Constants[a].String : $"#{a}")}";
			case ScriptOp.Local:
			case ScriptOp.StoreLocal:
				return a < function.Locals.Count ? $"{LocalName( function, a )}{Component( b )}  ({(b >= 0 ? "float" : function.Locals[a])})" : $"#{a}{Component( b )}";
			case ScriptOp.Global:
			case ScriptOp.StoreGlobal:
				return a < program.Globals.Count ? $"{program.Globals[a].Name}{Component( b )}  ({(b >= 0 ? "float" : program.Globals[a].Type)})" : $"#{a}{Component( b )}";
			case ScriptOp.Field:
			case ScriptOp.StoreField:
			{
				var field = FieldName( program, function, pc, a );
				return $"{field ?? $"#{a}"}{Component( b )}";
			}
			case ScriptOp.EntityToObject:
				return a < program.Constants.Count && program.Constants[a].Ref is ScriptObjectType type ? type.Name : $"#{a}";
			case ScriptOp.Jump:
				return $"-> {a:D4}";
			case ScriptOp.JumpIfFalse:
				return $"-> {a:D4}  (tests a {((ScriptTypeKind)b).ToString().ToLowerInvariant()})";
			case ScriptOp.Call:
			case ScriptOp.CallSelf:
			case ScriptOp.Thread:
				return $"{FunctionName( program, a )}  ({Arguments( b )})";
			case ScriptOp.CallMethod:
			case ScriptOp.ThreadMethod:
				// B holds the argument count in its low byte and the method the compiler found above it.
				return $"{(a < program.MethodNames.Count ? program.MethodNames[a] : $"#{a}")}  ({Arguments( b & 0xff )}, virtual, compiled against {FunctionName( program, b >> 8 )})";
			case ScriptOp.Event:
				return $"{EventName( program, a )}  ({Arguments( b )})";
			case ScriptOp.SysEvent:
				return $"sys.{EventName( program, a )}  ({Arguments( b )})";
			default:
				return "";
		}
	}

	static string Arguments( int count ) => count == 1 ? "1 argument" : $"{count} arguments";

	static string FunctionName( ScriptProgram program, int index ) => index >= 0 && index < program.Functions.Count ? program.Functions[index].Name : $"#{index}";

	static string EventName( ScriptProgram program, int index ) => index >= 0 && index < program.Events.Count ? program.Events[index].Name : $"#{index}";

	/// <summary>
	/// The name of field <paramref name="index"/> when what pushed its entity says which object type it's of (self, or a
	/// local, global, field or cast of an object type), as <c>type::field</c>; or null when it doesn't.
	/// </summary>
	static string FieldName( ScriptProgram program, ScriptFunction function, int pc, int index ) =>
		FindField( FieldOwner( program, function, pc ), index ) is var (owner, field) ? $"{owner.Name}::{field.Name}  ({field.Type})" : null;

	static (ScriptObjectType Owner, ScriptField Field)? FindField( ScriptObjectType type, int index )
	{
		for ( var t = type; t is not null; t = t.Base )
			foreach ( var field in t.Fields )
				if ( field.Index == index )
					return (t, field);
		return null;
	}

	/// <summary>The object type of the entity that the Field or StoreField at <paramref name="pc"/> reads or writes.</summary>
	static ScriptObjectType FieldOwner( ScriptProgram program, ScriptFunction function, int pc, int depth = 0 )
	{
		int at = EntityPush( program, function, pc, function.Code[pc].Op == ScriptOp.StoreField ? 2 : 1 );
		if ( at < 0 || depth > 8 )
			return null;
		var push = function.Code[at];
		return push.Op switch
		{
			ScriptOp.Self => function.Object,
			ScriptOp.Local when push.B < 0 && push.A < function.Locals.Count => function.Locals[push.A].Object,
			ScriptOp.Global when push.B < 0 && push.A < program.Globals.Count => program.Globals[push.A].Type.Object,
			ScriptOp.EntityToObject when push.A < program.Constants.Count => program.Constants[push.A].Ref as ScriptObjectType,
			ScriptOp.Field when push.B < 0 => FindField( FieldOwner( program, function, at, depth + 1 ), push.A )?.Field.Type.Object,
			_ => null,
		};
	}

	/// <summary>
	/// The instruction before <paramref name="pc"/> that pushed the value <paramref name="depth"/> down the stack when
	/// <paramref name="pc"/> runs (1 is the top), found by walking back over what each instruction pops and pushes; or -1
	/// when the walk meets a jump, a jump's target or an instruction it can't count.
	/// </summary>
	static int EntityPush( ScriptProgram program, ScriptFunction function, int pc, int depth )
	{
		var code = function.Code;
		bool IsTarget( int at )
		{
			foreach ( var instruction in code )
				if ( instruction.Op is ScriptOp.Jump or ScriptOp.JumpIfFalse && instruction.A == at )
					return true;
			return false;
		}

		int need = depth;
		for ( int at = pc - 1; at >= 0; at-- )
		{
			if ( IsTarget( at + 1 ) )
				return -1;
			if ( Effect( program, code[at] ) is not var (pops, pushes) )
				return -1;
			if ( pushes >= need )
				return pushes == 1 ? at : -1;
			need += pops - pushes;
		}
		return -1;
	}

	/// <summary>How many values an instruction pops and pushes, or null for one that jumps or ends the function.</summary>
	static (int Pops, int Pushes)? Effect( ScriptProgram program, ScriptInstruction instruction )
	{
		int Returns( ScriptType type ) => type == ScriptType.Void ? 0 : 1;
		var function = instruction.A >= 0 && instruction.A < program.Functions.Count ? program.Functions[instruction.A] : null;
		var e = instruction.A >= 0 && instruction.A < program.Events.Count ? program.Events[instruction.A] : null;
		var method = instruction.B >= 0 && instruction.B >> 8 < program.Functions.Count ? program.Functions[instruction.B >> 8] : null;
		return instruction.Op switch
		{
			ScriptOp.Nop => (0, 0),
			ScriptOp.Constant or ScriptOp.EntityByName or ScriptOp.Self or ScriptOp.Local or ScriptOp.Global => (0, 1),
			ScriptOp.StoreLocal or ScriptOp.StoreGlobal or ScriptOp.Field => (1, 1),
			ScriptOp.StoreField => (2, 1),
			ScriptOp.Pop => (1, 0),
			ScriptOp.PopBelow => (2, 1),
			ScriptOp.Dup => (1, 2),
			ScriptOp.FloatToString or ScriptOp.VectorToString or ScriptOp.BoolToString or ScriptOp.FloatToBool or ScriptOp.BoolToFloat
				or ScriptOp.EntityToObject or ScriptOp.NotF or ScriptOp.NotV or ScriptOp.NotS or ScriptOp.NotE or ScriptOp.NegF
				or ScriptOp.NegV or ScriptOp.Complement or ScriptOp.Int => (1, 1),
			>= ScriptOp.AddF and <= ScriptOp.Or => (2, 1),
			ScriptOp.Call or ScriptOp.CallSelf when function is not null => (function.Parameters.Length, Returns( function.ReturnType )),
			ScriptOp.CallMethod when method is not null => ((instruction.B & 0xff) + 1, Returns( method.ReturnType )),
			ScriptOp.Event when e is not null => (instruction.B + 1, Returns( e.ReturnType )),
			ScriptOp.SysEvent when e is not null => (instruction.B, Returns( e.ReturnType )),
			ScriptOp.Thread => (instruction.B, 1),
			ScriptOp.ThreadMethod => ((instruction.B & 0xff) + 1, 1),
			_ => null,
		};
	}

	static string Constant( ScriptProgram program, int index )
	{
		if ( index < 0 || index >= program.Constants.Count )
			return $"#{index}";
		var value = program.Constants[index];
		if ( value.Ref is ScriptObjectType type )
			return $"object {type.Name}";
		var kind = index < program.ConstantTypes.Count ? program.ConstantTypes[index] : null;
		kind ??= value.Ref is string ? ScriptType.String : value.Y != 0 || value.Z != 0 ? ScriptType.Vector : ScriptType.Float;
		return $"{Value( value, kind )}  ({kind})";
	}

	static string Value( ScriptValue value, ScriptType type ) => type.Kind switch
	{
		ScriptTypeKind.Float or ScriptTypeKind.Boolean => value.X.ToString( "R", CultureInfo.InvariantCulture ),
		ScriptTypeKind.Vector => $"'{value.X.ToString( "R", CultureInfo.InvariantCulture )} {value.Y.ToString( "R", CultureInfo.InvariantCulture )} {value.Z.ToString( "R", CultureInfo.InvariantCulture )}'",
		ScriptTypeKind.String => Quote( value.String ),
		ScriptTypeKind.Entity or ScriptTypeKind.Object => value.Ref is null ? "$null_entity" : value.Ref.ToString(),
		_ => "",
	};

	static string Quote( string text ) => "\"" + text.Replace( "\\", "\\\\" ).Replace( "\"", "\\\"" ).Replace( "\n", "\\n" ).Replace( "\t", "\\t" ) + "\"";
}
