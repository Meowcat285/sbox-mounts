HEADER
{
	Description = "idTech 4 surface";
}

FEATURES
{
	#include "common/features.hlsl"
	Feature( F_BLEND, 0..2( 0="Opaque", 1="Premultiplied", 2="Multiply" ), "idTech 4" );
	Feature( F_ALPHA_TEST, 0..1, "idTech 4" );
	Feature( F_TWO_LAYERS, 0..1, "idTech 4" );
	Feature( F_HEAT_HAZE, 0..1, "idTech 4" );
	FeatureRule( Allow1( F_ALPHA_TEST, F_BLEND ), "Only what's opaque has holes" );
	FeatureRule( Allow1( F_HEAT_HAZE, F_TWO_LAYERS ), "Haze isn't layered" );
	FeatureRule( Requires1( F_HEAT_HAZE, F_BLEND == 1 ), "Haze is see-through" );
}

MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
	ToolsShadingComplexity( "tools_shading_complexity.shader" );
}

COMMON
{
	#define CUSTOM_MATERIAL_INPUTS
	StaticCombo( S_RENDER_BACKFACES, F_RENDER_BACKFACES, Sys( ALL ) );
	StaticCombo( S_BLEND, F_BLEND, Sys( ALL ) );
	StaticCombo( S_TWO_LAYERS, F_TWO_LAYERS, Sys( ALL ) );
	#if S_BLEND
		#define S_TRANSLUCENT 1
	#endif
	#include "common/shared.hlsl"

	// How many stages there are on top of what's lit, and how many instructions work out what they need.
	float4 g_vCounts < Default4( 0, 0, 0, 0 ); >;
	// What the layers multiply by vertex colors, as 0 for nothing, 1 for the color and 2 for what's left of it.
	float4 g_vLayerColors < Default4( 0, 0, 0, 0 ); >;
	float4 g_vStageColors < Default4( 0, 0, 0, 0 ); >;
}

struct VertexInput
{
	#include "common/vertexinput.hlsl"
	float4 vColor : COLOR0 < Semantic( Color ); >;
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
	float4 vBumpDiffuse0 : TEXCOORD14;
	float2 vSpecular0 : TEXCOORD15;
	float4 vDiffuseColor0 : TEXCOORD16;
	float4 vSpecularColor0 : TEXCOORD17;
	float4 vStage01 : TEXCOORD18;
	float4 vStage23 : TEXCOORD19;
	float4 vStageColor0 : TEXCOORD20;
	float4 vStageColor1 : TEXCOORD21;
	float4 vStageColor2 : TEXCOORD22;
	float4 vStageColor3 : TEXCOORD23;
	// What alpha has to be more than, which is less than nothing for stages that don't test it.
	nointerpolation float4 vTests : TEXCOORD24;
	#if S_BLEND == 1
		float4 vBakedColor : TEXCOORD29;
	#endif
	#if S_TWO_LAYERS
		float4 vBumpDiffuse1 : TEXCOORD25;
		float2 vSpecular1 : TEXCOORD26;
		float4 vDiffuseColor1 : TEXCOORD27;
		float4 vSpecularColor1 : TEXCOORD28;
	#endif
};

