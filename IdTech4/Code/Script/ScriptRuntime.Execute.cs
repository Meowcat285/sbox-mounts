namespace IdTech4.Scripting;

public sealed partial class ScriptRuntime
{
	sealed class ScriptRuntimeError( string message ) : Exception( message );

	/// <summary>An exception other than a script error that an event's native (or its handler) threw, with the event's name.</summary>
	sealed class NativeFailure : Exception
	{
		public string EventName { get; }

		public NativeFailure( string eventName, Exception inner ) : base( $"{eventName} failed: {inner.Message}", inner ) => EventName = eventName;
	}

	/// <summary>A thread is ended by an exception that isn't a script error: warned once per event (or once for the VM itself).</summary>
	void ReportFailure( ScriptThread thread, string eventName, Exception ex )
	{
		FailedThreads++;
		if ( reportedFailures.Add( eventName ?? "" ) )
			Warn( thread, eventName is null ? $"the script VM failed, thread ended: {ex}" : $"event {eventName} failed, thread ended (reported once per event): {ex}" );
	}

	Action<string> warnCurrent;

	void Enter( ScriptThread thread, ScriptFunction function, ScriptEntity self, int below )
	{
		if ( !function.IsDefined )
			throw new ScriptRuntimeError( $"function {function.Name} was not defined" );
		if ( thread.depth >= CallDepthLimit )
			throw new ScriptRuntimeError( "call stack overflow" );
		if ( thread.depth == thread.frames.Length )
			Array.Resize( ref thread.frames, thread.frames.Length * 2 );

		int parameters = function.Parameters.Length;
		int locals = function.Locals.Count;
		int start = thread.sp - parameters;
		thread.Reserve( locals - parameters + 16 );
		for ( int i = parameters; i < locals; i++ )
			thread.stack[start + i] = default;
		thread.sp = start + locals;
		thread.frames[thread.depth++] = new ScriptThread.Frame { Function = function, Pc = 0, Base = start, Below = below, Self = self };
	}

