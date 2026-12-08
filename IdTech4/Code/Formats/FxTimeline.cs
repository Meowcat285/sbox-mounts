using System.Globalization;
using System.Text;

namespace IdTech4.Formats;

/// <summary>
/// Writes an fx's timeline in the schema of the <c>doom3-fx-trace</c> skill (dhewm3's <c>record fx samples</c>):
/// <c>fx_start</c>, <c>fx_action</c> (start, end, free), <c>fx_stop</c> and an <c>fx</c> sample each frame, one JSON object a
/// line. It sits between an <see cref="FxRun"/> and the world it drives (<see cref="Inner"/>), keeping what each slot made as
/// the game's renderLight/renderEntity would hold it. For comparing with dhewm3; nothing in play needs it.
/// </summary>
public sealed class FxTimeline : IFxWorld
{
	public IFxWorld Inner { get; init; }
	public TextWriter Writer { get; init; }
	public string EntityName { get; init; }
	public FxDecl Decl { get; init; }

	/// <summary>The fx entity's origin and axes (forward, left, up) now.</summary>
	public Func<(Vector3 Origin, Vector3 Forward, Vector3 Left, Vector3 Up)> Place { get; init; }

	/// <summary>What it's bound to, or null.</summary>
	public Func<string> BoundTo { get; init; }

	/// <summary>The current tic and trace milliseconds the records are stamped with.</summary>
	public int Tic { get; set; }
	public int Ms { get; set; }

	/// <summary>The game time of the current frame.</summary>
	public int GameMs { get; set; }

	public FxRun Run { get; set; }

	sealed class Slot
	{
		public bool HasLight, HasModel;
		public Vector3 LightOrigin, LightColor;
		public float LightRadius;
		public string LightShader;
		public int LightDef, ModelDef;
		public Vector3 ModelOrigin, MF, ML, MU;
		public string Model;
		public float[] ModelParms = new float[12];
	}

	Slot[] slots;
	int nextDef = 1;

	Slot SlotOf( int i )
	{
		slots ??= Enumerable.Range( 0, Decl.Actions.Count ).Select( _ => new Slot() ).ToArray();
		return slots[i];
	}

	// ---- IFxWorld

	public void MakeLight( int slot, FxAction action, int timeMs )
	{
		var s = SlotOf( slot );
		var p = Place();
		s.HasLight = true;
		s.LightOrigin = p.Origin + action.Offset;
		s.LightColor = action.LightColor;
		s.LightRadius = action.LightRadius;
		s.LightShader = action.Data;
		s.LightDef = nextDef++;
		Inner?.MakeLight( slot, action, timeMs );
	}

	public void MakeModel( int slot, FxAction action, int timeMs )
	{
		var s = SlotOf( slot );
		var p = Place();
		s.HasModel = true;
		s.ModelOrigin = p.Origin + action.Offset;
		(s.MF, s.ML, s.MU) = action.ExplicitAxis ? (action.AxisForward, action.AxisLeft, action.AxisUp) : (p.Forward, p.Left, p.Up);
		s.Model = action.Data;
		s.ModelParms = new float[12];
		s.ModelParms[0] = s.ModelParms[1] = s.ModelParms[2] = s.ModelParms[3] = 1;
		s.ModelParms[4] = -timeMs * 0.001f;
		s.ModelDef = nextDef++;
		Inner?.MakeModel( slot, action, timeMs );
	}

	public void PlaceModel( int slot, FxAction action )
	{
		var s = SlotOf( slot );
		var p = Place();
		s.ModelOrigin = p.Origin + action.Offset;
		(s.MF, s.ML, s.MU) = action.ExplicitAxis ? (action.AxisForward, action.AxisLeft, action.AxisUp) : (p.Forward, p.Left, p.Up);
		Inner?.PlaceModel( slot, action );
	}

	public void SetLightColor( int slot, Vector3 color )
	{
		SlotOf( slot ).LightColor = color;
		Inner?.SetLightColor( slot, color );
	}

	public void SetModelColor( int slot, float value )
	{
		var s = SlotOf( slot );
		s.ModelParms[0] = s.ModelParms[1] = s.ModelParms[2] = value;
		Inner?.SetModelColor( slot, value );
	}

	public void ModelsCastNoShadows() => Inner?.ModelsCastNoShadows();

	public void OneShot( int index, FxAction action, bool stale ) => Inner?.OneShot( index, action, stale );

	public void FreeLight( int slot )
	{
		SlotOf( slot ).HasLight = false;
		Inner?.FreeLight( slot );
	}

	public void FreeModel( int slot )
	{
		SlotOf( slot ).HasModel = false;
		Inner?.FreeModel( slot );
	}

