namespace IdTech4.Formats;

/// <summary>
/// A joint of a skeleton.
/// </summary>
/// <param name="Name">What it's called.</param>
/// <param name="Parent">Which joint it's attached to, or -1 if it's the first.</param>
/// <param name="Pose">Where it is in the model.</param>
public sealed record Md5Joint( string Name, int Parent, Transform Pose );

static class Md5
{
	const int Version = 10;

	public static void ReadHeader( Lexer lexer )
	{
		lexer.Expect( "MD5Version" );
		if ( lexer.ReadInt() is not Version and var version )
			throw new InvalidDataException( $"Unsupported MD5 version {version}" );
		if ( lexer.TryTake( "commandline" ) )
			lexer.Next();
	}

	public static int ReadCount( Lexer lexer, string name )
	{
		lexer.Expect( name );
		return lexer.ReadInt();
	}

	/// <summary>The last part of a quaternion is left out, as it's never positive.</summary>
	public static Rotation ToRotation( float x, float y, float z ) =>
		new Rotation( x, y, z, -MathF.Sqrt( MathF.Max( 1 - x * x - y * y - z * z, 0 ) ) ).Normal;
}

/// <summary>
/// A model with a skeleton.
/// </summary>
public sealed class Md5Mesh
{
	const int MaxWeights = 4;

	public IReadOnlyList<Md5Joint> Joints { get; }
	public IReadOnlyList<Surface3D> Surfaces { get; }

	public Md5Mesh( string text )
	{
		var lexer = new Lexer( text );
		Md5.ReadHeader( lexer );
		int jointCount = Md5.ReadCount( lexer, "numJoints" );
		int meshCount = Md5.ReadCount( lexer, "numMeshes" );

		lexer.Expect( "joints" );
		lexer.Expect( "{" );
		var joints = new Md5Joint[jointCount];
		for ( int i = 0; i < jointCount; i++ )
		{
			var name = lexer.Next().Text;
			int parent = lexer.ReadInt();
			if ( parent >= i )
				throw new InvalidDataException( $"Joint {name} comes before its parent" );
			var position = lexer.ReadVector3();
			var rotation = lexer.ReadVector3();
			joints[i] = new Md5Joint( name, parent, new Transform( position, Md5.ToRotation( rotation.x, rotation.y, rotation.z ) ) );
		}
		lexer.Expect( "}" );
		Joints = joints;

		var surfaces = new List<Surface3D>();
		for ( int i = 0; i < meshCount; i++ )
			surfaces.Add( ReadMesh( lexer ) );
		Surfaces = surfaces;
	}

	Surface3D ReadMesh( Lexer lexer )
	{
		lexer.Expect( "mesh" );
		lexer.Expect( "{" );
		lexer.Expect( "shader" );
		var material = DeclName.Normalize( lexer.Next().Text );

		int vertexCount = Md5.ReadCount( lexer, "numverts" );
		var texCoords = new Vector2[vertexCount];
		var ranges = new (int First, int Count)[vertexCount];
		for ( int i = 0; i < vertexCount; i++ )
		{
			lexer.Expect( "vert" );
			lexer.ReadInt();
			var uv = lexer.ReadVector( 2 );
			texCoords[i] = new Vector2( uv[0], uv[1] );
			ranges[i] = (lexer.ReadInt(), lexer.ReadInt());
		}

		int triangleCount = Md5.ReadCount( lexer, "numtris" );
		var indices = new int[triangleCount * 3];
		for ( int i = 0; i < triangleCount; i++ )
		{
			lexer.Expect( "tri" );
			lexer.ReadInt();
			// They're clockwise.
			indices[i * 3] = lexer.ReadInt();
			indices[i * 3 + 2] = lexer.ReadInt();
			indices[i * 3 + 1] = lexer.ReadInt();
		}

		int weightCount = Md5.ReadCount( lexer, "numweights" );
		var weights = new (int Joint, float Weight, Vector3 Offset)[weightCount];
		for ( int i = 0; i < weightCount; i++ )
		{
			lexer.Expect( "weight" );
			lexer.ReadInt();
			weights[i] = (lexer.ReadInt(), lexer.ReadFloat(), lexer.ReadVector3());
		}
		lexer.Expect( "}" );

		return new Surface3D
		{
			Material = material,
			Positions = ranges.Select( x => Position( weights.AsSpan( x.First, x.Count ) ) ).ToArray(),
			TexCoords = texCoords,
			Indices = indices,
			Weights = ranges.Select( x => Strongest( weights.AsSpan( x.First, x.Count ).ToArray() ) ).ToArray()
		};
	}

