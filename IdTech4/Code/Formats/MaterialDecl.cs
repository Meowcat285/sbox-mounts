namespace IdTech4.Formats;

public enum StageKind { Ambient, Bump, Diffuse, Specular }

public enum BlendFactor { Zero, One, SourceColor, InverseSourceColor, SourceAlpha, InverseSourceAlpha, DestColor, InverseDestColor, DestAlpha, InverseDestAlpha, SourceAlphaSaturate }

public enum VertexColorMode { None, Modulate, Inverse }

public enum TexGen { Explicit, Normal, Reflect, Skybox, WobbleSky, Screen }

public enum TextureRepeat { Wrap, Clamp, ZeroClamp, AlphaZeroClamp }

[Flags]
public enum ColorMask { None = 0, Red = 1, Green = 2, Blue = 4, Alpha = 8, Depth = 16, Color = Red | Green | Blue }

/// <summary>How a light that's drawn with a material lights what's around it.</summary>
public enum LightKind { Normal, Ambient, Fog, Blend }

public enum DeformKind { None, Sprite, Tube, Flare, Expand, Move, Turbulence, EyeBall, Particle }

/// <summary>
/// What a material's declaration says it covers, as Doom3.exe stores it (material +0xC0): <c>forceOpaque</c> writes 1
/// (0x48a92c), a stage's <c>alphaTest</c> 2 (0x489c13), <c>translucent</c> 3 (0x48a8aa), each as it's read, so the last
/// one wins. Only when none was written does the game work it out from the stages after parsing (0x48b0e9).
/// </summary>
public enum Coverage { Unset, Opaque, Perforated, Translucent }

/// <summary>
/// The first two rows of what texture coordinates are transformed by.
/// </summary>
public sealed record TextureMatrix( Expression M00, Expression M01, Expression M02, Expression M10, Expression M11, Expression M12 )
{
	public static readonly TextureMatrix Identity = new( 1, 0, 0, 0, 1, 0 );

	public static TextureMatrix Translate( Expression x, Expression y ) => new( 1, 0, x, 0, 1, y );
	public static TextureMatrix Scale( Expression x, Expression y ) => new( x, 0, 0, 0, y, 0 );
	public static TextureMatrix CenterScale( Expression x, Expression y ) => new( x, 0, Expression.Half - Expression.Half * x, 0, y, Expression.Half - Expression.Half * y );
	public static TextureMatrix Shear( Expression x, Expression y ) => new( 1, x, x * -0.5f, y, 1, y * -0.5f );

	public static TextureMatrix Rotate( Expression sin, Expression cos ) => new(
		cos, Expression.Zero - sin, Expression.Half + (Expression.Half * sin - Expression.Half * cos),
		sin, cos, Expression.Half - (Expression.Half * sin + Expression.Half * cos) );

	/// <summary>With something done before it.</summary>
	public TextureMatrix After( TextureMatrix other ) => new(
		M00 * other.M00 + M01 * other.M10, M00 * other.M01 + M01 * other.M11, M00 * other.M02 + M01 * other.M12 + M02,
		M10 * other.M00 + M11 * other.M10, M10 * other.M01 + M11 * other.M11, M10 * other.M02 + M11 * other.M12 + M12 );

	public IReadOnlyList<Expression> Rows => [M00, M01, M02, M10, M11, M12];

	public bool IsIdentity => M00.Is( 1 ) && M01.Is( 0 ) && M02.Is( 0 ) && M10.Is( 0 ) && M11.Is( 1 ) && M12.Is( 0 );
}

/// <summary>
/// One of the times that a material is drawn.
/// </summary>
public sealed class MaterialStage
{
	public StageKind Kind;
	public ImageProgram Image;
	/// <summary>What the paths of the faces of a cube start with.</summary>
	public string Cube;
	/// <summary>Whether the cube's faces are named by where a camera points, rather than by their axes.</summary>
	public bool IsCameraCube;
	public bool IsVideo;
	/// <summary>A <c>videoMap</c>'s file, with <c>video/</c> in front when it has no folder, as Doom3.exe does (0x4751a6).</summary>
	public string Video;
	/// <summary>Whether the video starts again at its end (<c>videoMap loop</c>).</summary>
	public bool VideoLoops;
	public bool IsRenderMap;
	/// <summary>The name of the fragment program that draws it, if it has one of its own.</summary>
	public string Program;
	public readonly Dictionary<int, ImageProgram> FragmentMaps = [];
	public Dictionary<int, Expression[]> VertexParms = [];
	public BlendFactor Source = BlendFactor.One, Dest = BlendFactor.Zero;
	public bool IsIgnoringAlphaTest;
	public Expression[] Color = [Expression.One, Expression.One, Expression.One, Expression.One];
	public VertexColorMode VertexColor;
	public Expression AlphaTest;
	public Expression Condition = Expression.One;
	public TextureMatrix Matrix = TextureMatrix.Identity;
	public TexGen TexGen;
	public TextureRepeat? Repeat;
	public ColorMask Mask;
	public bool HasPolygonOffset;

