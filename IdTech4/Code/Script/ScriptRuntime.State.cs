using System.Text;
using System.Text.Json.Nodes;

namespace IdTech4.Scripting;

/// <summary>
/// How a runtime's saved state refers to what isn't the runtime's own: entities and what threads belong to, each by a
/// number that's the same when the state is read back.
/// </summary>
public interface IScriptStateNames
{
	/// <summary>Every entity that scripts have seen and that's there now, disabled ones too.</summary>
	IEnumerable<ScriptEntity> Entities { get; }

	/// <summary>An entity's number, or -1 if the save has no way to name it.</summary>
	int NumberOf( ScriptEntity entity );

	/// <summary>Whether an entity is none of the save's business, nor are the threads that began on it and what's posted for it.</summary>
	bool LeavesOut( ScriptEntity entity );

	/// <summary>The entity with a number, or null if it isn't there.</summary>
	ScriptEntity FindEntity( int number );

	/// <summary>The number of a thread's <see cref="ScriptThread.Owner"/>, or -1 if the save has no way to name it.</summary>
	int NumberOfOwner( object owner );

	/// <summary>The owner with a number, or null if it isn't there.</summary>
	object FindOwner( int number );

	/// <summary>Whether <see cref="IScriptHost.RunPosted"/> knows an event.</summary>
	bool KnowsPosted( string name );
}

/// <summary>A runtime's state can't be written, or can't be read into this runtime; the message says why.</summary>
public sealed class ScriptStateException( string message ) : Exception( message );

/// <summary>
/// Writing a runtime's state for a save and reading it back: the globals, the threads where they're waiting, the events
/// posted for entities, and the entities' script objects and signals.
/// </summary>
/// <remarks>
/// <para>
/// Taken between game frames only, when no thread is in the middle of an instruction. Read back, the next
/// <see cref="RunFrame"/> goes on as it would have, but for <c>sys.random</c>, whose generator can't be written.
/// </para>
/// <para>
/// A saved thread has the instruction each of its functions is at and the values on its stack, which mean nothing in a
/// function compiled to something else (the scripts or the compiler changed). Each has a hash of its code with it
/// (<see cref="HashOf"/>). What only starts a function, a signal, needs just its name. Globals and fields have their name
/// and type, and are only written if they aren't what they start out as.
/// </para>
/// <para>
/// A value is written by what it holds: a number for a float or boolean, an array for a vector, a string, or an object
/// for the rest: <c>entity</c> (its number), <c>removed</c> (an entity that's gone, as its place in the list of those: the
/// values that hold the same one still compare equal), <c>bits</c> (a float that isn't a number JSON has) and <c>chars</c>
/// (a string that isn't valid Unicode).
/// </para>
/// </remarks>
public sealed partial class ScriptRuntime
{
	/// <summary>To be raised when what's written changes, or what an instruction does, which the hashes don't tell.</summary>
	const int StateVersion = 1;

	/// <summary>The state as JSON. Changes nothing.</summary>
	public JsonObject Write( IScriptStateNames names )
	{
		CheckBetweenFrames( names );
		return new StateWriter( this, names ).Write();
	}

	/// <summary>
	/// Put back a state that <see cref="Write"/> gave, in place of all of this runtime's. The entities it names have to be
	/// there. Throws a <see cref="ScriptStateException"/> if it can't be used, and then nothing has changed.
	/// </summary>
	public void Restore( JsonObject state, IScriptStateNames names ) => Prepare( state, names )();

	/// <summary>
	/// The first half of <see cref="Restore"/>: throws if the state can't be used, else gives what puts it back, which can't
	/// fail. To be called before the next game frame.
	/// </summary>
	public Action Prepare( JsonObject state, IScriptStateNames names )
	{
		CheckBetweenFrames( names );
		return new StateReader( this, names ).Read( state );
	}

	void CheckBetweenFrames( IScriptStateNames names )
	{
		if ( inFrame || executeNesting > 0 )
			throw new ScriptStateException( "scripts are running: their state can only be written or read between game frames" );
		// A weapon's: what it's doing belongs to the weapon, which makes its thread again. A monster's belong to the map, and
		// the monster finds them by their numbers.
		if ( threadsByNumber.Values.FirstOrDefault( x => x.HostDriven && !names.LeavesOut( x.depth > 0 ? x.frames[0].Self : null ) && (x.Owner is null || names.NumberOfOwner( x.Owner ) < 0) ) is { } driven )
			throw new ScriptStateException( $"thread {driven} is run by its host, which a save can't hold" );
	}