	public void ActionEvent( int index, FxAction action, FxEvent kind, int ageMs )
	{
		Inner?.ActionEvent( index, action, kind, ageMs );
		var b = Begin( "fx_action" );
		Field( b, "entity", EntityName );
		Field( b, "fx", Decl.Name );
		Field( b, "event", kind switch { FxEvent.Start => "start", FxEvent.End => "end", _ => "free" } );
		Field( b, "action", index );
		Field( b, "name", action.Name );
		Field( b, "type", TypeName( action.Type ) );
		Field( b, "fx_age_ms", ageMs );
		Field( b, "bound_to", BoundTo?.Invoke() );
		Field( b, "fx_origin", Place().Origin );
		if ( kind == FxEvent.Start )
		{
			b.Append( ",\"params\":" );
			Params( b, index, action );
			int slot = action.HasSibling ? action.Sibling : index;
			var s = SlotOf( slot );
			if ( action.Type is FxActionType.Light or FxActionType.AttachLight && s.HasLight )
			{
				Field( b, "light_origin", s.LightOrigin );
				Field( b, "light_color", s.LightColor );
				Field( b, "light_radius", s.LightRadius );
				Field( b, "light_shader", s.LightShader );
			}
			else if ( action.Type is FxActionType.Model or FxActionType.Particle or FxActionType.AttachEntity && s.HasModel )
			{
				Field( b, "model_origin", s.ModelOrigin );
				Field( b, "model_axis", s.MF, s.ML, s.MU );
				Field( b, "model", s.Model );
				Field( b, "model_shader_parms", s.ModelParms );
			}
		}
		End( b );
	}

	// ---- Records outside the actions

	public void WriteStart( int startedMs )
	{
		var p = Place();
		var b = Begin( "fx_start" );
		Field( b, "entity", EntityName );
		Field( b, "fx", Decl.Name );
		Field( b, "started_ms", startedMs );
		Field( b, "bound_to", BoundTo?.Invoke() );
		Field( b, "joint", Decl.Joint );
		Field( b, "origin", p.Origin );
		Field( b, "axis", p.Forward, p.Left, p.Up );
		Field( b, "duration_ms", Decl.DurationMs );
		Field( b, "thinker", (string)null );
		b.Append( ",\"actions\":[" );
		for ( int i = 0; i < Decl.Actions.Count; i++ )
		{
			if ( i > 0 )
				b.Append( ',' );
			Params( b, i, Decl.Actions[i] );
		}
		b.Append( ']' );
		End( b );
	}

	public void WriteStop( int startedMs )
	{
		var b = Begin( "fx_stop" );
		Field( b, "entity", EntityName );
		Field( b, "fx", Decl.Name );
		Field( b, "started_ms", startedMs );
		End( b );
	}

	/// <summary>The <c>fx</c> sample of this frame (after its Run).</summary>
	/// <param name="setUp">Whether the entity is set up (the game's started ≥ 0: Setup sets it to 0, Start to the time); dhewm3 samples it from then.</param>
	public void WriteSample( bool setUp )
	{
		if ( Run is null || !setUp && Run.Started < 0 )
			return;
		int started = Math.Max( Run.Started, 0 );
		var p = Place();
		var b = Begin( "fx" );
		Field( b, "entity", EntityName );
		Field( b, "fx", Decl.Name );
		Field( b, "started_ms", started );
		Field( b, "age_ms", GameMs - started );
		Field( b, "bound_to", BoundTo?.Invoke() );
		Field( b, "origin", p.Origin );
		Field( b, "axis", p.Forward, p.Left, p.Up );
		b.Append( ",\"actions\":[" );
		for ( int i = 0; i < Decl.Actions.Count; i++ )
		{
			var a = Decl.Actions[i];
			if ( i > 0 )
				b.Append( ',' );
			b.Append( '{' );
			Num( b, "action", i, first: true );
			Field( b, "name", a.Name );
			Field( b, "type", TypeName( a.Type ) );
			Field( b, "running", Run.IsRunning( i, GameMs ) );
			var s = SlotOf( i );
			if ( s.HasLight )
			{
				Field( b, "light_origin", s.LightOrigin );
				Field( b, "light_color", s.LightColor );
				Field( b, "light_radius", s.LightRadius );
				Field( b, "light_def", s.LightDef );
			}
			if ( s.HasModel )
			{
				Field( b, "model_origin", s.ModelOrigin );
				Field( b, "model_shader_parms", s.ModelParms );
				Field( b, "model_def", s.ModelDef );
			}
			b.Append( '}' );
		}
		b.Append( ']' );
		End( b );
	}

