using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Builds a material out of how it's declared.
/// </summary>
/// <param name="name">The name that it's declared by.</param>
sealed class MaterialLoader( string name ) : WeakLoader<Material>
{
	protected override Material Create() => Host.Decls.FindMaterial( name ) is { } material ? Host.BuildMaterial( material ) : null;
}

/// <summary>
/// Sets up the shader for a material, which is split up into layers that are lit and stages that are drawn on top.
/// </summary>
sealed class MaterialBuilder( IdTech4Mount mount, MaterialDecl decl )
{
	public const string Shader = "shaders/idtech4/surface.shader";

	const int MaxLayers = 2, MaxStages = 4;
	const int LayerValues = 28, StageValues = 12;

	/// <summary>What alpha is compared with if it isn't tested.</summary>
	const float NoTest = -1;

	const int SourceTexture = 0, SourceReflection = 1, SourceNormal = 2;

	sealed class Layer
	{
		public MaterialStage Bump, Diffuse, Specular;
	}

	readonly List<Resource> used = [];
	Material material;

	/// <summary>
	/// What can't be changed on a material once it's made, or only at a cost: its features, its textures and how many
	/// stages it draws. Two builds with the same signature differ only in values that can be set on the same material (see
	/// <see cref="LiveMaterial"/>).
	/// </summary>
	readonly System.Text.StringBuilder signature = new();

	/// <summary>The plain values a build sets (vectors and floats), which a material of the same signature takes in place.</summary>
	readonly List<(string Name, Vector4 Value)> values = [];

	/// <summary>Only working out what would be set, without a material.</summary>
	bool dry;

	public string Signature => signature.ToString();

	/// <summary>The texture of the material's numbers, once it's built.</summary>
	public Texture Values { get; private set; }

	/// <summary>The global parms its numbers are written with (see <see cref="StageProgram.Globals"/>); null for 0.</summary>
	public IReadOnlyList<float> Globals { get; init; }

	/// <summary>The parms its numbers are written with, and what's added to its time (see <see cref="StageProgram.OwnParms"/>).</summary>
	public IReadOnlyList<float> OwnParms { get; init; }
	public float OwnTimeOffset { get; init; }

	/// <summary>Which of its numbers are its own parms (see <see cref="StageProgram.ParmPlaces"/>), once it's built or planned.</summary>
	public IReadOnlyList<(int Instruction, int Parm)> ParmPlaces { get; private set; }

	/// <summary>The texels of its numbers, once it's built with its own parms.</summary>
	public float[] Texels { get; private set; }

	/// <summary>
	/// What a build would set, without making anything: its <see cref="Signature"/>, the texels of its numbers and their
	/// size, and its <c>g_vCounts</c>.
	/// </summary>
	public (string Signature, float[] Texels, int Width, int Height, IReadOnlyList<(string Name, Vector4 Value)> Values) Plan()
	{
		dry = true;
		var (program, counts) = Setup();
		var texels = program.Texels( out int width, out int height );
		values.Add( ("g_vCounts", counts) );
		return (Signature, texels, width, height, values);
	}

	/// <summary>Sets a value that <see cref="Plan"/> gave on a material: floats are in the vector's x.</summary>
	public static void SetValue( Material material, string name, Vector4 value )
	{
		if ( name == "g_flDeform" )
			material.Set( name, value.x );
		else
			material.Set( name, value );
	}

	/// <summary>A material that's never seen.</summary>
	public static Material BuildInvisible( string path )
	{
		var material = Material.Create( path, Shader );
		var program = new StageProgram();
		program.Add( Enumerable.Repeat( Expression.Zero, MaxLayers * LayerValues + MaxStages * StageValues ) );
		material.SetFeature( "F_ALPHA_TEST", 1 );
		material.Set( "g_tValues", program.Build() );
		material.Set( "g_vCounts", Vector4.Zero );
		return material;
	}

	/// <param name="path">Its name, which it's known by.</param>
	/// <param name="dynamic">Whether its numbers can be written again later (see <see cref="LiveMaterial"/>).</param>
	public Material Build( string path, bool dynamic = false )
	{
		material = Material.Create( path, Shader );
		var (program, counts) = Setup();
		Values = program.Build( dynamic );
		if ( OwnParms is not null )
			Texels = program.Texels( out _, out _ );
		material.Set( "g_tValues", Values );
		used.Add( Values );
		material.Set( "g_vCounts", counts );
		Dependencies.Keep( material, used );
		return material;
	}