	/// <summary>
	/// A hash of what a function was compiled to: the same for the same code in any process, another if an instruction or a
	/// place on its stack could mean something else. What instructions refer to by a place in the program's lists goes in by
	/// name or value, as those places move with any other script.
	/// </summary>
	internal static string HashOf( ScriptProgram program, ScriptFunction function )
	{
		var text = new StringBuilder();
		void Value( in ScriptValue value )
		{
			if ( value.Ref is string s )
				text.Append( 's' ).Append( s.Length ).Append( ' ' ).Append( s );
			else if ( value.Ref is not null )
				text.Append( 'o' ).Append( value.Ref );
			else
				text.Append( Bits( value.X ) ).Append( ' ' ).Append( Bits( value.Y ) ).Append( ' ' ).Append( Bits( value.Z ) );
		}
		void Signature( string name, ScriptType[] parameters, ScriptType returns ) =>
			text.Append( name ).Append( '(' ).AppendJoin( ',', parameters.Select( x => x.ToString() ) ).Append( ')' ).Append( returns );

		Signature( function.Name, function.Parameters, function.ReturnType );
		for ( int i = 0; i < function.Locals.Count; i++ )
			text.Append( '\n' ).Append( function.Locals[i] ).Append( ' ' ).Append( function.LocalNames[i] );
		for ( int pc = 0; pc < function.Code.Length; pc++ )
		{
			var (op, a, b) = function.Code[pc];
			text.Append( '\n' ).Append( op ).Append( ' ' );
			switch ( op )
			{
				case ScriptOp.Constant:
				case ScriptOp.EntityByName:
				case ScriptOp.EntityToObject:
					Value( program.Constants[a] );
					break;
				case ScriptOp.Global:
				case ScriptOp.StoreGlobal:
					text.Append( program.Globals[a].Type ).Append( ' ' ).Append( program.Globals[a].Name ).Append( ' ' ).Append( b );
					break;
				case ScriptOp.Field:
				case ScriptOp.StoreField:
					// Which object type it's of isn't always known from the code: then whatever any type has there.
					text.Append( a ).Append( ' ' ).Append( b ).Append( ' ' ).Append( ScriptDumper.FieldName( program, function, pc, a )
						?? string.Join( ",", program.Objects.Values.Select( x => ScriptDumper.FindField( x, a )?.Field ).Where( x => x is not null ).Select( x => $"{x.Type} {x.Name}" ).Distinct().Order( StringComparer.Ordinal ) ) );
					break;
				case ScriptOp.Call:
				case ScriptOp.CallSelf:
				case ScriptOp.Thread:
					Signature( program.Functions[a].Name, program.Functions[a].Parameters, program.Functions[a].ReturnType );
					text.Append( ' ' ).Append( b );
					break;
				// Both know their method by its signature (see ScriptProgram.MethodKey) and the function they were compiled against.
				case ScriptOp.CallMethod:
				case ScriptOp.ThreadMethod:
					text.Append( program.MethodNames[a] ).Append( ' ' ).Append( b & 0xff ).Append( ' ' ).Append( program.Functions[b >> 8].Name );
					break;
				case ScriptOp.Event:
				case ScriptOp.SysEvent:
					Signature( program.Events[a].Name, program.Events[a].Parameters, program.Events[a].ReturnType );
					text.Append( ' ' ).Append( b );
					break;
				default:
					text.Append( a ).Append( ' ' ).Append( b );
					break;
			}
		}

		// FNV-1a, 64 bits: string.GetHashCode differs from one process to the next.
		ulong hash = 14695981039346656037;
		foreach ( var chunk in text.GetChunks() )
			foreach ( char c in chunk.Span )
				hash = (hash ^ c) * 1099511628211;
		return hash.ToString( "x16" );
	}

	static uint Bits( float value ) => BitConverter.SingleToUInt32Bits( value );

	/// <summary>Whether two values are the same to the bit, which <c>==</c> on floats isn't (-0, NaN).</summary>
	static bool Same( in ScriptValue a, in ScriptValue b ) =>
		Bits( a.X ) == Bits( b.X ) && Bits( a.Y ) == Bits( b.Y ) && Bits( a.Z ) == Bits( b.Z ) && Equals( a.Ref, b.Ref );

