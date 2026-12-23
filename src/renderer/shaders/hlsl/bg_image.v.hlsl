#include "common.hlsl"

Texture2D<float4> image : register(t0);
SamplerState image_sampler : register(s0);

struct VSIn
{
    float in_opacity : TEXCOORD0;
    uint info : TEXCOORD1;
    uint vertex_id : SV_VertexID;
};

struct VSOut
{
    float4 position : SV_Position;
    nointerpolation float4 bg_color : TEXCOORD0;
    nointerpolation float2 offset : TEXCOORD1;
    nointerpolation float2 scale : TEXCOORD2;
    nointerpolation float opacity : TEXCOORD3;
    nointerpolation uint repeat : TEXCOORD4;
};

// 4 bits of info.
static const uint BG_IMAGE_POSITION = 15u;
static const uint BG_IMAGE_TL = 0u;
static const uint BG_IMAGE_TC = 1u;
static const uint BG_IMAGE_TR = 2u;
static const uint BG_IMAGE_ML = 3u;
static const uint BG_IMAGE_MC = 4u;
static const uint BG_IMAGE_MR = 5u;
static const uint BG_IMAGE_BL = 6u;
static const uint BG_IMAGE_BC = 7u;
static const uint BG_IMAGE_BR = 8u;

// 2 bits of info shifted 4.
static const uint BG_IMAGE_FIT = 3u << 4;
static const uint BG_IMAGE_CONTAIN = 0u << 4;
static const uint BG_IMAGE_COVER = 1u << 4;
static const uint BG_IMAGE_STRETCH = 2u << 4;
static const uint BG_IMAGE_NO_FIT = 3u << 4;

// 1 bit of info shifted 6.
static const uint BG_IMAGE_REPEAT = 1u << 6;

VSOut main(VSIn input)
{
    bool use_linear_blending = (bools & USE_LINEAR_BLENDING) != 0;

    float4 position;
    position.x = (input.vertex_id == 2) ? 3.0f : -1.0f;
    position.y = (input.vertex_id == 0) ? -3.0f : 1.0f;
    position.z = 0.0f;
    position.w = 1.0f;

    // Single triangle is clipped to viewport.
    //
    // X <- vid == 0: (-1, -3)
    // |\
    // | \
    // |  \
    // |###\
    // |#+# \ `+` is (0, 0). `#`s are viewport area.
    // |###  \
    // X------X <- vid == 2: (3, 1)
    // ^
    // vid == 1: (-1, 1)

    VSOut output;
    output.position = position;
    output.opacity = input.in_opacity;
    output.repeat = input.info & BG_IMAGE_REPEAT;

    float2 tex_size;
    {
        uint width, height;
        image.GetDimensions(width, height);
        tex_size = float2(width, height);
    }

    float2 dest_size = tex_size;
    switch (input.info & BG_IMAGE_FIT) {
        // For `contain` we scale by a factor that makes the image
        // width match the screen width or makes the image height
        // match the screen height, whichever is smaller.
        case BG_IMAGE_CONTAIN: {
            float scale = min(screen_size.x / tex_size.x, screen_size.y / tex_size.y);
            dest_size = tex_size * scale;
        } break;

        // For `cover` we scale by a factor that makes the image
        // width match the screen width or makes the image height
        // match the screen height, whichever is larger.
        case BG_IMAGE_COVER: {
            float scale = max(screen_size.x / tex_size.x, screen_size.y / tex_size.y);
            dest_size = tex_size * scale;
        } break;

        // For `stretch` we stretch the image to the size of
        // the screen without worrying about aspect ratio.
        case BG_IMAGE_STRETCH: {
            dest_size = screen_size;
        } break;

        // For `none` we just use the original texture size.
        case BG_IMAGE_NO_FIT: {
            dest_size = tex_size;
        } break;
    }

    float2 start = float2(0.0f, 0.0f);
    float2 mid = (screen_size - dest_size) / float2(2.0f, 2.0f);
    float2 end = screen_size - dest_size;

    float2 dest_offset = mid;
    switch (input.info & BG_IMAGE_POSITION) {
        case BG_IMAGE_TL: {
            dest_offset = float2(start.x, start.y);
        } break;
        case BG_IMAGE_TC: {
            dest_offset = float2(mid.x, start.y);
        } break;
        case BG_IMAGE_TR: {
            dest_offset = float2(end.x, start.y);
        } break;
        case BG_IMAGE_ML: {
            dest_offset = float2(start.x, mid.y);
        } break;
        case BG_IMAGE_MC: {
            dest_offset = float2(mid.x, mid.y);
        } break;
        case BG_IMAGE_MR: {
            dest_offset = float2(end.x, mid.y);
        } break;
        case BG_IMAGE_BL: {
            dest_offset = float2(start.x, end.y);
        } break;
        case BG_IMAGE_BC: {
            dest_offset = float2(mid.x, end.y);
        } break;
        case BG_IMAGE_BR: {
            dest_offset = float2(end.x, end.y);
        } break;
    }

    output.offset = dest_offset;
    output.scale = tex_size / dest_size;

    // We load a fully opaque version of the bg color and combine it with
    // the alpha separately, because we need these as separate values in
    // the fragment shader.
    uint4 u_bg_color = unpack4u8(bg_color_packed_4u8);
    output.bg_color = float4(load_color(
        uint4(u_bg_color.rgb, 255u),
        use_linear_blending).rgb, float(u_bg_color.a) / 255.0f);
    return output;
}