	Vector3 Position( ReadOnlySpan<(int Joint, float Weight, Vector3 Offset)> weights )
	{
		var position = Vector3.Zero;
		foreach ( var (joint, weight, offset) in weights )
			position += Joints[joint].Pose.PointToWorld( offset ) * weight;
		return position;
	}

	static (int, float)[] Strongest( (int Joint, float Weight, Vector3 Offset)[] weights )
	{
		var strongest = weights.OrderByDescending( x => x.Weight ).Take( MaxWeights ).ToArray();
		float total = strongest.Sum( x => x.Weight );
		return strongest.Select( x => (x.Joint, total > 0 ? x.Weight / total : 1f / strongest.Length) ).ToArray();
	}
}

/// <summary>
/// An animation of a skeleton.
/// </summary>
public sealed class Md5Anim
{
	[Flags]
	enum Channels { X = 1, Y = 2, Z = 4, RotationX = 8, RotationY = 16, RotationZ = 32 }

	public float FrameRate { get; }
	public int FrameCount { get; }
	public IReadOnlyList<(string Name, int Parent)> Joints { get; }

	/// <summary>The bounds of what's animated in each frame.</summary>
	public IReadOnlyList<BBox> Bounds { get; }

	readonly (Channels Channels, int Start)[] channels;
	readonly (Vector3 Position, Vector3 Rotation)[] baseFrame;
	readonly float[][] frames;

	public Md5Anim( string text )
	{
		var lexer = new Lexer( text );
		Md5.ReadHeader( lexer );
		FrameCount = Md5.ReadCount( lexer, "numFrames" );
		int jointCount = Md5.ReadCount( lexer, "numJoints" );
		FrameRate = Md5.ReadCount( lexer, "frameRate" );
		int componentCount = Md5.ReadCount( lexer, "numAnimatedComponents" );

		lexer.Expect( "hierarchy" );
		lexer.Expect( "{" );
		var joints = new (string, int)[jointCount];
		channels = new (Channels, int)[jointCount];
		for ( int i = 0; i < jointCount; i++ )
		{
			joints[i] = (lexer.Next().Text, lexer.ReadInt());
			channels[i] = ((Channels)lexer.ReadInt(), lexer.ReadInt());
		}
		lexer.Expect( "}" );
		Joints = joints;

		lexer.Expect( "bounds" );
		lexer.Expect( "{" );
		Bounds = ReadMany( FrameCount, () => new BBox( lexer.ReadVector3(), lexer.ReadVector3() ) );
		lexer.Expect( "}" );

		lexer.Expect( "baseframe" );
		lexer.Expect( "{" );
		baseFrame = ReadMany( jointCount, () => (lexer.ReadVector3(), lexer.ReadVector3()) );
		lexer.Expect( "}" );

		frames = new float[FrameCount][];
		for ( int i = 0; i < FrameCount; i++ )
		{
			lexer.Expect( "frame" );
			lexer.ReadInt();
			lexer.Expect( "{" );
			frames[i] = ReadMany( componentCount, lexer.ReadFloat );
			lexer.Expect( "}" );
		}
	}

	static T[] ReadMany<T>( int count, Func<T> read )
	{
		var values = new T[count];
		for ( int i = 0; i < count; i++ )
			values[i] = read();
		return values;
	}

	/// <summary>Where each joint is in a frame, from its parent.</summary>
	public Transform[] ReadFrame( int frame )
	{
		var values = frames[frame];
		var pose = new Transform[Joints.Count];
		for ( int i = 0; i < pose.Length; i++ )
		{
			var (animated, next) = channels[i];
			var (position, rotation) = baseFrame[i];
			if ( animated.HasFlag( Channels.X ) ) position.x = values[next++];
			if ( animated.HasFlag( Channels.Y ) ) position.y = values[next++];
			if ( animated.HasFlag( Channels.Z ) ) position.z = values[next++];
			if ( animated.HasFlag( Channels.RotationX ) ) rotation.x = values[next++];
			if ( animated.HasFlag( Channels.RotationY ) ) rotation.y = values[next++];
			if ( animated.HasFlag( Channels.RotationZ ) ) rotation.z = values[next++];
			pose[i] = new Transform( position, Md5.ToRotation( rotation.x, rotation.y, rotation.z ) );
		}
		return pose;
	}

	/// <summary>Where each joint is in the model, out of where they are from their parents.</summary>
	public static Transform[] ToModel( IReadOnlyList<Transform> pose, Func<int, int> parentOf )
	{
		var result = new Transform[pose.Count];
		for ( int i = 0; i < result.Length; i++ )
			result[i] = parentOf( i ) < 0 ? pose[i] : result[parentOf( i )].ToWorld( pose[i] );
		return result;
	}
}