	public bool IsOpaque => Source == BlendFactor.One && Dest == BlendFactor.Zero;

	/// <summary>Whether it's never drawn.</summary>
	public bool IsOff => Condition.Is( 0 ) || Source == BlendFactor.Zero && Dest == BlendFactor.One && AlphaTest is null;

	IEnumerable<Expression> Expressions => Color.Concat( Matrix.Rows ).Append( Condition ).Concat( VertexParms.Values.SelectMany( x => x ) )
		.Concat( AlphaTest is null ? [] : [AlphaTest] );

	/// <summary>Whether anything of it reads the parms of what it's drawn on.</summary>
	public bool HasParms => Expressions.Any( x => x.HasParms );

	/// <summary>Whether anything of it reads a global parm (<c>global0</c> to <c>global7</c>).</summary>
	public bool HasGlobals => Expressions.Any( x => x.HasGlobals );

	/// <summary>
	/// The same, with the parms of what it's drawn on bound in, and <paramref name="timeOffset"/> added to the time it
	/// reads (see <see cref="Expression.Bind"/>).
	/// </summary>
	public MaterialStage Bind( IReadOnlyList<float> parms, float timeOffset = 0 ) => Bind( parms, timeOffset, false );

	/// <summary>
	/// The same with only its condition's parms bound in (no time offset), if its condition reads parms alone
	/// (<see cref="HasParmCondition"/>): the rest still reads its parms, which a live material then takes as numbers
	/// (see <see cref="MaterialDecl.BindConditions"/>). A material with a condition that reads parms and the time is bound
	/// whole instead (<c>LiveMaterial</c>).
	/// </summary>
	public MaterialStage BindCondition( IReadOnlyList<float> parms ) => Bind( parms, 0, true );

	/// <summary>
	/// Whether its condition reads parms and nothing else that changes as it's drawn (the time, global parms, sound): one
	/// that decides from the parms alone whether it's drawn.
	/// </summary>
	public bool HasParmCondition => Condition.HasParms && !Condition.HasTime && !Condition.HasGlobals && !Condition.HasSound;

	MaterialStage Bind( IReadOnlyList<float> parms, float timeOffset, bool conditionOnly )
	{
		var stage = new MaterialStage
		{
			Kind = Kind, Image = Image, Cube = Cube, IsCameraCube = IsCameraCube, IsVideo = IsVideo, Video = Video, VideoLoops = VideoLoops, IsRenderMap = IsRenderMap,
			Program = Program, Source = Source, Dest = Dest, IsIgnoringAlphaTest = IsIgnoringAlphaTest, VertexColor = VertexColor,
			TexGen = TexGen, Repeat = Repeat, Mask = Mask, HasPolygonOffset = HasPolygonOffset,
		};
		foreach ( var (index, map) in FragmentMaps )
			stage.FragmentMaps[index] = map;
		if ( conditionOnly )
		{
			stage.Color = Color;
			stage.AlphaTest = AlphaTest;
			stage.Condition = HasParmCondition ? Condition.Bind( parms ) : Condition;
			stage.Matrix = Matrix;
			stage.VertexParms = VertexParms;
			return stage;
		}
		stage.Color = Color.Select( x => x.Bind( parms, timeOffset ) ).ToArray();
		stage.AlphaTest = AlphaTest?.Bind( parms, timeOffset );
		stage.Condition = Condition.Bind( parms, timeOffset );
		stage.Matrix = new TextureMatrix( Matrix.M00.Bind( parms, timeOffset ), Matrix.M01.Bind( parms, timeOffset ), Matrix.M02.Bind( parms, timeOffset ),
			Matrix.M10.Bind( parms, timeOffset ), Matrix.M11.Bind( parms, timeOffset ), Matrix.M12.Bind( parms, timeOffset ) );
		stage.VertexParms = VertexParms.ToDictionary( x => x.Key, x => x.Value.Select( y => y.Bind( parms, timeOffset ) ).ToArray() );
		return stage;
	}
}

