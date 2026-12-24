namespace IdTech4.Formats;

/// <summary>
/// A place or direction, which can be told by joints.
/// </summary>
/// <param name="Value">What it is, if it's not told by joints.</param>
/// <param name="First">The joint that it's at, or the first of two that it's between.</param>
/// <param name="Second">The joint at the other end, if there are two.</param>
public readonly record struct FigureVector( Vector3 Value, string First, string Second )
{
	public static FigureVector Parse( Lexer lexer )
	{
		if ( lexer.Peek.Is( "(" ) )
			return new FigureVector( lexer.ReadVector3(), null, null );

		var kind = lexer.Next();
		lexer.Expect( "(" );
		var first = lexer.Next().Text;
		string second = null;
		if ( kind.Is( "bonecenter" ) || kind.Is( "bonedir" ) )
		{
			lexer.Expect( "," );
			second = lexer.Next().Text;
		}
		lexer.Expect( ")" );
		return new FigureVector( default, first, second );
	}

	/// <param name="find">Finds where a joint is.</param>
	public Vector3 ToPosition( Func<string, Vector3?> find )
	{
		if ( First is null )
			return Value;
		var first = find( First ) ?? default;
		return Second is null ? first : (first + (find( Second ) ?? first)) / 2;
	}

	/// <param name="find">Finds where a joint is.</param>
	public Vector3 ToDirection( Func<string, Vector3?> find )
	{
		if ( First is null )
			return Value.Normal;
		var first = find( First ) ?? default;
		return Second is null ? first.Normal : ((find( Second ) ?? first) - first).Normal;
	}
}

public enum FigureShape { Box, Cylinder, Cone, Bone, Dodecahedron }

/// <summary>
/// A body of a figure, which is turned along with a joint.
/// </summary>
public sealed class FigureBody
{
	public string Name { get; init; }
	public string Joint { get; private set; }
	public FigureShape Shape { get; private set; }
	public FigureVector Min { get; private set; }
	public FigureVector Max { get; private set; }
	public int Sides { get; private set; } = 6;
	/// <summary>How wide a bone is.</summary>
	public float Width { get; private set; }
	public FigureVector Origin { get; private set; }
	public Vector3 Angles { get; private set; }
	public float Density { get; private set; } = 0.2f;
	public bool CollidesWithSelf { get; private set; } = true;

