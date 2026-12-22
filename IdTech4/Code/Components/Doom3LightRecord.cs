using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// The record that the mount's surface shader lights by, for a light that moves (one that's bound to a door or
/// another entity that moves). The record holds the light's planes in the world, so it's made again here whenever
/// the light has moved, and the light's fog strength points the shader at it. Lights that stay put get theirs when
/// the map is built.
/// </summary>
/// <remarks>
/// The record's texture is made at run time rather than kept in the scene, which only keeps what can be found again
/// by name. The image indices are bindless, so they hold for the session that built the map, as every light's do.
/// </remarks>
[Title( "Doom 3 Light Record" ), Category( "Doom 3" ), Icon( "lightbulb" )]
public sealed class Doom3LightRecord : Component
{
	// What a record is: its four planes, then its images, whether it's ambient, and a mark that it's one, then where it
	// lights from, then its light stage's texture matrix (two rows, the first with how its image repeats, the second with
	// whether another stage lights with it). That stage follows if there is one: its colour and image, and its matrix. Keep in
	// step with the mount's surface shader.
	public const int Texels = 8;
	const int AllTexels = Texels + 3;

	/// <summary>How far out a parallel light lights from (Doom3.exe 0x4cb56b).</summary>
	public const float ParallelDistance = 100000;
	public const float Mark = 1234.5f;
	const int Tag = 5;

	// Profiler scopes: a moving image's matrix (per such light per frame), and writing the record to its texture.
	static readonly Sandbox.Diagnostics.ProfileScope ScopeSetMatrix = new( "Doom3LightRecord.SetMatrix" );
	static readonly Sandbox.Diagnostics.ProfileScope ScopeRewrite = new( "Doom3LightRecord.Rewrite" );

	/// <summary>The light's planes about its entity's origin, before they're turned and moved into the world.</summary>
	[Property] public Vector4 S { get; set; }
	[Property] public Vector4 T { get; set; }
	[Property] public Vector4 Q { get; set; }
	[Property] public Vector4 Falloff { get; set; }

	/// <summary>Bindless indices of the light's projected and falloff images, or -1 for white.</summary>
	[Property] public int Image { get; set; } = -1;
	[Property] public int FalloffImage { get; set; } = -1;
	[Property] public bool Ambient { get; set; }

	/// <summary>How the entity is turned from this object (projected lights point the object at their target).</summary>
	[Property] public Rotation Turn { get; set; } = Rotation.Identity;

	/// <summary>
	/// Where the entity's origin is from this object: the light's box (its planes) is about the origin. The game lights
	/// from, and casts shadows from, the origin moved by <c>light_center</c> (dhewm3's light dump: a point light's
	/// <c>global_light_origin</c> is <c>origin + center</c>), which is where this object is.
	/// </summary>
	[Property] public Vector3 Origin { get; set; }

	/// <summary>
	/// For a parallel light, the way to the point it lights from, unit length, in the entity's own axes (its
	/// <c>light_center</c>'s); zero for any other.
	/// </summary>
	[Property] public Vector3 Parallel { get; set; }

	/// <summary>
	/// The light stage's texture matrix now, its two rows: where in its image a point is, from where it is in the light's
	/// projection, (s, t, 1). Doom3Light works it out from the stage's expressions as they change.
	/// </summary>
	[Property] public Vector3 MatrixS { get; set; } = new( 1, 0, 0 );
	[Property] public Vector3 MatrixT { get; set; } = new( 0, 1, 0 );

	/// <summary>How the image repeats: 0 wraps, 1 clamps, 2 clamps with its edge texels black (<c>zeroClamp</c>).</summary>
	[Property] public int Repeat { get; set; }

	/// <summary>
	/// The other stage of its material that's on (the game lights with each that is, one added to the other: lights/twopass,
	/// lights/rotate): its colour as the game has it with <c>r_lightScale</c> in it, and its image's index or -1; and its
	/// matrix's rows with how it repeats. Only read if <see cref="HasSecond"/>.
	/// </summary>
	[Property] public bool HasSecond { get; set; }
	[Property] public Vector4 SecondLight { get; set; }
	[Property] public Vector4 SecondS { get; set; }
	[Property] public Vector4 SecondT { get; set; }

	Texture record;
	Transform written;
	float[] scratch;