	/// <summary>Run a thread until it waits or ends.</summary>
	ScriptValue Execute( ScriptThread thread, bool keepResult = false )
	{
		var previous = Current;
		bool wasExecuting = thread.executing;
		Current = thread;
		thread.executing = true;
		thread.lastRunFrame = Frame;
		thread.Wait = ScriptWait.None;
		warnCurrent ??= message => Warn( Current, message );
		ScriptValue result = default;
		int budget = InstructionLimit;
		// Changes if an event this run calls gives the thread a new function (see SetFunction); the run then stops.
		int restarts = thread.restarts;

		executeNesting++;
		executingThreads.Add( thread );
		try
		{
			// Runs nest when a thread starts another (the thread statement runs it at once) or an event runs a script (a signal,
			// a trigger's call, a weapon's OwnerDied): `void f() { thread f(); }` nests without end. The game has no guard
			// there: dhewm3 (`review2\probes\m4thread`) died with no error after 33,900 nested threads. A stack overflow kills
			// s&box and can't be caught, so the run that goes too deep fails as a script error and the ones it nests in carry
			// on, with a fixed limit so every machine fails at the same place, and the engine's stack check behind it.
			if ( executeNesting > NestingLimit )
				throw new ScriptRuntimeError( $"threads nested too deep (more than {NestingLimit} runs inside one another)" );
			try
			{
				System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
			}
			// The one exception it throws (InsufficientExecutionStackException), which s&box's API list doesn't let code name.
			catch ( Exception )
			{
				throw new ScriptRuntimeError( "threads nested too deep (out of stack)" );
			}

			while ( thread.depth > 0 && !thread.IsDone )
			{
				ref var frame = ref thread.frames[thread.depth - 1];
				var instruction = frame.Function.Code[frame.Pc++];
				if ( --budget == 0 )
					throw new ScriptRuntimeError( "runaway loop error" );

				switch ( instruction.Op )
				{
					case ScriptOp.Constant:
						thread.Push( Program.Constants[instruction.A] );
						break;
					case ScriptOp.EntityByName:
						thread.Push( ScriptValue.FromEntity( Host.FindEntity( Program.Constants[instruction.A].String, thread ) ) );
						break;
					case ScriptOp.Self:
						thread.Push( ScriptValue.FromEntity( frame.Self ) );
						break;

					case ScriptOp.Local:
					{
						var value = thread.stack[frame.Base + instruction.A];
						thread.Push( instruction.B >= 0 ? ScriptValue.FromFloat( value[instruction.B] ) : value );
						break;
					}
					case ScriptOp.StoreLocal:
						Store( ref thread.stack[frame.Base + instruction.A], instruction.B, thread.stack[thread.sp - 1] );
						break;
					case ScriptOp.Global:
					{
						var value = Globals[instruction.A];
						thread.Push( instruction.B >= 0 ? ScriptValue.FromFloat( value[instruction.B] ) : value );
						break;
					}
					case ScriptOp.StoreGlobal:
						Store( ref Globals[instruction.A], instruction.B, thread.stack[thread.sp - 1] );
						break;
					case ScriptOp.Field:
					{
						var entity = thread.stack[thread.sp - 1].Entity;
						ScriptValue value = default;
						if ( entity is not null && instruction.A < entity.Fields.Length )
						{
							value = entity.Fields[instruction.A];
							if ( instruction.B >= 0 )
								value = ScriptValue.FromFloat( value[instruction.B] );
						}
						thread.stack[thread.sp - 1] = value;
						break;
					}
					case ScriptOp.StoreField:
					{
						var value = thread.stack[thread.sp - 1];
						var entity = thread.stack[thread.sp - 2].Entity;
						// Fields of nothing, or of an entity whose object hasn't got them, aren't stored anywhere.
						if ( entity is not null && instruction.A < entity.Fields.Length )
							Store( ref entity.Fields[instruction.A], instruction.B, value );
						thread.sp--;
						thread.stack[thread.sp - 1] = value;
						break;
					}

					case ScriptOp.Pop:
						thread.sp--;
						break;
					case ScriptOp.PopBelow:
						thread.stack[thread.sp - 2] = thread.stack[thread.sp - 1];
						thread.sp--;
						break;
					case ScriptOp.Dup:
						thread.Push( thread.stack[thread.sp - 1] );
						break;

					// A boolean is held as 0 or 1, so it turns into text as a float does.
					case ScriptOp.FloatToString:
					case ScriptOp.BoolToString:
						thread.stack[thread.sp - 1] = ScriptValue.FromString( ScriptValue.FormatFloat( thread.stack[thread.sp - 1].X ) );
						break;
					case ScriptOp.VectorToString:
					{
						var v = thread.stack[thread.sp - 1];
						thread.stack[thread.sp - 1] = ScriptValue.FromString( ScriptValue.FormatVector( v.X, v.Y, v.Z ) );
						break;
					}
					case ScriptOp.FloatToBool:
						thread.stack[thread.sp - 1] = ScriptValue.FromBool( thread.stack[thread.sp - 1].X != 0 );
						break;
					case ScriptOp.EntityToObject:
					{
						// An entity whose object isn't of the type becomes nothing (checked in the game).
						var type = (ScriptObjectType)Program.Constants[instruction.A].Ref;
						var entity = thread.stack[thread.sp - 1].Entity;
						if ( entity?.ObjectType is null || !entity.ObjectType.IsA( type ) )
							thread.stack[thread.sp - 1] = default;
						break;
					}

					case ScriptOp.AddF: case ScriptOp.AddV: case ScriptOp.AddS: case ScriptOp.SubF: case ScriptOp.SubV:
					case ScriptOp.MulF: case ScriptOp.MulV: case ScriptOp.MulFV: case ScriptOp.MulVF: case ScriptOp.DivF: case ScriptOp.DivVF:
					case ScriptOp.ModF: case ScriptOp.BitAnd: case ScriptOp.BitOr:
					case ScriptOp.EqF: case ScriptOp.EqV: case ScriptOp.EqS: case ScriptOp.EqE:
					case ScriptOp.NeF: case ScriptOp.NeV: case ScriptOp.NeS: case ScriptOp.NeE:
					case ScriptOp.Lt: case ScriptOp.Le: case ScriptOp.Gt: case ScriptOp.Ge: case ScriptOp.And: case ScriptOp.Or:
					{
						var value = ScriptMath.Binary( instruction.Op, thread.stack[thread.sp - 2], thread.stack[thread.sp - 1], instruction.A, instruction.B, warnCurrent );
						thread.sp--;
						thread.stack[thread.sp - 1] = value;
						break;
					}
					case ScriptOp.NotF: case ScriptOp.NotV: case ScriptOp.NotS: case ScriptOp.NotE:
					case ScriptOp.NegF: case ScriptOp.NegV: case ScriptOp.Complement: case ScriptOp.Int:
						thread.stack[thread.sp - 1] = ScriptMath.Unary( instruction.Op, thread.stack[thread.sp - 1] );
						break;

					case ScriptOp.Jump:
						frame.Pc = instruction.A;
						break;
					case ScriptOp.JumpIfFalse:
						if ( !ScriptMath.IsTrue( thread.stack[--thread.sp], instruction.B ) )
							frame.Pc = instruction.A;
						break;

					case ScriptOp.Call:
						Enter( thread, Program.Functions[instruction.A], null, 0 );
						break;
					case ScriptOp.CallSelf:
						Enter( thread, Program.Functions[instruction.A], frame.Self, 0 );
						break;
					case ScriptOp.CallMethod:
					{
						int count = instruction.B & 0xff;
						var method = Program.Functions[instruction.B >> 8];
						var entity = thread.stack[thread.sp - count - 1].Entity;
						var function = FindVirtual( entity, instruction.A );
						if ( function is null )
						{
							// A method called on nothing does nothing.
							thread.sp -= count + 1;
							if ( method.ReturnType != ScriptType.Void )
								thread.Push( ScriptValue.Default( method.ReturnType ) );
							break;
						}
						Enter( thread, function, entity, 1 );
						break;
					}
					case ScriptOp.Event:
					case ScriptOp.SysEvent:
					{
						bool system = instruction.Op == ScriptOp.SysEvent;
						int count = instruction.B;
						var e = Program.Events[instruction.A];
						int start = thread.sp - count;
						var target = system ? null : thread.stack[start - 1].Entity;
						var pending = new PendingCall();
						var value = CallEvent( thread, target, e, new ReadOnlySpan<ScriptValue>( thread.stack, start, count ), system, ref pending );
						if ( thread.restarts != restarts )
							return default;
						thread.sp = system ? start : start - 1;
						if ( e.ReturnType != ScriptType.Void )
							thread.Push( value );
						if ( pending.Function is not null )
						{
							Enter( thread, pending.Function, pending.Self, 0 );
							thread.frames[thread.depth - 1].DiscardResult = true;
						}
						break;
					}
					case ScriptOp.Thread:
					case ScriptOp.ThreadMethod:
					{
						bool method = instruction.Op == ScriptOp.ThreadMethod;
						int count = method ? instruction.B & 0xff : instruction.B;
						int start = thread.sp - count;
						ScriptEntity self = null;
						ScriptFunction function;
						if ( method )
						{
							self = thread.stack[start - 1].Entity;
							function = FindVirtual( self, instruction.A );
						}
						else
						{
							function = Program.Functions[instruction.A];
						}
						var arguments = new ReadOnlySpan<ScriptValue>( thread.stack, start, count ).ToArray();
						thread.sp = method ? start - 1 : start;
						if ( function is null )
						{
							thread.Push( ScriptValue.FromFloat( 0 ) );
							break;
						}
						var started = Create( function, self, arguments, function.Name, thread );
						Execute( started );
						if ( !started.IsDone )
							threads.Add( started );
						if ( thread.restarts != restarts )
							return default;
						thread.Push( ScriptValue.FromFloat( started.Number ) );
						break;
					}

					case ScriptOp.Return:
					case ScriptOp.ReturnValue:
					{
						bool hasValue = instruction.Op == ScriptOp.ReturnValue && !frame.DiscardResult;
						var value = hasValue ? thread.stack[thread.sp - 1] : default;
						thread.sp = frame.Base - frame.Below;
						thread.depth--;
						if ( thread.depth == 0 )
						{
							result = value;
							End( thread, killed: false );
						}
						else if ( hasValue )
						{
							thread.Push( value );
						}
						break;
					}

					default:
						throw new ScriptRuntimeError( $"bad instruction {instruction.Op}" );
				}

				// A signal it was waiting for was raised while it ran (see Redirect): it runs the signal's function instead.
				if ( thread.redirectFunction is { } redirect && !thread.IsDone )
				{
					var self = thread.redirectSelf;
					thread.redirectFunction = null;
					thread.redirectSelf = null;
					Restart( thread, redirect, self );
					restarts = thread.restarts;
					continue;
				}

				if ( thread.Wait != ScriptWait.None )
					break;
			}
		}
		catch ( ScriptRuntimeError error )
		{
			Warn( thread, error.Message );
			Kill( thread );
		}
		// Anything else is the mount's own failure, not the script's: the thread ends as a script error would end it, so its
		// state isn't left half-run (its pc moved on, its stack not unwound) and the threads after it still run this frame.
		catch ( NativeFailure failure )
		{
			ReportFailure( thread, failure.EventName, failure.InnerException );
			Kill( thread );
		}
		catch ( Exception ex )
		{
			ReportFailure( thread, null, ex );
			Kill( thread );
		}
		finally
		{
			executeNesting--;
			executingThreads.RemoveAt( executingThreads.Count - 1 );
			Current = previous;
			thread.executing = wasExecuting;
		}
		return keepResult ? result : default;
	}