	public static FigureBody Parse( string name, Lexer lexer )
	{
		var body = new FigureBody { Name = name };
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var key = lexer.Next();
			switch ( key.Text.ToLowerInvariant() )
			{
				case "joint": body.Joint = lexer.Next().Text; break;
				case "model": body.ParseModel( lexer ); break;
				case "origin": body.Origin = FigureVector.Parse( lexer ); break;
				case "angles": body.Angles = lexer.ReadVector3(); break;
				case "density": body.Density = lexer.ReadFloat(); break;
				case "selfcollision": body.CollidesWithSelf = lexer.ReadInt() != 0; break;
				default: lexer.SkipLine(); break;
			}
		}
		return body;
	}

	void ParseModel( Lexer lexer )
	{
		var type = lexer.Next().Text;
		Shape = type.ToLowerInvariant() switch
		{
			"box" => FigureShape.Box,
			"cylinder" => FigureShape.Cylinder,
			"cone" => FigureShape.Cone,
			"bone" => FigureShape.Bone,
			"dodecahedron" => FigureShape.Dodecahedron,
			_ => throw new InvalidDataException( $"Unknown shape {type}" )
		};
		lexer.Expect( "(" );
		Min = FigureVector.Parse( lexer );
		lexer.Expect( "," );
		Max = FigureVector.Parse( lexer );
		if ( lexer.TryTake( "," ) )
		{
			if ( Shape == FigureShape.Bone ) Width = lexer.ReadFloat();
			else Sides = Math.Max( lexer.ReadInt(), 3 );
		}
		lexer.Expect( ")" );
	}

	/// <summary>
	/// Where the body itself is with the model at rest, which is what a map's <c>body</c> keys tell of it: in its middle,
	/// which a cone has a quarter of the way up from its base, its top being at the origin; and a bone's points along it.
	/// </summary>
	/// <param name="find">Finds where a joint is.</param>
	/// <remarks>Read off the maps (see <see cref="PlacedFigure"/>): Rloleg's knee is 15.75 above its cone of 21 in all.</remarks>
	public Transform Rest( Func<string, Vector3?> find )
	{
		var origin = Origin.ToPosition( find );
		if ( Shape == FigureShape.Bone )
		{
			var along = (Max.ToPosition( find ) - Min.ToPosition( find )).Normal;
			var side = new Vector3( -along.y, along.x, 0 ).Normal;
			if ( side.IsNearlyZero() )
				side = Vector3.Forward;
			// Its x, y and z are side, across and along: forward is x, and up is z.
			return new Transform( origin, Rotation.LookAt( side, along ) );
		}
		var rotation = Rotation.From( Angles.x, Angles.y, Angles.z );
		if ( Shape == FigureShape.Cone )
			origin += rotation * new Vector3( 0, 0, -0.75f * (Max.Value.z - Min.Value.z) );
		return new Transform( origin, rotation );
	}

	/// <summary>The points of the shape's hull, in the model.</summary>
	/// <param name="find">Finds where a joint is.</param>
	public Vector3[] BuildHull( Func<string, Vector3?> find )
	{
		if ( Shape == FigureShape.Bone )
		{
			// A diamond that's widest in the middle.
			var (start, end) = (Min.ToPosition( find ), Max.ToPosition( find ));
			var direction = (end - start).Normal;
			if ( direction.IsNearlyZero() )
				return [];
			var side = Vector3.Cross( direction, MathF.Abs( direction.z ) < 0.9f ? Vector3.Up : Vector3.Forward ).Normal;
			var other = Vector3.Cross( direction, side );
			var middle = (start + end) / 2;
			float radius = Width / 2;
			return [start, end, middle + side * radius, middle - side * radius, middle + other * radius, middle - other * radius];
		}

		var (min, max) = (Min.Value, Max.Value);
		var (center, extents) = ((min + max) / 2, (max - min) / 2);
		var points = new List<Vector3>();
		switch ( Shape )
		{
			case FigureShape.Box:
				for ( int i = 0; i < 8; i++ )
					points.Add( new Vector3( (i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z ) );
				break;
			case FigureShape.Dodecahedron:
			{
				const float Golden = 1.618034f;
				foreach ( int x in new[] { -1, 1 } )
				{
					foreach ( int y in new[] { -1, 1 } )
					{
						points.Add( new Vector3( 0, x / Golden, y * Golden ) );
						points.Add( new Vector3( x / Golden, y * Golden, 0 ) );
						points.Add( new Vector3( x * Golden, 0, y / Golden ) );
						points.Add( new Vector3( x, y, -1 ) );
						points.Add( new Vector3( x, y, 1 ) );
					}
				}
				points = points.Select( x => center + x / Golden * extents ).ToList();
				break;
			}
			default:
				for ( int i = 0; i < Sides; i++ )
				{
					float angle = MathF.PI * 2 * i / Sides;
					var around = new Vector3( center.x + MathF.Cos( angle ) * extents.x, center.y + MathF.Sin( angle ) * extents.y, min.z );
					points.Add( around );
					if ( Shape == FigureShape.Cylinder ) points.Add( around.WithZ( max.z ) );
				}
				// Cones point up.
				if ( Shape == FigureShape.Cone ) points.Add( new Vector3( center.x, center.y, max.z ) );
				break;
		}

		var origin = Origin.ToPosition( find );
		var rotation = Rotation.From( Angles.x, Angles.y, Angles.z );
		return points.Select( x => origin + rotation * x ).ToArray();
	}
}

public enum FigureJoint { Fixed, BallAndSocket, Universal, Hinge, Slider, Spring }