	/// <summary>Sets everything up but the material's numbers, which it gives with its <c>g_vCounts</c>.</summary>
	(StageProgram Program, Vector4 Counts) Setup()
	{
		var layers = SplitLayers().Take( MaxLayers ).ToArray();
		var stages = decl.Stages.Where( IsDrawn ).Take( MaxStages ).ToArray();
		var haze = decl.Stages.FirstOrDefault( x => !x.Condition.Is( 0 ) && x.Program?.StartsWith( "heathaze" ) == true );
		bool isTranslucent = IsTranslucent();
		bool isMultiplied = isTranslucent && layers.Length == 0 && haze is null && stages.Length > 0 && stages.All( OnlyDarkens );
		bool isTested = !isTranslucent && (layers.Any( x => x.Diffuse?.AlphaTest is not null ) || stages.Any( x => x.AlphaTest is not null ));

		SetFeature( "F_RENDER_BACKFACES", decl.IsTwoSided || decl.IsBackSided || decl.Deform is DeformKind.Sprite or DeformKind.Tube ? 1 : 0 );
		SetFeature( "F_TRANSLUCENT", isMultiplied ? 2 : isTranslucent ? 1 : 0 );
		SetFeature( "F_ALPHA_TEST", isTested ? 1 : 0 );
		SetFeature( "F_TWO_LAYERS", layers.Length > 1 ? 1 : 0 );
		SetFeature( "F_HEAT_HAZE", haze is not null && isTranslucent && layers.Length < 2 ? 1 : 0 );

		var program = new StageProgram { Globals = Globals, OwnParms = OwnParms, OwnTimeOffset = OwnTimeOffset };
		SetLayers( program, layers );
		SetStages( program, stages );
		if ( haze is not null && isTranslucent )
			SetHaze( haze );
		ParmPlaces = program.ParmPlaces;

		signature.Append( "stages=" ).Append( stages.Length ).Append( ';' );
		Set( "g_flDeform", decl.Deform switch { DeformKind.Sprite => 1f, DeformKind.Tube => 2f, _ => 0f } );
		if ( !dry )
		{
			// Shaders ask for this themselves, but materials made at runtime don't pick that up.
			material.Attributes.Set( "NeedsLightProbe", true );
			// The same for what's blended: the scene's objects take whether they're translucent from this, and draw what isn't
			// in the depth prepass, which hides everything behind glass in the editor's view (renders of a single camera don't
			// go by it, so they look right).
			if ( isTranslucent )
				material.Attributes.Set( "translucent", 1 );
		}
		return (program, new Vector4( stages.Length, program.InstructionCount, 0, 0 ));
	}

	void SetFeature( string name, int value )
	{
		signature.Append( name ).Append( '=' ).Append( value ).Append( ';' );
		if ( !dry )
			material.SetFeature( name, value );
	}

	void Set( string name, Vector4 value )
	{
		values.Add( (name, value) );
		if ( !dry )
			material.Set( name, value );
	}

	void Set( string name, float value )
	{
		values.Add( (name, new Vector4( value, 0, 0, 0 )) );
		if ( !dry )
			material.Set( name, value );
	}

	/// <summary>Whether a stage is one of those on top that there's anything to be seen of.</summary>
	bool IsDrawn( MaterialStage stage ) => stage.Kind == StageKind.Ambient && !stage.IsOff && !stage.IsVideo && !stage.IsRenderMap && stage.Program is null
		&& (stage.Cube is not null ? stage.TexGen is TexGen.Reflect or TexGen.Normal : stage.Image is not null && stage.TexGen != TexGen.Screen);

	static bool OnlyDarkens( MaterialStage stage ) =>
		stage.Source == BlendFactor.DestColor && stage.Dest is BlendFactor.Zero or BlendFactor.SourceColor
		|| stage.Source == BlendFactor.Zero && stage.Dest is BlendFactor.SourceColor or BlendFactor.InverseSourceColor or BlendFactor.SourceAlpha or BlendFactor.InverseSourceAlpha;