/// <summary>
/// A material, as it's declared.
/// </summary>
public sealed class MaterialDecl
{
	public string Name { get; private set; }
	public List<MaterialStage> Stages { get; private set; } = [];

	/// <summary>
	/// The last of <c>translucent</c>, <c>forceOpaque</c> and a stage's <c>alphaTest</c> in the declaration: a
	/// <c>translucent</c> material with an alpha-tested stage after it (the video disk's disc) is perforated in the game.
	/// </summary>
	public Coverage DeclaredCoverage { get; private set; }
	public bool IsTwoSided { get; private set; }
	public bool IsBackSided { get; private set; }
	public bool IsNonSolid { get; private set; }
	public bool IsCollisionOnly { get; private set; }
	public bool IsGui { get; private set; }
	/// <summary>
	/// What <c>guiSurf</c> says is drawn on it: <c>entity</c>, <c>entity2</c> or <c>entity3</c> for the GUI that the
	/// entity's <c>gui</c>, <c>gui2</c> or <c>gui3</c> names, or a <c>.gui</c> file's path.
	/// </summary>
	public string GuiSurf { get; private set; }
	public bool IsLight { get; private set; }
	public LightKind LightKind { get; private set; }

	/// <summary>How a light fades along its own vertical, or toward its end if it's projected. Null for the default.</summary>
	public ImageProgram FalloffImage { get; private set; }

	/// <summary>Whether players collide with it, even if nothing else does.</summary>
	public bool IsPlayerClip { get; private set; }

	/// <summary>It stops monsters.</summary>
	public bool IsMonsterClip { get; private set; }
	public bool IsDecal { get; private set; }
	public bool HasPolygonOffset { get; private set; }
	public bool HasUnsmoothedTangents { get; private set; }
	/// <summary>Whether it names a <c>renderbump</c> (anything after the keyword; Doom3.exe keeps the rest of the line, 0x48ac36).
	/// LightWave's and Maya's models generate the normals of such surfaces instead of using the file's (see <see cref="Lwo"/>
	/// and <see cref="Ma"/>).</summary>
	public bool HasRenderBump { get; private set; }
	/// <summary>
	/// Whether it casts shadows: not if it's <c>noShadows</c>, <c>twoSided</c>, <c>backSided</c> or a decal, nor if it's
	/// translucent, which Doom3.exe makes <c>noShadows</c> once the material is parsed (0x48b157 sets the same bit, +0x68 4,
	/// as the keyword at 0x48a7a4). <c>forceShadows</c> isn't looked at: no translucent material has it.
	/// </summary>
	public bool CastsShadows => declaresShadows && !IsTranslucent;
	bool declaresShadows = true;

	/// <summary>Whether it's <c>forceShadows</c> (Doom3.exe 0x48a843 sets +0x68 bit 8).</summary>
	public bool HasForceShadows { get; private set; }

	/// <summary>
	/// Whether a light with it casts shadows as the renderer asks it (Doom3.exe 0x4cb76f and 0x4b8b3e): <c>forceShadows</c>, or
	/// none of <c>fogLight</c>, <c>blendLight</c>, <c>ambientLight</c> and the noShadows bit (<see cref="CastsShadows"/>).
	/// </summary>
	public bool IsShadowingLight => HasForceShadows || LightKind == LightKind.Normal && CastsShadows;

	/// <summary>
	/// Whether the game draws it over what's behind it. The last of <c>translucent</c>, <c>forceOpaque</c> and a stage's
	/// <c>alphaTest</c> decides, as in the game: the video disk's disc is translucent and then alpha-tested, and the game draws
	/// it as a perforated surface that hides the tray under it. After that the game makes whatever reads the screen translucent
	/// (0x48b234, 0x48b267); kept here for perforated ones, so the order rule never turns such a material opaque (none in the
	/// shipped files do). Those that declare none of them and aren't lit go by what's drawn first (0x48b0e9).
	/// </summary>
	public bool IsTranslucent
	{
		get
		{
			if ( DeclaredCoverage == Coverage.Opaque )
				return false;
			if ( DeclaredCoverage == Coverage.Translucent || DeclaredCoverage == Coverage.Perforated && ReadsScreen )
				return true;
			if ( IsLit )
				return false;
			var first = Stages.FirstOrDefault( x => !x.IsOff );
			return first is not null && (!first.IsOpaque || first.Program is not null);
		}
	}