	/// <summary>The name a field is written under: with the type that declares it, as a derived type can have one of the same name.</summary>
	static string FieldKey( ScriptObjectType type, int index ) =>
		ScriptDumper.FindField( type, index ) is var (owner, field) ? $"{owner.Name}::{field.Name}" : throw new ScriptStateException( $"object {type.Name} has no field {index}" );

	sealed class StateWriter( ScriptRuntime runtime, IScriptStateNames names )
	{
		/// <summary>The entities that are gone but still held, whose place here is how the state names them.</summary>
		readonly List<ScriptEntity> removed = [];
		readonly Dictionary<ScriptFunction, string> hashes = [];

		public JsonObject Write()
		{
			var program = runtime.Program;
			var globals = new JsonObject();
			foreach ( var global in program.Globals )
				if ( !Same( runtime.Globals[global.Index], program.InitialGlobals[global.Index] ) )
					globals[global.Name] = Typed( global.Type, runtime.Globals[global.Index] );

			var threads = new JsonArray();
			foreach ( var thread in runtime.threads )
				if ( thread is { IsDone: false } && !LeavesOut( thread ) )
					threads.Add( (JsonNode)(thread.IsPosted ? Posted( thread ) : Thread( thread )) );
			// Those that their host runs aren't in the list that the frames go through.
			foreach ( var thread in runtime.threadsByNumber.Values.Where( x => x is { HostDriven: true, IsDone: false } ).OrderBy( x => x.Number ) )
				if ( !LeavesOut( thread ) )
					threads.Add( (JsonNode)Thread( thread ) );

			var entities = new JsonArray();
			// One that counts as removed but has a number is only disabled: it keeps its object, for when it's enabled again.
			foreach ( var (entity, number) in names.Entities.Select( x => (x, names.NumberOf( x )) ).Where( x => x.Item2 >= 0 ).OrderBy( x => x.Item2 ) )
				if ( Object( entity, number ) is { } saved )
					entities.Add( (JsonNode)saved );

			return new JsonObject
			{
				["version"] = StateVersion,
				["time"] = runtime.Time,
				["frame"] = runtime.Frame,
				["nextThread"] = runtime.nextThread,
				["scheduled"] = runtime.scheduled,
				["globals"] = globals,
				["threads"] = threads,
				["entities"] = entities,
				// Last: the rest has filled it.
				["removed"] = new JsonArray( removed.Select( x => Text( x.Name ) ).ToArray() ),
			};
		}

		bool LeavesOut( ScriptThread thread ) => names.LeavesOut( thread.IsPosted ? thread.postedFor : thread.depth > 0 ? thread.frames[0].Self : null );

		JsonObject Thread( ScriptThread thread )
		{
			var saved = new JsonObject { ["number"] = thread.Number, ["name"] = Text( thread.Name ) };
			if ( thread.Cause is not null )
				saved["cause"] = Text( thread.Cause );
			if ( thread.HostDriven )
				saved["host"] = true;
			Owner( saved, thread );
			saved["wait"] = thread.Wait.ToString();
			saved["due"] = thread.dueMs;
			saved["order"] = thread.order;
			if ( thread.Wait == ScriptWait.Entity )
				saved["waitEntity"] = Entity( thread.WaitEntity );
			if ( thread.Wait == ScriptWait.Thread )
				saved["waitThread"] = thread.WaitThread;
			if ( thread.spawnArgs is { Count: > 0 } args )
				saved["spawnArgs"] = new JsonArray( args.Select( x => (JsonNode)new JsonArray( Text( x.Key ), Text( x.Value ) ) ).ToArray() );
			var frames = new JsonArray();
			foreach ( var frame in thread.frames.AsSpan( 0, thread.depth ) )
			{
				var f = new JsonObject { ["function"] = Name( frame.Function ), ["hash"] = Hash( frame.Function ), ["pc"] = frame.Pc, ["base"] = frame.Base, ["below"] = frame.Below };
				if ( frame.Self is not null )
					f["self"] = Entity( frame.Self );
				if ( frame.DiscardResult )
					f["discard"] = true;
				frames.Add( (JsonNode)f );
			}
			saved["frames"] = frames;
			var stack = new JsonArray();
			foreach ( var value in thread.stack.AsSpan( 0, thread.sp ) )
				stack.Add( Value( value ) );
			saved["stack"] = stack;
			return saved;
		}

