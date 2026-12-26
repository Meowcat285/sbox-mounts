namespace IdTech4.Scripting;

/// <summary>
/// The events that need nothing from the world: threads and waiting, time, printing, maths and strings. Everything
/// else is the host's.
/// </summary>
public sealed partial class ScriptRuntime
{
	readonly Random random = new();

	void AddBuiltinNatives()
	{
		// Threads and time. sys.wait( 0 ) never returns (checked in the game), which ScriptThread.WaitFor keeps.
		SetSystemNative( "wait", static ( ref ScriptCall c ) => c.Thread.WaitFor( c.Float( 0 ) ) );
		SetSystemNative( "waitFrame", static ( ref ScriptCall c ) => c.Thread.WaitFrame() );
		SetSystemNative( "waitFor", static ( ref ScriptCall c ) =>
		{
			// None, or a removed one: "Entity not found for event 'waitFor'. Terminating thread." in dhewm3.
			if ( c.Entity( 0 ) is not { } entity )
			{
				c.Runtime.Fail( c.Thread, "Entity not found for event 'waitFor'. Terminating thread." );
				return;
			}
			if ( entity.Handler?.StartWaiting() == true )
				c.Thread.WaitUntilIdle( entity );
		} );
		SetSystemNative( "waitForThread", static ( ref ScriptCall c ) =>
		{
			int number = (int)c.Float( 0 );
			if ( c.Runtime.FindThread( number ) is { IsDone: false } )
				c.Thread.WaitForThread( number );
		} );
		SetSystemNative( "terminate", static ( ref ScriptCall c ) => c.Runtime.Kill( c.Runtime.FindThread( (int)c.Float( 0 ) ) ) );
		SetSystemNative( "killthread", static ( ref ScriptCall c ) => c.Runtime.Kill( c.String( 0 ) ) );
		SetSystemNative( "threadname", static ( ref ScriptCall c ) => c.Thread.Name = c.String( 0 ) );
		SetSystemNative( "pause", static ( ref ScriptCall c ) => c.Thread.WaitFor( 0 ) );
		// idThread's getTime (base gamex86.dll 0x10141a70): the game time in ms times 0.001f, rounded to a float; not the nearest
		// float to ms / 1000. The pistol's next_attack (getTime + 0.4) at 4816 ms is 5.2160006, which 5216 ms (5.216) doesn't
		// reach, so it fired a frame later than "4.816 + 0.4" would have it (dhewm3 weapon trace: tic 313, not 312).
		SetSystemNative( "getTime", static ( ref ScriptCall c ) => c.Return( (float)(c.Runtime.TimeMs * (double)0.001f) ) );
		// A little more than any frame, whose length goes between 16 and 17 ms here and is always the same in the game: its only
		// use (monster_base_lost_combat) is to tell whether no more than one frame has gone by.
		SetSystemNative( "getFrameTime", static ( ref ScriptCall c ) => c.Return( (float)(c.Runtime.FrameTime + 0.0008) ) );
		SetSystemNative( "getTicsPerSecond", static ( ref ScriptCall c ) => c.Return( (float)Math.Round( 1.0 / c.Runtime.FrameTime ) ) );

		// Every entity can make the calling thread wait too.
		SetEntityNative( "wait", static ( ref ScriptCall c ) => c.Thread.WaitFor( c.Float( 0 ) ) );
		SetEntityNative( "waitFrame", static ( ref ScriptCall c ) => c.Thread.WaitFrame() );
		SetEntityNative( "getName", static ( ref ScriptCall c ) => c.Return( c.Target.Name ) );
		// idEntity's hasFunction (base gamex86.dll 0x1001ce70): whether its script object has a method of that name.
		SetEntityNative( "hasFunction", static ( ref ScriptCall c ) => c.Return( c.Target.ObjectType?.FindMethod( c.String( 0 ) ) is not null ) );
		// callFunction (0x1001cea0): the method of its script object, run in the calling thread; one it hasn't got is a fatal
		// error in the game ("Unknown function '%s' in '%s'"), which here ends the thread. Only methods: the game looks the
		// name up in the object alone. dhewm3: a method with parameters is a fatal error too ("Function
		// 'witharg' has the wrong number of parameters for 'callFunction'"), so it's entered with none; what it returns is
		// dropped (no change to the caller's variables after 2000 calls of one that returns a float); one that waits makes the
		// caller wait and carry on after it, in the same thread ("waiter after 0.116", then "CF after waiter 0.116").
		SetEntityNative( "callFunction", static ( ref ScriptCall c ) =>
		{
			if ( c.Target.ObjectType?.FindMethod( c.String( 0 ) ) is not { } method )
				c.Runtime.Fail( c.Thread, $"Unknown function '{c.String( 0 )}' in '{c.Target.ObjectType?.Name ?? ""}'" );
			else if ( method.Parameters.Length != 0 )
				c.Runtime.Fail( c.Thread, $"Function '{c.String( 0 )}' has the wrong number of parameters for 'callFunction'" );
			else
				c.CallInThread( method, c.Target );
		} );

		// Printing.
		SetSystemNative( "print", static ( ref ScriptCall c ) => c.Runtime.Print( c.Thread, c.String( 0 ), false ) );
		SetSystemNative( "println", static ( ref ScriptCall c ) => c.Runtime.Print( c.Thread, c.String( 0 ), true ) );
		SetSystemNative( "say", static ( ref ScriptCall c ) => c.Runtime.Print( c.Thread, c.String( 0 ), true ) );

		// Signals (idThread's event table, base gamex86.dll 0x101e8a48). onSignal (0x10141240): a null entity, a signal
		// outside 0 to 9 and a function that doesn't exist are script errors, in that order (the last checked with a probe:
		// "Function 'x' not found"); the calling thread is the one that will run the function (see Signal).
		SetSystemNative( "onSignal", static ( ref ScriptCall c ) =>
		{
			int signal = (int)c.Float( 0 );
			var entity = c.Entity( 1 );
			if ( entity is null )
			{
				c.Runtime.Fail( c.Thread, "Entity not found" );
				return;
			}
			if ( signal is < 0 or >= ScriptEntity.SignalCount )
			{
				c.Runtime.Fail( c.Thread, "Signal out of range" );
				return;
			}
			if ( c.Runtime.Program.FindFunction( c.String( 2 ) ) is not { } function )
			{
				c.Runtime.Fail( c.Thread, $"Function '{c.String( 2 )}' not found" );
				return;
			}
			if ( !entity.SetSignal( signal, c.Thread.Number, function ) )
				c.Runtime.Fail( c.Thread, "Exceeded maximum number of signals per object" );
		} );
		// 0x101412b0: the same checks for the entity and the signal.
		SetSystemNative( "clearSignalThread", static ( ref ScriptCall c ) =>
		{
			int signal = (int)c.Float( 0 );
			var entity = c.Entity( 1 );
			if ( entity is null )
			{
				c.Runtime.Fail( c.Thread, "Entity not found" );
				return;
			}
			if ( signal is < 0 or >= ScriptEntity.SignalCount )
			{
				c.Runtime.Fail( c.Thread, "Signal out of range" );
				return;
			}
			entity.ClearSignalThread( signal, c.Thread.Number );
		} );

		// The keys for the calling thread's next spawn (see ScriptThread.SpawnArgs): setSpawnArg (0x10141210) is idDict::Set;
		// SpawnString / SpawnFloat / SpawnVector (0x10141aa0, 0x10141ae0, 0x10141b30) read them back, with a default.
		SetSystemNative( "setSpawnArg", static ( ref ScriptCall c ) => c.Thread.SpawnArgs[c.String( 0 )] = c.String( 1 ) );
		SetSystemNative( "SpawnString", static ( ref ScriptCall c ) => c.Return( c.Thread.SpawnArgs.GetValueOrDefault( c.String( 0 ) ) ?? c.String( 1 ) ) );
		SetSystemNative( "SpawnFloat", static ( ref ScriptCall c ) =>
			c.Return( c.Thread.SpawnArgs.TryGetValue( c.String( 0 ), out var text ) ? LeadingFloat( text ) : c.Float( 1 ) ) );
		SetSystemNative( "SpawnVector", static ( ref ScriptCall c ) =>
		{
			if ( !c.Thread.SpawnArgs.TryGetValue( c.String( 0 ), out var text ) )
			{
				c.Return( c.Vector( 1 ) );
				return;
			}
			var parts = text.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			c.Return( new Vector3( parts.Length > 0 ? LeadingFloat( parts[0] ) : 0, parts.Length > 1 ? LeadingFloat( parts[1] ) : 0, parts.Length > 2 ? LeadingFloat( parts[2] ) : 0 ) );
		} );
		SetSystemNative( "warning", static ( ref ScriptCall c ) => c.Runtime.Warn( c.Thread, c.String( 0 ) ) );
		SetSystemNative( "error", static ( ref ScriptCall c ) =>
		{
			c.Runtime.Warn( c.Thread, c.String( 0 ) );
			c.Runtime.Kill( c.Thread );
		} );
		SetSystemNative( "assert", static ( ref ScriptCall c ) =>
		{
			if ( c.Float( 0 ) == 0 )
				c.Runtime.Warn( c.Thread, "assertion failed" );
		} );

		SetSystemNative( "getEntity", static ( ref ScriptCall c ) => c.Return( c.Runtime.Host.FindEntity( c.String( 0 ), c.Thread ) ) );
		SetSystemNative( "isClient", static ( ref ScriptCall c ) => c.Return( 0f ) );
		SetSystemNative( "isMultiplayer", static ( ref ScriptCall c ) => c.Return( 0f ) );
		SetSystemNative( "getcvar", static ( ref ScriptCall c ) => c.Return( "" ) );
		SetSystemNative( "setcvar", static ( ref ScriptCall c ) => { } );
		SetSystemNative( "cacheSoundShader", static ( ref ScriptCall c ) => { } );
		SetSystemNative( "debugLine", static ( ref ScriptCall c ) => { } );
		SetSystemNative( "debugArrow", static ( ref ScriptCall c ) => { } );
		SetSystemNative( "debugCircle", static ( ref ScriptCall c ) => { } );
		SetSystemNative( "debugBounds", static ( ref ScriptCall c ) => { } );
		SetSystemNative( "drawText", static ( ref ScriptCall c ) => { } );

		// Maths. Angles are pitch, yaw, roll in degrees, with x forward, y left and z up.
		SetSystemNative( "random", static ( ref ScriptCall c ) => c.Return( (float)(c.Runtime.random.NextDouble() * c.Float( 0 )) ) );
		SetSystemNative( "randomInt", static ( ref ScriptCall c ) => c.Return( (float)c.Runtime.random.Next( Math.Max( (int)c.Float( 0 ), 1 ) ) ) );
		SetSystemNative( "sin", static ( ref ScriptCall c ) => c.Return( MathF.Sin( c.Float( 0 ) * MathF.PI / 180 ) ) );
		SetSystemNative( "cos", static ( ref ScriptCall c ) => c.Return( MathF.Cos( c.Float( 0 ) * MathF.PI / 180 ) ) );
		SetSystemNative( "asin", static ( ref ScriptCall c ) => c.Return( MathF.Asin( c.Float( 0 ) ) * 180 / MathF.PI ) );
		SetSystemNative( "acos", static ( ref ScriptCall c ) => c.Return( MathF.Acos( c.Float( 0 ) ) * 180 / MathF.PI ) );
		SetSystemNative( "sqrt", static ( ref ScriptCall c ) => c.Return( MathF.Sqrt( c.Float( 0 ) ) ) );
		SetSystemNative( "vecLength", static ( ref ScriptCall c ) => c.Return( c.Vector( 0 ).Length ) );
		SetSystemNative( "vecNormalize", static ( ref ScriptCall c ) => c.Return( c.Vector( 0 ).Normal ) );
		SetSystemNative( "DotProduct", static ( ref ScriptCall c ) => c.Return( Vector3.Dot( c.Vector( 0 ), c.Vector( 1 ) ) ) );
		SetSystemNative( "CrossProduct", static ( ref ScriptCall c ) => c.Return( Vector3.Cross( c.Vector( 0 ), c.Vector( 1 ) ) ) );
		SetSystemNative( "VecToAngles", static ( ref ScriptCall c ) => c.Return( VectorToAngles( c.Vector( 0 ) ) ) );
		SetSystemNative( "angToForward", static ( ref ScriptCall c ) => c.Return( AngleVectors( c.Vector( 0 ) ).Forward ) );
		SetSystemNative( "angToRight", static ( ref ScriptCall c ) => c.Return( AngleVectors( c.Vector( 0 ) ).Right ) );
		SetSystemNative( "angToUp", static ( ref ScriptCall c ) => c.Return( AngleVectors( c.Vector( 0 ) ).Up ) );
		// RoE's (d3xp 0x1015cc60).
		SetSystemNative( "rotateVector", static ( ref ScriptCall c ) =>
		{
			var (vector, (forward, right, up)) = (c.Vector( 0 ), AngleVectors( c.Vector( 1 ) ));
			c.Return( forward * vector.x - right * vector.y + up * vector.z );
		} );
		SetSystemNative( "VecToOrthoBasisAngles", static ( ref ScriptCall c ) => c.Return( AnglesWithUp( c.Vector( 0 ) ) ) );

		// Strings. Counts are clamped to the string.
		SetSystemNative( "strLength", static ( ref ScriptCall c ) => c.Return( (float)c.String( 0 ).Length ) );
		SetSystemNative( "strLeft", static ( ref ScriptCall c ) =>
		{
			var s = c.String( 0 );
			c.Return( s[..Math.Clamp( (int)c.Float( 1 ), 0, s.Length )] );
		} );
		SetSystemNative( "strRight", static ( ref ScriptCall c ) =>
		{
			var s = c.String( 0 );
			c.Return( s[(s.Length - Math.Clamp( (int)c.Float( 1 ), 0, s.Length ))..] );
		} );
		SetSystemNative( "strSkip", static ( ref ScriptCall c ) =>
		{
			var s = c.String( 0 );
			c.Return( s[Math.Clamp( (int)c.Float( 1 ), 0, s.Length )..] );
		} );
		SetSystemNative( "strMid", static ( ref ScriptCall c ) =>
		{
			var s = c.String( 0 );
			int start = Math.Clamp( (int)c.Float( 1 ), 0, s.Length );
			int count = Math.Clamp( (int)c.Float( 2 ), 0, s.Length - start );
			c.Return( s.Substring( start, count ) );
		} );
		SetSystemNative( "strToFloat", static ( ref ScriptCall c ) => c.Return( LeadingFloat( c.String( 0 ) ) ) );
	}

