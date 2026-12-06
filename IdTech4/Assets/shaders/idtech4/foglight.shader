// HEADER: Description = "Doom 3 fog and blend lights, over what a camera drew";
// HEADER: DevShader = true;
//
// A blit over the frame once the translucent pass is done (Doom3FogLights.cs). Doom3.exe draws fog and blend lights after
// every shader pass but the post-process ones, redrawing the surfaces in each light with depth EQUAL: so per pixel it's the
// opaque surface there, fogged or blended by where it is. Here that surface comes from the depth buffer, and each light of
// the frame's records (in entity order) is applied in turn, in gamma space as the game's framebuffer held it.
//
// Fog (RB_FogPass 0x4bdef0): alpha = colour.a * _fog(0.5 + 0.5 depth / distance, 0.5) * _fogEnter(0.001 view height +
// 0.5078125, 0.001 point height + 0.5078125), heights above the box's top face; blended over with that alpha. Past the box,
// at the box's far side (the game draws the light's frustum triangles too, depth LEQUAL).
// Blend (RB_BlendLight 0x4bdbd0): colour * image(s, t) * falloff(f, 0.5), blended by the stage's own factors, inside the box.

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/post/shared.slangh"

struct VertexInput
{
	float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
	float2 vTexCoord : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
	float2 vTexCoord : TEXCOORD0;
	float4 vPositionPs : SV_Position;
	property float4 vPositionSs { get { return vPositionPs; } }
};

[shader( "vertex" )] PixelInput MainVs( VertexInput i )
{
	PixelInput o;
	o.vPositionPs = float4( i.vPositionOs.xy, 0.0f, 1.0f );
	o.vTexCoord = i.vTexCoord;
	return o;
}

#include "sbox/post/common.slangh"
#include "sbox/view.slangh"
#include "sbox/classes/depth.slangh"
#include "sbox/classes/bindless.slangh"

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, false );

// What Doom3FogLights binds: the frame as drawn, the lights' records (6 texels a light, a row each, then a row whose first
// texel holds how many) and the game's two fog images
#define MAX_LIGHTS 128
Texture2D g_tFrame < Attribute( "Doom3FogFrame" ); SrgbRead( false ); >;
Texture2D g_tRecords < Attribute( "Doom3FogRecords" ); SrgbRead( false ); >;
Texture2D g_tFog < Attribute( "Doom3FogImage" ); SrgbRead( false ); >;
Texture2D g_tFogEnter < Attribute( "Doom3FogEnterImage" ); SrgbRead( false ); >;

// The game blended into its framebuffer, which is what was shown. The frame here is linear and is shown sRGB-encoded (no
// tonemap or exposure on a plain camera), so the blend is done on the frame's sRGB values: then what's shown is the
// game's blend of the colour over what's shown without it. With a pow-2.2 round trip (as the surface shader has) the
// result was right in that space, but sRGB's linear toe shows dark values far darker than 2.2 does (0.03 shows as 0.006),
// so thin fog over dark surfaces added about half what the game adds, or nothing at 8 bits (package 6c).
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

// Formats/MaterialDecl.cs BlendFactor: Zero, One, SourceColor, InverseSourceColor, SourceAlpha, InverseSourceAlpha, DestColor,
// InverseDestColor, DestAlpha, InverseDestAlpha, SourceAlphaSaturate. The frame's alpha is taken as 1.
float3 Factor( int factor, float4 source, float3 dest )
{
	switch ( factor )
	{
		case 0: return 0.0;
		case 1: return 1.0;
		case 2: return source.rgb;
		case 3: return 1.0 - source.rgb;
		case 4: return source.a;
		case 5: return 1.0 - source.a;
		case 6: return dest;
		case 7: return 1.0 - dest;
		case 8: return 1.0;
		case 9: return 0.0;
		default: return min( source.a, 0.0 );
	}
}

float4 LightImage( int index, float2 uv )
{
	if ( index < 0 ) return 1.0;
	return Bindless::GetTexture2D( index ).SampleLevel( g_sBilinearClamp, uv, 0 );
}

// Where along camera + t * ray each of the box's planes keeps it inside (0 to 1); false if never
bool Clip( float4 plane, float3 camera, float3 ray, inout float enter, inout float leave )
{
	float v = dot( plane.xyz, camera ) + plane.w;
	float dv = dot( plane.xyz, ray );
	if ( abs( dv ) < 1e-8 )
		return v >= 0.0 && v <= 1.0;
	float t0 = -v / dv, t1 = ( 1.0 - v ) / dv;
	enter = max( enter, min( t0, t1 ) );
	leave = min( leave, max( t0, t1 ) );
	return enter <= leave;
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float4 scene = g_tFrame.Load( int3( i.vPositionSs.xy, 0 ) );
	int count = min( (int)round( g_tRecords.Load( int3( 0, MAX_LIGHTS, 0 ) ).x ), MAX_LIGHTS );
	if ( count <= 0 )
		return scene;

	float3 position = Depth::GetWorldPosition( i.vPositionSs.xy - g_vViewportOffset );
	float3 camera = g_vCameraPositionWs;
	float3 ray = position - camera;
	float3 color = ToGamma( scene.rgb );

	[loop]
	for ( int n = 0; n < count; n++ )
	{
		float4 planeS = g_tRecords.Load( int3( 0, n, 0 ) );
		float4 planeT = g_tRecords.Load( int3( 1, n, 0 ) );
		float4 planeF = g_tRecords.Load( int3( 2, n, 0 ) );
		float4 lightColor = g_tRecords.Load( int3( 3, n, 0 ) );
		float4 info = g_tRecords.Load( int3( 4, n, 0 ) );
		float4 extra = g_tRecords.Load( int3( 5, n, 0 ) );
		int kind = (int)round( info.x );

		if ( kind == 0 )
		{
			// The surface if it's in the box, else where the view leaves the box if that's nearer
			float enter = 0.0, leave = 1e30;
			if ( !Clip( planeS, camera, ray, enter, leave ) || !Clip( planeT, camera, ray, enter, leave ) || !Clip( planeF, camera, ray, enter, leave ) )
				continue;
			if ( enter > 1.0 )
				continue;
			float3 fogged = camera + ray * min( leave, 1.0 );
			float depth = dot( fogged - camera, g_vCameraDirWs );
			float fog = g_tFog.SampleLevel( g_sBilinearClamp, float2( 0.5 + 0.5 * depth / info.y, 0.5 ), 0 ).a;
			float viewHeight = dot( extra.xyz, camera ) + extra.w;
			float height = dot( extra.xyz, fogged ) + extra.w;
			float entered = g_tFogEnter.SampleLevel( g_sBilinearClamp, float2( viewHeight * 0.001 + 0.5078125, height * 0.001 + 0.5078125 ), 0 ).a;
			color = lerp( color, lightColor.rgb, lightColor.a * fog * entered );
		}
		else if ( kind == 1 )
		{
			float4 p = float4( position, 1.0 );
			float s = dot( planeS, p ), t = dot( planeT, p ), f = dot( planeF, p );
			if ( s < 0.0 || s > 1.0 || t < 0.0 || t > 1.0 || f < 0.0 || f > 1.0 )
				continue;
			float4 source = lightColor * LightImage( (int)info.w, float2( s, t ) ) * LightImage( (int)extra.x, float2( f, 0.5 ) );
			color = source.rgb * Factor( (int)info.y, source, color ) + color * Factor( (int)info.z, source, color );
		}
	}
	return float4( ToLinear( color ), scene.a );
}
