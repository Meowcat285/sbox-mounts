// HEADER: Description = "Doom 3: Resurrection of Evil's artifact screen effect (helltime, berserk, invulnerability)";
// HEADER: DevShader = true;
//
// Doom3PowerScreen.cs blits this three ways a frame. d3xp's FullscreenFX_Helltime (gamex86.dll vtable 0x101DAFE4) draws, with
// g_lowresFullscreenFX 0 (the default):
//   AccumPass (0x100992E0), into the bottom-left 512x512 of the framebuffer (CropRenderSize), then copied to _accum:
//     the first frame after it was faded out, ac_init (black, alpha 1) only; else ac_capture's stages, then cr_capture.
//   HighQuality (0x100993B0), full size: ac_draw's stages, then cr_draw.
//   then the manager's blendBack (0x10098B50): _currentRender blended over with alpha 1 - fade (fade in and out 1 s).
// The materials are textures/smf/bloodorb1 (helltime), bloodorb2 (berserk), bloodorb3 (invulnerability), in d3xp's smf.mtr;
// their stages are written out below by level. Everything is in the game's framebuffer space (gamma), with its blends,
// destination alpha included: the accumulation keeps its alpha, which the next frame blends by.
//
// Pass 0 (init) and 1 (accumulate) write the 512x512 accumulation (RGBA8, as the game's framebuffer and _accum are);
// pass 2 draws the frame. Coordinates are the game's: s right, t up, 0 to 1 over the screen.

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

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, false );

// The finished frame (Doom3PowerScreen draws after the tonemap, as the game draws the effect over its final framebuffer):
// an sRGB target there, read as linear as the engine's own post-processing reads it (pp_uber's ColorBuffer), then encoded
// to the game's gamma space by Frame().
Texture2D g_tFrame < Attribute( "Doom3PowerFrame" ); SrgbRead( true ); >;
Texture2D g_tAccum < Attribute( "Doom3PowerAccum" ); SrgbRead( false ); >;
Texture2D g_tMask < Attribute( "Doom3PowerMask" ); SrgbRead( false ); >;
float g_flPass < Attribute( "Doom3PowerPass" ); Default( 0.0 ); >;
float g_flLevel < Attribute( "Doom3PowerLevel" ); Default( 0.0 ); >;
float g_flPowerTime < Attribute( "Doom3PowerTime" ); Default( 0.0 ); >;
float g_flFade < Attribute( "Doom3PowerFade" ); Default( 1.0 ); >;
float2 g_vScreen < Attribute( "Doom3PowerScreen" ); Default2( 1920.0, 1080.0 ); >;

// The size of what's drawn into: the grabbed frame's, which is the target's. The camera's ScreenRect (g_vScreen) isn't
// that when the camera renders at another size (a screenshot of it), and using it there puts the oval off centre.
float2 ScreenSize()
{
	uint w, h;
	g_tFrame.GetDimensions( w, h );
	return w > 0 && h > 0 ? float2( w, h ) : g_vScreen;
}

static const float AccumSize = 512.0;
static const float TwoPi = 6.28318530718;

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

// The game's coordinates (t up) to a texture's (v down)
float2 Uv( float2 st ) { return float2( st.x, 1.0 - st.y ); }

// The frame as the game's framebuffer held it, alpha 1 (taken to be: what the game's scene left in destination alpha
// wasn't checked; it only enters cr_capture's alpha, times 0.05)
float4 Frame( float2 st ) { return float4( saturate( ToGamma( g_tFrame.SampleLevel( g_sBilinearClamp, Uv( st ), 0 ).rgb ) ), 1.0 ); }
// _accum read with alpha 1: the game's copy of the framebuffer into it keeps no alpha. Taken from the game's own frames
// (doom3-screen-fx-capture, RoE invulnerability, 2026-12-13): the trail fills every edge of the screen around the clear oval,
// which only happens if ac_capture's and ac_draw's first stage ("blend blend" with _accum, alpha 1) cover what's under
// them everywhere. Read with the alpha the accumulation was written with (0 at the edges, where the mask is 0), the
// edges show the plain frame, and the unscaled accumulation left in the bottom-left corner shows through as a ghost.
float4 Accum( float2 st ) { return float4( g_tAccum.SampleLevel( g_sBilinearClamp, Uv( st ), 0 ).rgb, 1.0 ); }
float Mask( float2 st ) { return g_tMask.SampleLevel( g_sBilinearClamp, Uv( st ), 0 ).a; }