	/// <summary>
	/// A record's data, for planes in the world, the point in the world the light lights from (its origin moved by
	/// <c>light_center</c> for a point light, far out that way for a parallel one, its origin for a projected one), its light
	/// stage's texture matrix and how its image repeats.
	/// </summary>
	public static float[] Data( LightPlanes planes, int image, int falloff, bool ambient, Vector3 lightOrigin, Vector3 matrixS, Vector3 matrixT, int repeat )
	{
		var data = new float[Texels * 4];
		Write( data, planes, image, falloff, ambient, lightOrigin, matrixS, matrixT, repeat );
		return data;
	}

	/// <summary><see cref="Data"/> into <paramref name="d"/> (<see cref="Texels"/> × 4 floats).</summary>
	public static void Write( Span<float> d, LightPlanes planes, int image, int falloff, bool ambient, Vector3 lightOrigin, Vector3 matrixS, Vector3 matrixT, int repeat )
	{
		(d[0], d[1], d[2], d[3]) = (planes.S.x, planes.S.y, planes.S.z, planes.S.w);
		(d[4], d[5], d[6], d[7]) = (planes.T.x, planes.T.y, planes.T.z, planes.T.w);
		(d[8], d[9], d[10], d[11]) = (planes.Q.x, planes.Q.y, planes.Q.z, planes.Q.w);
		(d[12], d[13], d[14], d[15]) = (planes.Falloff.x, planes.Falloff.y, planes.Falloff.z, planes.Falloff.w);
		(d[16], d[17], d[18], d[19]) = (image, falloff, ambient ? 1 : 0, Mark);
		(d[20], d[21], d[22], d[23]) = (lightOrigin.x, lightOrigin.y, lightOrigin.z, 1);
		(d[24], d[25], d[26], d[27]) = (matrixS.x, matrixS.y, matrixS.z, repeat);
		(d[28], d[29], d[30], d[31]) = (matrixT.x, matrixT.y, matrixT.z, 0);
	}

	/// <summary>
	/// A light stage's texture matrix at a time (seconds) with the light's parms: the game moves a light's projected image by
	/// it as it moves a surface's (lights/cloudscroll2 scrolls, lights/fanblade3 turns; dhewm3 shots at game times 0, 100 ms
	/// and 5 s). Identity for a light without a stage.
	/// </summary>
	public static (Vector3 S, Vector3 T) MatrixOf( MaterialStage stage, float seconds, IReadOnlyList<float> parms, IReadOnlyList<float> globals = null, float sound = 1 )
	{
		if ( stage is null || stage.Matrix.IsIdentity )
			return (new Vector3( 1, 0, 0 ), new Vector3( 0, 1, 0 ));
		var m = stage.Matrix;
		float E( Expression x ) => x.Evaluate( seconds, parms, globals, sound );
		return (new Vector3( E( m.M00 ), E( m.M01 ), E( m.M02 ) ), new Vector3( E( m.M10 ), E( m.M11 ), E( m.M12 ) ));
	}

	/// <summary>
	/// How a light stage's image repeats, for the record: as the stage says, else as its material says, else it wraps.
	/// <c>alphaZeroClamp</c> only clears alpha, which a light doesn't use, so it clamps.
	/// </summary>
	public static int RepeatOf( MaterialStage stage, MaterialDecl material ) => (stage?.Repeat ?? material?.Repeat ?? TextureRepeat.Wrap) switch
	{
		TextureRepeat.Wrap => 0,
		TextureRepeat.ZeroClamp => 2,
		_ => 1,
	};

	/// <summary>A new texture matrix for a light with one stage, written to the record if it changed.</summary>
	internal void SetMatrix( Vector3 s, Vector3 t ) => SetStages( s, t, default, default, default );

	/// <summary>A new texture matrix, and the other stage's colour and matrix, written to the record if any changed.</summary>
	internal void SetStages( Vector3 s, Vector3 t, Vector3 secondColor, Vector3 secondS, Vector3 secondT )
	{
		using var profile = ScopeSetMatrix.Start();
		if ( s == MatrixS && t == MatrixT && (!HasSecond || SecondIs( secondColor, secondS, secondT )) )
			return;
		(MatrixS, MatrixT) = (s, t);
		if ( HasSecond )
			SetSecond( secondColor, secondS, secondT );
		Rewrite();
	}

