namespace IdTech4.Formats;

/// <summary>
/// The kinds of an fx action, numbered as Doom3.exe's parser sets them (idDeclFX::ParseSingleFXAction, 0x4308a0): light 0
/// (also <c>uselight</c>), particle 1, decal 2, model 3 (also <c>useModel</c>), sound 4, shake 5, attachlight 6, attachentity 7,
/// launch 8, shockwave 9. An action with none of those keys stays -1.
/// </summary>
public enum FxActionType { None = -1, Light = 0, Particle = 1, Decal = 2, Model = 3, Sound = 4, Shake = 5, AttachLight = 6, AttachEntity = 7, Launch = 8, Shockwave = 9 }

/// <summary>
/// One action of an <c>fx</c> decl, with Doom3.exe's defaults (0x4308e8..0x430a50: every number 0, the strings
/// <c>"&lt;none&gt;"</c>, the axis the identity, type and sibling -1) and keys (0x430a70..0x4316c2). The game's field offsets
/// are in the remarks; gamex86.dll reads them in idEntityFx::Run (0x100306c0).
/// </summary>
public sealed class FxAction
{
	public const string NoName = "<none>";

	/// <summary>+0x00.</summary>
	public FxActionType Type = FxActionType.None;

	/// <summary>
	/// +0x04: the action whose light (<c>uselight</c>) or model (<c>useModel</c>) this one changes, -1 for none: the last
	/// earlier action with that name (the search keeps going after a match, 0x431090, 0x4312f3).
	/// </summary>
	public int Sibling = -1;

	/// <summary>+0x08: the material, model, sound shader, entityDef or (uselight, useModel) the sibling's name.</summary>
	public string Data = NoName;

	/// <summary>+0x28.</summary>
	public string Name = NoName;

	/// <summary>+0x48: the name of the actions whose delay goes to 0 while this one runs (see <see cref="FxRun"/>).</summary>
	public string Fire = NoName;

	/// <summary>+0x68, +0x6C, +0x70 (seconds; restart is only tested for being non-zero).</summary>
	public float Delay, Duration, Restart;

	/// <summary>+0x74: a decal's size.</summary>
	public float Size;

	/// <summary>+0x78, +0x7C (seconds).</summary>
	public float FadeIn, FadeOut;

	/// <summary>+0x80 .. +0x8C, +0xDE, +0xDF: <c>shake time, amplitude, distance, falloff, impulse</c> and <c>ignoreMaster</c>.</summary>
	public float ShakeTime, ShakeAmplitude, ShakeDistance, ShakeImpulse;
	public bool ShakeFalloff, ShakeIgnoreMaster;

	/// <summary>+0x90: a light's radius; +0xA0: its colour (uselight takes both from its sibling, 0x4310ac).</summary>
	public float LightRadius;
	public Vector3 LightColor;

	/// <summary>+0x94: read and never used by the game (idEntityFx doesn't look at it).</summary>
	public float Rotate;

	/// <summary>+0x98, +0x9C: <c>random min, max</c>, which also sets the delay to 0 when it's read (0x430c5f).</summary>
	public float Random1, Random2;

	/// <summary>+0xAC: added to the fx entity's origin in the world, not turned with it (gamex86.dll 0x10030963, 0x10030f23).</summary>
	public Vector3 Offset;

	/// <summary>+0xB8: <c>axis</c> or <c>angle</c> made into axes (rows forward, left, up), used for models in place of the entity's axis when <see cref="ExplicitAxis"/>.</summary>
	public Vector3 AxisForward = new( 1, 0, 0 ), AxisLeft = new( 0, 1, 0 ), AxisUp = new( 0, 0, 1 );

	/// <summary>+0xE1.</summary>
	public bool ExplicitAxis;

	/// <summary>+0xE2: <c>noshadows</c>.</summary>
	public bool NoShadows;

	/// <summary>+0xE3: <c>particleTrackVelocity</c>, read and never used by the game.</summary>
	public bool ParticleTrackVelocity;

	/// <summary>+0xE4: <c>trackorigin</c>: a model follows the fx entity while the action runs.</summary>
	public bool TrackOrigin;

	public bool HasSibling => Sibling >= 0;
}

/// <summary>
/// An <c>fx</c> decl (<c>fx/*.fx</c>): a list of timed actions, and the joint an fx started on an entity is bound to.
/// Parsed as Doom3.exe's idDeclFX::Parse (0x431a00: <c>bindto</c> and action blocks; other tokens are skipped) and
/// ParseSingleFXAction (0x4308a0: keys compared ignoring case; an unknown key prints "FX File: bad token" and parsing goes
/// on).
/// </summary>
public sealed class FxDecl
{
	public string Name { get; init; }