	static void Store( ref ScriptValue slot, int component, in ScriptValue value )
	{
		if ( component >= 0 )
			slot.Set( component, value.X );
		else
			slot = value;
	}

	static ScriptFunction FindVirtual( ScriptEntity entity, int methodId )
	{
		var table = entity?.ObjectType?.VirtualTable;
		return table is not null && methodId < table.Length ? table[methodId] : null;
	}

	/// <summary>A function that an event asks to be run in the calling thread once it's returned.</summary>
	internal struct PendingCall
	{
		public ScriptFunction Function;
		public ScriptEntity Self;
	}

	/// <summary>Profiler scope for an event call (a native), per call; script functions it starts run under it.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeNative = new( "ScriptRuntime.CallEvent" );

	ScriptValue CallEvent( ScriptThread thread, ScriptEntity target, ScriptEvent e, ReadOnlySpan<ScriptValue> arguments, bool system, ref PendingCall pending )
	{
		using var profile = ScopeNative.Start();
		var call = new ScriptCall { Runtime = this, Thread = thread, Event = e, Target = target, Arguments = arguments };
		bool handled = false;
		try
		{
			if ( system )
			{
				if ( systemNatives[e.Index] is { } native )
				{
					native( ref call );
					handled = true;
				}
				else
				{
					handled = Host.TryCallSystem( ref call );
				}
			}
			else if ( target is not null && !target.IsRemoved )
			{
				handled = target.Handler?.TryCall( ref call ) ?? false;
				if ( !handled && entityNatives[e.Index] is { } native )
				{
					native( ref call );
					handled = true;
				}
			}
			else
			{
				// Events on nothing give nothing, without an error (checked in the game).
				handled = true;
			}
		}
		// Named here, where the event is known; the thread is ended in Execute. A script error, or one already named by a
		// nested call, goes through as it is.
		catch ( Exception ex ) when ( ex is not ScriptRuntimeError and not NativeFailure )
		{
			throw new NativeFailure( e.Name, ex );
		}

		var use = EventUse.GetValueOrDefault( e.Name );
		EventUse[e.Name] = (use.Calls + 1, use.Handled || handled && (system || target is not null));
		if ( !handled )
		{
			var key = (e.Name, system ? "sys" : target?.Handler?.Kind ?? "?");
			Unanswered[key] = Unanswered.GetValueOrDefault( key ) + 1;
			if ( reportedUnknown.Add( e.Name ) )
				Host.UnknownEvent( e, system );
		}

		if ( call.pendingFunction is not null )
		{
			pending.Function = call.pendingFunction;
			pending.Self = call.pendingSelf;
		}

		var value = call.returned ? call.result : ScriptValue.Default( e.ReturnType );
		Tracer?.EventCalled( thread, target, e, arguments, value, handled );
		return value;
	}
}