/// <summary>
/// Keeps two of a figure's bodies together.
/// </summary>
public sealed class FigureConstraint
{
	public string Name { get; init; }
	public FigureJoint Type { get; init; }
	public string Body1 { get; private set; }
	public string Body2 { get; private set; }
	public FigureVector Anchor { get; private set; }
	/// <summary>What a hinge turns around.</summary>
	public FigureVector Axis { get; private set; }
	/// <summary>Where the first body points out from what it's attached to.</summary>
	public FigureVector Shaft { get; private set; }
	public bool HasShaft { get; private set; }
	/// <summary>The middle of where the first body can point.</summary>
	public FigureVector LimitAxis { get; private set; }
	/// <summary>How far apart in degrees the directions can be that it points in, along each way if there are two.</summary>
	public float[] LimitAngles { get; private set; } = [];

	public static FigureConstraint Parse( FigureJoint type, string name, Lexer lexer )
	{
		var constraint = new FigureConstraint { Name = name, Type = type };
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var key = lexer.Next();
			switch ( key.Text.ToLowerInvariant() )
			{
				case "body1": constraint.Body1 = lexer.Next().Text; break;
				case "body2": constraint.Body2 = lexer.Next().Text; break;
				case "anchor" or "anchor1": constraint.Anchor = FigureVector.Parse( lexer ); break;
				case "axis": constraint.Axis = FigureVector.Parse( lexer ); break;
				case "shafts":
					constraint.Shaft = FigureVector.Parse( lexer );
					constraint.HasShaft = true;
					lexer.Expect( "," );
					FigureVector.Parse( lexer );
					break;
				case "conelimit":
					constraint.LimitAxis = FigureVector.Parse( lexer );
					lexer.Expect( "," );
					constraint.LimitAngles = [lexer.ReadFloat()];
					break;
				case "pyramidlimit":
					constraint.LimitAxis = FigureVector.Parse( lexer );
					lexer.Expect( "," );
					constraint.LimitAngles = ReadAngles( lexer, 3 )[..2];
					break;
				case "limit":
					// The middle, how far apart the limits are, and what the shaft is at.
					constraint.LimitAngles = ReadAngles( lexer, 3 );
					break;
				default: lexer.SkipLine(); break;
			}
		}
		return constraint;
	}

	static float[] ReadAngles( Lexer lexer, int count )
	{
		var angles = new float[count];
		for ( int i = 0; i < count; i++ )
		{
			if ( i > 0 ) lexer.Expect( "," );
			angles[i] = lexer.ReadFloat();
		}
		return angles;
	}
}

/// <summary>
/// How a model with a skeleton goes limp.
/// </summary>
public sealed class ArticulatedFigure
{
	public string Name { get; init; }

	/// <summary>The model that it's for.</summary>
	public string Model { get; private set; }
	public float TotalMass { get; private set; } = -1;
	public bool CollidesWithSelf { get; private set; } = true;
	public readonly List<FigureBody> Bodies = [];
	public readonly List<FigureConstraint> Constraints = [];

	public static ArticulatedFigure Parse( string name, Lexer lexer )
	{
		var figure = new ArticulatedFigure { Name = name };
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var key = lexer.Next();
			switch ( key.Text.ToLowerInvariant() )
			{
				case "settings": figure.ParseSettings( lexer ); break;
				case "body": figure.Bodies.Add( FigureBody.Parse( lexer.Next().Text, lexer ) ); break;
				case "fixed": Add( FigureJoint.Fixed ); break;
				case "ballandsocketjoint": Add( FigureJoint.BallAndSocket ); break;
				case "universaljoint": Add( FigureJoint.Universal ); break;
				case "hinge": Add( FigureJoint.Hinge ); break;
				case "slider": Add( FigureJoint.Slider ); break;
				case "spring": Add( FigureJoint.Spring ); break;
				case "{": lexer.SkipBlock(); break;
			}
		}
		return figure;

		void Add( FigureJoint type ) => figure.Constraints.Add( FigureConstraint.Parse( type, lexer.Next().Text, lexer ) );
	}

	void ParseSettings( Lexer lexer )
	{
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			var key = lexer.Next();
			switch ( key.Text.ToLowerInvariant() )
			{
				case "model": Model = lexer.Next().Text.ToLowerInvariant(); break;
				case "totalmass": TotalMass = lexer.ReadFloat(); break;
				case "selfcollision": CollidesWithSelf = lexer.ReadInt() != 0; break;
				default: lexer.SkipLine(); break;
			}
		}
	}
}
