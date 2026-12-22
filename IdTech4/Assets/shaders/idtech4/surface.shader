// HEADER: Description = "Doom 3 surface: idTech 4's lit layers, light projection and falloff, stages and deforms";
// HEADER: DevShader = true;
//
// A pass module of its own (the engine's #include form), since it lights each light the way the game does from that
// light's record, which only the light loop's light data leads to. Written from Doom 3's own files: glprogs/interaction.vfp
// (lighting), environment.vfp (reflections), and Doom3.exe for the specular table (0x479210) and the sprite
// and tube deforms (0x4C2460, 0x4C2FB0). Everything is worked out in gamma space, as the game's framebuffer held it, and
// turned linear at the end.
//
// What the mount gives it (MaterialLoader.cs, StageProgram.cs, Doom3LightRecord.cs, ModelLoader.cs):
//  - g_tValues: the material's numbers, and the instructions that work out the ones that change (rows 0 and 1 hold each
//    value and the register it comes from, row 2 the instructions, the rows after that the tables they look up).
//  - Up to two lit layers (bump, diffuse, specular) and up to four stages drawn over them, blended as the game blends them.
//  - Each light's record: its fog strength points at a texture of its planes and images.

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );

#include "sbox/features.slangh"
// Keep this name: the engine looks for it to see that a material made in code blends, and sorts its draws by that
Feature( F_TRANSLUCENT, 0..2( 0 = "Opaque", 1 = "Translucent", 2 = "Multiply" ), "Doom 3" );
Feature( F_ALPHA_TEST, 0..1, "Doom 3" );
Feature( F_TWO_LAYERS, 0..1, "Doom 3" );
// Heat haze, which bends a copy of the frame: the mount's own (Doom3FogLights.cs), since smoke can still be drawn after the
// engine takes its copy, and the haze would then cut it out
Feature( F_HEAT_HAZE, 0..1, "Doom 3" );

StaticCombo( S_BLEND, F_TRANSLUCENT, Sys( ALL ) );
StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
StaticCombo( S_TWO_LAYERS, F_TWO_LAYERS, Sys( ALL ) );
StaticCombo( S_HEAT_HAZE, F_HEAT_HAZE, Sys( ALL ) );
StaticCombo( S_RENDER_BACKFACES, F_RENDER_BACKFACES, Sys( ALL ) );
StaticComboRule( Allow1( S_ALPHA_TEST, S_BLEND ) );

#define S_TRANSLUCENT ( S_BLEND != 0 )
// The blend is this shader's own (below), not the engine's alpha blend or alpha to coverage
#define BLEND_MODE_ALREADY_SET

// What the engine sorts and passes the material by, worked out from its features per material (the engine reads an
// attribute's first declaration, and only feature expressions, not this file's own defines): blended materials draw with
// the translucent ones and stay out of the depth prepass
BoolAttribute( translucent, F_TRANSLUCENT ? true : false );

#include "sbox/system.slangh"
#include "sbox/shading.slangh"

//-------------------------------------------------------------------------------------------------------------------------
// What the material sets
//-------------------------------------------------------------------------------------------------------------------------

#define MAX_INSTRUCTIONS 128
#define LAYER_VALUES 28
#define STAGE_VALUES 12
#define MAX_STAGES 4
#define FIRST_STAGE_VALUE 56

// Where in the program texture each row starts
#define VALUE_ROW 0
#define SOURCE_ROW 1
#define INSTRUCTION_ROW 2

// Instruction codes after the operations (Formats/Expression.cs: Add .. Or are 0 .. 12)
#define CODE_CONSTANT 13
#define CODE_TIME 14
#define CODE_LOOKUP 15
// 15 to 18 are lookups (with their flags); then one of the parms of what's drawn, from the attributes below
#define CODE_PARM 19

