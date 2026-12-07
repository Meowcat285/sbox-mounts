namespace IdTech4.Formats;

public enum ParticleDistribution { Rect, Cylinder, Sphere }

public enum ParticleDirection { Cone, Outward }

/// <summary>Orientation tokens in the order Doom3.exe numbers them (0x43c01c..0x43c0b9): view 0, aimed 1, x 2, y 3, z 4.</summary>
public enum ParticleOrientation { View, Aimed, X, Y, Z }

/// <summary>
/// Custom path tokens (0x43c114..0x43c1b6): standard 0, helix 1, flies 2, spherical 3. ParticleOrigin's jump table
/// (0x43b3a4) also has a fourth case (a drip straight down) that no token selects.
/// </summary>
public enum ParticlePath { Standard, Helix, Flies, Orbit, Drip }

/// <summary>
/// A value that goes from one number to another over a particle's life, or a table looked up by it (Doom3.exe's parm
/// parser 0x4397d0: a number, optionally followed by <c>to</c> and a second number; anything else names a table).
/// </summary>
public readonly record struct ParticleParm( float From, float To, Table Table = null )
{
	/// <summary>The value at a fraction of the life (0x43cae4: <c>from + (to - from) * frac</c>, or the table at frac).</summary>
	public float Evaluate( float frac ) => Table is not null ? Table.Lookup( frac ) : From + (To - From) * frac;

	/// <summary>
	/// The integral over the life up to <paramref name="frac"/>, in units of the life (0x43ab28:
	/// <c>((to - from) * frac * 0.5 + from) * frac</c>). A table can't be integrated: the game warns and uses 0 (0x43ab0b).
	/// </summary>
	public float Integrate( float frac ) => Table is not null ? 0 : ((To - From) * frac * 0.5f + From) * frac;

	public bool IsTable => Table is not null;
}

/// <summary>
/// One stage of a <c>particle</c> decl, with Doom3.exe's defaults (idParticleStage::Default 0x43a180) and keys (the stage
/// parser 0x43bc90). Offsets in the remarks are fields of the game's stage.
/// </summary>
public sealed class ParticleStage
{
	public string Material = "_default";
	public int Count = 100;
	/// <summary>How many cycles it runs, 0 for forever (+0x0C; not set by Default, so 0).</summary>
	public float Cycles;
	/// <summary>Seconds a particle lives (+0x18).</summary>
	public float Time = 1.5f;
	public float TimeOffset;
	public float DeadTime;
	public float Bunching = 1;
	public bool RandomDistribution = true;
	public ParticleDistribution Distribution = ParticleDistribution.Rect;
	public float[] DistributionParms = [8, 8, 8, 0];
	public ParticleDirection Direction = ParticleDirection.Cone;
	public float[] DirectionParms = [90, 0, 0, 0];
	public ParticleOrientation Orientation = ParticleOrientation.View;
	public float[] OrientationParms = [0, 0, 0, 0];
	public ParticlePath Path = ParticlePath.Standard;
	public float[] PathParms = new float[8];
	public ParticleParm Speed = new( 150, 150 );
	public ParticleParm Rotation = new( 0, 0 );
	/// <summary>Degrees; 0 means a random angle per particle (0x43d016).</summary>
	public float InitialAngle;
	public bool EntityColor;
	public ParticleParm Size = new( 4, 4 );
	public ParticleParm Aspect = new( 1, 1 );
	public float FadeIn = 0.1f;
	public float FadeOut = 0.25f;
	public float FadeIndex;
	public float[] Color = [1, 1, 1, 1];
	public float[] FadeColor = [0, 0, 0, 0];
	public Vector3 Offset;
	public int AnimationFrames;
	public float AnimationRate;
	public float BoundsExpansion;
	/// <summary>Default 1 (0x43a1fb), most stages give their own.</summary>
	public float Gravity = 1;
	public bool WorldGravity;

	/// <summary>Milliseconds of one cycle: <c>(time + deadTime) * 1000</c>, truncated (0x43c54a).</summary>
	public int CycleMsec => (int)((DeadTime + Time) * 1000);

	/// <summary>Quads a particle is drawn with (0x43a300): aimed ones have one per trail plus one; animated ones twice as many.</summary>
	public int QuadsPerParticle
	{
		get
		{
			int quads = Orientation == ParticleOrientation.Aimed ? (int)OrientationParms[0] + 1 : 1;
			return AnimationFrames > 1 ? quads * 2 : quads;
		}
	}
}

/// <summary>
/// A <c>particle</c> decl of <c>particles/*.prt</c>: stages drawn together. Keys the parser doesn't know are reported in
/// <see cref="UnknownKeys"/> (the game prints "unknown token" and goes on).
/// </summary>
public sealed class ParticleDecl
{
	public string Name { get; init; }
	public List<ParticleStage> Stages { get; } = [];
	public float DepthHack { get; private set; }

	/// <summary>Keys that Doom3.exe's parser wouldn't know, as "key" or "stage.key".</summary>
	public List<string> UnknownKeys { get; } = [];