	public TextureRepeat Repeat { get; private set; }
	public DeformKind Deform { get; private set; }
	public Expression[] DeformValues { get; private set; } = [];
	public string SurfaceType { get; private set; }
	public string Sort { get; private set; }
	public string EditorImage { get; private set; }

	/// <summary>Whether it's lit.</summary>
	public bool IsLit => Stages.Any( x => x.Kind != StageKind.Ambient );

	public bool IsSky => Stages.Any( x => x.TexGen is TexGen.Skybox or TexGen.WobbleSky );

	/// <summary>Whether there's nothing to be seen of it.</summary>
	public bool IsInvisible => Stages.Count == 0;

	/// <summary>Whether any of its stages draws with what's already on the screen, whether as its image or a program's.</summary>
	public bool ReadsScreen => Stages.Any( x => x.Image?.Name == CurrentRender || x.FragmentMaps.Values.Any( y => y.Name == CurrentRender ) );

	const string CurrentRender = "_currentrender";

	/// <summary>Where <see cref="SortOrder"/> puts what's drawn after everything else, with a copy of the screen.</summary>
	public const float PostProcessSort = 100;

	/// <summary>
	/// Where it's drawn among other materials, lowest first. From <c>Doom3.exe</c>: the <c>sort</c> keyword's names are
	/// subview -3, opaque 0, portalSky 1, decal 2, far 3, medium 4, close 5, almostNearest 6, nearest 7 and postProcess
	/// 100, or else a number (0x486400). Without it, it's decal if it has a polygon offset, medium if it's translucent
	/// and opaque otherwise; then anything that draws with <c>_currentRender</c> is postProcess, and translucent, unless
	/// it's portalSky (0x48b17c). The screen is copied for the first surface that's postProcess (0x4bd2c5).
	/// </summary>
	/// <param name="isTranslucent">Whether it's drawn over what's behind it.</param>
	public float SortOrder( bool isTranslucent )
	{
		float sort = Sort switch
		{
			null => HasPolygonOffset ? 2 : isTranslucent ? 4 : 0,
			"subview" => -3,
			"opaque" => 0,
			"portalsky" => 1,
			"decal" => 2,
			"far" => 3,
			"medium" => 4,
			"close" => 5,
			"almostnearest" => 6,
			"nearest" => 7,
			"postprocess" => PostProcessSort,
			_ => Lexer.TryParse( Sort, out float value ) ? value : 0
		};
		return ReadsScreen && sort != 1 ? PostProcessSort : sort;
	}

	MaterialDecl( string name ) => Name = name;

	/// <summary>The <c>spectrum</c> keyword's number, 0 by default: lights only light surfaces of their own spectrum.</summary>
	public int Spectrum { get; private set; }

	/// <summary>Whether anything of it reads the parms of what it's drawn on.</summary>
	public bool HasParms => hasParms ??= Stages.Any( x => x.HasParms ) || DeformValues.Any( x => x.HasParms );

	/// <summary>
	/// Whether any stage's colour, condition, alpha test, matrix or vertex parms read the time. Both are worked out once,
	/// when first asked after the declaration is read (as queries they'd run again on every parm change, every frame for an
	/// entity whose parms keep changing).
	/// </summary>
	public bool ReadsTime => readsTime ??= Stages.Any( x => x.Color.Any( y => y.HasTime ) || x.Condition.HasTime || x.AlphaTest?.HasTime == true
		|| x.Matrix.Rows.Any( y => y.HasTime ) || x.VertexParms.Values.Any( y => y.Any( z => z.HasTime ) ) );

	bool? hasParms, readsTime;

	/// <summary>Whether anything of it reads a global parm, which <c>sys.setShaderParm</c> changes while the map runs.</summary>
	public bool HasGlobals => Stages.Any( x => x.HasGlobals );