	bool IsTranslucent() => decl.IsTranslucent;

	/// <summary>
	/// What's lit, which is put together in order: each goes on until there's another of something that it has.
	/// </summary>
	IEnumerable<Layer> SplitLayers()
	{
		var layer = new Layer();
		foreach ( var stage in decl.Stages.Where( x => x.Kind != StageKind.Ambient && !x.Condition.Is( 0 ) && x.Image is not null ) )
		{
			switch ( stage.Kind )
			{
				case StageKind.Bump:
					if ( layer.Diffuse is not null || layer.Specular is not null )
					{
						yield return layer;
						layer = new Layer();
					}
					layer.Bump = stage;
					break;
				case StageKind.Diffuse:
					if ( layer.Diffuse is not null )
					{
						yield return layer;
						layer = new Layer { Bump = layer.Bump };
					}
					layer.Diffuse = stage;
					break;
				case StageKind.Specular:
					if ( layer.Specular is not null )
					{
						yield return layer;
						layer = new Layer { Bump = layer.Bump };
					}
					layer.Specular = stage;
					break;
			}
		}
		if ( layer.Diffuse is not null || layer.Specular is not null )
			yield return layer;
	}

	void SetLayers( StageProgram program, Layer[] layers )
	{
		// Bump maps that were declared too late for the first layer still belong to it.
		var lateBump = decl.Stages.FirstOrDefault( x => x.Kind == StageKind.Bump && !x.Condition.Is( 0 ) );
		var colors = Vector4.Zero;
		for ( int i = 0; i < MaxLayers; i++ )
		{
			program.PadTo( i * LayerValues );
			if ( i >= layers.Length )
				continue;

			var layer = layers[i];
			var bump = layer.Bump ?? lateBump;
			program.Add( (bump?.Matrix ?? TextureMatrix.Identity).Rows );
			program.Add( (layer.Diffuse?.Matrix ?? TextureMatrix.Identity).Rows );
			program.Add( (layer.Specular?.Matrix ?? TextureMatrix.Identity).Rows );
			program.Add( layer.Diffuse?.Color ?? [Expression.One, Expression.One, Expression.One, Expression.One] );
			program.Add( (layer.Specular?.Color ?? [Expression.One, Expression.One, Expression.One, Expression.One]).Take( 3 ) );
			program.Add( layer.Diffuse?.AlphaTest ?? NoTest );
			colors[i * 2] = (int)(layer.Diffuse?.VertexColor ?? VertexColorMode.None);
			colors[i * 2 + 1] = (int)(layer.Specular?.VertexColor ?? VertexColorMode.None);

			SetTexture( $"g_tBump{i}", Find( bump?.Image ) ?? mount.FlatNormal );
			SetTexture( $"g_tDiffuse{i}", Find( layer.Diffuse?.Image ) ?? Texture.Black );
			SetTexture( $"g_tSpecular{i}", Find( layer.Specular?.Image ) ?? Texture.Black );
		}
		program.PadTo( MaxLayers * LayerValues );
		Set( "g_vLayerColors", colors );
		Set( "g_vLit", new Vector4( layers.Length > 0 ? 1 : 0, (int)decl.Repeat, 0, 0 ) );
	}

	void SetStages( StageProgram program, MaterialStage[] stages )
	{
		var colors = Vector4.Zero;
		var masks = Vector4.Zero;
		for ( int i = 0; i < stages.Length; i++ )
		{
			var stage = stages[i];
			program.Add( stage.Matrix.Rows );
			program.Add( stage.Color );
			program.Add( stage.AlphaTest ?? NoTest, stage.Condition );
			colors[i] = (int)stage.VertexColor;
			masks[i] = (stage.Mask.HasFlag( ColorMask.Color ) ? 1 : 0) | (stage.Mask.HasFlag( ColorMask.Alpha ) ? 2 : 0);

			int source = SourceTexture;
			if ( stage.Cube is not null )
			{
				source = stage.TexGen == TexGen.Normal ? SourceNormal : SourceReflection;
				SetTexture( "g_tCube", mount.FindCube( stage.Cube, stage.IsCameraCube ) );
			}
			else
			{
				SetTexture( $"g_tStage{i}", Find( stage.Image ) ?? Texture.Black );
			}
			Set( $"g_vStage{i}", new Vector4( (int)stage.Source, (int)stage.Dest, source, (int)(stage.Repeat ?? decl.Repeat) ) );
		}
		program.PadTo( MaxLayers * LayerValues + MaxStages * StageValues );
		Set( "g_vStageColors", colors );
		Set( "g_vMasks", masks );
	}

