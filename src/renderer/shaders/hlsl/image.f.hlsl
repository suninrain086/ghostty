#include "common.hlsl"

Texture2D<float4> image : register(t0);
SamplerState image_sampler : register(s0);

// NOTE: the inputs are declared in the order the vertex shader writes its
// outputs, SV_Position first, and the pixel shader reads the position. The
// stages are linked by register, so an input that sits in a different
// register than the matching output reads the wrong value.
struct PSIn
{
    float4 frag_coord : SV_Position;
    float2 tex_coord : TEXCOORD0;
};

float4 main(PSIn input) : SV_Target
{
    bool use_linear_blending = (bools & USE_LINEAR_BLENDING) != 0;

    // Never true: the position is only read to keep it in the signature.
    if (input.frag_coord.x < 0.0f) discard;

    float4 rgba = image.SampleLevel(image_sampler, input.tex_coord, 0);

    if (!use_linear_blending) {
        rgba = unlinearize(rgba);
    }

    rgba.rgb *= float3(rgba.a, rgba.a, rgba.a);

    return rgba;
}