	/// <summary>
	/// The same, with the parms of what it's drawn on bound in, under another name (it's a material of its own), and
	/// <paramref name="timeOffset"/> added to the time it reads.
	/// </summary>
	public MaterialDecl Bind( string name, IReadOnlyList<float> parms, float timeOffset = 0 )
	{
		var material = new MaterialDecl( name )
		{
			DeclaredCoverage = DeclaredCoverage, IsTwoSided = IsTwoSided, IsBackSided = IsBackSided,
			IsNonSolid = IsNonSolid, IsCollisionOnly = IsCollisionOnly, IsGui = IsGui, GuiSurf = GuiSurf, IsLight = IsLight, LightKind = LightKind,
			FalloffImage = FalloffImage, IsPlayerClip = IsPlayerClip, IsMonsterClip = IsMonsterClip, IsDecal = IsDecal, HasPolygonOffset = HasPolygonOffset,
			HasUnsmoothedTangents = HasUnsmoothedTangents, HasRenderBump = HasRenderBump, declaresShadows = declaresShadows, HasForceShadows = HasForceShadows, Repeat = Repeat, Deform = Deform,
			SurfaceType = SurfaceType, Sort = Sort, EditorImage = EditorImage, Spectrum = Spectrum,
		};
		material.Stages = Stages.Select( x => x.Bind( parms, timeOffset ) ).ToList();
		material.DeformValues = DeformValues.Select( x => x.Bind( parms, timeOffset ) ).ToArray();
		return material;
	}

	/// <summary>
	/// The same, under the same name, with only its stages' conditions bound to these parms: what stages it draws (and so its
	/// features and images) is then fixed, and everything else still reads its parms, as a live material that takes them as
	/// numbers needs (<c>LiveMaterial</c>).
	/// </summary>
	public MaterialDecl BindConditions( IReadOnlyList<float> parms )
	{
		var material = Bind( Name, parms );
		material.Stages = Stages.Select( x => x.BindCondition( parms ) ).ToList();
		material.DeformValues = DeformValues;
		return material;
	}

	/// <summary>
	/// Which parms its stages' conditions read when they don't read the time too (those are bound in by
	/// <see cref="BindConditions"/>), a bit each (parm 0 is bit 0).
	/// </summary>
	public ulong ConditionParms
	{
		get
		{
			ulong mask = 0;
			foreach ( var stage in Stages )
				if ( stage.HasParmCondition )
					mask |= stage.Condition.ParmsRead;
			return mask;
		}
	}

	/// <summary>What images that no material was declared for are drawn with.</summary>
	public static MaterialDecl Implicit( string name )
	{
		var material = new MaterialDecl( name );
		material.Stages.Add( new MaterialStage { Kind = StageKind.Diffuse, Image = ImageProgram.Of( name ) } );
		material.AddImplicitStages();
		return material;
	}

	/// <summary>Parse a material, whose name has been read.</summary>
	public static MaterialDecl Parse( string name, Lexer lexer, Func<string, Table> findTable )
	{
		var material = new MaterialDecl( name );
		lexer.Expect( "{" );
		while ( !lexer.TryTake( "}" ) )
		{
			if ( lexer.TryTake( "{" ) )
			{
				var stage = ParseStage( lexer, findTable );
				material.Stages.Add( stage );
				if ( stage.AlphaTest is not null )
					material.DeclaredCoverage = Coverage.Perforated;
			}
			else
				material.ParseKeyword( lexer, findTable );
		}
		material.AddImplicitStages();
		return material;
	}