	void SetHaze( MaterialStage stage )
	{
		const int ScrollParm = 0, MagnitudeParm = 1;
		const int NormalMap = 1, MaskMap = 2;

		Expression Parm( int index, int part ) => stage.VertexParms.TryGetValue( index, out var values ) ? values[Math.Min( part, values.Length - 1 )] : Expression.Zero;
		// They scroll at a steady rate.
		float RateOf( Expression expression ) => expression.Evaluate( 1 ) - expression.Evaluate( 0 );

		var mask = stage.FragmentMaps.GetValueOrDefault( MaskMap );
		float maskKind = mask is null || stage.Program == "heathaze.vfp" ? 0 : stage.Program.Contains( "vertex" ) ? 2 : 1;
		Set( "g_vHaze", new Vector4( RateOf( Parm( ScrollParm, 0 ) ), RateOf( Parm( ScrollParm, 1 ) ), Parm( MagnitudeParm, 0 ).Initial, maskKind ) );
		SetTexture( "g_tHaze", Find( stage.FragmentMaps.GetValueOrDefault( NormalMap ) ) ?? mount.FlatNormal );
		SetTexture( "g_tHazeMask", Find( mask ) ?? Texture.White );
	}

	Texture Find( ImageProgram image )
	{
		switch ( image )
		{
			case null: return null;
			case { IsBuiltIn: false }: return mount.FindStreamedTexture( image );
		}
		return image.Name switch
		{
			"_flat" => mount.FlatNormal,
			"_white" => Texture.White,
			_ => Texture.Black
		};
	}

	void SetTexture( string name, Texture texture )
	{
		if ( texture is null )
			return;
		signature.Append( name ).Append( '=' ).Append( texture.Index ).Append( ';' );
		if ( dry )
			return;
		material.Set( name, texture );
		used.Add( texture );
	}
}

/// <summary>
/// A material of one entity's whose parms change at run time (scripts, targets, fades), so that it can't share the
/// materials that the map baked its parms into (see <c>Decls.WithParms</c>). Its time is the game's (the script clock that
/// parm 4's time offsets are taken from) rather than the scene's, which baked materials read.
/// </summary>
/// <remarks>
/// It's made one of two ways:
/// <list type="bullet">
/// <item>Most (1,243 of the 1,460 declarations that read parms): made once from the material as declared, with its parms
/// left in; its program holds them and the time offset as numbers of its own (<see cref="StageProgram.OwnParms"/>), so a
/// change of parms writes its small texture of numbers again and makes nothing. Binding the parms into a
/// new declaration instead would plan and write the whole material again on every change (~3 MiB over the plasma gun's
/// 1.5 s nozzle fade). Built unbound, these 1,243 come out with the same features, images and stages as bound with the
/// default parms, parm 7 at 1, parm 3 at 0 and parm 4 at -1, but for <c>textures/decals/sdirt1</c>'s image at parm 4 -1.
/// The shader's <c>Doom3Parms0..2</c> attributes can't be set on a material: the engine reads attributes only from what's
/// drawn, so they're for a material that several renderers share (<see cref="Shared"/>).</item>
/// <item>Those whose stage conditions read parms (217: stages and layers a parm turns on or off, which decide the
/// material's features, images and stages). Where such a condition reads the time, global parms or sound too (26, weapon
/// flashes' <c>( time + parm4 ) * 8 &lt; 1.0</c>), the material is bound whole, its numbers written again when they change
/// and made again when what else it is changes: the shader doesn't read parms in a condition (made unbound, the
/// chaingun's flash didn't draw). The other 191 have only those conditions bound to the parms they read
/// (<see cref="MaterialDecl.BindConditions"/>), the rest taking its parms as numbers as above, and are made again only
/// when such a condition turns on or off. Bound whole, they'd be planned and written again on every change (Alpha Labs 1's
/// epd_emlight every frame). Checked against binding whole with six parm sets: the same features, images and stages for
/// all but <c>textures/base_wall/jimtest1</c> (3 stages kept where whole binding drops 2) and
/// <c>lights/xianspecial_stages</c> at parm 3 = 0.</item>
/// </list>
/// </remarks>
sealed class LiveMaterial
{
	/// <summary>Profiler scope for handing a live material new parms.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeUpdate = new( "LiveMaterial.Update" );

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IdTech4Mount, Dictionary<string, LiveMaterial>> sharedByMount = new();