	/// <summary>The joint of <c>bindto</c>, or null (idDeclFX +0x18).</summary>
	public string Joint { get; private set; }

	public List<FxAction> Actions { get; } = [];

	/// <summary>What the game would have warned of while reading it.</summary>
	public List<string> Warnings { get; } = [];

	/// <summary>
	/// How long it runs, in milliseconds: the longest of its actions' delay plus duration (idEntityFx 0x10030280),
	/// truncated, after which the game kills it.
	/// </summary>
	public int DurationMs
	{
		get
		{
			int longest = 0;
			foreach ( var action in Actions )
				longest = Math.Max( longest, (int)((action.Duration + action.Delay) * 1000f) );
			return longest;
		}
	}

	public static FxDecl Parse( string name, Lexer lexer )
	{
		var decl = new FxDecl { Name = name };
		lexer.Expect( "{" );
		while ( !lexer.AtEnd )
		{
			var token = lexer.Next();
			if ( token.Text == "}" && !token.IsString )
				break;
			if ( token.Is( "bindto" ) )
				decl.Joint = lexer.Next().Text;
			else if ( token.Is( "{" ) )
				decl.Actions.Add( ParseAction( decl, lexer ) );
		}
		return decl;
	}

	static FxAction ParseAction( FxDecl decl, Lexer lexer )
	{
		var action = new FxAction();
		while ( !lexer.AtEnd )
		{
			var token = lexer.Next();
			if ( token.Text == "}" && !token.IsString )
				break;
			string key = token.Text.ToLowerInvariant();
			switch ( key )
			{
				case "shake":
					action.Type = FxActionType.Shake;
					action.ShakeTime = Number( decl, lexer );
					Comma( decl, lexer );
					action.ShakeAmplitude = Number( decl, lexer );
					Comma( decl, lexer );
					action.ShakeDistance = Number( decl, lexer );
					Comma( decl, lexer );
					action.ShakeFalloff = Bool( lexer );
					Comma( decl, lexer );
					action.ShakeImpulse = Number( decl, lexer );
					break;
				case "noshadows": action.NoShadows = true; break;
				case "name": action.Name = lexer.Next().Text; break;
				case "fire": action.Fire = lexer.Next().Text; break;
				case "random":
					action.Random1 = Number( decl, lexer );
					Comma( decl, lexer );
					action.Random2 = Number( decl, lexer );
					// 0x430c5f: the delay is cleared as random is read.
					action.Delay = 0;
					break;
				case "delay": action.Delay = Number( decl, lexer ); break;
				case "rotate": action.Rotate = Number( decl, lexer ); break;
				case "duration": action.Duration = Number( decl, lexer ); break;
				case "trackorigin": action.TrackOrigin = Bool( lexer ); break;
				case "restart": action.Restart = Number( decl, lexer ); break;
				case "fadein": action.FadeIn = Number( decl, lexer ); break;
				case "fadeout": action.FadeOut = Number( decl, lexer ); break;
				case "size": action.Size = Number( decl, lexer ); break;
				case "offset": action.Offset = Vector( decl, lexer ); break;
				case "axis":
					SetAxis( action, Vector( decl, lexer ) );
					break;
				case "angle":
					SetAngles( action, Vector( decl, lexer ) );
					break;
				case "uselight":
					action.Data = lexer.Next().Text;
					FindSibling( decl, action, copyLight: true );
					action.Type = FxActionType.Light;
					break;
				case "attachlight": action.Data = lexer.Next().Text; action.Type = FxActionType.AttachLight; break;
				case "attachentity": action.Data = lexer.Next().Text; action.Type = FxActionType.AttachEntity; break;
				case "launch": action.Data = lexer.Next().Text; action.Type = FxActionType.Launch; break;
				case "usemodel":
					action.Data = lexer.Next().Text;
					FindSibling( decl, action, copyLight: false );
					action.Type = FxActionType.Model;
					break;
				case "light":
					action.Data = lexer.Next().Text;
					Comma( decl, lexer );
					var color = new float[3];
					for ( int i = 0; i < 3; i++ )
					{
						color[i] = Number( decl, lexer );
						Comma( decl, lexer );
					}
					action.LightColor = new Vector3( color[0], color[1], color[2] );
					action.LightRadius = Number( decl, lexer );
					action.Type = FxActionType.Light;
					break;
				case "model": action.Data = lexer.Next().Text; action.Type = FxActionType.Model; break;
				case "particle": action.Data = lexer.Next().Text; action.Type = FxActionType.Particle; break;
				case "decal": action.Data = lexer.Next().Text; action.Type = FxActionType.Decal; break;
				case "particletrackvelocity": action.ParticleTrackVelocity = true; break;
				case "sound": action.Data = lexer.Next().Text; action.Type = FxActionType.Sound; break;
				case "ignoremaster": action.ShakeIgnoreMaster = true; break;
				case "shockwave": action.Data = lexer.Next().Text; action.Type = FxActionType.Shockwave; break;
				default:
					decl.Warnings.Add( $"FX File: bad token '{token.Text}' on line {token.Line}" );
					break;
			}
		}
		return action;
	}