	void ParseKeyword( Lexer lexer, Func<string, Table> findTable )
	{
		var token = lexer.Next();
		var keyword = token.Text.ToLowerInvariant();
		switch ( keyword )
		{
			case "translucent": DeclaredCoverage = Coverage.Translucent; break;
			case "forceopaque": DeclaredCoverage = Coverage.Opaque; break;
			case "twosided": IsTwoSided = true; declaresShadows = false; break;
			case "backsided": IsBackSided = true; declaresShadows = false; break;
			case "nonsolid": IsNonSolid = true; break;
			case "collision": IsCollisionOnly = true; break;
			case "noshadows": declaresShadows = false; break;
			case "forceshadows": HasForceShadows = true; break;
			case "unsmoothedtangents": HasUnsmoothedTangents = true; break;
			case "renderbump":
				HasRenderBump = lexer.IsSameLine && !lexer.Peek.Is( "{" ) && !lexer.Peek.Is( "}" );
				lexer.SkipLine();
				break;
			case "clamp": Repeat = TextureRepeat.Clamp; break;
			case "zeroclamp": Repeat = TextureRepeat.ZeroClamp; break;
			case "alphazeroclamp": Repeat = TextureRepeat.AlphaZeroClamp; break;
			case "lightfalloffimage": IsLight = true; FalloffImage = ImageProgram.Parse( lexer ); break;
			case "foglight": IsLight = true; LightKind = LightKind.Fog; break;
			case "blendlight": IsLight = true; LightKind = LightKind.Blend; break;
			case "ambientlight": IsLight = true; LightKind = LightKind.Ambient; break;
			case "playerclip": IsPlayerClip = true; break;
			case "monsterclip": IsMonsterClip = true; break;
			case "guisurf":
				IsGui = true;
				GuiSurf = lexer.IsSameLine && !lexer.Peek.Is( "{" ) && !lexer.Peek.Is( "}" ) ? lexer.Next().Text.ToLowerInvariant() : "entity";
				lexer.SkipLine();
				break;
			case "diffusemap": Stages.Add( new MaterialStage { Kind = StageKind.Diffuse, Image = ImageProgram.Parse( lexer ) } ); break;
			case "specularmap": Stages.Add( new MaterialStage { Kind = StageKind.Specular, Image = ImageProgram.Parse( lexer ) } ); break;
			case "bumpmap": Stages.Add( new MaterialStage { Kind = StageKind.Bump, Image = ImageProgram.Parse( lexer ) } ); break;
			case "decal_macro":
				IsDecal = HasPolygonOffset = IsNonSolid = true;
				declaresShadows = false;
				break;
			case "polygonoffset": HasPolygonOffset = true; lexer.SkipLine(); break;
			case "sort": Sort = lexer.Next().Text.ToLowerInvariant(); lexer.SkipLine(); break;
			case "deform": ParseDeform( lexer, findTable ); break;
			case "qer_editorimage": EditorImage = lexer.IsSameLine ? lexer.Next().Text : null; lexer.SkipLine(); break;
			// A light and a surface light each other only with the same spectrum (dhewm3's light dump of fx/teleporter: its
			// lights/spectrumlight, spectrum 1, lit 0 surfaces where lights/squareblast lit the floor). Read for fx lights.
			case "spectrum":
				if ( lexer.IsSameLine && Lexer.TryParse( lexer.Peek.Text, out float spectrum ) )
				{
					Spectrum = (int)spectrum;
					lexer.Next();
				}
				lexer.SkipLine();
				break;
			default:
				if ( SurfaceTypes.Declared.Contains( keyword ) ) SurfaceType = keyword;
				// Nothing else makes a difference to how it looks.
				else if ( !token.Is( "{" ) && keyword is "description" or "decalinfo" ) lexer.SkipLine();
				break;
		}
	}

	void ParseDeform( Lexer lexer, Func<string, Table> findTable )
	{
		Deform = lexer.Next().Text.ToLowerInvariant() switch
		{
			"sprite" => DeformKind.Sprite,
			"tube" => DeformKind.Tube,
			"flare" => DeformKind.Flare,
			"expand" => DeformKind.Expand,
			"move" => DeformKind.Move,
			"turbulent" => DeformKind.Turbulence,
			"eyeball" => DeformKind.EyeBall,
			"particle" or "particle2" => DeformKind.Particle,
			_ => DeformKind.None
		};
		if ( Deform is DeformKind.Flare or DeformKind.Expand or DeformKind.Move )
			DeformValues = [Expression.Parse( lexer, findTable )];
		else
			lexer.SkipLine();
	}

