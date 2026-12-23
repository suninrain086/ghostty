// Common definitions shared across Ghostty's shaders. Every shader that
// needs these starts with `#include "common.hlsl"`.
//
// Included in this file are:
// - The global constant buffer.
// - Functions for unpacking values.
// - Functions for working with colors.
//
// This is the HLSL counterpart of common.glsl. The constant buffer sits
// at register b1, like the OpenGL uniform block at binding 1 and the
// Metal buffer at index 1.

cbuffer Globals : register(b1)
{
    // The projection matrix for turning world coordinates to normalized.
    // Column-major, as in GLSL: the first four floats in memory are the
    // first column.
    float4x4 projection_matrix;

    // Size of the screen (render target) in pixels.
    float2 screen_size;

    // Size of a single cell in pixels, unscaled.
    float2 cell_size;

    // Size of the grid in columns and rows, packed as two u16.
    uint grid_size_packed_2u16;

    // The padding around the terminal grid in pixels. In order:
    // top, right, bottom, left.
    float4 grid_padding;

    // Bit mask defining which directions to
    // extend cell colors in to the padding.
    // Order, LSB first: left, right, up, down
    uint padding_extend;

    // The minimum contrast ratio for text. The contrast ratio is calculated
    // according to the WCAG 2.0 spec.
    float min_contrast;

    // The cursor position and color.
    uint cursor_pos_packed_2u16;
    uint cursor_color_packed_4u8;

    // The background color for the whole surface.
    uint bg_color_packed_4u8;

    // Various booleans, in a packed struct for space efficiency.
    uint bools;
};

// Bools
static const uint CURSOR_WIDE = 1u;
static const uint USE_DISPLAY_P3 = 2u;
static const uint USE_LINEAR_BLENDING = 4u;
static const uint USE_LINEAR_CORRECTION = 8u;

// Padding extend enum
static const uint EXTEND_LEFT = 1u;
static const uint EXTEND_RIGHT = 2u;
static const uint EXTEND_UP = 4u;
static const uint EXTEND_DOWN = 8u;

//----------------------------------------------------------------------------//
// Functions for Unpacking Values
//----------------------------------------------------------------------------//
// NOTE: These unpack functions assume little-endian.

uint4 unpack4u8(uint packed_value)
{
    return uint4(
        (packed_value >> 0) & 0xFFu,
        (packed_value >> 8) & 0xFFu,
        (packed_value >> 16) & 0xFFu,
        (packed_value >> 24) & 0xFFu);
}

uint2 unpack2u16(uint packed_value)
{
    return uint2(
        (packed_value >> 0) & 0xFFFFu,
        (packed_value >> 16) & 0xFFFFu);
}

int2 unpack2i16(int packed_value)
{
    return int2(
        (packed_value << 16) >> 16,
        (packed_value << 0) >> 16);
}

//----------------------------------------------------------------------------//
// Color Functions
//----------------------------------------------------------------------------//

// Compute the luminance of the provided color.
//
// Takes colors in linear RGB space. If your colors are gamma
// encoded, linearize them before using them with this function.
float luminance(float3 color)
{
    return dot(color, float3(0.2126f, 0.7152f, 0.0722f));
}

// https://www.w3.org/TR/2008/REC-WCAG20-20081211/#contrast-ratiodef
//
// Takes colors in linear RGB space. If your colors are gamma
// encoded, linearize them before using them with this function.
float contrast_ratio(float3 color1, float3 color2)
{
    float luminance1 = luminance(color1) + 0.05f;
    float luminance2 = luminance(color2) + 0.05f;
    return max(luminance1, luminance2) / min(luminance1, luminance2);
}

// Return the fg if the contrast ratio is greater than min, otherwise
// return a color that satisfies the contrast ratio. Currently, the color
// is always white or black, whichever has the highest contrast ratio.
//
// Takes colors in linear RGB space. If your colors are gamma
// encoded, linearize them before using them with this function.
float4 contrasted_color(float min_ratio, float4 fg, float4 bg)
{
    float ratio = contrast_ratio(fg.rgb, bg.rgb);
    if (ratio < min_ratio) {
        float white_ratio = contrast_ratio(float3(1.0f, 1.0f, 1.0f), bg.rgb);
        float black_ratio = contrast_ratio(float3(0.0f, 0.0f, 0.0f), bg.rgb);
        if (white_ratio > black_ratio) {
            return float4(1.0f, 1.0f, 1.0f, 1.0f);
        } else {
            return float4(0.0f, 0.0f, 0.0f, 1.0f);
        }
    }

    return fg;
}

// 1 where v <= edge, else 0 (step(edge, x) is 1 where x >= edge).
float3 leq(float3 v, float edge)
{
    return step(v, float3(edge, edge, edge));
}

// Converts a color from sRGB gamma encoding to linear.
float4 linearize(float4 srgb)
{
    float3 higher = pow(max((srgb.rgb + 0.055f) / 1.055f, 0.0f), 2.4f);
    float3 lower = srgb.rgb / 12.92f;

    return float4(lerp(higher, lower, leq(srgb.rgb, 0.04045f)), srgb.a);
}

float linearize(float v)
{
    return v <= 0.04045f ? v / 12.92f : pow((v + 0.055f) / 1.055f, 2.4f);
}

// Converts a color from linear to sRGB gamma encoding.
float4 unlinearize(float4 color)
{
    float3 higher = pow(max(color.rgb, 0.0f), 1.0f / 2.4f) * 1.055f - 0.055f;
    float3 lower = color.rgb * 12.92f;

    return float4(lerp(higher, lower, leq(color.rgb, 0.0031308f)), color.a);
}

float unlinearize(float v)
{
    return v <= 0.0031308f ? v * 12.92f : pow(v, 1.0f / 2.4f) * 1.055f - 0.055f;
}

// Load a 4 byte RGBA non-premultiplied color and linearize
// and convert it as necessary depending on the provided info.
//
// `is_linear` controls whether the returned color is linear or gamma encoded.
float4 load_color(uint4 in_color, bool is_linear)
{
    // 0 .. 255 -> 0.0 .. 1.0
    float4 color = float4(in_color) / float4(255.0f, 255.0f, 255.0f, 255.0f);

    // Linearize if necessary.
    if (is_linear) color = linearize(color);

    // Premultiply our color by its alpha.
    color.rgb *= float3(color.a, color.a, color.a);

    return color;
}