		/// <summary>An event posted for an entity (see <see cref="RunLater"/>), which is kept among the threads for its place there.</summary>
		JsonObject Posted( ScriptThread entry )
		{
			var saved = new JsonObject { ["posted"] = entry.posted, ["entity"] = Entity( entry.postedFor ), ["due"] = entry.dueMs, ["order"] = entry.order };
			Owner( saved, entry );
			return saved;
		}

		void Owner( JsonObject saved, ScriptThread thread )
		{
			if ( thread.Owner is null )
				return;
			int number = names.NumberOfOwner( thread.Owner );
			if ( number < 0 )
				throw new ScriptStateException( $"thread {thread} belongs to something a save can't name ({thread.Owner})" );
			saved["owner"] = number;
		}

		/// <summary>An entity's script object and who waits for its signals, or null if it has neither.</summary>
		JsonObject Object( ScriptEntity entity, int number )
		{
			var signals = new JsonArray();
			foreach ( var (signal, thread, function) in entity.Signals )
				signals.Add( (JsonNode)new JsonObject { ["signal"] = signal, ["thread"] = thread, ["function"] = Name( function ) } );
			if ( entity.ObjectType is null && signals.Count == 0 )
				return null;
			var saved = new JsonObject { ["entity"] = number };
			if ( entity.ObjectType is { } type )
			{
				saved["object"] = type.Name;
				var fields = new JsonObject();
				for ( int i = 0; i < entity.Fields.Length; i++ )
					if ( !Same( entity.Fields[i], ScriptValue.Default( type.FieldTypes[i] ) ) )
						fields[FieldKey( type, i )] = Typed( type.FieldTypes[i], entity.Fields[i] );
				saved["fields"] = fields;
			}
			if ( signals.Count > 0 )
				saved["signals"] = signals;
			return saved;
		}

		string Name( ScriptFunction function ) => runtime.Program.FindFunction( function.Name ) == function ? function.Name
			: throw new ScriptStateException( $"function {function.Name} can't be found by its name" );

		string Hash( ScriptFunction function ) => hashes.TryGetValue( function, out var hash ) ? hash : hashes[function] = HashOf( runtime.Program, function );

		JsonArray Typed( ScriptType type, in ScriptValue value ) => new( type.ToString(), Value( value ) );

		JsonNode Value( in ScriptValue value )
		{
			if ( value.Ref is null )
				return Bits( value.Y ) == 0 && Bits( value.Z ) == 0 ? Number( value.X ) : new JsonArray( Number( value.X ), Number( value.Y ), Number( value.Z ) );
			if ( Bits( value.X ) != 0 || Bits( value.Y ) != 0 || Bits( value.Z ) != 0 )
				throw new ScriptStateException( "a value is a number and something else at once" );
			return value.Ref switch
			{
				string text => Text( text ),
				ScriptEntity entity => Entity( entity ),
				_ => throw new ScriptStateException( $"a value holds a {value.Ref.GetType().Name}, which a save can't" ),
			};
		}

		static JsonNode Number( float value ) => float.IsFinite( value ) ? JsonValue.Create( value ) : new JsonObject { ["bits"] = Bits( value ) };

		/// <summary>JSON has only valid Unicode: half of a surrogate pair, which cutting a string can leave, would come back as another character.</summary>
		static JsonNode Text( string text )
		{
			for ( int i = 0; i < text.Length; i++ )
			{
				if ( !char.IsSurrogate( text[i] ) )
					continue;
				if ( !char.IsHighSurrogate( text[i] ) || i + 1 == text.Length || !char.IsLowSurrogate( text[i + 1] ) )
					return new JsonObject { ["chars"] = new JsonArray( text.Select( x => (JsonNode)(int)x ).ToArray() ) };
				i++;
			}
			return JsonValue.Create( text );
		}

		JsonObject Entity( ScriptEntity entity )
		{
			int number = names.NumberOf( entity );
			if ( number >= 0 )
				return new JsonObject { ["entity"] = number };
			int at = removed.IndexOf( entity );
			if ( at < 0 )
			{
				// What the save can't name won't be there after a load, so it's gone to the scripts then.
				if ( !entity.IsRemoved )
					runtime.Warn( null, $"a save can't hold the entity \"{entity.Name}\" that scripts use; after a load it counts as removed" );
				at = removed.Count;
				removed.Add( entity );
			}
			return new JsonObject { ["removed"] = at };
		}
	}