	/// <summary>The mount's shared materials go, as it's shut down.</summary>
	internal static void Forget( IdTech4Mount mount ) => sharedByMount.Remove( mount );

	static int count;

	/// <summary>How many live materials have been made in this session, for checking that changes don't make new ones.</summary>
	public static int Made => count;

	public Material Material { get; private set; }

	Texture values;

	/// <summary>Bound whole (see <see cref="HasTimedParmCondition"/>), with what its build planned.</summary>
	bool bound;
	string signature;
	int width, height;

	/// <summary>The parms and time offset it's drawn with, unless it's bound or shared, which have none of their own.</summary>
	float[] ownParms;
	float ownTimeOffset;

	/// <summary>With parms of its own: what's in its texture, and where in it they are.</summary>
	float[] texels;
	IReadOnlyList<(int Instruction, int Parm)> parmPlaces;

	/// <summary>Which parms its stages' conditions read when they don't read the time (none for most).</summary>
	ulong conditionMask;

	/// <summary>Whether each stage's condition is on with the parms it was made with (for those that read parms but not the time).</summary>
	bool[] conditionsOn;

	/// <summary>What it was last made or written from: the declaration, bound to parms if it's bound.</summary>
	MaterialDecl made;

	/// <summary>Whether the mount writes its numbers again when the global parms change (see <see cref="ApplyGlobals"/>).</summary>
	bool watchesGlobals;

	/// <summary>
	/// Numbers textures of materials that were put out of use, freed a little later, once nothing draws with them any more
	/// (an override replaced this frame may still be drawn with this frame).
	/// </summary>
	static readonly List<(Texture Texture, double At)> retired = [];

	/// <summary>Frees what was retired long enough ago. Called each update by <see cref="Doom3ScriptSystem"/>.</summary>
	public static void Collect()
	{
		for ( int i = retired.Count - 1; i >= 0; i-- )
		{
			if ( RealTime.NowDouble - retired[i].At < 1 )
				continue;
			retired[i].Texture?.Dispose();
			retired.RemoveAt( i );
		}
	}

	/// <summary>
	/// It's no longer used (its renderer's override was cleared or replaced): its numbers texture is freed soon. The
	/// material itself holds no bindless slot of its own and goes with the garbage collector; its images are the mount's,
	/// shared with every other material.
	/// </summary>
	public void Release()
	{
		if ( values is not null )
			retired.Add( (values, RealTime.NowDouble) );
		values = null;
		Material = null;
	}

	/// <summary>Whether any stage's condition reads parms alone (then those conditions are bound, see the class).</summary>
	static bool ConditionsReadParms( MaterialDecl declared ) => declared.ConditionParms != 0;

	/// <summary>
	/// Whether any stage's condition reads parms together with the time, global parms or sound (a weapon flash's
	/// <c>( time + parm4 ) * 8 &lt; 1.0</c>): the shader doesn't read parms in a condition (made unbound, the chaingun's flash
	/// stopped drawing), so the material is bound whole and its numbers written again as they change.
	/// </summary>
	static bool HasTimedParmCondition( MaterialDecl declared ) => declared.Stages.Any( x => x.Condition.HasParms && !x.HasParmCondition );