VS
{
	#include "common/vertex.hlsl"

	// The first row has the numbers that stages use and the second which register has each of them instead, if any.
	// The third has the instructions, and the rest are tables.
	CreateInputTexture2D( ValueMap, Linear, 8, "None", "_values", "idTech 4", Default4( 0, 0, 0, 0 ) );
	Texture2D g_tValues < Channel( RGBA, Box( ValueMap ), Linear ); OutputFormat( RGBA32323232F ); SrgbRead( false ); >;
	// 1 for sprites and 2 for tubes.
	float g_flDeform < Default( 0 ); >;

	#define MaxInstructions 128
	static const int LayerValues = 28;
	static const int StageValues = 12;
	static const int Layers = 2;

	float LookUp( float index, int row, float count, bool clamps, bool snaps )
	{
		float position = index * (clamps ? count - 1 : count);
		position = clamps ? clamp( position, 0, count - 1 ) : position - floor( position / count ) * count;
		float first = min( floor( position ), count - 1 );
		float second = clamps ? min( first + 1, count - 1 ) : fmod( first + 1, count );
		float value = g_tValues.Load( int3( first, row, 0 ) ).r;
		return snaps ? value : lerp( value, g_tValues.Load( int3( second, row, 0 ) ).r, position - first );
	}

	static float registers[MaxInstructions];

	void RunInstructions()
	{
		int count = min( (int)g_vCounts.y, MaxInstructions );
		for ( int i = 0; i < count; i++ )
		{
			float4 instruction = g_tValues.Load( int3( i, 2, 0 ) );
			int operation = (int)instruction.x;
			float a = registers[clamp( (int)instruction.y, 0, MaxInstructions - 1 )];
			float b = registers[clamp( (int)instruction.z, 0, MaxInstructions - 1 )];
			float value = 0;
			switch ( operation )
			{
				case 0: value = a + b; break;
				case 1: value = a - b; break;
				case 2: value = a * b; break;
				case 3: value = b == 0 ? 0 : a / b; break;
				case 4: value = trunc( b ) == 0 ? 0 : fmod( trunc( a ), trunc( b ) ); break;
				case 5: value = a > b; break;
				case 6: value = a >= b; break;
				case 7: value = a < b; break;
				case 8: value = a <= b; break;
				case 9: value = a == b; break;
				case 10: value = a != b; break;
				case 11: value = a != 0 && b != 0; break;
				case 12: value = a != 0 || b != 0; break;
				case 13: value = instruction.y; break;
				case 14: value = g_flTime; break;
				default:
				{
					int flags = operation - 15;
					value = LookUp( a, (int)instruction.z, instruction.w, (flags & 1) != 0, (flags & 2) != 0 );
					break;
				}
			}
			registers[i] = value;
		}
	}

	float4 ReadValues( int index )
	{
		float4 values = g_tValues.Load( int3( index / 4, 0, 0 ) );
		if ( g_vCounts.y < 0.5 )
			return values;
		float4 sources = g_tValues.Load( int3( index / 4, 1, 0 ) );
		for ( int i = 0; i < 4; i++ )
		{
			if ( sources[i] >= 0 )
				values[i] = registers[clamp( (int)sources[i], 0, MaxInstructions - 1 )];
		}
		return values;
	}

	float2 Transform( float2 uv, float3 u, float3 v )
	{
		return float2( dot( float3( uv, 1 ), u ), dot( float3( uv, 1 ), v ) );
	}

	float4 ApplyVertexColor( float4 color, float4 baked, float mode )
	{
		return mode < 0.5 ? color : color * (mode < 1.5 ? baked : 1 - baked);
	}

	void EvaluateLayer( int index, float2 uv, float4 baked, float2 modes, out float4 bumpDiffuse, out float2 specular, out float4 diffuseColor, out float4 specularColor )
	{
		int first = index * LayerValues;
		float4 a = ReadValues( first ), b = ReadValues( first + 4 ), c = ReadValues( first + 8 ), d = ReadValues( first + 12 );
		float4 e = ReadValues( first + 16 ), f = ReadValues( first + 20 ), g = ReadValues( first + 24 );
		bumpDiffuse = float4( Transform( uv, a.xyz, float3( a.w, b.xy ) ), Transform( uv, float3( b.zw, c.x ), c.yzw ) );
		specular = Transform( uv, d.xyz, float3( d.w, e.xy ) );
		diffuseColor = ApplyVertexColor( float4( e.zw, f.xy ), baked, modes.x );
		// What's left is what alpha has to be more than.
		specularColor = float4( ApplyVertexColor( float4( f.zw, g.x, 1 ), baked, modes.y ).rgb, g.y );
	}

	void EvaluateStage( int index, float2 uv, float4 baked, out float2 stageUv, out float4 color, out float test )
	{
		int first = Layers * LayerValues + index * StageValues;
		float4 a = ReadValues( first ), b = ReadValues( first + 4 ), c = ReadValues( first + 8 );
		stageUv = Transform( uv, a.xyz, float3( a.w, b.xy ) );
		color = ApplyVertexColor( float4( b.zw, c.xy ), baked, g_vStageColors[index] );
		// Stages that are off can't pass.
		test = c.w != 0 ? c.z : 1000;
	}

	PixelInput MainVs( VertexInput v )
	{
		PixelInput i = ProcessVertex( v );

		if ( g_flDeform > 0.5 )
		{
			// The tangent points to the middle of the sprite, or to that of the end of the tube.
			float3x4 toWorld = GetTransformMatrix( v.nInstanceTransformID );
			float3 toMiddle = mul( (float3x3)toWorld, v.vTangentUOs_flTangentVSign.xyz );
			float3 middle = i.vPositionWs + toMiddle;
			if ( g_flDeform < 1.5 )
			{
				float radius = length( toMiddle ) * 0.70710678;
				float2 side = v.vTexCoord.xy * 2 - 1;
				float3 right = normalize( cross( g_vCameraDirWs.xyz, g_vCameraUpDirWs.xyz ) );
				i.vPositionWs = middle + (right * side.x - g_vCameraUpDirWs.xyz * side.y) * radius;
			}
			else
			{
				float3 axis = normalize( mul( (float3x3)toWorld, v.vNormalOs.xyz ) );
				float3 across = normalize( cross( axis, g_vCameraPositionWs - middle ) );
				i.vPositionWs = middle + across * length( toMiddle ) * v.vTangentUOs_flTangentVSign.w;
			}
			i.vPositionPs = Position3WsToPs( i.vPositionWs );
			i.vNormalWs = normalize( g_vCameraPositionWs - middle );
		}

		RunInstructions();
		float2 uv = v.vTexCoord.xy;
		#if S_BLEND == 1
			i.vBakedColor = v.vColor;
		#endif
		EvaluateLayer( 0, uv, v.vColor, g_vLayerColors.xy, i.vBumpDiffuse0, i.vSpecular0, i.vDiffuseColor0, i.vSpecularColor0 );
		#if S_TWO_LAYERS
			EvaluateLayer( 1, uv, v.vColor, g_vLayerColors.zw, i.vBumpDiffuse1, i.vSpecular1, i.vDiffuseColor1, i.vSpecularColor1 );
		#endif
		EvaluateStage( 0, uv, v.vColor, i.vStage01.xy, i.vStageColor0, i.vTests.x );
		EvaluateStage( 1, uv, v.vColor, i.vStage01.zw, i.vStageColor1, i.vTests.y );
		EvaluateStage( 2, uv, v.vColor, i.vStage23.xy, i.vStageColor2, i.vTests.z );
		EvaluateStage( 3, uv, v.vColor, i.vStage23.zw, i.vStageColor3, i.vTests.w );
		return FinalizeVertex( i );
	}
}