	void Params( StringBuilder b, int index, FxAction a )
	{
		b.Append( '{' );
		Num( b, "action", index, first: true );
		Field( b, "name", a.Name );
		Field( b, "type", TypeName( a.Type ) );
		Field( b, "data", a.Data );
		Field( b, "delay", a.Delay );
		Field( b, "duration", a.Duration );
		Field( b, "restart", a.Restart );
		if ( a.Random1 != 0 || a.Random2 != 0 )
		{
			Field( b, "random1", a.Random1 );
			Field( b, "random2", a.Random2 );
		}
		if ( a.FadeIn != 0 )
			Field( b, "fade_in", a.FadeIn );
		if ( a.FadeOut != 0 )
			Field( b, "fade_out", a.FadeOut );
		if ( a.HasSibling )
			Field( b, "sibling", a.Sibling );
		Field( b, "fire", a.Fire );
		Field( b, "offset", a.Offset );
		if ( a.ExplicitAxis )
			Field( b, "axis", a.AxisForward, a.AxisLeft, a.AxisUp );
		switch ( a.Type )
		{
			case FxActionType.Light or FxActionType.AttachLight:
				Field( b, "light_color", a.LightColor );
				Field( b, "light_radius", a.LightRadius );
				Field( b, "noshadows", a.NoShadows );
				break;
			case FxActionType.Model or FxActionType.Particle:
				Field( b, "track_origin", a.TrackOrigin );
				break;
			case FxActionType.Shake:
				Field( b, "shake_time", a.ShakeTime );
				Field( b, "shake_amplitude", a.ShakeAmplitude );
				Field( b, "shake_distance", a.ShakeDistance );
				Field( b, "shake_impulse", a.ShakeImpulse );
				Field( b, "shake_falloff", a.ShakeFalloff );
				Field( b, "shake_ignore_master", a.ShakeIgnoreMaster );
				break;
			case FxActionType.Decal:
				Field( b, "size", a.Size );
				Field( b, "rotate", a.Rotate );
				break;
		}
		b.Append( '}' );
	}

	public static string TypeName( FxActionType type ) => type switch
	{
		FxActionType.Light => "light",
		FxActionType.Particle => "particle",
		FxActionType.Decal => "decal",
		FxActionType.Model => "model",
		FxActionType.Sound => "sound",
		FxActionType.Shake => "shake",
		FxActionType.AttachLight => "attachlight",
		FxActionType.AttachEntity => "attachentity",
		FxActionType.Launch => "launch",
		FxActionType.Shockwave => "shockwave",
		_ => "none",
	};

	// ---- JSON

	StringBuilder Begin( string type )
	{
		var b = new StringBuilder( 256 );
		b.Append( "{\"tic\":" ).Append( Tic ).Append( ",\"ms\":" ).Append( Ms ).Append( ",\"type\":\"" ).Append( type ).Append( '"' );
		return b;
	}

	void End( StringBuilder b )
	{
		b.Append( '}' );
		Writer?.WriteLine( b.ToString() );
	}

	static void Key( StringBuilder b, string key, bool first = false )
	{
		if ( !first )
			b.Append( ',' );
		b.Append( '"' ).Append( key ).Append( "\":" );
	}

	static void Num( StringBuilder b, string key, int value, bool first = false )
	{
		Key( b, key, first );
		b.Append( value );
	}

	static void Field( StringBuilder b, string key, int value ) => Num( b, key, value );

	static void Field( StringBuilder b, string key, float value )
	{
		Key( b, key );
		b.Append( Number( value ) );
	}

	static void Field( StringBuilder b, string key, bool value )
	{
		Key( b, key );
		b.Append( value ? "true" : "false" );
	}

	static void Field( StringBuilder b, string key, string value )
	{
		Key( b, key );
		if ( value is null )
			b.Append( "null" );
		else
			b.Append( '"' ).Append( value.Replace( "\\", "\\\\" ).Replace( "\"", "\\\"" ) ).Append( '"' );
	}

	static void Field( StringBuilder b, string key, Vector3 v )
	{
		Key( b, key );
		Vec( b, v );
	}

	static void Field( StringBuilder b, string key, Vector3 a, Vector3 c, Vector3 d )
	{
		Key( b, key );
		b.Append( '[' );
		Vec( b, a );
		b.Append( ',' );
		Vec( b, c );
		b.Append( ',' );
		Vec( b, d );
		b.Append( ']' );
	}

	static void Field( StringBuilder b, string key, float[] values )
	{
		Key( b, key );
		b.Append( '[' );
		for ( int i = 0; i < values.Length; i++ )
		{
			if ( i > 0 )
				b.Append( ',' );
			b.Append( Number( values[i] ) );
		}
		b.Append( ']' );
	}

	static void Vec( StringBuilder b, Vector3 v ) => b.Append( '[' ).Append( Number( v.x ) ).Append( ',' ).Append( Number( v.y ) ).Append( ',' ).Append( Number( v.z ) ).Append( ']' );

	/// <summary>Up to 4 decimals, trailing zeros dropped, as the skill's records are.</summary>
	public static string Number( float value )
	{
		double rounded = Math.Round( (double)value, 4, MidpointRounding.AwayFromZero );
		if ( rounded == 0 )
			rounded = 0;
		return rounded.ToString( "0.####", CultureInfo.InvariantCulture );
	}
}