	bool SecondIs( Vector3 color, Vector3 s, Vector3 t ) => (Vector3)SecondLight == color * MapBuilder.LightScale && (Vector3)SecondS == s && (Vector3)SecondT == t;

	void SetSecond( Vector3 color, Vector3 s, Vector3 t ) =>
		(SecondLight, SecondS, SecondT) = (new Vector4( color * MapBuilder.LightScale, SecondLight.w ), new Vector4( s, SecondS.w ), new Vector4( t, 0 ));

	/// <summary>Which stage lights beside the first, or none.</summary>
	internal void SetSecond( MaterialStage stage, MaterialDecl material, Texture image, Vector3 color, Vector3 s, Vector3 t )
	{
		HasSecond = stage is not null;
		if ( !HasSecond )
			return;
		SecondLight = new Vector4( 0, 0, 0, image?.Index ?? -1 );
		SecondS = new Vector4( 0, 0, 0, RepeatOf( stage, material ) );
		SetSecond( color, s, t );
	}

	/// <summary>
	/// What a light's fog strength is set to so that the shader finds a record: one and a little more, which is as
	/// strong as fog is by default. Null if the record's index doesn't fit.
	/// </summary>
	public static float? StrengthFor( Texture record ) =>
		record is null || record.Index <= 0 || record.Index >= 1 << 17 ? null : 1 + ((record.Index << 3) | Tag) / (float)(1 << 20);

	Vector3 WorldOrigin => WorldTransform.PointToWorld( Origin );

	float[] WorldData
	{
		get
		{
			var data = new float[AllTexels * 4];
			WriteWorld( data );
			return data;
		}
	}

	void WriteWorld( Span<float> into )
	{
		Write( into, new LightPlanes( S, T, Q, Falloff ).ToWorld( WorldRotation * Turn, WorldOrigin ), Image, FalloffImage, Ambient,
			Parallel.IsNearlyZero() ? WorldPosition : WorldOrigin + WorldRotation * Turn * Parallel * ParallelDistance, MatrixS, MatrixT, Repeat );
		into[Texels * 4 - 1] = HasSecond ? 1 : 0;
		var second = into[(Texels * 4)..];
		(second[0], second[1], second[2], second[3]) = (SecondLight.x, SecondLight.y, SecondLight.z, SecondLight.w);
		(second[4], second[5], second[6], second[7]) = (SecondS.x, SecondS.y, SecondS.z, SecondS.w);
		(second[8], second[9], second[10], second[11]) = (SecondT.x, SecondT.y, SecondT.z, SecondT.w);
	}

	protected override void OnEnabled()
	{
		// Enabled again (it's disabled while the light is off): the light may have moved meanwhile, and OnPreRender doesn't
		// run while it's disabled, so the record is written again rather than taken as up to date.
		if ( record is not null )
			Rewrite();
		else
		{
			record = Texture.Create( AllTexels, 1, ImageFormat.RGBA32323232F ).WithName( $"{GameObject.Name} record" )
				.WithData( WorldData ).Finish();
			written = WorldTransform;
		}
		// The light may be off now (start_off), and be turned on later.
		if ( Components.Get<Light>( FindMode.EverythingInSelf ) is { } light && StrengthFor( record ) is { } strength )
			light.FogStrength = strength;
	}

	protected override void OnDestroy()
	{
		record?.Dispose();
		record = null;
	}

	protected override void OnPreRender() => RewriteIfMoved();

	/// <summary>Writes the record again if the light has moved since it was last written (for a light moved after its own <see cref="OnPreRender"/> ran).</summary>
	internal void RewriteIfMoved()
	{
		if ( record is null || WorldTransform == written )
			return;
		Rewrite();
	}

	/// <summary>Writes the record again now, after its planes or images changed (a light's radius or material, see <see cref="Doom3Light"/>).</summary>
	internal void Rewrite()
	{
		if ( record is null )
			return;
		using var profile = ScopeRewrite.Start();
		written = WorldTransform;
		// Into one buffer kept with the record: a moving light writes every frame it moves.
		WriteWorld( scratch ??= new float[AllTexels * 4] );
		record.Update<float>( scratch );
	}
}