PS
{
	StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
	StaticCombo( S_HEAT_HAZE, F_HEAT_HAZE, Sys( ALL ) );

	#if S_BLEND
		#define BLEND_MODE_ALREADY_SET
		#define DEPTH_STATE_ALREADY_SET
	#endif
	#include "common/pixel.hlsl"

	#if S_BLEND
		RenderState( DepthEnable, true );
		RenderState( DepthFunc, GREATER_EQUAL );
		RenderState( DepthWriteEnable, false );
		RenderState( BlendEnable, true );
		#if S_BLEND == 1
			RenderState( SrcBlend, ONE );
			RenderState( DstBlend, INV_SRC_ALPHA );
		#else
			RenderState( SrcBlend, DEST_COLOR );
			RenderState( DstBlend, ZERO );
		#endif
		RenderState( SrcBlendAlpha, ZERO );
		RenderState( DstBlendAlpha, ONE );
		RenderState( ColorWriteEnable0, RGB );
	#endif
	BoolAttribute( renderbackfaces, F_RENDER_BACKFACES != 0 );

	static const float Gamma = 2.2;
	float3 ToGamma( float3 color ) { return pow( max( color, 0 ), 1 / Gamma ); }
	float3 ToLinear( float3 color ) { return pow( max( color, 0 ), Gamma ); }

	SamplerState g_sWrap < Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;
	SamplerState g_sClamp < Filter( ANISO ); AddressU( CLAMP ); AddressV( CLAMP ); >;

	#define COLOR_TEXTURE( name, input ) CreateInputTexture2D( input, Linear, 8, "None", "_color", "idTech 4", Default4( 1, 1, 1, 1 ) ); \
		Texture2D name < Channel( RGBA, Box( input ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
	#define NORMAL_TEXTURE( name, input ) CreateInputTexture2D( input, Linear, 8, "None", "_normal", "idTech 4", Default4( 0.5, 0.5, 1, 1 ) ); \
		Texture2D name < Channel( RGBA, Box( input ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
	NORMAL_TEXTURE( g_tBump0, BumpMap )
	COLOR_TEXTURE( g_tDiffuse0, DiffuseMap )
	COLOR_TEXTURE( g_tSpecular0, SpecularMap )
	#if S_TWO_LAYERS
		NORMAL_TEXTURE( g_tBump1, BumpMap1 )
		COLOR_TEXTURE( g_tDiffuse1, DiffuseMap1 )
		COLOR_TEXTURE( g_tSpecular1, SpecularMap1 )
	#endif
	COLOR_TEXTURE( g_tStage0, Stage0 )
	COLOR_TEXTURE( g_tStage1, Stage1 )
	COLOR_TEXTURE( g_tStage2, Stage2 )
	COLOR_TEXTURE( g_tStage3, Stage3 )
	CreateInputTextureCube( CubeMap, Linear, 8, "None", "_cube", "idTech 4", Default4( 0, 0, 0, 1 ) );
	TextureCube g_tCube < Channel( RGBA, Box( CubeMap ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
	TextureAttribute( RepresentativeTexture, g_tDiffuse0 );

	// Whether it's lit, and whether the edges of the textures are repeated.
	float4 g_vLit < Default4( 0, 0, 0, 0 ); >;
	// Whether it blends by its own alpha, by which colors have already been multiplied.
	float g_flBlendsAlpha < Default( 0 ); >;
	// The factors for what's drawn and what's behind, where the texture comes from, and how it repeats.
	float4 g_vStage0 < Default4( 1, 0, 0, 0 ); >;
	float4 g_vStage1 < Default4( 1, 0, 0, 0 ); >;
	float4 g_vStage2 < Default4( 1, 0, 0, 0 ); >;
	float4 g_vStage3 < Default4( 1, 0, 0, 0 ); >;
	// What isn't drawn by each stage, as 1 for colors and 2 for alpha.
	float4 g_vMasks < Default4( 0, 0, 0, 0 ); >;

	static const int RepeatClamp = 1;
	static const int RepeatZero = 2;
	static const int RepeatZeroAlpha = 3;

	static const int SourceReflection = 1;
	static const int SourceNormal = 2;

	float4 SampleRepeated( Texture2D tex, float2 uv, float repeat )
	{
		int kind = (int)(repeat + 0.5);
		if ( kind == 0 )
			return tex.Sample( g_sWrap, uv );
		float4 color = tex.Sample( g_sClamp, uv );
		bool outside = any( uv < 0 ) || any( uv > 1 );
		if ( outside && kind == RepeatZero )
			return float4( 0, 0, 0, 1 );
		if ( outside && kind == RepeatZeroAlpha )
			return 0;
		return color;
	}

	#if S_HEAT_HAZE
		#include "common/classes/Depth.hlsl"
		BoolAttribute( bWantsFBCopyTexture, true );
		Texture2D g_tFrame < Attribute( "FrameBufferCopyTexture" ); SrgbRead( false ); >;
		NORMAL_TEXTURE( g_tHaze, HazeMap )
		COLOR_TEXTURE( g_tHazeMask, HazeMask )
		// How fast it moves, how much it bends, and 1 if it has a mask or 2 if that's multiplied by vertex colors.
		float4 g_vHaze < Default4( 0, 0, 1, 0 ); >;

		// The farthest that it's ever bent, as a part of the screen.
		static const float MaxHaze = 0.02;

		// What's behind, bent by the slope of a texture. The game takes that as if it were the screen's.
		float3 Haze( float2 uv, float4 position, float4 baked )
		{
			float2 slope = g_tHaze.Sample( g_sWrap, uv + g_vHaze.xy * g_flTime ).xy * 2 - 1;
			if ( g_vHaze.w > 0.5 )
			{
				float2 mask = g_tHazeMask.Sample( g_sWrap, uv ).xy;
				if ( g_vHaze.w > 1.5 )
					mask *= baked.xy;
				clip( mask - 0.01 );
				slope *= mask;
			}
			float depth = Depth::Linearize( position.z, position.xy );
			float strength = min( g_matViewToProjection[0][0] / max( depth, 1 ), MaxHaze ) * g_vHaze.z;
			float2 here = CalculateViewportUv( position.xy );
			float2 there = saturate( here + float2( slope.x, -slope.y ) * strength );
			return g_tFrame.SampleLevel( g_sClamp, there * g_vFrameBufferCopyInvSizeAndUvScale.zw, 0 ).rgb;
		}
	#endif

	struct Lit
	{
		float3 Diffuse;
		float3 Specular;
	};

	// The game's own table of highlights.
	float Shine( float facing )
	{
		float shine = saturate( (facing - 0.75) * 4 );
		return shine * shine;
	}

	// The game lights a surface by how much it faces a light, and how it faces it for highlights. Ambient lights it by
	// how much it faces another way, which is the same for any light.
	void AddLight( inout Lit lit, float3 normal, float3 view, float3 direction, float3 facing, float3 color, bool diffuse, bool specular )
	{
		color *= saturate( dot( normal, facing ) );
		if ( diffuse )
			lit.Diffuse += color;
		if ( specular )
			lit.Specular += color * Shine( dot( normal, normalize( direction + view ) ) );
	}

	// How much of a light gets to a surface through the distance between them, in gamma space.
	float Attenuation( float3 position, Light light )
	{
		float attenuation = pow( max( light.Attenuation, 0 ), 1 / Gamma );
		if ( light.LightData.Type == LightType::LightTypeDirectional )
			return attenuation;
		// It would end in a hard edge otherwise.
		float distance = saturate( length( light.LightData.GetPosition() - position ) / light.LightData.Radius );
		return attenuation * saturate( (1 - distance) * 4 );
	}

	// A light's record, which the mount makes for each of the game's lights and finds by its fog strength: one, and a
	// little more that's the record's texture with a tag. Keep in step with the mount's map loader.
	static const int RecordTag = 5;
	static const float RecordMark = 1234.5;

	// How much of a light of the game's gets to a point, by its images, and whether it's an ambient light. False if
	// the light isn't one of the game's.
	bool GameLight( BinnedLight data, float3 position, out float3 amount, out bool isAmbient )
	{
		amount = 0;
		isAmbient = false;
		float code = ( data.FogIntensity - 1 ) * 1048576;
		if ( code < 1 || code >= 1048576 || frac( code ) != 0 )
			return false;
		uint bits = (uint)code;
		if ( ( bits & 7 ) != RecordTag )
			return false;
		Texture2D record = Bindless::GetTexture2D( (int)( bits >> 3 ) );
		float4 info = record.Load( int3( 4, 0, 0 ) );
		if ( info.w != RecordMark )
			return false;

		isAmbient = info.z > 0.5;
		float4 p = float4( position, 1 );
		float q = dot( record.Load( int3( 2, 0, 0 ) ), p );
		float2 st = float2( dot( record.Load( int3( 0, 0, 0 ) ), p ), dot( record.Load( int3( 1, 0, 0 ) ), p ) ) / q;
		float falloff = dot( record.Load( int3( 3, 0, 0 ) ), p );
		if ( q <= 0 || any( st < 0 ) || any( st > 1 ) || falloff < 0 || falloff > 1 )
			return true;

		amount = info.x >= 0 ? Bindless::GetTexture2D( (int)info.x ).SampleLevel( g_sClamp, st, 0 ).rgb : 1;
		if ( info.y >= 0 )
			amount *= Bindless::GetTexture2D( (int)info.y ).SampleLevel( g_sClamp, float2( falloff, 0.5 ), 0 ).rgb;
		return true;
	}

	// What reaches a surface. Everything's added up in gamma space, as the game does. Ambient lights light it by how
	// much it faces the given way.
	Lit Receive( Material m, float3 view, float3 ambient )
	{
		Lit lit = (Lit)0;
		float3 receiver = normalize( m.GeometricNormal );

		uint count = Light::Count( m.ScreenPosition );
		for ( uint index = 0; index < count; index++ )
		{
			Light light = Light::From( m.WorldPosition, m.ScreenPosition, index, m.LightmapUV, receiver );
			float3 amount;
			bool isAmbient;
			bool isGame = GameLight( light.LightData, m.WorldPosition, amount, isAmbient );
			if ( !isGame )
				amount = light.Attenuation > 0 ? Attenuation( m.WorldPosition, light ) : 0;
			if ( any( amount > 0 ) && light.Visibility > 0 )
				AddLight( lit, m.Normal, view, light.Direction, isAmbient ? ambient : light.Direction, ToGamma( light.Color ) * amount * light.Visibility, light.LightData.IsDiffuseEnabled(), light.LightData.IsSpecularEnabled() );
		}

		// A sun that isn't baked isn't in that list.
		if ( g_DirectionalLightEnabled && !LightmappedLight::UsesLightmaps() && !ProbeLight::UsesProbes() )
		{
			float visibility = g_DirectionalLightCascadeCount > 0 ? DirectionalLightShadow::GetVisibility( m.WorldPosition, receiver, m.ScreenPosition ) : 1;
			AddLight( lit, m.Normal, view, -g_DirectionalLightDirection.xyz, -g_DirectionalLightDirection.xyz, ToGamma( g_DirectionalLightColor.rgb ) * visibility, true, true );
		}

		float occlusion = m.AmbientOcclusion;
		#if !S_BLEND
			occlusion *= ScreenSpaceAmbientOcclusion::Sample( m.ScreenPosition );
		#endif
		lit.Diffuse += ToGamma( AmbientLight::From( m.WorldPosition, m.ScreenPosition, m.Normal ) * occlusion );
		return lit;
	}

	// What's drawn so far: a color, and how much there is left of what's behind it.
	struct Drawn
	{
		float3 Color;
		float3 Behind;
		float Alpha;
	};

	void Blend( inout Drawn drawn, float4 source, float2 factors, float mask )
	{
		int from = (int)(factors.x + 0.5), to = (int)(factors.y + 0.5);

		float3 kept = 0;
		float keptAlpha = 0;
		switch ( to )
		{
			case 1: kept = 1; keptAlpha = 1; break;
			case 2: kept = source.rgb; keptAlpha = source.a; break;
			case 3: kept = 1 - source.rgb; keptAlpha = 1 - source.a; break;
			case 4: kept = keptAlpha = source.a; break;
			case 5: kept = keptAlpha = 1 - source.a; break;
			case 8: kept = keptAlpha = drawn.Alpha; break;
			case 9: kept = keptAlpha = 1 - drawn.Alpha; break;
		}

		// How much is added by itself, and how much along with what's there.
		float3 added = 0;
		float multiplied = 0;
		float addedAlpha = 0;
		switch ( from )
		{
			case 1: added = 1; addedAlpha = 1; break;
			case 2: added = source.rgb; addedAlpha = source.a; break;
			case 3: added = 1 - source.rgb; addedAlpha = 1 - source.a; break;
			case 4: added = addedAlpha = source.a; break;
			case 5: added = addedAlpha = 1 - source.a; break;
			case 6: multiplied = 1; addedAlpha = drawn.Alpha; break;
			case 7: added = 1; multiplied = -1; addedAlpha = 1 - drawn.Alpha; break;
			case 8: added = addedAlpha = drawn.Alpha; break;
			case 9: added = addedAlpha = 1 - drawn.Alpha; break;
			case 10: added = min( source.a, 1 - drawn.Alpha ); addedAlpha = 1; break;
		}

		int masked = (int)(mask + 0.5);
		if ( (masked & 1) == 0 )
		{
			drawn.Color = min( source.rgb * (added + multiplied * drawn.Color) + drawn.Color * kept, 1 );
			drawn.Behind = source.rgb * multiplied * drawn.Behind + drawn.Behind * kept;
		}
		if ( (masked & 2) == 0 )
			drawn.Alpha = saturate( source.a * addedAlpha + drawn.Alpha * keptAlpha );
	}

	float4 SampleStage( Texture2D tex, float2 uv, float4 stage, float4 color, Material m, float3 view )
	{
		int source = (int)(stage.z + 0.5);
		if ( source == SourceReflection )
			return color * g_tCube.Sample( g_sWrap, reflect( -view, m.Normal ) );
		if ( source == SourceNormal )
			return color * g_tCube.Sample( g_sWrap, m.Normal );
		return color * SampleRepeated( tex, uv, stage.w );
	}

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		#if S_RENDER_BACKFACES
			float side = i.face ? 1 : -1;
		#else
			float side = 1;
		#endif

		// Custom inputs leave out where the pixel is, which lights are found by.
		Material m = Material::Init( i.vPositionWithOffsetWs.xyz, i.vPositionSs );
		m.LightmapUV = i.vLightmapUV;
		float3 geometric = normalize( i.vNormalWs ) * side;
		float3 bump = SampleRepeated( g_tBump0, i.vBumpDiffuse0.xy, g_vLit.y ).xyz * 2 - 1;
		float4 diffuse = SampleRepeated( g_tDiffuse0, i.vBumpDiffuse0.zw, g_vLit.y );
		#if S_TWO_LAYERS
			float3 bump1 = SampleRepeated( g_tBump1, i.vBumpDiffuse1.xy, g_vLit.y ).xyz * 2 - 1;
		#endif

		bool isLit = g_vLit.x > 0.5;		// Green points along V, which is how the vertices' tangent frames are built.
		m.Normal = isLit ? normalize( i.vTangentUWs * bump.x + i.vTangentVWs * bump.y + i.vNormalWs * bump.z * side ) : geometric;
		m.GeometricNormal = geometric;
		m.Opacity = 1;
		m.Albedo = isLit ? ToLinear( diffuse.rgb * i.vDiffuseColor0.rgb ) : 0;
		// Only for what's drawn over the surface, such as screen space reflections.
		m.Roughness = 0.7;
		m.Metalness = 0;
		m.Emission = 0;
		m.AmbientOcclusion = 1;
		m.Transmission = 0;
		m.TextureCoords = i.vTextureCoords.xy;

		float3 view = CalculatePositionToCameraDirWs( m.WorldPosition );
		float4 sources[4];
		int count = (int)(g_vCounts.x + 0.5);
		sources[0] = count > 0 ? SampleStage( g_tStage0, i.vStage01.xy, g_vStage0, i.vStageColor0, m, view ) : 0;
		sources[1] = count > 1 ? SampleStage( g_tStage1, i.vStage01.zw, g_vStage1, i.vStageColor1, m, view ) : 0;
		sources[2] = count > 2 ? SampleStage( g_tStage2, i.vStage23.xy, g_vStage2, i.vStageColor2, m, view ) : 0;
		sources[3] = count > 3 ? SampleStage( g_tStage3, i.vStage23.zw, g_vStage3, i.vStageColor3, m, view ) : 0;

		#if S_ALPHA_TEST
			// It's there if any of what tests alpha is.
			float room = -1;
			if ( i.vSpecularColor0.w >= 0 )
				room = max( room, diffuse.a * i.vDiffuseColor0.a - i.vSpecularColor0.w );
			for ( int test = 0; test < count; test++ )
			{
				if ( i.vTests[test] >= 0 )
					room = max( room, sources[test].a - i.vTests[test] );
			}
			clip( room );
		#endif

		if ( DepthNormals::WantsDepthNormals() )
			return DepthNormals::Output( m.Normal, m.Roughness, m.Opacity );
		#ifdef FORWARD_NORMALS_KEEP
			ForwardNormalsKeep( m.Normal, m.Roughness );
		#endif

		Drawn drawn;
		drawn.Color = 0;
		drawn.Behind = S_BLEND ? 1 : 0;
		drawn.Alpha = 1;

		#if S_HEAT_HAZE
			drawn.Color = ToGamma( Haze( i.vTextureCoords.xy, i.vPositionSs, i.vBakedColor ) );
			drawn.Behind = 0;
		#endif

		Lit lit = (Lit)0;
		if ( isLit )
		{
			#if !S_BLEND
				if ( !DepthNormals::WantsDepthNormals() )
					Decals::Apply( m.WorldPosition, m );
			#endif
			// The game's ambient lights take the way to the light from a cube that's the same all around: (0.5,
			// 0.115, 0.8925) in bytes, along the surface's tangents and normal (in Doom3.exe).
			static const float3 AmbientFacing = float3( 127, 29, 227 ) / 255 * 2 - 1;
			float3 ambient = i.vTangentUWs * AmbientFacing.x + i.vTangentVWs * AmbientFacing.y + i.vNormalWs * side * AmbientFacing.z;
			lit = Receive( m, view, ambient );
			float3 highlights = SampleRepeated( g_tSpecular0, i.vSpecular0, g_vLit.y ).rgb * i.vSpecularColor0.rgb;
			drawn.Color += ToGamma( m.Albedo ) * lit.Diffuse + highlights * 2 * lit.Specular;

			#if S_TWO_LAYERS
				m.Normal = normalize( i.vTangentUWs * bump1.x + i.vTangentVWs * bump1.y + i.vNormalWs * bump1.z * side );
				Lit lit1 = Receive( m, view, ambient );
				float3 diffuse1 = SampleRepeated( g_tDiffuse1, i.vBumpDiffuse1.zw, g_vLit.y ).rgb * i.vDiffuseColor1.rgb;
				float3 highlights1 = SampleRepeated( g_tSpecular1, i.vSpecular1, g_vLit.y ).rgb * i.vSpecularColor1.rgb;
				drawn.Color += diffuse1 * lit1.Diffuse + highlights1 * 2 * lit1.Specular;
			#endif
			drawn.Color = min( drawn.Color, 1 );
		}

		float4 stages[4] = { g_vStage0, g_vStage1, g_vStage2, g_vStage3 };
		for ( int index = 0; index < count; index++ )
		{
			if ( i.vTests[index] < 0 || sources[index].a > i.vTests[index] )
				Blend( drawn, sources[index], stages[index].xy, g_vMasks[index] );
		}

		if ( g_bWireframeMode )
			return g_vWireframeColor;

		float4 tint = i.vVertexColor;
		#if S_BLEND == 2
			float3 behind = ToLinear( drawn.Behind );
			return float4( lerp( 1, behind, tint.a ), 1 );
		#elif S_BLEND == 1
			float covered = saturate( 1 - dot( drawn.Behind, 1.0 / 3 ) );
			float3 color = ToLinear( drawn.Color );
			if ( g_flBlendsAlpha > 0.5 && covered > 0.001 )
				color = ToLinear( min( drawn.Color / covered, 1 ) ) * covered;
			if ( g_bFogEnabled )
				color = Fog::Apply( m.WorldPosition, m.ScreenPosition.xy, color );
			return float4( color * tint.rgb * tint.a, covered * tint.a );
		#else
			float4 result = float4( ToLinear( drawn.Color ) * tint.rgb, 1 );
			if ( ToolsVis::WantsToolsVis() )
			{
				LightingTerms_t terms = InitLightingTerms();
				terms.vDiffuse = ToLinear( lit.Diffuse );
				terms.vSpecular = ToLinear( lit.Specular );
				return ShadingModelStandard::DoToolsVis( result, m, terms );
			}
			if ( g_bFogEnabled )
				result.rgb = Fog::Apply( m.WorldPosition, m.ScreenPosition.xy, result.rgb );
			return result;
		#endif
	}
}