	/// <summary>
	/// <c>uselight</c> and <c>useModel</c>: the sibling is the last earlier action named so (case ignored); uselight also
	/// takes its colour and radius (0x4310ac..0x4310e6).
	/// </summary>
	static void FindSibling( FxDecl decl, FxAction action, bool copyLight )
	{
		for ( int i = 0; i < decl.Actions.Count; i++ )
		{
			var other = decl.Actions[i];
			if ( !string.Equals( other.Name, action.Data, StringComparison.OrdinalIgnoreCase ) )
				continue;
			action.Sibling = i;
			if ( copyLight )
			{
				action.LightColor = other.LightColor;
				action.LightRadius = other.LightRadius;
			}
		}
	}

	/// <summary><c>axis</c>: the vector normalized and made into axes as idVec3::ToMat3 does (Doom3.exe 0x67ea60).</summary>
	static void SetAxis( FxAction action, Vector3 v )
	{
		float length = MathF.Sqrt( v.x * v.x + v.y * v.y + v.z * v.z );
		var forward = length > 0 ? v / length : v;
		float flat = forward.x * forward.x + forward.y * forward.y;
		Vector3 left;
		if ( flat == 0 )
			left = new Vector3( 1, 0, 0 );
		else
		{
			float d = 1 / MathF.Sqrt( flat );
			left = new Vector3( -forward.y * d, forward.x * d, 0 );
		}
		action.AxisForward = forward;
		action.AxisLeft = left;
		action.AxisUp = Vector3.Cross( forward, left );
		action.ExplicitAxis = true;
	}

	/// <summary><c>angle pitch, yaw, roll</c> made into axes (idAngles::ToMat3, Doom3.exe 0x67fff0).</summary>
	static void SetAngles( FxAction action, Vector3 angles )
	{
		float DegToRad( float d ) => d * MathF.PI / 180f;
		float sp = MathF.Sin( DegToRad( angles.x ) ), cp = MathF.Cos( DegToRad( angles.x ) );
		float sy = MathF.Sin( DegToRad( angles.y ) ), cy = MathF.Cos( DegToRad( angles.y ) );
		float sr = MathF.Sin( DegToRad( angles.z ) ), cr = MathF.Cos( DegToRad( angles.z ) );
		action.AxisForward = new Vector3( cp * cy, cp * sy, -sp );
		action.AxisLeft = new Vector3( sr * sp * cy + cr * -sy, sr * sp * sy + cr * cy, sr * cp );
		action.AxisUp = new Vector3( cr * sp * cy + -sr * -sy, cr * sp * sy + -sr * cy, cr * cp );
		action.ExplicitAxis = true;
	}

	static float Number( FxDecl decl, Lexer lexer )
	{
		float sign = lexer.TryTake( "-" ) ? -1 : 1;
		var token = lexer.Next();
		if ( Lexer.TryParse( token.Text, out float value ) )
			return value * sign;
		decl.Warnings.Add( $"expected a number but found '{token.Text}' on line {token.Line}" );
		return 0;
	}

	static Vector3 Vector( FxDecl decl, Lexer lexer )
	{
		float x = Number( decl, lexer );
		Comma( decl, lexer );
		float y = Number( decl, lexer );
		Comma( decl, lexer );
		float z = Number( decl, lexer );
		return new Vector3( x, y, z );
	}

	/// <summary>The game expects a comma between numbers (ExpectTokenString, 0x67d620); a missing one is warned of here.</summary>
	static void Comma( FxDecl decl, Lexer lexer )
	{
		if ( !lexer.TryTake( "," ) )
			decl.Warnings.Add( $"expected ',' before '{lexer.Peek.Text}' on line {lexer.Peek.Line}" );
	}

	/// <summary>idLexer::ParseBool (0x67e250): a number, non-zero for true.</summary>
	static bool Bool( Lexer lexer )
	{
		var token = lexer.Next();
		return Lexer.TryParse( token.Text, out float value ) && value != 0;
	}
}