	/// <summary>
	/// <c>sys.strToFloat</c> reads the number a string starts with, as C's atof: dhewm3 gave
	/// "12abc" 12, " 12" 12, "-3.5x" -3.5, "1e" 1, "3.25.5" 3.25, "1,5" 1, "5-" 5, "0x10" 16, "inf" inf, "abc" 0,
	/// "  -  4" 0 and "" 0. Leading white space, a sign, then a decimal number with an exponent if one follows in full, a
	/// hexadecimal one after 0x, or inf/infinity/nan; nothing of that gives 0. Also atof of a key's value (SpawnFloat,
	/// SpawnVector).
	/// </summary>
	internal static float LeadingFloat( string text )
	{
		if ( string.IsNullOrEmpty( text ) )
			return 0;
		int i = 0;
		while ( i < text.Length && (text[i] == ' ' || text[i] is >= '\t' and <= '\r') )
			i++;
		bool negative = false;
		if ( i < text.Length && text[i] is '+' or '-' )
			negative = text[i++] == '-';
		var rest = text.AsSpan( i );
		double value;
		if ( rest.StartsWith( "inf", StringComparison.OrdinalIgnoreCase ) )
			value = double.PositiveInfinity;
		else if ( rest.StartsWith( "nan", StringComparison.OrdinalIgnoreCase ) )
			value = double.NaN;
		else if ( rest.Length > 2 && rest[0] == '0' && rest[1] is 'x' or 'X' && char.IsAsciiHexDigit( rest[2] ) )
		{
			static int Hex( char ch ) => ch <= '9' ? ch - '0' : (ch | 0x20) - 'a' + 10;
			value = 0;
			int j = 2;
			for ( ; j < rest.Length && char.IsAsciiHexDigit( rest[j] ); j++ )
				value = value * 16 + Hex( rest[j] );
			if ( j < rest.Length && rest[j] == '.' )
			{
				double scale = 1.0 / 16;
				for ( int k = j + 1; k < rest.Length && char.IsAsciiHexDigit( rest[k] ); k++, scale /= 16 )
					value += Hex( rest[k] ) * scale;
			}
		}
		else
		{
			int j = 0, digits = 0;
			while ( j < rest.Length && char.IsAsciiDigit( rest[j] ) ) { j++; digits++; }
			if ( j < rest.Length && rest[j] == '.' )
			{
				j++;
				while ( j < rest.Length && char.IsAsciiDigit( rest[j] ) ) { j++; digits++; }
			}
			if ( digits == 0 )
				return 0;
			// An exponent counts only with at least one digit after it ("1e" is 1).
			if ( j < rest.Length && rest[j] is 'e' or 'E' )
			{
				int k = j + 1;
				if ( k < rest.Length && rest[k] is '+' or '-' )
					k++;
				if ( k < rest.Length && char.IsAsciiDigit( rest[k] ) )
				{
					while ( k < rest.Length && char.IsAsciiDigit( rest[k] ) )
						k++;
					j = k;
				}
			}
			value = double.Parse( rest[..j], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture );
		}
		return (float)(negative ? -value : value);
	}

