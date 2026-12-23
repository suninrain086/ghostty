#include "common.hlsl"

Texture2D<float4> image : register(t0);
SamplerState image_sampler : register(s0);

struct PSIn
{
    // Pixel center coordinates, origin at the top left.
    float4 frag_coord : SV_Position;
    nointerpolation float4 bg_color : TEXCOORD0;
    nointerpolation float2 offset : TEXCOORD1;
    nointerpolation float2 scale : TEXCOORD2;
    nointerpolation float opacity : TEXCOORD3;
    nointerpolation uint repeat : TEXCOORD4;
};

float4 main(PSIn input) : SV_Target
{
    bool use_linear_blending = (bools & USE_LINEAR_BLENDING) != 0;

    // Our texture coordinate is based on the screen position, offset by the
    // dest rect origin, and scaled by the ratio between the dest rect size
    // and the original texture size, which effectively scales the original
    // size of the texture to the dest rect size.
    float2 tex_coord = (input.frag_coord.xy - input.offset) * input.scale;

    uint width, height;
    image.GetDimensions(width, height);
    float2 tex_size = float2(width, height);

    // If we need to repeat the texture, wrap the coordinates.
    if (input.repeat != 0) {
        tex_coord = fmod(fmod(tex_coord, tex_size) + tex_size, tex_size);
    }

    float4 rgba;
    // If we're out of bounds, we have no color,
    // otherwise we sample the texture for it.
    if (any(tex_coord < float2(0.0f, 0.0f)) ||
        any(tex_coord > tex_size))
    {
        rgba = float4(0.0f, 0.0f, 0.0f, 0.0f);
    } else {
        // We divide by the texture size to normalize for sampling.
        rgba = image.SampleLevel(image_sampler, tex_coord / tex_size, 0);

        if (!use_linear_blending) {
            rgba = unlinearize(rgba);
        }

        rgba.rgb *= float3(rgba.a, rgba.a, rgba.a);
    }

    // Multiply it by the configured opacity, but cap it at
    // the value that will make it fully opaque relative to
    // the background color alpha, so it isn't overexposed.
    rgba *= min(input.opacity, 1.0f / input.bg_color.a);

    // Blend it on to a fully opaque version of the background color.
    float3 keep = float3(1.0f - rgba.a, 1.0f - rgba.a, 1.0f - rgba.a);
    rgba += max(float4(0.0f, 0.0f, 0.0f, 0.0f), float4(input.bg_color.rgb * keep, keep.x));

    // Multiply everything by the background color alpha.
    rgba *= input.bg_color.a;

    return rgba;
}