	/// <summary>Made for a material as it's declared, with these parms and a time offset.</summary>
	public static LiveMaterial Build( IdTech4Mount mount, MaterialDecl declared, IReadOnlyList<float> parms, float timeOffset )
	{
		var live = new LiveMaterial();
		if ( !HasTimedParmCondition( declared ) )
			(live.ownParms, live.ownTimeOffset) = (parms.ToArray(), timeOffset);
		if ( HasTimedParmCondition( declared ) )
		{
			live.bound = true;
			live.Make( mount, declared.Bind( declared.Name, parms, timeOffset ), true );
			return live;
		}
		if ( ConditionsReadParms( declared ) )
		{
			// Its conditions bound to the parms they read, the rest taken as numbers: made again only when one of those
			// conditions turns on or off (Alpha Labs 1's epd_emlight, textures/sfx/flare_8 with "if ( parm7 == 0 )", has its
			// colour parms change every frame).
			live.conditionMask = declared.ConditionParms;
			live.conditionsOn = ConditionsOn( declared, parms );
			live.Make( mount, declared.BindConditions( parms ) );
		}
		else
			live.Make( mount, declared );
		return live;
	}

	static bool[] ConditionsOn( MaterialDecl declared, IReadOnlyList<float> parms )
	{
		var on = new bool[declared.Stages.Count];
		for ( int i = 0; i < on.Length; i++ )
			on[i] = declared.Stages[i].Condition.Evaluate( 0, parms ) != 0;
		return on;
	}

	/// <summary>
	/// Whether what it was made with still holds for these parms: each stage condition that reads parms (and not the time,
	/// which is worked out as it's drawn) is on or off as it was. A fading parm that a condition reads (a weapon's nozzle)
	/// doesn't make it again until the condition turns over.
	/// </summary>
	bool SameConditions( MaterialDecl declared, IReadOnlyList<float> parms )
	{
		if ( conditionMask == 0 )
			return true;
		for ( int s = 0; s < declared.Stages.Count && s < conditionsOn.Length; s++ )
		{
			var stage = declared.Stages[s];
			if ( stage.HasParmCondition && (stage.Condition.Evaluate( 0, parms ) != 0) != conditionsOn[s] )
				return false;
		}
		return true;
	}

	void Make( IdTech4Mount mount, MaterialDecl decl, bool dynamic = false )
	{
		// With the global parms as they are now, as the shared materials are (IdTech4Mount.BuildMaterial); one that reads them
		// has its numbers written again when they change (ApplyGlobals), so its texture has to be writable.
		bool readsGlobals = decl.HasGlobals;
		var builder = new MaterialBuilder( mount, decl ) { Globals = mount.Globals, OwnParms = ownParms, OwnTimeOffset = ownTimeOffset };
		Material = builder.Build( $"mount://{mount.Ident}/{decl.Name}@live{++count}.vmat", dynamic || readsGlobals || ownParms is not null );
		(texels, parmPlaces) = (builder.Texels, builder.ParmPlaces);
		made = decl;
		signature = builder.Signature;
		values = builder.Values;
		width = values.Width;
		height = values.Height;
		if ( readsGlobals && !watchesGlobals )
		{
			watchesGlobals = true;
			mount.WatchGlobals( this );
		}
	}

	/// <summary>
	/// New global parms (<see cref="IdTech4Mount.ApplyGlobals"/>): its numbers are written again with them, as the shared
	/// materials' are. Gives false once it's been released, so the mount lets it go.
	/// </summary>
	internal bool ApplyGlobals( IdTech4Mount mount )
	{
		if ( Material is null || !values.IsValid() || made is null )
		{
			watchesGlobals = false;
			return false;
		}
		var plan = new MaterialBuilder( mount, made ) { Globals = mount.Globals, OwnParms = ownParms, OwnTimeOffset = ownTimeOffset }.Plan();
		// Globals only change numbers, never what's planned; anything else is left as it is.
		if ( plan.Signature == signature && WriteValues( plan ) && ownParms is not null )
			texels = plan.Texels;
		return true;
	}