	sealed class StateReader( ScriptRuntime runtime, IScriptStateNames names )
	{
		ScriptProgram Program => runtime.Program;
		ScriptEntity[] removed;
		readonly Dictionary<ScriptFunction, string> hashes = [];

		/// <summary>Reads all of a state, or throws, and gives what puts it in place of the runtime's.</summary>
		public Action Read( JsonObject state )
		{
			if ( state is null )
				throw new ScriptStateException( "there's no script state" );
			int version = Get<int>( state, "version", "the script state" );
			if ( version != StateVersion )
				throw new ScriptStateException( $"the script state has version {version}, and this version of the mount reads {StateVersion}" );
			var time = Get<double>( state, "time", "the script state" );
			var frame = Get<long>( state, "frame", "the script state" );
			var nextThread = Get<int>( state, "nextThread", "the script state" );
			var scheduled = Get<long>( state, "scheduled", "the script state" );
			removed = List( state, "removed", "the script state" ).Select( x => new ScriptEntity( Text( x, "a removed entity's name" ) ) { IsRemoved = true } ).ToArray();

			var globals = Program.InitialGlobals.ToArray();
			var byName = new Dictionary<string, ScriptGlobal>( StringComparer.Ordinal );
			foreach ( var global in Program.Globals )
				byName[global.Name] = global;
			foreach ( var (name, node) in Object( state, "globals", "the script state" ) )
			{
				if ( !byName.TryGetValue( name, out var global ) )
					throw new ScriptStateException( $"the scripts have no global {name}" );
				globals[global.Index] = Typed( node, global.Type, $"global {name}" );
			}

			var threads = new List<ScriptThread>();
			var byNumber = new Dictionary<int, ScriptThread>();
			foreach ( var node in List( state, "threads", "the script state" ) )
			{
				var saved = node as JsonObject ?? throw new ScriptStateException( "a thread isn't an object" );
				var thread = saved["posted"] is null ? Thread( saved ) : Posted( saved );
				if ( !thread.HostDriven )
					threads.Add( thread );
				if ( !thread.IsPosted && (thread.Number >= nextThread || !byNumber.TryAdd( thread.Number, thread )) )
					throw new ScriptStateException( $"thread {thread} has a number that's another's" );
			}

			var entities = new Dictionary<ScriptEntity, (ScriptObjectType Type, ScriptValue[] Fields, List<(int, int, ScriptFunction)> Signals)>();
			foreach ( var node in List( state, "entities", "the script state" ) )
			{
				var saved = node as JsonObject ?? throw new ScriptStateException( "an entity isn't an object" );
				var entity = Entity( saved, "an entity" );
				entities[entity] = ObjectOf( saved, $"entity {Get<int>( saved, "entity", "an entity" )} ({entity.Name})" );
			}

			var present = names.Entities.ToArray();

			// Everything could be read, and the host isn't asked for anything more: from here on nothing can fail.
			return () =>
			{
				foreach ( var old in runtime.threads.Concat( runtime.threadsByNumber.Values ) )
					old.IsDone = true;
				runtime.threads.Clear();
				runtime.threads.AddRange( threads );
				runtime.threadsByNumber.Clear();
				foreach ( var (number, thread) in byNumber )
					runtime.threadsByNumber[number] = thread;
				globals.CopyTo( runtime.Globals, 0 );
				runtime.Time = time;
				runtime.Frame = frame;
				runtime.nextThread = nextThread;
				runtime.scheduled = scheduled;
				foreach ( var entity in present )
					if ( !entities.ContainsKey( entity ) )
						entity.SetState( null, [], [] );
				foreach ( var (entity, (type, fields, signals)) in entities )
					entity.SetState( type, fields, signals );
			};
		}

