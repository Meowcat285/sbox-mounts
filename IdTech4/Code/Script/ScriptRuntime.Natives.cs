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
			var entity = c.Entity( 0 );
			if ( entity?.Handler?.StartWaiting() == true )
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
		SetSystemNative( "getTime", static ( ref ScriptCall c ) => c.Return( (float)c.Runtime.Time ) );
		SetSystemNative( "getFrameTime", static ( ref ScriptCall c ) => c.Return( (float)c.Runtime.FrameTime ) );
		SetSystemNative( "getTicsPerSecond", static ( ref ScriptCall c ) => c.Return( (float)Math.Round( 1.0 / c.Runtime.FrameTime ) ) );

		// Every entity can make the calling thread wait too.
		SetEntityNative( "wait", static ( ref ScriptCall c ) => c.Thread.WaitFor( c.Float( 0 ) ) );
		SetEntityNative( "waitFrame", static ( ref ScriptCall c ) => c.Thread.WaitFrame() );
		SetEntityNative( "getName", static ( ref ScriptCall c ) => c.Return( c.Target.Name ) );
		SetEntityNative( "hasFunction", static ( ref ScriptCall c ) => c.Return( c.Target.ObjectType?.FindMethod( c.String( 0 ) ) is not null ) );
		SetEntityNative( "callFunction", static ( ref ScriptCall c ) =>
		{
			if ( c.Target.ObjectType?.FindMethod( c.String( 0 ) ) is { } method )
				c.CallInThread( method, c.Target );
			else if ( c.Runtime.Program.FindFunction( c.String( 0 ) ) is { Parameters.Length: 0 } function )
				c.CallInThread( function, null );
		} );

		// Printing.
		SetSystemNative( "print", static ( ref ScriptCall c ) => c.Runtime.Host.Print( c.Thread, c.String( 0 ), false ) );
		SetSystemNative( "println", static ( ref ScriptCall c ) => c.Runtime.Host.Print( c.Thread, c.String( 0 ), true ) );
		SetSystemNative( "say", static ( ref ScriptCall c ) => c.Runtime.Host.Print( c.Thread, c.String( 0 ), true ) );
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
		SetSystemNative( "strToFloat", static ( ref ScriptCall c ) =>
		{
			float.TryParse( c.String( 0 ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value );
			c.Return( value );
		} );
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
}