	public static ParticleDecl Parse( string name, Lexer lexer, Func<string, Table> findTable )
	{
		var decl = new ParticleDecl { Name = name };
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			if ( lexer.TryTake( "{" ) )
				decl.Stages.Add( ParseStage( lexer, findTable, decl.UnknownKeys ) );
			else if ( lexer.TryTake( "depthHack" ) )
				decl.DepthHack = lexer.ReadFloat();
			else
				decl.UnknownKeys.Add( lexer.Next().Text );
		}
		return decl;
	}

	/// <summary>Up to <paramref name="count"/> numbers on the rest of the line (0x439700); missing ones stay 0.</summary>
	static float[] ReadLineParms( Lexer lexer, int count )
	{
		var values = new float[count];
		for ( int i = 0; i < count && lexer.IsSameLine && !lexer.Peek.Is( "}" ); i++ )
		{
			if ( !Lexer.TryParse( lexer.Peek.Text, out _ ) && !lexer.Peek.Is( "-" ) )
				break;
			values[i] = lexer.ReadFloat();
		}
		return values;
	}

	static ParticleParm ReadParm( Lexer lexer, Func<string, Table> findTable )
	{
		var first = lexer.Peek;
		if ( first.Is( "-" ) || Lexer.TryParse( first.Text, out _ ) )
		{
			float from = lexer.ReadFloat();
			if ( lexer.TryTake( "to" ) )
				return new ParticleParm( from, lexer.ReadFloat() );
			return new ParticleParm( from, from );
		}
		lexer.Next();
		return new ParticleParm( 0, 0, findTable( DeclName.Normalize( first.Text ) ) );
	}

	static bool ReadBool( Lexer lexer ) => lexer.ReadFloat() != 0;

	static ParticleStage ParseStage( Lexer lexer, Func<string, Table> findTable, List<string> unknown )
	{
		var stage = new ParticleStage();
		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			switch ( token.Text.ToLowerInvariant() )
			{
				case "material": stage.Material = DeclName.Normalize( lexer.Next().Text ); break;
				case "count": stage.Count = lexer.ReadInt(); break;
				case "time": stage.Time = lexer.ReadFloat(); break;
				case "cycles": stage.Cycles = lexer.ReadFloat(); break;
				case "timeoffset": stage.TimeOffset = lexer.ReadFloat(); break;
				case "deadtime": stage.DeadTime = lexer.ReadFloat(); break;
				case "randomdistribution": stage.RandomDistribution = ReadBool( lexer ); break;
				case "bunching": stage.Bunching = lexer.ReadFloat(); break;
				case "distribution":
				{
					var type = lexer.Next().Text.ToLowerInvariant();
					stage.Distribution = type switch { "cylinder" => ParticleDistribution.Cylinder, "sphere" => ParticleDistribution.Sphere, _ => ParticleDistribution.Rect };
					if ( type is not ("rect" or "cylinder" or "sphere") ) unknown.Add( $"distribution {type}" );
					stage.DistributionParms = ReadLineParms( lexer, 4 );
					break;
				}
				case "direction":
				{
					var type = lexer.Next().Text.ToLowerInvariant();
					stage.Direction = type == "outward" ? ParticleDirection.Outward : ParticleDirection.Cone;
					if ( type is not ("cone" or "outward") ) unknown.Add( $"direction {type}" );
					stage.DirectionParms = ReadLineParms( lexer, 4 );
					break;
				}
				case "orientation":
				{
					var type = lexer.Next().Text.ToLowerInvariant();
					stage.Orientation = type switch
					{
						"aimed" => ParticleOrientation.Aimed,
						"x" => ParticleOrientation.X,
						"y" => ParticleOrientation.Y,
						"z" => ParticleOrientation.Z,
						_ => ParticleOrientation.View
					};
					if ( type is not ("view" or "aimed" or "x" or "y" or "z") ) unknown.Add( $"orientation {type}" );
					stage.OrientationParms = ReadLineParms( lexer, 4 );
					break;
				}
				case "custompath":
				{
					var type = lexer.Next().Text.ToLowerInvariant();
					stage.Path = type switch
					{
						"helix" => ParticlePath.Helix,
						"flies" => ParticlePath.Flies,
						"spherical" => ParticlePath.Orbit,
						_ => ParticlePath.Standard
					};
					if ( type is not ("standard" or "helix" or "flies" or "spherical") ) unknown.Add( $"customPath {type}" );
					stage.PathParms = ReadLineParms( lexer, 8 );
					break;
				}
				case "speed": stage.Speed = ReadParm( lexer, findTable ); break;
				case "rotation": stage.Rotation = ReadParm( lexer, findTable ); break;
				case "angle": stage.InitialAngle = lexer.ReadFloat(); break;
				case "entitycolor": stage.EntityColor = ReadBool( lexer ); break;
				case "size": stage.Size = ReadParm( lexer, findTable ); break;
				case "aspect": stage.Aspect = ReadParm( lexer, findTable ); break;
				case "fadein": stage.FadeIn = lexer.ReadFloat(); break;
				case "fadeout": stage.FadeOut = lexer.ReadFloat(); break;
				case "fadeindex": stage.FadeIndex = lexer.ReadFloat(); break;
				case "color":
					stage.Color = [lexer.ReadFloat(), lexer.ReadFloat(), lexer.ReadFloat(), lexer.ReadFloat()];
					break;
				case "fadecolor":
					stage.FadeColor = [lexer.ReadFloat(), lexer.ReadFloat(), lexer.ReadFloat(), lexer.ReadFloat()];
					break;
				case "offset": stage.Offset = new Vector3( lexer.ReadFloat(), lexer.ReadFloat(), lexer.ReadFloat() ); break;
				case "animationframes": stage.AnimationFrames = lexer.ReadInt(); break;
				case "animationrate": stage.AnimationRate = lexer.ReadFloat(); break;
				case "boundsexpansion": stage.BoundsExpansion = lexer.ReadFloat(); break;
				case "gravity":
					stage.WorldGravity = lexer.TryTake( "world" );
					stage.Gravity = lexer.ReadFloat();
					break;
				default:
					unknown.Add( $"stage.{token.Text}" );
					break;
			}
		}
		return stage;
	}
}