	static MaterialStage ParseStage( Lexer lexer, Func<string, Table> findTable )
	{
		var stage = new MaterialStage();
		Expression Read() => Expression.Parse( lexer, findTable );
		(Expression, Expression) ReadPair()
		{
			var first = Read();
			lexer.Expect( "," );
			return (first, Read());
		}
		void Transform( TextureMatrix matrix ) => stage.Matrix = stage.Matrix.After( matrix );

		while ( !lexer.TryTake( "}" ) )
		{
			var token = lexer.Next();
			switch ( token.Text.ToLowerInvariant() )
			{
				case "{": lexer.SkipBlock(); break;
				case "map":
					stage.Image = ParseImage( stage, lexer );
					break;
				case "cubemap" or "cameracubemap":
					stage.IsCameraCube = token.Is( "cameracubemap" );
					stage.Cube = ParseImage( stage, lexer ).Name;
					break;
				case "videomap":
				{
					// From 0x48900c: an optional "loop", then the file.
					stage.IsVideo = true;
					var file = lexer.Next().Text;
					if ( file.Equals( "loop", StringComparison.OrdinalIgnoreCase ) && lexer.IsSameLine )
					{
						stage.VideoLoops = true;
						file = lexer.Next().Text;
					}
					file = file.Replace( '\\', '/' );
					stage.Video = file.Contains( '/' ) ? file : "video/" + file;
					lexer.SkipLine();
					break;
				}
				case "soundmap" or "remoterendermap" or "mirrorrendermap" or "xrayrendermap":
					stage.IsRenderMap = true;
					lexer.SkipLine();
					break;
				case "blend": ParseBlend( stage, lexer ); break;
				case "ignorealphatest": stage.IsIgnoringAlphaTest = true; break;
				case "alphatest": stage.AlphaTest = Read(); break;
				case "if": stage.Condition = Read(); break;
				case "red": stage.Color[0] = Read(); break;
				case "green": stage.Color[1] = Read(); break;
				case "blue": stage.Color[2] = Read(); break;
				case "alpha": stage.Color[3] = Read(); break;
				case "rgb": stage.Color[0] = stage.Color[1] = stage.Color[2] = Read(); break;
				case "rgba": stage.Color[0] = stage.Color[1] = stage.Color[2] = stage.Color[3] = Read(); break;
				case "color":
					for ( int i = 0; i < 4; i++ )
					{
						if ( i > 0 ) lexer.TryTake( "," );
						stage.Color[i] = Read();
					}
					break;
				// The colour of what it's drawn on, and its alpha: white for whatever has none of its own.
				case "colored": stage.Color = [new Expression.Parm( 0 ), new Expression.Parm( 1 ), new Expression.Parm( 2 ), new Expression.Parm( 3 )]; break;
				case "vertexcolor": stage.VertexColor = VertexColorMode.Modulate; break;
				case "inversevertexcolor": stage.VertexColor = VertexColorMode.Inverse; break;
				case "clamp": stage.Repeat = TextureRepeat.Clamp; break;
				case "noclamp": stage.Repeat = TextureRepeat.Wrap; break;
				case "zeroclamp": stage.Repeat = TextureRepeat.ZeroClamp; break;
				case "alphazeroclamp": stage.Repeat = TextureRepeat.AlphaZeroClamp; break;
				case "maskred": stage.Mask |= ColorMask.Red; break;
				case "maskgreen": stage.Mask |= ColorMask.Green; break;
				case "maskblue": stage.Mask |= ColorMask.Blue; break;
				case "maskcolor": stage.Mask |= ColorMask.Color; break;
				case "maskalpha": stage.Mask |= ColorMask.Alpha; break;
				case "maskdepth": stage.Mask |= ColorMask.Depth; break;
				case "privatepolygonoffset": stage.HasPolygonOffset = true; lexer.SkipLine(); break;
				case "program" or "fragmentprogram": stage.Program = lexer.Next().Text.ToLowerInvariant(); break;
				case "vertexprogram" or "megatexture": lexer.Next(); break;
				case "fragmentmap":
				{
					int index = lexer.ReadInt();
					stage.FragmentMaps[index] = ParseImage( stage, lexer );
					break;
				}
				case "vertexparm":
				{
					int index = lexer.ReadInt();
					var values = new List<Expression> { Read() };
					while ( lexer.TryTake( "," ) )
						values.Add( Read() );
					stage.VertexParms[index] = values.ToArray();
					break;
				}
				case "screen": stage.TexGen = TexGen.Screen; break;
				case "texgen":
					stage.TexGen = lexer.Next().Text.ToLowerInvariant() switch
					{
						"normal" => TexGen.Normal,
						"reflect" => TexGen.Reflect,
						"skybox" => TexGen.Skybox,
						"wobblesky" => TexGen.WobbleSky,
						"screen" => TexGen.Screen,
						_ => TexGen.Explicit
					};
					// How the sky wobbles.
					lexer.SkipLine();
					break;
				case "scroll" or "translate":
				{
					var (x, y) = ReadPair();
					Transform( TextureMatrix.Translate( x, y ) );
					break;
				}
				case "scale":
				{
					var (x, y) = ReadPair();
					Transform( TextureMatrix.Scale( x, y ) );
					break;
				}
				case "centerscale":
				{
					var (x, y) = ReadPair();
					Transform( TextureMatrix.CenterScale( x, y ) );
					break;
				}
				case "shear":
				{
					var (x, y) = ReadPair();
					Transform( TextureMatrix.Shear( x, y ) );
					break;
				}
				case "rotate":
				{
					var turns = Read();
					if ( findTable( "sintable" ) is { } sin && findTable( "costable" ) is { } cos )
						Transform( TextureMatrix.Rotate( Expression.Find( sin, turns ), Expression.Find( cos, turns ) ) );
					break;
				}
				case "name": lexer.SkipLine(); break;
			}
		}
		return stage;
	}