		ScriptThread Thread( JsonObject saved )
		{
			int number = Get<int>( saved, "number", "a thread" );
			var what = $"thread {number}";
			var thread = new ScriptThread
			{
				Number = number, Name = Text( saved["name"], $"{what}'s name" ), Cause = saved["cause"] is { } cause ? Text( cause, $"{what}'s cause" ) : null,
				Runtime = runtime, Owner = Owner( saved, what ), dueMs = Get<int>( saved, "due", what ), order = Get<long>( saved, "order", what ),
				HostDriven = saved["host"] is not null,
			};
			what = $"thread {thread}";
			var wait = Get<string>( saved, "wait", what );
			if ( !Enum.TryParse<ScriptWait>( wait, out var kind ) )
				throw new ScriptStateException( $"{what} waits for \"{wait}\", which isn't known" );
			thread.Wait = kind;
			if ( kind == ScriptWait.Entity )
				thread.WaitEntity = Entity( saved["waitEntity"], $"what {what} waits for" );
			if ( kind == ScriptWait.Thread )
				thread.WaitThread = Get<int>( saved, "waitThread", what );
			if ( saved["spawnArgs"] is not null )
				foreach ( var pair in List( saved, "spawnArgs", what ) )
				{
					if ( pair is not JsonArray { Count: 2 } )
						throw new ScriptStateException( $"{what}'s spawnArgs aren't pairs" );
					thread.SpawnArgs[Text( pair[0], $"{what}'s spawnArg" )] = Text( pair[1], $"{what}'s spawnArg" );
				}

			foreach ( var node in List( saved, "stack", what ) )
				thread.Push( Value( node, $"{what}'s stack" ) );
			var frames = List( saved, "frames", what );
			if ( frames.Count is 0 or > CallDepthLimit )
				throw new ScriptStateException( $"{what} is {frames.Count} calls deep" );
			thread.frames = new ScriptThread.Frame[Math.Max( frames.Count, thread.frames.Length )];
			foreach ( var node in frames )
			{
				var f = node as JsonObject ?? throw new ScriptStateException( $"{what}'s call isn't an object" );
				var name = Get<string>( f, "function", what );
				var function = Function( name, what );
				if ( !hashes.TryGetValue( function, out var hash ) )
					hashes[function] = hash = HashOf( Program, function );
				if ( Get<string>( f, "hash", what ) != hash )
					throw new ScriptStateException( $"{what} is in {name}, which has changed since" );
				var frame = new ScriptThread.Frame
				{
					Function = function, Pc = Get<int>( f, "pc", what ), Base = Get<int>( f, "base", what ), Below = Get<int>( f, "below", what ),
					Self = f["self"] is { } self ? Entity( self, $"{what}'s self" ) : null, DiscardResult = f["discard"] is not null,
				};
				if ( frame.Pc < 0 || frame.Pc >= function.Code.Length || frame.Below < 0 || frame.Base < frame.Below || frame.Base + function.Locals.Count > thread.sp )
					throw new ScriptStateException( $"{what}'s place in {name} isn't one it can have" );
				thread.frames[thread.depth++] = frame;
			}
			return thread;
		}

		ScriptThread Posted( JsonObject saved )
		{
			var name = Get<string>( saved, "posted", "a posted event" );
			if ( !names.KnowsPosted( name ) )
				throw new ScriptStateException( $"there's no event called \"{name}\" to post" );
			var what = $"posted event {name}";
			return new ScriptThread
			{
				Name = "(posted)", Runtime = runtime, Owner = Owner( saved, what ), posted = name, postedFor = Entity( saved["entity"], what ),
				dueMs = Get<int>( saved, "due", what ), order = Get<long>( saved, "order", what ),
			};
		}

		object Owner( JsonObject saved, string what )
		{
			if ( saved["owner"] is null )
				return null;
			int number = Get<int>( saved, "owner", what );
			return names.FindOwner( number ) ?? throw new ScriptStateException( $"{what} belongs to entity {number}, which isn't there" );
		}

		(ScriptObjectType, ScriptValue[], List<(int, int, ScriptFunction)>) ObjectOf( JsonObject saved, string what )
		{
			ScriptObjectType type = null;
			ScriptValue[] fields = [];
			if ( saved["object"] is not null )
			{
				var name = Get<string>( saved, "object", what );
				type = Program.FindObject( name ) ?? throw new ScriptStateException( $"{what} is an object {name}, which the scripts haven't got" );
				fields = new ScriptValue[type.FieldCount];
				var index = new Dictionary<string, int>( StringComparer.Ordinal );
				for ( int i = 0; i < fields.Length; i++ )
				{
					fields[i] = ScriptValue.Default( type.FieldTypes[i] );
					index[FieldKey( type, i )] = i;
				}
				foreach ( var (key, node) in Object( saved, "fields", what ) )
				{
					if ( !index.TryGetValue( key, out int at ) )
						throw new ScriptStateException( $"{what}: object {name} has no field {key}" );
					fields[at] = Typed( node, type.FieldTypes[at], $"{what}'s {key}" );
				}
			}
			var signals = new List<(int, int, ScriptFunction)>();
			if ( saved["signals"] is not null )
				foreach ( var node in List( saved, "signals", what ) )
				{
					var s = node as JsonObject ?? throw new ScriptStateException( $"{what}'s signal isn't an object" );
					int signal = Get<int>( s, "signal", what );
					if ( signal is < 0 or >= ScriptEntity.SignalCount )
						throw new ScriptStateException( $"{what} has no signal {signal}" );
					signals.Add( (signal, Get<int>( s, "thread", what ), Function( Get<string>( s, "function", what ), what )) );
				}
			return (type, fields, signals);
		}