// sintable/costable: one turn over 0 to 1
float SinTable( float x ) { return sin( TwoPi * x ); }

// centerscale s, then rotate (turns), as the material's texture matrix applies them in order
float2 CenterScale( float2 st, float s ) { return ( st - 0.5 ) * s + 0.5; }
float2 Rotate( float2 st, float turns )
{
	float sn = sin( TwoPi * turns ), cs = cos( TwoPi * turns );
	float2 d = st - 0.5;
	return float2( cs * d.x - sn * d.y, sn * d.x + cs * d.y ) + 0.5;
}

// blend blend: src alpha, one minus src alpha (alpha too)
float4 Blend( float4 src, float4 dst ) { return src * src.a + dst * ( 1.0 - src.a ); }
// blend gl_dst_alpha, gl_one_minus_dst_alpha
float4 BlendDstAlpha( float4 src, float4 dst ) { return src * dst.a + dst * ( 1.0 - dst.a ); }

// ac_capture's stages and cr_capture, over what the crop held (the frame's bottom-left 512x512, unscaled)
float4 Capture( float2 st, int level )
{
	float t = g_flPowerTime;
	float4 f = Frame( st * AccumSize / ScreenSize() );
	if ( level == 0 )
	{
		f = Blend( Accum( CenterScale( st, 0.995 ) ), f );
		f.a = Mask( st );
		f = BlendDstAlpha( Frame( st ) * float4( 1, 1, 1, 0.05 ), f );
	}
	else if ( level == 1 )
	{
		float wave = SinTable( t * 0.5 );
		float2 q = Rotate( CenterScale( st, 0.990 + wave * 0.004 ), 0.005 );
		f = Blend( Accum( saturate( q ) ) * float4( 1, 0.98 - wave * 0.01, 0.98 - wave * 0.01, 1 ), f );
		f.a = Mask( saturate( CenterScale( st, 1.0 + SinTable( t * 0.2 ) * 0.1 ) ) );
		f = BlendDstAlpha( Frame( st ) * float4( 1, 0.8, 0.8, 0.05 ), f );
	}
	else
	{
		float wave = SinTable( t * 0.5 );
		float2 c = CenterScale( st, 0.995 + wave * 0.004 );
		f = Blend( Accum( saturate( Rotate( c, 0.005 ) ) ) * float4( 1 - wave * 0.01, 1 - wave * 0.01, 1, 1 ), f );
		f = Blend( Accum( saturate( Rotate( c, -0.0025 ) ) ) * float4( 1, 0.95 - wave * 0.01, 0.95, 0.5 ), f );
		f += Accum( saturate( Rotate( c, 0.0025 ) ) ) * float4( 0.015, 0.015, 0.015, 0.01 );
		f.a = Mask( st );
		f = BlendDstAlpha( Frame( st ) * float4( 0.8, 0.5, 0.5, 1 ), f );
	}
	return saturate( f );
}

// ac_draw's stages and cr_draw over the framebuffer after AccumPass (the accumulation unscaled in its bottom-left corner),
// then blendBack
float4 Draw( float2 st, float2 pixel, int level )
{
	float4 frame = Frame( st );
	float4 f = frame;
	if ( pixel.x < AccumSize && pixel.y < AccumSize )
		f = Accum( ( pixel + 0.5 ) / AccumSize );
	f = Blend( Accum( st ), f );
	f.a = level == 1 ? Mask( saturate( CenterScale( st, 1.0 + SinTable( g_flPowerTime * 0.2 ) * 0.1 ) ) ) : Mask( st );
	f = BlendDstAlpha( frame, f );
	f = frame * ( 1.0 - g_flFade ) + f * g_flFade;
	return float4( ToLinear( f.rgb ), 1.0 );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	int pass = (int)round( g_flPass );
	int level = (int)round( g_flLevel );
	float2 position = floor( i.vPositionSs.xy );
	if ( pass == 0 )
		return float4( 0, 0, 0, 1 );
	if ( pass == 1 )
	{
		float2 st = float2( ( position.x + 0.5 ) / AccumSize, 1.0 - ( position.y + 0.5 ) / AccumSize );
		return Capture( st, level );
	}
	float2 screen = ScreenSize();
	float2 st2 = float2( ( position.x + 0.5 ) / screen.x, 1.0 - ( position.y + 0.5 ) / screen.y );
	// Pixels from the bottom-left, as the crop was
	float2 fromBottom = float2( position.x, screen.y - 1.0 - position.y );
	return Draw( st2, fromBottom, level );
}