// The twelve shader parms of what's drawn, for materials whose programs read them (an entity's live materials, see
// MaterialLoader.cs LiveMaterial): the material's attributes, so a change of parms rebuilds nothing. Unset, a new render
// entity's (parms 0 to 3 white, the rest 0). The time offset is added to the time those programs read (the game's clock
// against the scene's).
float4 g_vDoom3Parms0 < Attribute( "Doom3Parms0" ); Default4( 1.0, 1.0, 1.0, 1.0 ); >;
float4 g_vDoom3Parms1 < Attribute( "Doom3Parms1" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float4 g_vDoom3Parms2 < Attribute( "Doom3Parms2" ); Default4( 0.0, 0.0, 0.0, 0.0 ); >;
float g_flDoom3TimeOffset < Attribute( "Doom3TimeOffset" ); Default( 0.0 ); >;

float Doom3Parm( int index )
{
	float4 row = index < 4 ? g_vDoom3Parms0 : index < 8 ? g_vDoom3Parms1 : g_vDoom3Parms2;
	return row[index & 3];
}

// What a light's record holds (Doom3LightRecord.cs)
#define RECORD_TAG 5
#define RECORD_MARK 1234.5

CreateInputTexture2D( Values, Linear, 8, "", "", "Doom 3,10/10", Default4( 0.0, 0.0, 0.0, 0.0 ) );
Texture2D g_tValues < Channel( RGBA, Box( Values ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;

CreateInputTexture2D( Bump0, Linear, 8, "", "", "Doom 3,10/20", Default4( 0.5, 0.5, 1.0, 1.0 ) );
CreateInputTexture2D( Diffuse0, Linear, 8, "", "", "Doom 3,10/21", Default4( 0.0, 0.0, 0.0, 1.0 ) );
CreateInputTexture2D( Specular0, Linear, 8, "", "", "Doom 3,10/22", Default4( 0.0, 0.0, 0.0, 1.0 ) );
CreateInputTexture2D( Bump1, Linear, 8, "", "", "Doom 3,10/23", Default4( 0.5, 0.5, 1.0, 1.0 ) );
CreateInputTexture2D( Diffuse1, Linear, 8, "", "", "Doom 3,10/24", Default4( 0.0, 0.0, 0.0, 1.0 ) );
CreateInputTexture2D( Specular1, Linear, 8, "", "", "Doom 3,10/25", Default4( 0.0, 0.0, 0.0, 1.0 ) );
Texture2D g_tBump0 < Channel( RGBA, Box( Bump0 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tDiffuse0 < Channel( RGBA, Box( Diffuse0 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tSpecular0 < Channel( RGBA, Box( Specular0 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tBump1 < Channel( RGBA, Box( Bump1 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tDiffuse1 < Channel( RGBA, Box( Diffuse1 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tSpecular1 < Channel( RGBA, Box( Specular1 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;

CreateInputTexture2D( Stage0, Linear, 8, "", "", "Doom 3,10/30", Default4( 0.0, 0.0, 0.0, 1.0 ) );
CreateInputTexture2D( Stage1, Linear, 8, "", "", "Doom 3,10/31", Default4( 0.0, 0.0, 0.0, 1.0 ) );
CreateInputTexture2D( Stage2, Linear, 8, "", "", "Doom 3,10/32", Default4( 0.0, 0.0, 0.0, 1.0 ) );
CreateInputTexture2D( Stage3, Linear, 8, "", "", "Doom 3,10/33", Default4( 0.0, 0.0, 0.0, 1.0 ) );
Texture2D g_tStage0 < Channel( RGBA, Box( Stage0 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tStage1 < Channel( RGBA, Box( Stage1 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tStage2 < Channel( RGBA, Box( Stage2 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tStage3 < Channel( RGBA, Box( Stage3 ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;

CreateInputTextureCube( Cube, Linear, 8, "", "", "Doom 3,10/40", Default4( 0.0, 0.0, 0.0, 1.0 ) );
TextureCube g_tCube < Channel( RGBA, Box( Cube ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;

CreateInputTexture2D( Haze, Linear, 8, "", "", "Doom 3,10/50", Default4( 0.5, 0.5, 1.0, 1.0 ) );
CreateInputTexture2D( HazeMask, Linear, 8, "", "", "Doom 3,10/51", Default4( 1.0, 1.0, 1.0, 1.0 ) );
Texture2D g_tHaze < Channel( RGBA, Box( Haze ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tHazeMask < Channel( RGBA, Box( HazeMask ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;

// x: stages drawn, y: instructions
float4 g_vCounts < Default4( 0.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/60" ); >;
// Each layer's vertex colour, for its diffuse (x, z) and specular (y, w): 0 none, 1 modulate, 2 inverse
float4 g_vLayerColors < Default4( 0.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/61" ); >;
// x: whether it's lit, y: how the lit layers repeat
float4 g_vLit < Default4( 0.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/62" ); >;
// Each stage's source and destination blend factors, where its colour comes from (0 its image, 1 the cube reflected, 2 the
// cube by the normal) and how it repeats
float4 g_vStage0 < Default4( 1.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/63" ); >;
float4 g_vStage1 < Default4( 1.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/64" ); >;
float4 g_vStage2 < Default4( 1.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/65" ); >;
float4 g_vStage3 < Default4( 1.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/66" ); >;
// Each stage's vertex colour, and what it doesn't write (1 colour, 2 alpha)
float4 g_vStageColors < Default4( 0.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/67" ); >;
float4 g_vMasks < Default4( 0.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/68" ); >;
// 1 for a sprite, 2 for a tube
float g_flDeform < Default( 0.0 ); UiGroup( "Doom 3,10/69" ); >;
// Heat haze: how fast its normal map scrolls (x, y), how much it bends (z), and its mask (w: 0 none, 1 mask, 2 mask by
// vertex colour)
float4 g_vHaze < Default4( 0.0, 0.0, 0.0, 0.0 ); UiGroup( "Doom 3,10/70" ); >;

#if ( S_HEAT_HAZE )
	// The mount's copy of what the camera drew before the haze (Doom3FogLights.cs, Doom3ParticleDraw.cs)
	Texture2D g_tFrameCopy < Attribute( "Doom3FrameCopy" ); SrgbRead( false ); >;
#endif

// The game's framebuffer was gamma, and its numbers are too: the bytes it wrote are what was shown. The engine encodes what
// it draws as sRGB on the way out (piecewise: linear below 0.0031308), so colours are turned linear by the exact inverse,
// and the byte shown is the game's. A plain power of 2.2 instead shows every dark value darker than the game (0.02 as
// 1/255 instead of 5), the darker the more. Lights' colours are still raised to 2.2 (MapLoader.Linear): that's a light's
// strength, not a byte shown.
#define GAMMA 2.2

float3 ToGamma( float3 linearColor )
{
	float3 c = max( linearColor, 0.0 );
	return lerp( c * 12.92, 1.055 * pow( c, 1.0 / 2.4 ) - 0.055, step( 0.0031308, c ) );
}
float3 ToLinear( float3 gammaColor )
{
	float3 c = max( gammaColor, 0.0 );
	return lerp( c / 12.92, pow( ( c + 0.055 ) / 1.055, 2.4 ), step( 0.04045, c ) );
}
// A light's colour back to the game's numbers: MapLoader.Linear raised it to GAMMA, a plain power and not the sRGB curve
// that surfaces' colours go through (ToLinear)
float3 LightToGamma( float3 linearColor ) { return pow( max( linearColor, 0.0 ), 1.0 / GAMMA ); }

// What a translucent draw's colour is raised to on its way out, GAMMA unless the draw sets it: the mount's particle quads
// whose material only adds set the same power as the engine's sprites drawing added particle stages
// (Doom3ParticleDraw.AddExponent), so the two ways agree. Nothing else sets it.
float g_flDoom3AddExponent < Attribute( "Doom3AddExponent" ); Default( 2.2 ); >;

// How far a draw's vertices were moved toward the camera, 1 unless the draw sets it: the mount's particle quads of a decl
// with a depthHack are drawn that factor nearer and smaller (Doom3ParticleDraw.DepthHackScale), where the game only changes
// their depth, so heat haze divides its depth by it to bend by the true distance as the game's program does.
float g_flDoom3DepthScale < Attribute( "Doom3DepthScale" ); Default( 1.0 ); >;

//-------------------------------------------------------------------------------------------------------------------------
// Inputs
//-------------------------------------------------------------------------------------------------------------------------

struct VS_INPUT
{
	#include "sbox/vertex_input.slangh"

	// The mesh's own colour, which Doom 3's vertex colour stages use (vVertexColor is the instance's tint)
	float4 vMeshColor : COLOR0 < Semantic( Color ); >;
};

struct PS_INPUT
{
	#include "sbox/pixel_input.slangh"

	float4 vMeshColor : TEXCOORD5;

	// Texture coordinates through each texture's matrix, as the game's vertex programs make them
	float4 vLayerUv0 : TEXCOORD8;   // bump 0, diffuse 0
	float4 vLayerUv1 : TEXCOORD9;   // specular 0, bump 1
	float4 vLayerUv2 : TEXCOORD10;  // diffuse 1, specular 1
	float4 vStageUv01 : TEXCOORD11;
	float4 vStageUv23 : TEXCOORD12;

	// The numbers that the material's program worked out, the same at every vertex
	nointerpolation float4 vDiffuseColor0 : TEXCOORD13;
	nointerpolation float4 vDiffuseColor1 : TEXCOORD14;
	nointerpolation float4 vSpecularColor0 : TEXCOORD15;  // with the diffuse alpha test in w
	nointerpolation float4 vSpecularColor1 : TEXCOORD16;
	nointerpolation float4 vStageColor0 : TEXCOORD17;
	nointerpolation float4 vStageColor1 : TEXCOORD18;
	nointerpolation float4 vStageColor2 : TEXCOORD19;
	nointerpolation float4 vStageColor3 : TEXCOORD20;
	nointerpolation float4 vStageTests : TEXCOORD21;      // what each stage's alpha is tested against; SKIP_STAGE when it's off

	// For cube maps: the normal, and the way to the eye, in the model's own space (environment.vfp)
	float3 vCubeNormalOs : TEXCOORD22;
	float3 vCubeToEyeOs : TEXCOORD23;

#if ( S_HEAT_HAZE )
	// The scrolled coordinates of the haze's normal map (xy), and how far it moves the screen (z)
	float4 vHaze : TEXCOORD24;
#endif
};

// A stage alpha test that nothing passes stands for a stage whose condition is off
#define NO_TEST -1.0
#define SKIP_STAGE 1.0e9

//=========================================================================================================================
// Vertex stage
//=========================================================================================================================

#include "sbox/vertex_processing.slangh"

#if ( PROGRAM == VFX_PROGRAM_VS )

/// A table lookup, as Formats/Expression.cs's Table.Lookup: clamped tables span count - 1, others wrap around count.
float Lookup( float index, int row, int count, bool clamped, bool snapped )
{
	if ( count <= 1 )
		return count == 1 ? g_tValues.Load( int3( 0, row, 0 ) ).x : 1.0;

	float position = index * ( clamped ? count - 1 : count );
	position = clamped ? clamp( position, 0.0, count - 1.0 ) : position - floor( position / count ) * count;
	int first = min( (int)position, count - 1 );
	float value = g_tValues.Load( int3( first, row, 0 ) ).x;
	if ( snapped )
		return value;
	int next = clamped ? min( first + 1, count - 1 ) : ( first + 1 ) % count;
	return lerp( value, g_tValues.Load( int3( next, row, 0 ) ).x, position - first );
}

/// One operation (Formats/Expression.cs's Apply).
float Operate( int code, float a, float b )
{
	switch ( code )
	{
		case 0: return a + b;
		case 1: return a - b;
		case 2: return a * b;
		case 3: return b == 0.0 ? 0.0 : a / b;
		case 4: return (int)b == 0 ? 0.0 : (float)( (int)a % (int)b );
		case 5: return a > b ? 1.0 : 0.0;
		case 6: return a >= b ? 1.0 : 0.0;
		case 7: return a < b ? 1.0 : 0.0;
		case 8: return a <= b ? 1.0 : 0.0;
		case 9: return a == b ? 1.0 : 0.0;
		case 10: return a != b ? 1.0 : 0.0;
		case 11: return ( a != 0.0 && b != 0.0 ) ? 1.0 : 0.0;
		case 12: return ( a != 0.0 || b != 0.0 ) ? 1.0 : 0.0;
	}
	return 0.0;
}

/// The material's numbers at this time: its program run through once into its registers.
struct Program
{
	float Registers[MAX_INSTRUCTIONS];

	[mutating]
	void Run()
	{
		int count = min( (int)g_vCounts.y, MAX_INSTRUCTIONS );
		[loop]
		for ( int n = 0; n < count; n++ )
		{
			float4 instruction = g_tValues.Load( int3( n, INSTRUCTION_ROW, 0 ) );
			int code = (int)instruction.x;
			float result;
			if ( code == CODE_CONSTANT ) result = instruction.y;
			else if ( code == CODE_TIME ) result = g_flTime + g_flDoom3TimeOffset;
			else if ( code == CODE_PARM ) result = Doom3Parm( (int)instruction.y );
			else if ( code >= CODE_LOOKUP )
			{
				int flags = code - CODE_LOOKUP;
				result = Lookup( Registers[(int)instruction.y], (int)instruction.z, (int)instruction.w, ( flags & 1 ) != 0, ( flags & 2 ) != 0 );
			}
			else result = Operate( code, Registers[(int)instruction.y], Registers[(int)instruction.z] );
			Registers[n] = result;
		}
	}

	/// The value at a place: as it was at first, or from the register that works it out.
	float Value( int index )
	{
		int texel = index >> 2;
		int part = index & 3;
		float initial = g_tValues.Load( int3( texel, VALUE_ROW, 0 ) )[part];
		float source = g_tValues.Load( int3( texel, SOURCE_ROW, 0 ) )[part];
		return source < 0.0 ? initial : Registers[(int)source];
	}

	/// Texture coordinates through the matrix whose two rows start at a place (s' = M00 s + M01 t + M02).
	float2 Transform( int index, float2 uv )
	{
		float3 st = float3( uv, 1.0 );
		return float2( dot( float3( Value( index ), Value( index + 1 ), Value( index + 2 ) ), st ),
			dot( float3( Value( index + 3 ), Value( index + 4 ), Value( index + 5 ) ), st ) );
	}

	float4 Value4( int index ) { return float4( Value( index ), Value( index + 1 ), Value( index + 2 ), Value( index + 3 ) ); }
	float3 Value3( int index ) { return float3( Value( index ), Value( index + 1 ), Value( index + 2 ) ); }
};

/// A sprite's corners, from the viewer's top left around (Doom3.exe 0x4C2460): which way along left and up, and the texture
/// coordinates the game gives them.
void SpriteCorner( int corner, out float2 sides, out float2 uv )
{
	if ( corner == 1 ) { sides = float2( 1, 1 ); uv = float2( 0, 0 ); }
	else if ( corner == 2 ) { sides = float2( -1, 1 ); uv = float2( 1, 0 ); }
	else if ( corner == 3 ) { sides = float2( -1, -1 ); uv = float2( 1, 1 ); }
	else { sides = float2( 1, -1 ); uv = float2( 0, 1 ); }
}

[shader( "vertex" )] PS_INPUT MainVs( VS_INPUT i )
{
	PS_INPUT o = VS_CommonProcessing( i );
	float2 uv = i.vTexCoord.xy;

	float3 vNormalOs;
	float4 vTangentOs;
	VS_DecodeObjectSpaceNormalAndTangent( i, vNormalOs, vTangentOs );

#if ( D_CS_VERTEX_ANIMATION )
	// Skinned on the GPU already, in the world: no model space to speak of
	o.vCubeNormalOs = o.vNormalWs.xyz;
	o.vCubeToEyeOs = g_vCameraPositionWs - o.vPositionWs;
#else
	float3x4 matObjectToWorld = GetTransformMatrix( i.nInstanceTransformID, i.nBoneIndex.x );
	float3x3 matObjectToWorld3 = (float3x3)matObjectToWorld;

	// Sprites and tubes turn to face the viewer. The mount puts what they need where the normal and tangent are.
	[branch]
	if ( g_flDeform > 0.5 )
	{
		float3 vMiddleWs = mul( matObjectToWorld, float4( i.vPositionOs.xyz + vTangentOs.xyz, 1.0 ) );
		float3 vUpWs = normalize( g_vCameraUpDirWs );
		float3 vLeftWs = normalize( cross( vUpWs, g_vCameraDirWs ) );
		float3 vPositionWs = o.vPositionWs;

		if ( g_flDeform < 1.5 )
		{
			// A sprite: its corner (1 to 4; mirroring turns the sign over), and its size from the first corner
			int corner = (int)round( abs( vTangentOs.w ) );
			if ( corner > 0 )
			{
				float flRadius = length( mul( matObjectToWorld3, vNormalOs ) ) * 0.707;
				float2 sides;
				SpriteCorner( corner, sides, uv );
				vPositionWs = vMiddleWs + ( vLeftWs * sides.x + vUpWs * sides.y ) * flRadius;
				o.vNormalWs = -g_vCameraDirWs;
				o.vTangentUWs = -vLeftWs;
				o.vTangentVWs = -vUpWs;
			}
		}
		else
		{
			// A tube: each end faces the viewer at its own width, across the axis
			float flHalfWidth = length( mul( matObjectToWorld3, vTangentOs.xyz ) );
			float3 vAxisWs = mul( matObjectToWorld3, vNormalOs );
			float3 vAcross = cross( vAxisWs, vMiddleWs - g_vCameraPositionWs );
			float flAcross = length( vAcross );
			vAcross = flAcross > 1.0e-6 ? vAcross / flAcross : float3( 0, 0, 0 );
			// The game works in the model's space, so a mirrored model turns the sides over
			float flSide = vTangentOs.w * ( determinant( matObjectToWorld3 ) < 0.0 ? -1.0 : 1.0 );
			vPositionWs = vMiddleWs + vAcross * flSide * flHalfWidth;
			float3 vAlong = flAcross > 1.0e-6 ? normalize( vAxisWs ) : float3( 1, 0, 0 );
			o.vNormalWs = normalize( g_vCameraPositionWs - vMiddleWs );
			o.vTangentUWs = vAlong;
			o.vTangentVWs = vAcross;
		}

		o.vPositionWs = vPositionWs;
		o.vPositionPs = Position3WsToPs( vPositionWs );
		vNormalOs = mul( transpose( matObjectToWorld3 ), o.vNormalWs.xyz );
	}

	o.vCubeNormalOs = vNormalOs;
	// Directions only matter, so the transpose stands in for the inverse
	o.vCubeToEyeOs = mul( transpose( matObjectToWorld3 ), g_vCameraPositionWs - o.vPositionWs );
#endif

	o.vMeshColor = i.vMeshColor;

	Program program;
	program.Run();

	// The lit layers: bump, diffuse and specular coordinates, colours and the diffuse alpha test
	o.vLayerUv0 = float4( program.Transform( 0, uv ), program.Transform( 6, uv ) );
	o.vLayerUv1 = float4( program.Transform( 12, uv ), 0, 0 );
	o.vDiffuseColor0 = program.Value4( 18 );
	o.vSpecularColor0 = float4( program.Value3( 22 ), program.Value( 25 ) );
#if ( S_TWO_LAYERS )
	o.vLayerUv1.zw = program.Transform( LAYER_VALUES + 0, uv );
	o.vLayerUv2 = float4( program.Transform( LAYER_VALUES + 6, uv ), program.Transform( LAYER_VALUES + 12, uv ) );
	o.vDiffuseColor1 = program.Value4( LAYER_VALUES + 18 );
	o.vSpecularColor1 = float4( program.Value3( LAYER_VALUES + 22 ), program.Value( LAYER_VALUES + 25 ) );
#else
	o.vLayerUv2 = 0;
	o.vDiffuseColor1 = 0;
	o.vSpecularColor1 = float4( 0, 0, 0, NO_TEST );
#endif

	// The stages: coordinates, colour, and the alpha test, or nothing passing when the stage's condition is off
	float4 tests = SKIP_STAGE;
	float4 stageUv[2] = { float4( 0, 0, 0, 0 ), float4( 0, 0, 0, 0 ) };
	float4 colors[MAX_STAGES];
	int stages = (int)g_vCounts.x;
	[unroll]
	for ( int s = 0; s < MAX_STAGES; s++ )
	{
		int at = FIRST_STAGE_VALUE + s * STAGE_VALUES;
		colors[s] = 0;
		if ( s < stages )
		{
			float2 st = program.Transform( at, uv );
			if ( ( s & 1 ) == 0 ) stageUv[s >> 1].xy = st; else stageUv[s >> 1].zw = st;
			colors[s] = program.Value4( at + 6 );
			tests[s] = program.Value( at + 11 ) != 0.0 ? program.Value( at + 10 ) : SKIP_STAGE;
		}
	}
	o.vStageUv01 = stageUv[0];
	o.vStageUv23 = stageUv[1];
	o.vStageColor0 = colors[0];
	o.vStageColor1 = colors[1];
	o.vStageColor2 = colors[2];
	o.vStageColor3 = colors[3];
	o.vStageTests = tests;

#if ( S_HEAT_HAZE )
	{
		// heatHaze.vfp: the normal map scrolls; the bend shrinks with distance (the projection's x scale over depth, no
		// nearer than 1) and is kept to 0.02 so it doesn't go wild up close
		float3 vRightWs = cross( g_vCameraDirWs, g_vCameraUpDirWs );
		float4 vSide = Position3WsToPs( g_vCameraPositionWs + g_vCameraDirWs + vRightWs );
		float flScaleX = abs( vSide.x / vSide.w );
		float flDepth = dot( o.vPositionWs - g_vCameraPositionWs, g_vCameraDirWs ) / g_flDoom3DepthScale;
		float flBend = min( flScaleX / max( flDepth, 1.0 ), 0.02 ) * g_vHaze.z;
		o.vHaze = float4( uv + g_vHaze.xy * g_flTime, flBend, 0 );
	}
#endif

	return VS_CommonProcessing_Post( o );
}

#endif

//=========================================================================================================================
// Pixel stage
//=========================================================================================================================

// The pixel stage's states (depth, culling) and the final combiner's lighting, fog and light loop, without the standard
// shading model, which this shader doesn't use
#include "sbox/pixel_states.slangh"
#include "sbox/gbuffer.slangh"

#if ( S_BLEND == 1 )
	// Premultiplied: what the stages add, and how much of what's behind them is left (alpha is one minus that)
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, ONE );
	RenderState( DstBlend, INV_SRC_ALPHA );
#elif ( S_BLEND == 2 )
	// Stages that only darken what's behind them: what's behind times what the shader gives
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, DEST_COLOR );
	RenderState( DstBlend, ZERO );
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )

/// An image as a stage or layer repeats it: 0 wraps, 1 clamps, 2 is black and clear outside it, 3 is clear outside it.
float4 SampleRepeating( Texture2D image, float2 uv, int repeat )
{
	if ( repeat == 0 ) return image.Sample( g_sTrilinearWrap, uv );
	float4 color = image.Sample( g_sTrilinearClamp, uv );
	bool outside = any( uv < 0.0 ) || any( uv > 1.0 );
	if ( repeat == 2 && outside ) return 0;
	if ( repeat == 3 && outside ) color.a = 0;
	return color;
}

/// Vertex colour by its mode: 0 none, 1 modulate, 2 inverse (interaction.vfp's env[16] and env[17]).
float4 VertexColorBy( int mode, float4 color )
{
	if ( mode == 1 ) return color;
	if ( mode == 2 ) return 1.0 - color;
	return 1.0;
}

/// _specularTable (Doom3.exe 0x479210): 256 texels of trunc( 255 max( 0, 4x - 3 )² ), read with linear filtering and
/// clamped at its ends.
float SpecularTableTexel( float i )
{
	float f = max( 0.0, ( i / 255.0 - 0.75 ) * 4.0 );
	return floor( f * f * 255.0 ) / 255.0;
}

float SpecularTable( float x )
{
	float position = saturate( x ) * 256.0 - 0.5;
	float first = clamp( floor( position ), 0.0, 255.0 );
	float next = min( first + 1.0, 255.0 );
	return lerp( SpecularTableTexel( first ), SpecularTableTexel( next ), saturate( position - first ) );
}

/// What a lit layer gives each light, read before the light loop.
struct LitLayer
{
	float3 Normal;      // tangent space, from the bump map, not normalized (interaction.vfp doesn't)
	float3 Diffuse;     // the diffuse image by its colour and vertex colour
	float3 Specular;    // the specular image doubled, by its colour and vertex colour
};

LitLayer ReadLayer( Texture2D bump, Texture2D diffuse, Texture2D specular, float2 bumpUv, float2 diffuseUv, float2 specularUv,
	float4 diffuseColor, float3 specularColor, int repeat, float4 diffuseVertex, float4 specularVertex )
{
	LitLayer layer;
	// The game reads x from alpha, where its loader moves red; the mount's images keep it in red
	layer.Normal = SampleRepeating( bump, bumpUv, repeat ).rgb * 2.0 - 1.0;
	layer.Diffuse = SampleRepeating( diffuse, diffuseUv, repeat ).rgb * diffuseColor.rgb * diffuseVertex.rgb;
	layer.Specular = SampleRepeating( specular, specularUv, repeat ).rgb * 2.0 * specularColor * specularVertex.rgb;
	return layer;
}

/// One light on one layer, as interaction.vfp lights it: N.L (not clamped) by the light's images, times the diffuse plus the
/// specular table at N.H, clamped as the framebuffer clamped each light.
float3 Interact( LitLayer layer, float3 toLightTs, float3 halfTs, float3 light, float3 diffuseColor, float3 specularColor )
{
	float3 amount = dot( toLightTs, layer.Normal ) * light;
	float3 color = layer.Diffuse * diffuseColor + SpecularTable( dot( halfTs, layer.Normal ) ) * layer.Specular * specularColor;
	return saturate( amount * color );
}

/// The light's record, if its fog strength points at one: 1 and a little more, the index of the record's texture and a tag.
bool FindRecord( BinnedLight light, out int record )
{
	record = 0;
	float strength = light.FogIntensity;
	if ( strength <= 1.0 || strength >= 2.0 )
		return false;
	uint bits = (uint)round( ( strength - 1.0 ) * 1048576.0 );
	if ( ( bits & 7 ) != RECORD_TAG )
		return false;
	record = (int)( bits >> 3 );
	return Bindless::GetTexture2D( record ).Load( int3( 4, 0, 0 ) ).w == RECORD_MARK;
}

/// A light image through its projection, with the gradients worked out from the position's (the loop's lanes diverge).
/// repeat: 0 wraps (a light stage without clamp: lights/cloudscroll2 scrolls), 1 clamps, 2 clamps with the image's edge
/// texels black (zeroClamp: dhewm3 leaves Mars City 1's ceiling dark where light_4796's box ends, at the edge row of
/// lights/triangle1's bright apex; bilinear between the black edge texel and the next, as the game's clamped sampling of
/// such an image gives).
float3 LightImage( int index, float2 uv, float2 uvDdx, float2 uvDdy, int repeat )
{
	if ( index < 0 ) return 1.0;
	Texture2D image = Bindless::GetTexture2D( index );
	if ( repeat == 0 ) return image.SampleGrad( g_sTrilinearWrap, uv, uvDdx, uvDdy ).rgb;
	float3 color = image.SampleGrad( g_sTrilinearClamp, uv, uvDdx, uvDdy ).rgb;
	if ( repeat == 2 )
	{
		uint width, height;
		image.GetDimensions( width, height );
		float2 size = float2( width, height );
		float2 texel = uv * size;
		float2 inside = saturate( texel - 0.5 ) * saturate( size - 0.5 - texel );
		color *= inside.x * inside.y;
	}
	return color;
}

/// For the tools' lighting views: one light on the first layer, its diffuse light (before the diffuse image) and its
/// specular, added up unclamped.
void AddToolsLight( LitLayer layer, float3 toLightTs, float3 halfTs, float3 light, float3 diffuseColor, float3 specularColor,
	float visibility, inout float3 diffuseLight, inout float3 specularLight )
{
	float3 amount = saturate( dot( toLightTs, layer.Normal ) ) * light * visibility;
	diffuseLight += amount * diffuseColor;
	specularLight += amount * SpecularTable( dot( halfTs, layer.Normal ) ) * layer.Specular * specularColor;
}

/// Each light on the lit layers, in gamma space, as the game adds them up. The tools' views also get the first layer's
/// diffuse light and specular apart (gamma, zero when no view wants them).
float3 LightLayers( float3 vPositionWs, float4 vPositionSs, float3 vNormalWs, float3 vTangentUWs, float3 vTangentVWs,
	LitLayer layer0, LitLayer layer1, bool twoLayers, out float3 diffuseLight, out float3 specularLight )
{
	float3 total = 0;
	diffuseLight = 0;
	specularLight = 0;

	// Taken in uniform control flow, for the shadows and the light images' gradients. Shadow maps are read from a little
	// off the surface, along the interpolated vertex normal as the engine's own shading does (lighting.slangh's
	// ShadowReceiverNormal): the triangle's own normal moves each triangle a different way, which cuts the edge of a shadow
	// into triangles on low-poly models (the view weapons' hands in the player's shadow). Turned to the triangle's side,
	// for the backs of two-sided surfaces.
	float3 vFaceNormalWs = ComputeShadowReceiverNormal( vPositionWs );
	float3 vReceiverNormalWs = vFaceNormalWs;
	float flVertexNormalSq = dot( vNormalWs, vNormalWs );
	if ( flVertexNormalSq > 1.0e-8 )
	{
		vReceiverNormalWs = vNormalWs * rsqrt( flVertexNormalSq );
		if ( dot( vReceiverNormalWs, vFaceNormalWs ) < 0.0 )
			vReceiverNormalWs = -vReceiverNormalWs;
	}
	float3 vPositionDdx = ddx( vPositionWs );
	float3 vPositionDdy = ddy( vPositionWs );
	float3 vToEyeWs = normalize( g_vCameraPositionWs - vPositionWs );

	ClusterRange range = Cluster::Query( ClusterItemType_Light, vPositionSs );
	[loop]
	for ( uint n = 0; n < range.Count; n++ )
	{
		BinnedLight light = DynamicLightConstantByIndex( Cluster::LoadItem( range, n ) );
		float3 vToLightWs = light.GetPosition() - vPositionWs;
		if ( light.Type != LightType::LightTypeDirectional && dot( vToLightWs, vToLightWs ) > light.RadiusSquared )
			continue;

		float3 diffuseColor = light.IsDiffuseEnabled() ? 1.0 : 0.0;
		float3 specularColor = light.IsSpecularEnabled() ? 1.0 : 0.0;
		float3 lit;
		// What a second stage of the light's material lights with, drawn and clamped on its own as the first is
		bool hasSecond = false;
		float3 litSecond = 0;
		float3 toLightTs;

		int record;
		if ( FindRecord( light, record ) )
		{
			Texture2D data = Bindless::GetTexture2D( record );
			float4 planeS = data.Load( int3( 0, 0, 0 ) );
			float4 planeT = data.Load( int3( 1, 0, 0 ) );
			float4 planeQ = data.Load( int3( 2, 0, 0 ) );
			float4 planeFalloff = data.Load( int3( 3, 0, 0 ) );
			float4 images = data.Load( int3( 4, 0, 0 ) );
			// Where the game lights from: a point light's origin moved by light_center (where the engine's light is, and
			// shadows come from too), a projected light's origin
			vToLightWs = data.Load( int3( 5, 0, 0 ) ).xyz - vPositionWs;

			// The projection divides by q (TXP); behind it the game has nothing to light
			float4 position = float4( vPositionWs, 1.0 );
			float s = dot( position, planeS ), t = dot( position, planeT ), q = dot( position, planeQ ), f = dot( position, planeFalloff );
			if ( q <= 0.0 )
				continue;

			// Outside its box (a point light's) or its pyramid between start and end (a projected one's) the game lights
			// nothing (LightPlanes.TryProject; dhewm3 draws Mars City 1's hangar light_5253 nowhere in the start room, which
			// is outside its box). The images are sampled clamped, so without this a light whose image isn't black at its
			// edges lights everything in the engine light's sphere around it, which is far bigger than the box.
			float2 st = float2( s, t ) / q;
			if ( any( st < 0.0 ) || any( st > 1.0 ) || f < 0.0 || f > 1.0 )
				continue;

			float3 dsx = float3( dot( vPositionDdx, planeS.xyz ), dot( vPositionDdx, planeT.xyz ), dot( vPositionDdx, planeQ.xyz ) );
			float3 dsy = float3( dot( vPositionDdy, planeS.xyz ), dot( vPositionDdy, planeT.xyz ), dot( vPositionDdy, planeQ.xyz ) );
			float2 stDdx = ( dsx.xy - st * dsx.z ) / q;
			float2 stDdy = ( dsy.xy - st * dsy.z ) / q;
			// The light stage's texture matrix moves the image within the box, not the box (Doom3LightRecord.MatrixOf)
			float4 matrixS = data.Load( int3( 6, 0, 0 ) );
			float4 matrixT = data.Load( int3( 7, 0, 0 ) );
			float2 uv = float2( dot( matrixS.xyz, float3( st, 1.0 ) ), dot( matrixT.xyz, float3( st, 1.0 ) ) );
			float2 uvDdx = float2( dot( matrixS.xy, stDdx ), dot( matrixT.xy, stDdx ) );
			float2 uvDdy = float2( dot( matrixS.xy, stDdy ), dot( matrixT.xy, stDdy ) );
			float3 projected = LightImage( (int)images.x, uv, uvDdx, uvDdy, (int)matrixS.w );
			float3 falloff = LightImage( (int)images.y, float2( f, 0.5 ), float2( dot( vPositionDdx, planeFalloff.xyz ), 0 ), float2( dot( vPositionDdy, planeFalloff.xyz ), 0 ), 1 );

			lit = projected * falloff * LightToGamma( light.Color );
			hasSecond = matrixT.w > 0.5;
			if ( hasSecond )
			{
				float4 second = data.Load( int3( 8, 0, 0 ) );
				float4 secondS = data.Load( int3( 9, 0, 0 ) );
				float4 secondT = data.Load( int3( 10, 0, 0 ) );
				float2 secondUv = float2( dot( secondS.xyz, float3( st, 1.0 ) ), dot( secondT.xyz, float3( st, 1.0 ) ) );
				float2 secondDdx = float2( dot( secondS.xy, stDdx ), dot( secondT.xy, stDdx ) );
				float2 secondDdy = float2( dot( secondS.xy, stDdy ), dot( secondT.xy, stDdy ) );
				litSecond = LightImage( (int)second.w, secondUv, secondDdx, secondDdy, (int)secondS.w ) * falloff * second.rgb;
			}
			// Ambient lights bind a cube of one colour where the light's direction would be (Doom3.exe's _ambient)
			if ( images.z > 0.5 ) toLightTs = float3( 0.5, 0.115, 0.8925 ) * 2.0 - 1.0;
			else toLightTs = normalize( float3( dot( vTangentUWs, vToLightWs ), dot( vTangentVWs, vToLightWs ), dot( vNormalWs, vToLightWs ) ) );
		}
		else
		{
			// A light that isn't the game's (a flashlight of the engine's): its own falloff and cone, in gamma space
			float flDistSq = dot( vToLightWs, vToLightWs );
			float3 vDirection = vToLightWs * rsqrt( max( flDistSq, 1.0e-6 ) );
			float flCone = dot( vDirection, -light.GetDirection() ) - light.SpotLightInnerOuterConeCosines.y;
			if ( flCone <= 0.0 )
				continue;
			float flMask = CalculateDistanceFalloff( flDistSq, light.LinearFalloff, light.QuadraticFalloff, light.FalloffBias, 1.0 ) * flCone * light.SpotLightInnerOuterConeCosines.z;
			lit = LightToGamma( light.Color * flMask );
			toLightTs = normalize( float3( dot( vTangentUWs, vToLightWs ), dot( vTangentVWs, vToLightWs ), dot( vNormalWs, vToLightWs ) ) );
		}

		// The half angle comes from where the light is, ambient lights too
		float3 vHalfWs = normalize( vToLightWs ) + vToEyeWs;
		float3 halfTs = normalize( float3( dot( vTangentUWs, vHalfWs ), dot( vTangentVWs, vHalfWs ), dot( vNormalWs, vHalfWs ) ) );

		float3 sum = Interact( layer0, toLightTs, halfTs, lit, diffuseColor, specularColor );
		if ( twoLayers )
			sum += Interact( layer1, toLightTs, halfTs, lit, diffuseColor, specularColor );
		if ( hasSecond )
		{
			sum += Interact( layer0, toLightTs, halfTs, litSecond, diffuseColor, specularColor );
			if ( twoLayers )
				sum += Interact( layer1, toLightTs, halfTs, litSecond, diffuseColor, specularColor );
		}

		float visibility = LightShadow::Visibility( light, vPositionWs, vReceiverNormalWs, vPositionSs.xy, 1.0 );
		total += sum * visibility;
		if ( ToolsVis::WantsToolsVis() )
			AddToolsLight( layer0, toLightTs, halfTs, lit + litSecond, diffuseColor, specularColor, visibility, diffuseLight, specularLight );
	}

	// The engine's sun, which the game hasn't got, lit the same way
	if ( g_DirectionalLightEnabled )
	{
		float3 vToLightWs = -normalize( g_DirectionalLightDirection.xyz );
		float3 toLightTs = normalize( float3( dot( vTangentUWs, vToLightWs ), dot( vTangentVWs, vToLightWs ), dot( vNormalWs, vToLightWs ) ) );
		float3 vHalfWs = vToLightWs + vToEyeWs;
		float3 halfTs = normalize( float3( dot( vTangentUWs, vHalfWs ), dot( vTangentVWs, vHalfWs ), dot( vNormalWs, vHalfWs ) ) );
		float3 lit = LightToGamma( g_DirectionalLightColor.rgb );
		float3 sum = Interact( layer0, toLightTs, halfTs, lit, 1.0, 1.0 );
		if ( twoLayers )
			sum += Interact( layer1, toLightTs, halfTs, lit, 1.0, 1.0 );
		float visibility = LightShadow::Sun( vPositionWs - g_vHighPrecisionLightingOffsetWs.xyz, vReceiverNormalWs, vPositionSs );
		total += sum * visibility;
		if ( ToolsVis::WantsToolsVis() )
			AddToolsLight( layer0, toLightTs, halfTs, lit, 1.0, 1.0, visibility, diffuseLight, specularLight );
	}

	// The framebuffer couldn't go past one
	return saturate( total );
}

/// The priority the mount gives the cube map probes it puts in Doom 3's areas (MapLoader.AddReflections), as the engine
/// packs it into the probe's Attributes.z (LightBinnerFeature.EnvMaps.cs: 10000 + 10000 - priority)
#define DOOM3_PROBE_PRIORITY_KEY 30000

/// The light a scene gives besides its lights (linear, as irradiance), the way the engine's own shading takes it for a
/// surface without lightmaps (lighting.slangh's CalculateIndirectLighting): the light probe volume when the object is in
/// one, else the cube map probes' diffuse blended with the scene's ambient colour by its alpha; DDGI over either.
/// Doom 3's own maps have none of these (no probe volume, no DDGI, no ambient light, the sky's indirect light off), so
/// there it is zero and they stay as dark as the game. Their only cube maps are the realtime ones the mount puts in each
/// area for the engine's own shading, which the game never had: those are known by their priority and left out.
float3 SceneAmbient( float3 vPositionWs, float4 vPositionSs, float3 vNormalWs )
{
	float3 ambient;
	if ( ProbeLight::UsesProbes() )
	{
		ambient = SampleLightProbeVolume( vPositionWs, vNormalWs );
	}
	else
	{
		// AmbientLight::FromEnvMapProbe's walk: each cube over what the ones before it left uncovered
		float3 cubes = 0;
		float covered = 0;
		ClusterRange range = Cluster::Query( ClusterItemType_EnvMap, vPositionSs );
		ClusterForEach( range )
		{
			const uint index = range.Item;
			if ( BinnedEnvMapBuffer[index].Attributes.z == DOOM3_PROBE_PRIORITY_KEY )
				continue;
			const float3 vLocalPosition = mul( float4( vPositionWs, 1.0 ), EnvMapWorldToLocal( index ) ).xyz;
			const EnvMapBlend blend = EnvMapBlend::At( index, vLocalPosition );
			if ( !blend.Reaches() )
				continue;
			const float3 vLocalNormal = normalize( mul( float4( vNormalWs, 0.0 ), EnvMapWorldToLocal( index ) ).xyz );
			cubes = lerp( cubes, SampleEnvironmentMapLevel( vLocalNormal, 1.0, index, ClusterEnvMapTexture( index ) ), 1.0 - covered );
			if ( blend.Cover( covered ) )
				break;
		}
		ambient = lerp( cubes, lerp( 1.0, AmbientLightColor.rgb, AmbientLightColor.a ), AmbientLightColor.a );
	}

	[branch]
	if ( DDGI::IsEnabled() )
	{
		float4 ddgi = DDGI::EvaluateVolumes( vPositionWs, vNormalWs, CalculatePositionToCameraDirWs( vPositionWs ) );
		ambient = ddgi.rgb + ( 1.0 - ddgi.a ) * ambient;
	}
	return max( ambient, 0.0 );
}

/// A blend factor as a + b D, where D is what was behind the surface before it was drawn (unknown for translucent
/// surfaces, so what's drawn is kept as A + B D). Factors that read the destination's alpha across to colour take D's alpha
/// as one when it isn't known.
void Factor( int factor, float4 src, float4 A, float4 B, out float4 a, out float4 b )
{
	a = 0;
	b = 0;
	float destAlpha = A.a + B.a;
	switch ( factor )
	{
		case 1: a = 1; break;                                       // one
		case 2: a = src; break;                                     // source colour
		case 3: a = 1.0 - src; break;                               // one minus source colour
		case 4: a = src.a; break;                                   // source alpha
		case 5: a = 1.0 - src.a; break;                             // one minus source alpha
		case 6: a = A; b = B; break;                                // destination colour
		case 7: a = 1.0 - A; b = -B; break;                         // one minus destination colour
		case 8: a = destAlpha; break;                               // destination alpha
		case 9: a = 1.0 - destAlpha; break;                         // one minus destination alpha
		case 10: a = float4( min( src.a, 1.0 - destAlpha ).xxx, 1.0 ); break;  // source alpha saturate
	}
}

/// One stage blended over what's been drawn: src SF + dest DF, then clamped as the framebuffer clamped it where it's known.
void Blend( float4 src, float4 settings, int mask, inout float4 A, inout float4 B )
{
	float4 sa, sb, da, db;
	Factor( (int)settings.x, src, A, B, sa, sb );
	Factor( (int)settings.y, src, A, B, da, db );

	float4 newA = src * sa + A * da;
	// Destination factors that read the destination square it: taken as D, which it is at the ends
	float4 newB = src * sb + A * db + B * da + B * db;
	if ( all( newB == 0.0 ) )
		newA = saturate( newA );

	// What's masked keeps what it was
	if ( ( mask & 1 ) == 0 ) { A.rgb = newA.rgb; B.rgb = newB.rgb; }
	if ( ( mask & 2 ) == 0 ) { A.a = newA.a; B.a = newB.a; }
}

float4 StageSettings( int s )
{
	if ( s == 0 ) return g_vStage0;
	if ( s == 1 ) return g_vStage1;
	if ( s == 2 ) return g_vStage2;
	return g_vStage3;
}

/// A stage's colour before it's blended: its image (or the cube) by its colour and vertex colour.
float4 StageColor( int s, PS_INPUT i, float4 settings, float3 reflected, float3 normalOs )
{
	float2 uv = s == 0 ? i.vStageUv01.xy : s == 1 ? i.vStageUv01.zw : s == 2 ? i.vStageUv23.xy : i.vStageUv23.zw;
	float4 color = s == 0 ? i.vStageColor0 : s == 1 ? i.vStageColor1 : s == 2 ? i.vStageColor2 : i.vStageColor3;
	int source = (int)settings.z;
	int repeat = (int)settings.w;

	float4 texel;
	if ( source == 1 ) texel = g_tCube.Sample( g_sTrilinearClamp, reflected );
	else if ( source == 2 ) texel = g_tCube.Sample( g_sTrilinearClamp, normalOs );
	else if ( s == 0 ) texel = SampleRepeating( g_tStage0, uv, repeat );
	else if ( s == 1 ) texel = SampleRepeating( g_tStage1, uv, repeat );
	else if ( s == 2 ) texel = SampleRepeating( g_tStage2, uv, repeat );
	else texel = SampleRepeating( g_tStage3, uv, repeat );

	return texel * color * VertexColorBy( (int)g_vStageColors[s], i.vMeshColor );
}

/// The editor's tools views (Albedo, Normals, Lighting, ...). Doom 3 has no roughness or metalness: its albedo is the first
/// lit layer's diffuse colour, or what the stages drew on an unlit surface, and its reflectance the first layer's specular.
/// Lighting comes in gamma, as the shader works it out, and is shown linear.
void ToolsView( inout float4 color, float3 albedo, float3 reflectance, float3 normalTs, float3 normalWs, float3 vPositionWs,
	float4 vPositionSs, float3 vGeometricNormalWs, float3 vTangentUWs, float3 vTangentVWs, float3 diffuseLight,
	float3 specularLight, Texture2D image, float2 uv )
{
	ToolsVis toolVis = ToolsVis::Init( color, ToLinear( diffuseLight ), ToLinear( specularLight ), float3( 0, 0, 0 ), float3( 0, 0, 0 ), float3( 0, 0, 0 ) );
	toolVis.HandleFullbright( color, albedo, vPositionWs, normalWs );
	toolVis.HandleDiffuseLighting( color );
	toolVis.HandleSpecularLighting( color );
	toolVis.HandleLightingComplexity( color, vPositionWs, vPositionSs, normalWs );
	toolVis.HandleAlbedo( color, albedo );
	toolVis.HandleReflectance( color, reflectance );
	toolVis.HandleDiffuseAmbientOcclusion( color, float3( 1, 1, 1 ) );
	toolVis.HandleSpecularAmbientOcclusion( color, float3( 1, 1, 1 ) );
	toolVis.HandleCubemapReflections( color, vPositionWs, vPositionSs, normalWs );
	toolVis.HandleNormalTs( color, normalTs );
	toolVis.HandleNormalWs( color, normalWs );
	toolVis.HandleTangentUWs( color, vTangentUWs );
	toolVis.HandleTangentVWs( color, vTangentVWs );
	toolVis.HandleGeometricRoughness( color, vGeometricNormalWs );
	toolVis.HandleTiledRenderingColors( color, albedo, vPositionSs );
	toolVis.ShowUVs( color, albedo, image, uv );
	toolVis.ShowMipUtilization( color, albedo, image, uv );
	color.rgb = saturate( color.rgb );
}

struct Doom3Output
{
	float4 vColor : SV_Target0;
};

[shader( "pixel" )] Doom3Output MainPs( PS_INPUT i )
{
	Doom3Output o;
	float3 vPositionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
	int repeat = (int)g_vLit.y;
	int stages = (int)g_vCounts.x;
	bool lit = g_vLit.x > 0.5;

	// Cube maps look up in the model's space (environment.vfp): the eye reflected about the normal
	float3 normalOs = normalize( i.vCubeNormalOs );
	float3 toEyeOs = normalize( i.vCubeToEyeOs );
	float3 reflected = 2.0 * dot( toEyeOs, normalOs ) * normalOs - toEyeOs;

	// Every stage's colour, read in uniform control flow
	float4 stageColors[MAX_STAGES];
	[unroll]
	for ( int s = 0; s < MAX_STAGES; s++ )
		stageColors[s] = s < stages ? StageColor( s, i, StageSettings( s ), reflected, normalOs ) : 0;

	LitLayer layer0 = ReadLayer( g_tBump0, g_tDiffuse0, g_tSpecular0, i.vLayerUv0.xy, i.vLayerUv0.zw, i.vLayerUv1.xy,
		i.vDiffuseColor0, i.vSpecularColor0.rgb, repeat, VertexColorBy( (int)g_vLayerColors.x, i.vMeshColor ), VertexColorBy( (int)g_vLayerColors.y, i.vMeshColor ) );
	float diffuseAlpha0 = SampleRepeating( g_tDiffuse0, i.vLayerUv0.zw, repeat ).a * i.vDiffuseColor0.a;
#if ( S_TWO_LAYERS )
	LitLayer layer1 = ReadLayer( g_tBump1, g_tDiffuse1, g_tSpecular1, i.vLayerUv1.zw, i.vLayerUv2.xy, i.vLayerUv2.zw,
		i.vDiffuseColor1, i.vSpecularColor1.rgb, repeat, VertexColorBy( (int)g_vLayerColors.z, i.vMeshColor ), VertexColorBy( (int)g_vLayerColors.w, i.vMeshColor ) );
	float diffuseAlpha1 = SampleRepeating( g_tDiffuse1, i.vLayerUv2.xy, repeat ).a * i.vDiffuseColor1.a;
	const bool twoLayers = true;
#else
	LitLayer layer1 = layer0;
	float diffuseAlpha1 = 0;
	const bool twoLayers = false;
#endif

#if ( S_ALPHA_TEST )
	{
		// A perforated surface is in the depth buffer wherever any tested stage's alpha is over its reference (the game's
		// depth fill draws them with GL_GREATER); the light and the stages only draw where it is
		bool visible = false;
		if ( lit && i.vSpecularColor0.w > NO_TEST + 0.5 && diffuseAlpha0 > i.vSpecularColor0.w ) visible = true;
		if ( twoLayers && lit && i.vSpecularColor1.w > NO_TEST + 0.5 && diffuseAlpha1 > i.vSpecularColor1.w ) visible = true;
		[unroll]
		for ( int s = 0; s < MAX_STAGES; s++ )
		{
			float test = i.vStageTests[s];
			if ( s < stages && test > NO_TEST + 0.5 && test < SKIP_STAGE && stageColors[s].a > test ) visible = true;
		}
		clip( visible ? 1.0 : -1.0 );
	}
#endif

#if ( S_MODE_DEPTH )
	o.vColor = DepthNormals::Output( normalize( i.vNormalWs.xyz ), 1.0, 1.0 );
	return o;
#else
	// What's behind the stages: the lights on the lit layers, the haze's view of the scene, or (translucent) unknown
	float4 A = float4( 0, 0, 0, 1 );
	float4 B = 0;
#if ( S_TRANSLUCENT )
	A = 0;
	B = 1;
#endif
#if ( S_HEAT_HAZE )
	{
		// heatHaze*.vfp: the normal map bends where the scene is read from, in screen space with y up as the game's was.
		// The mask's pixels below 0.01 kill the haze stage alone, which leaves what's behind as it was.
		float4 bend = float4( g_tHaze.Sample( g_sTrilinearWrap, i.vHaze.xy ).rgb * 2.0 - 1.0, 1.0 );
		bool drawn = true;
		if ( g_vHaze.w > 0.5 )
		{
			float4 mask = g_tHazeMask.Sample( g_sTrilinearWrap, i.vTextureCoords.xy );
			if ( g_vHaze.w > 1.5 ) mask.xy *= i.vMeshColor.xy;
			drawn = min( mask.x, mask.y ) >= 0.01;
			bend *= mask;
		}

		// Only a copy the size of the view is this view's: none is made for the editor's own camera
		float copyWidth, copyHeight;
		g_tFrameCopy.GetDimensions( copyWidth, copyHeight );
		[branch]
		if ( drawn && abs( copyWidth - g_vViewportSize.x ) < 1.0 && abs( copyHeight - g_vViewportSize.y ) < 1.0 )
		{
			float2 screen = i.vPositionSs.xy * g_vInvViewportSize;
			screen = saturate( screen + float2( bend.x, -bend.y ) * i.vHaze.z );
			float3 scene = g_tFrameCopy.SampleLevel( g_sBilinearClamp, screen, 0 ).rgb;
			A = float4( ToGamma( scene ), 1 );
			B = 0;
		}
	}
#endif
	float3 diffuseLight = 0;
	float3 specularLight = 0;
#if ( !S_TRANSLUCENT )
	[branch]
	if ( lit )
	{
		A.rgb = LightLayers( vPositionWs, i.vPositionSs, i.vNormalWs.xyz, i.vTangentUWs.xyz, i.vTangentVWs.xyz, layer0, layer1, twoLayers, diffuseLight, specularLight );

		// The scene's ambient light on the diffuse colour, added in linear space as the engine adds it, by the bumped normal.
		// Zero in Doom 3's maps, so it changes nothing there.
		float3 vBumpedNormalWs = normalize( layer0.Normal.x * i.vTangentUWs.xyz + layer0.Normal.y * i.vTangentVWs.xyz + layer0.Normal.z * i.vNormalWs.xyz );
		float3 ambient = SceneAmbient( vPositionWs, i.vPositionSs, vBumpedNormalWs );
		[branch]
		if ( any( ambient > 0.0 ) )
		{
			float3 albedo = ToLinear( saturate( layer0.Diffuse ) );
			if ( twoLayers )
				albedo += ToLinear( saturate( layer1.Diffuse ) );
			A.rgb = saturate( ToGamma( ToLinear( A.rgb ) + ambient * albedo ) );
		}
	}
#else
	[branch]
	if ( lit )
	{
		// A translucent surface's lights are added over what's behind it, before its stages are drawn (the video disk's
		// disc, glass with bump and specular maps, lit decals). Where a layer's diffuse alpha doesn't pass its test that
		// layer adds no light: the disc's square of grey around it (alpha 0) isn't seen in the game.
		if ( i.vSpecularColor0.w > NO_TEST + 0.5 && !( diffuseAlpha0 > i.vSpecularColor0.w ) )
		{
			layer0.Diffuse = 0;
			layer0.Specular = 0;
		}
		if ( twoLayers && i.vSpecularColor1.w > NO_TEST + 0.5 && !( diffuseAlpha1 > i.vSpecularColor1.w ) )
		{
			layer1.Diffuse = 0;
			layer1.Specular = 0;
		}
		A.rgb += LightLayers( vPositionWs, i.vPositionSs, i.vNormalWs.xyz, i.vTangentUWs.xyz, i.vTangentVWs.xyz, layer0, layer1, twoLayers, diffuseLight, specularLight );
	}
#endif

	// The stages in order, each where its condition is on and its alpha passes its test
	[unroll]
	for ( int s = 0; s < MAX_STAGES; s++ )
	{
		float test = i.vStageTests[s];
		if ( s >= stages || test >= SKIP_STAGE ) continue;
		if ( test > NO_TEST + 0.5 && !( stageColors[s].a > test ) ) continue;
		Blend( stageColors[s], StageSettings( s ), (int)g_vMasks[s], A, B );
	}

	float3 tint = i.vVertexColor.rgb;
#if ( S_BLEND == 2 )
	// Only what's behind it, darkened
	o.vColor = float4( ToLinear( B.rgb ) * tint, 1.0 );
#elif ( S_BLEND == 1 )
	float keep = saturate( dot( B.rgb, 1.0 / 3.0 ) );
	// The shader's own (2.2, unless a particle draw sets its power) turns the colour linear as everything else does
	float3 added = abs( g_flDoom3AddExponent - GAMMA ) < 0.001 ? ToLinear( saturate( A.rgb ) ) : pow( saturate( A.rgb ), g_flDoom3AddExponent );
	o.vColor = float4( added * tint, 1.0 - keep );
#else
	float3 color = ToLinear( saturate( A.rgb ) ) * tint;
	if ( g_bFogEnabled && !ToolsVis::WantsToolsVis() )
		color = Fog::Apply( vPositionWs, color );
	o.vColor = float4( color, 1.0 );
#endif

	[branch]
	if ( ToolsVis::WantsToolsVis() )
	{
		// The tangent frame the lighting uses (interaction.vfp's): x along tangent U, y along V, z the normal
		float3 vNormalWs = normalize( i.vNormalWs.xyz );
		float3 normalTs = lit ? normalize( layer0.Normal ) : float3( 0, 0, 1 );
		float3 normalWs = lit ? normalize( normalTs.x * i.vTangentUWs.xyz + normalTs.y * i.vTangentVWs.xyz + normalTs.z * vNormalWs ) : vNormalWs;
		float3 albedo = ToLinear( saturate( lit ? layer0.Diffuse : A.rgb ) );
		float3 reflectance = lit ? ToLinear( saturate( layer0.Specular * 0.5 ) ) : 0;
		if ( lit )
			ToolsView( o.vColor, albedo, reflectance, normalTs, normalWs, vPositionWs, i.vPositionSs, vNormalWs, i.vTangentUWs.xyz, i.vTangentVWs.xyz, diffuseLight, specularLight, g_tDiffuse0, i.vLayerUv0.zw );
		else
			ToolsView( o.vColor, albedo, reflectance, normalTs, normalWs, vPositionWs, i.vPositionSs, vNormalWs, i.vTangentUWs.xyz, i.vTangentVWs.xyz, diffuseLight, specularLight, g_tStage0, i.vStageUv01.xy );
	#if ( S_BLEND == 1 )
		// Premultiplied, as the blend expects
		o.vColor.rgb *= o.vColor.a;
	#elif ( S_BLEND == 2 )
		// Multiplying the view over the views behind it would mean nothing: it leaves them as they are
		o.vColor = 1.0;
	#endif
	}

	return o;
#endif
}

#endif