		ScriptFunction Function( string name, string what ) => Program.FindFunction( name ) is { IsDefined: true } function ? function
			: throw new ScriptStateException( $"{what} uses function {name}, which the scripts haven't got" );

		/// <summary>A global's or a field's value, which has to be of the type the scripts give it now.</summary>
		ScriptValue Typed( JsonNode node, ScriptType type, string what )
		{
			if ( node is not JsonArray { Count: 2 } pair )
				throw new ScriptStateException( $"{what} isn't a type and a value" );
			var was = Text( pair[0], what );
			if ( was != type.ToString() )
				throw new ScriptStateException( $"{what} is a {type} now and was a {was}" );
			var value = Value( pair[1], what );
			bool fits = value.Ref is null || (type.Kind == ScriptTypeKind.String ? value.Ref is string : type.HoldsEntity && value.Ref is ScriptEntity);
			return fits ? value : throw new ScriptStateException( $"{what} is a {type}, but its value isn't" );
		}

		ScriptValue Value( JsonNode node, string what ) => node switch
		{
			JsonArray { Count: 3 } v => ScriptValue.FromVector( Number( v[0], what ), Number( v[1], what ), Number( v[2], what ) ),
			JsonObject o when o["bits"] is not null => ScriptValue.FromFloat( Number( o, what ) ),
			JsonObject o when o["chars"] is not null => ScriptValue.FromString( Text( o, what ) ),
			JsonObject o => ScriptValue.FromEntity( Entity( o, what ) ),
			JsonValue v when v.TryGetValue<string>( out var text ) => ScriptValue.FromString( text ),
			JsonValue => ScriptValue.FromFloat( Number( node, what ) ),
			_ => throw new ScriptStateException( $"{what} has a value that isn't one" ),
		};

		static float Number( JsonNode node, string what ) => node switch
		{
			JsonObject o => BitConverter.UInt32BitsToSingle( Get<uint>( o, "bits", what ) ),
			JsonValue v when v.TryGetValue<float>( out var number ) => number,
			_ => throw new ScriptStateException( $"{what} has a number that isn't one" ),
		};

		static string Text( JsonNode node, string what ) => node switch
		{
			JsonObject o => new string( List( o, "chars", what ).Select( x => x is JsonValue v && v.TryGetValue<int>( out int c ) ? (char)c : throw new ScriptStateException( $"{what} has a character that isn't one" ) ).ToArray() ),
			JsonValue v when v.TryGetValue<string>( out var text ) => text,
			_ => throw new ScriptStateException( $"{what} isn't text" ),
		};

		ScriptEntity Entity( JsonNode node, string what )
		{
			if ( node is not JsonObject o )
				throw new ScriptStateException( $"{what} isn't an entity" );
			if ( o["removed"] is not null )
			{
				int at = Get<int>( o, "removed", what );
				return at >= 0 && at < removed.Length ? removed[at] : throw new ScriptStateException( $"{what} is removed entity {at}, which isn't in the list" );
			}
			int number = Get<int>( o, "entity", what );
			return names.FindEntity( number ) ?? throw new ScriptStateException( $"{what} is entity {number}, which isn't there" );
		}

		static T Get<T>( JsonObject from, string key, string what ) => from[key] is JsonValue v && v.TryGetValue<T>( out var value ) ? value
			: throw new ScriptStateException( from[key] is null ? $"{what} has no \"{key}\"" : $"{what}'s \"{key}\" can't be read" );

		static JsonArray List( JsonObject from, string key, string what ) => from[key] as JsonArray ?? throw new ScriptStateException( $"{what} has no list \"{key}\"" );

		static JsonObject Object( JsonObject from, string key, string what ) => from[key] as JsonObject ?? throw new ScriptStateException( $"{what} has no \"{key}\"" );
	}
}
