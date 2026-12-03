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

	public Material Build( string path )
	{
		material = Material.Create( path, Shader );

		var layers = SplitLayers().Take( MaxLayers ).ToArray();
		var stages = decl.Stages.Where( IsDrawn ).Take( MaxStages ).ToArray();
		var haze = decl.Stages.FirstOrDefault( x => !x.Condition.Is( 0 ) && x.Program?.StartsWith( "heathaze" ) == true );
		bool isTranslucent = IsTranslucent();
		bool isMultiplied = isTranslucent && layers.Length == 0 && haze is null && stages.Length > 0 && stages.All( OnlyDarkens );
		bool isTested = !isTranslucent && (layers.Any( x => x.Diffuse?.AlphaTest is not null ) || stages.Any( x => x.AlphaTest is not null ));

		material.SetFeature( "F_RENDER_BACKFACES", decl.IsTwoSided || decl.IsBackSided || decl.Deform is DeformKind.Sprite or DeformKind.Tube ? 1 : 0 );
		material.SetFeature( "F_BLEND", isMultiplied ? 2 : isTranslucent ? 1 : 0 );
		material.SetFeature( "F_ALPHA_TEST", isTested ? 1 : 0 );
		material.SetFeature( "F_TWO_LAYERS", layers.Length > 1 ? 1 : 0 );
		material.SetFeature( "F_HEAT_HAZE", haze is not null && isTranslucent && layers.Length < 2 ? 1 : 0 );

		var program = new StageProgram();
		SetLayers( program, layers );
		SetStages( program, stages );
		if ( haze is not null && isTranslucent )
			SetHaze( haze );

		SetTexture( "g_tValues", program.Build() );
		material.Set( "g_vCounts", new Vector4( stages.Length, program.InstructionCount, 0, 0 ) );
		material.Set( "g_flBlendsAlpha", stages.Any( x => x.Source == BlendFactor.SourceAlpha || x.Dest == BlendFactor.InverseSourceAlpha ) ? 1f : 0f );
		material.Set( "g_flDeform", decl.Deform switch { DeformKind.Sprite => 1f, DeformKind.Tube => 2f, _ => 0f } );
		// Shaders ask for this themselves, but materials made at runtime don't pick that up.
		material.Attributes.Set( "NeedsLightProbe", true );
		// The same for what's blended: the scene's objects take whether they're translucent from this, and draw what isn't
		// in the depth prepass, which hid everything behind glass in the editor's view (renders of a single camera don't go
		// by it, so they looked right)
		if ( isTranslucent )
			material.Attributes.Set( "translucent", 1 );
		Dependencies.Keep( material, used );
		return material;
	}

	/// <summary>Whether a stage is one of those on top that there's anything to be seen of.</summary>
	bool IsDrawn( MaterialStage stage ) => stage.Kind == StageKind.Ambient && !stage.IsOff && !stage.IsVideo && !stage.IsRenderMap && stage.Program is null
		&& (stage.Cube is not null ? stage.TexGen is TexGen.Reflect or TexGen.Normal : stage.Image is not null && stage.TexGen != TexGen.Screen);

	static bool OnlyDarkens( MaterialStage stage ) =>
		stage.Source == BlendFactor.DestColor && stage.Dest is BlendFactor.Zero or BlendFactor.SourceColor
		|| stage.Source == BlendFactor.Zero && stage.Dest is BlendFactor.SourceColor or BlendFactor.InverseSourceColor or BlendFactor.SourceAlpha or BlendFactor.InverseSourceAlpha;

	bool IsTranslucent()
	{
		if ( decl.IsForcedOpaque )
			return false;
		if ( decl.IsTranslucentKeyword )
			return true;
		if ( decl.IsLit )
			return false;
		// Those that aren't lit go by what's drawn first.
		var first = decl.Stages.FirstOrDefault( x => !x.IsOff );
		return first is not null && (!first.IsOpaque || first.Program is not null);
	}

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
		material.Set( "g_vLayerColors", colors );
		material.Set( "g_vLit", new Vector4( layers.Length > 0 ? 1 : 0, (int)decl.Repeat, 0, 0 ) );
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
			material.Set( $"g_vStage{i}", new Vector4( (int)stage.Source, (int)stage.Dest, source, (int)(stage.Repeat ?? decl.Repeat) ) );
		}
		program.PadTo( MaxLayers * LayerValues + MaxStages * StageValues );
		material.Set( "g_vStageColors", colors );
		material.Set( "g_vMasks", masks );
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
		material.Set( "g_vHaze", new Vector4( RateOf( Parm( ScrollParm, 0 ) ), RateOf( Parm( ScrollParm, 1 ) ), Parm( MagnitudeParm, 0 ).Initial, maskKind ) );
		SetTexture( "g_tHaze", Find( stage.FragmentMaps.GetValueOrDefault( NormalMap ) ) ?? mount.FlatNormal );
		SetTexture( "g_tHazeMask", Find( mask ) ?? Texture.White );
	}

	Texture Find( ImageProgram image )
	{
		switch ( image )
		{
			case null: return null;
			case { IsBuiltIn: false }: return mount.FindTexture( image );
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
		material.Set( name, texture );
		used.Add( texture );
	}
}