	/// <summary>Writes a plan's numbers into its texture and material (the texture may be bigger than the plan: see <see cref="UpdateBound"/>).</summary>
	bool WriteValues( (string Signature, float[] Texels, int Width, int Height, IReadOnlyList<(string Name, Vector4 Value)> Values) plan )
	{
		if ( plan.Width > width || plan.Height > height || !values.IsValid() )
			return false;
		// Into a texture of the size it has: the rest stays zero, which the shader never reads.
		var texels = plan.Texels;
		if ( plan.Width != width || plan.Height != height )
		{
			texels = new float[width * height * 4];
			for ( int row = 0; row < plan.Height; row++ )
				Array.Copy( plan.Texels, row * plan.Width * 4, texels, row * width * 4, plan.Width * 4 );
		}
		values.Update<float>( texels );
		foreach ( var (name, value) in plan.Values )
			MaterialBuilder.SetValue( Material, name, value );
		return true;
	}

	/// <summary>
	/// Parms and a time offset as a renderer's own attributes, which the shader reads for a material that has no parms of its
	/// own (<see cref="Shared"/>). For parms that are set once and never change (a projectile's).
	/// </summary>
	public static void SetAttributes( RenderAttributes attributes, IReadOnlyList<float> parms, float timeOffset )
	{
		float P( int i ) => i < parms.Count ? parms[i] : Expression.DefaultParm( i );
		attributes.Set( "Doom3Parms0", new Vector4( P( 0 ), P( 1 ), P( 2 ), P( 3 ) ) );
		attributes.Set( "Doom3Parms1", new Vector4( P( 4 ), P( 5 ), P( 6 ), P( 7 ) ) );
		attributes.Set( "Doom3Parms2", new Vector4( P( 8 ), P( 9 ), P( 10 ), P( 11 ) ) );
		attributes.Set( "Doom3TimeOffset", timeOffset );
	}

	/// <summary>
	/// One material per declaration, shared by every model whose parms are fixed when it's made and given through its
	/// renderer's attributes (<see cref="SetAttributes"/>), or null for a declaration whose stage conditions read parms (the
	/// bound way, which needs a material per set of parms). With a material each, the plasma gun's bolts would make one
	/// apiece for their random parm 5 (~2.8 MiB per 2 s of fire); shared, the first bolt makes it and the rest share it.
	/// </summary>
	public static Material Shared( IdTech4Mount mount, MaterialDecl declared )
	{
		var byName = sharedByMount.GetOrCreateValue( mount );
		if ( !byName.TryGetValue( declared.Name, out var live ) )
		{
			live = ConditionsReadParms( declared ) || HasTimedParmCondition( declared ) ? null : new LiveMaterial();
			live?.Make( mount, declared );
			byName[declared.Name] = live;
		}
		return live?.Material;
	}

	/// <summary>
	/// Takes new parms. Gives whether <see cref="Material"/> is now another material, which then has to be put in place of
	/// the old one (the old one is then released): only when a parm that a stage condition reads changed, as what it draws
	/// may then change. Otherwise its numbers are written again if they changed, and nothing is made.
	/// </summary>
	public bool Update( IdTech4Mount mount, MaterialDecl declared, IReadOnlyList<float> parms, float timeOffset )
	{
		using var _ = ScopeUpdate.Start();
		if ( bound )
			return UpdateBound( mount, declared, parms, timeOffset );
		(ownParms, ownTimeOffset) = (parms.ToArray(), timeOffset);
		if ( SameConditions( declared, parms ) )
		{
			if ( StageProgram.PutParms( texels, width, parmPlaces, parms, timeOffset ) )
				values.Update<float>( texels );
			return false;
		}
		Release();
		conditionsOn = ConditionsOn( declared, parms );
		Make( mount, declared.BindConditions( parms ) );
		return true;
	}

	/// <summary>
	/// A bound one: bound again and planned; with the same features, images and stages and numbers that fit, its numbers
	/// are written again into the texture it has; else it's made again.
	/// </summary>
	bool UpdateBound( IdTech4Mount mount, MaterialDecl declared, IReadOnlyList<float> parms, float timeOffset )
	{
		var boundDecl = declared.Bind( declared.Name, parms, timeOffset );
		var plan = new MaterialBuilder( mount, boundDecl ) { Globals = mount.Globals }.Plan();
		if ( plan.Signature == signature && WriteValues( plan ) )
		{
			made = boundDecl;
			return false;
		}
		Release();
		Make( mount, boundDecl, true );
		return true;
	}
}