	/// <summary>A script's print, to the host and to a tracer.</summary>
	void Print( ScriptThread thread, string text, bool newline )
	{
		Host.Print( thread, text, newline );
		Tracer?.Printed( thread, text, newline );
	}

	/// <summary>The directions that angles face. Assumed to be the usual Quake convention; not checked in the game.</summary>
	public static (Vector3 Forward, Vector3 Right, Vector3 Up) AngleVectors( Vector3 angles )
	{
		float p = angles.x * MathF.PI / 180, y = angles.y * MathF.PI / 180, r = angles.z * MathF.PI / 180;
		float sp = MathF.Sin( p ), cp = MathF.Cos( p ), sy = MathF.Sin( y ), cy = MathF.Cos( y ), sr = MathF.Sin( r ), cr = MathF.Cos( r );
		var forward = new Vector3( cp * cy, cp * sy, -sp );
		var right = new Vector3( -sr * sp * cy + cr * sy, -sr * sp * sy - cr * cy, -sr * cp );
		var up = new Vector3( cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp );
		return (forward, right, up);
	}

	/// <summary>The angles that face along a vector, pitch down positive. Assumed; not checked in the game.</summary>
	public static Vector3 VectorToAngles( Vector3 v )
	{
		float yaw = 0, pitch;
		float forward = MathF.Sqrt( v.x * v.x + v.y * v.y );
		if ( v.x == 0 && v.y == 0 )
		{
			pitch = v.z > 0 ? 90 : 270;
		}
		else
		{
			yaw = MathF.Atan2( v.y, v.x ) * 180 / MathF.PI;
			if ( yaw < 0 ) yaw += 360;
			pitch = MathF.Atan2( v.z, forward ) * 180 / MathF.PI;
			if ( pitch < 0 ) pitch += 360;
		}
		return new Vector3( -pitch, yaw, 0 );
	}

	/// <summary>
	/// Resurrection of Evil's (d3xp 0x1015ca50, with three of dhewm3's results): the angles whose up is along a unit vector,
	/// and whose forward is level unless that's steep.
	/// </summary>
	public static Vector3 AnglesWithUp( Vector3 up )
	{
		Vector3 forward, left;
		if ( MathF.Abs( up.z ) > 0.7f )
		{
			float length = MathF.Sqrt( up.y * up.y + up.z * up.z );
			left = new Vector3( 0, up.z, -up.y ) / length;
			forward = new Vector3( length, -up.x * left.z, up.x * left.y );
		}
		else
		{
			float length = MathF.Sqrt( up.x * up.x + up.y * up.y );
			if ( length == 0 )
				return Vector3.Zero;
			forward = new Vector3( -up.y, up.x, 0 ) / length;
			left = new Vector3( -forward.y * up.z, forward.x * up.z, length );
		}
		return new Vector3( -MathF.Asin( Math.Clamp( forward.z, -1, 1 ) ), MathF.Atan2( forward.y, forward.x ), MathF.Atan2( left.z, up.z ) ) * (180 / MathF.PI);
	}
}