	/// <summary>Parse an image, whose settings can come before it.</summary>
	static ImageProgram ParseImage( MaterialStage stage, Lexer lexer )
	{
		while ( true )
		{
			var token = lexer.Peek;
			if ( token.Is( "clamp" ) ) stage.Repeat = TextureRepeat.Clamp;
			else if ( token.Is( "noclamp" ) ) stage.Repeat = TextureRepeat.Wrap;
			else if ( token.Is( "zeroclamp" ) ) stage.Repeat = TextureRepeat.ZeroClamp;
			else if ( token.Is( "alphazeroclamp" ) ) stage.Repeat = TextureRepeat.AlphaZeroClamp;
			else if ( token.Is( "cubemap" ) || token.Is( "cameracubemap" ) ) stage.IsCameraCube = token.Is( "cameracubemap" );
			else if ( !new[] { "nearest", "linear", "forcehighquality", "highquality", "uncompressed", "nopicmip" }.Any( x => token.Is( x ) ) ) break;
			lexer.Next();
		}
		return ImageProgram.Parse( lexer );
	}

	static void ParseBlend( MaterialStage stage, Lexer lexer )
	{
		var name = lexer.Next().Text.ToLowerInvariant();
		switch ( name )
		{
			case "blend": (stage.Source, stage.Dest) = (BlendFactor.SourceAlpha, BlendFactor.InverseSourceAlpha); return;
			case "add": (stage.Source, stage.Dest) = (BlendFactor.One, BlendFactor.One); return;
			case "filter" or "modulate": (stage.Source, stage.Dest) = (BlendFactor.DestColor, BlendFactor.Zero); return;
			case "none": (stage.Source, stage.Dest) = (BlendFactor.Zero, BlendFactor.One); return;
			case "bumpmap": stage.Kind = StageKind.Bump; return;
			case "diffusemap": stage.Kind = StageKind.Diffuse; return;
			case "specularmap": stage.Kind = StageKind.Specular; return;
		}

		stage.Source = Factor( name );
		lexer.Expect( "," );
		stage.Dest = Factor( lexer.Next().Text.ToLowerInvariant() );

		static BlendFactor Factor( string name ) => name switch
		{
			"gl_zero" => BlendFactor.Zero,
			"gl_one" => BlendFactor.One,
			"gl_src_color" => BlendFactor.SourceColor,
			"gl_one_minus_src_color" => BlendFactor.InverseSourceColor,
			"gl_src_alpha" => BlendFactor.SourceAlpha,
			"gl_one_minus_src_alpha" => BlendFactor.InverseSourceAlpha,
			"gl_dst_color" => BlendFactor.DestColor,
			"gl_one_minus_dst_color" => BlendFactor.InverseDestColor,
			"gl_dst_alpha" => BlendFactor.DestAlpha,
			"gl_one_minus_dst_alpha" => BlendFactor.InverseDestAlpha,
			"gl_src_alpha_saturate" => BlendFactor.SourceAlphaSaturate,
			_ => throw new InvalidDataException( $"Unknown blend {name}" )
		};
	}

	/// <summary>What's lit needs normals, and some color unless it has highlights or reflections instead.</summary>
	void AddImplicitStages()
	{
		if ( !IsLit )
			return;
		if ( Stages.All( x => x.Kind != StageKind.Bump ) )
			Stages.Add( new MaterialStage { Kind = StageKind.Bump, Image = ImageProgram.Of( "_flat" ) } );
		if ( Stages.All( x => x.Kind is not (StageKind.Diffuse or StageKind.Specular) && x.TexGen != TexGen.Reflect ) )
			Stages.Add( new MaterialStage { Kind = StageKind.Diffuse, Image = ImageProgram.Of( "_white" ) } );
	}
}
