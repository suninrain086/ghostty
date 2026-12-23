#include "common.hlsl"

// The font atlases are read with integer pixel coordinates, like OpenGL's
// sampler2DRect.
Texture2D<float> atlas_grayscale : register(t0);
Texture2D<float4> atlas_color : register(t1);

// NOTE: the inputs are declared in the order the vertex shader writes its
// outputs, SV_Position first, and the pixel shader reads the position. The
// stages are linked by register, so an input that sits in a different
// register than the matching output reads the wrong value.
struct PSIn
{
    float4 frag_coord : SV_Position;
    nointerpolation uint atlas : TEXCOORD0;
    nointerpolation float4 color : TEXCOORD1;
    nointerpolation float4 bg_color : TEXCOORD2;
    float2 tex_coord : TEXCOORD3;
};

// Values `atlas` can take.
static const uint ATLAS_GRAYSCALE = 0u;
static const uint ATLAS_COLOR = 1u;

float4 main(PSIn in_data) : SV_Target
{
    bool use_linear_blending = (bools & USE_LINEAR_BLENDING) != 0;
    bool use_linear_correction = (bools & USE_LINEAR_CORRECTION) != 0;

    // Never true: the position is only read to keep it in the signature.
    if (in_data.frag_coord.x < 0.0f) discard;

    switch (in_data.atlas) {
        default:
        case ATLAS_GRAYSCALE:
        {
            // Our input color is always linear.
            float4 color = in_data.color;

            // If we're not doing linear blending, then we need to
            // re-apply the gamma encoding to our color manually.
            //
            // Since the alpha is premultiplied, we need to divide
            // it out before unlinearizing and re-multiply it after.
            // (Skipped for a fully transparent color, where that would
            // be a division by zero.)
            if (!use_linear_blending && color.a > 0.0f) {
                color.rgb /= float3(color.a, color.a, color.a);
                color = unlinearize(color);
                color.rgb *= float3(color.a, color.a, color.a);
            }

            // Fetch our alpha mask for this pixel.
            float a = atlas_grayscale.Load(int3(in_data.tex_coord, 0)).r;

            // Linear blending weight correction corrects the alpha value to
            // produce blending results which match gamma-incorrect blending.
            if (use_linear_correction) {
                // Short explanation of how this works:
                //
                // We get the luminances of the foreground and background colors,
                // and then unlinearize them and perform blending on them. This
                // gives us our desired luminance, which we derive our new alpha
                // value from by mapping the range [bg_l, fg_l] to [0, 1], since
                // our final blend will be a linear interpolation from bg to fg.
                //
                // This yields virtually identical results for grayscale blending,
                // and very similar but non-identical results for color blending.
                float4 bg = in_data.bg_color;
                float fg_l = luminance(color.rgb);
                float bg_l = luminance(bg.rgb);
                // To avoid numbers going haywire, we don't apply correction
                // when the bg and fg luminances are within 0.001 of each other.
                if (abs(fg_l - bg_l) > 0.001f) {
                    float blend_l = linearize(unlinearize(fg_l) * a + unlinearize(bg_l) * (1.0f - a));
                    a = clamp((blend_l - bg_l) / (fg_l - bg_l), 0.0f, 1.0f);
                }
            }

            // Multiply our whole color by the alpha mask.
            // Since we use premultiplied alpha, this is
            // the correct way to apply the mask.
            color *= a;

            return color;
        }

        case ATLAS_COLOR:
        {
            float4 color = atlas_color.Load(int3(in_data.tex_coord, 0));

            // `src/font/face/freetype.zig` has a `renderGlyph()` that requests
            // sRGB with premultiplied alpha.
            // This is the FT_PIXEL_MODE_BGRA representation documented at
            // https://freetype.org/freetype2/docs/reference/ft2-basic_types.html#ft_pixel_mode
            // To linearly blend, we need to decode this to premultiplied linear RGB
            if (use_linear_blending && color.a > 0.0f) {
                color.rgb /= float3(color.a, color.a, color.a);
                color = linearize(color);
                color.rgb *= float3(color.a, color.a, color.a);
            }

            return color;
        }
    }
}
