#include "common.hlsl"

Texture2D<float4> image : register(t0);
SamplerState image_sampler : register(s0);

struct VSIn
{
    float2 grid_pos : TEXCOORD0;
    float2 cell_offset : TEXCOORD1;
    float4 source_rect : TEXCOORD2;
    float2 dest_size : TEXCOORD3;
    uint vertex_id : SV_VertexID;
};

struct VSOut
{
    float4 position : SV_Position;
    float2 tex_coord : TEXCOORD0;
};

VSOut main(VSIn input)
{
    uint vid = input.vertex_id;

    // We use a triangle strip with 4 vertices to render quads,
    // so we determine which corner of the cell this vertex is in
    // based on the vertex ID.
    //
    //   0 --> 1
    //   |   .'|
    //   |  /  |
    //   | L   |
    //   2 --> 3
    //
    // 0 = top-left  (0, 0)
    // 1 = top-right (1, 0)
    // 2 = bot-left  (0, 1)
    // 3 = bot-right (1, 1)
    float2 corner;
    corner.x = (vid == 1 || vid == 3) ? 1.0f : 0.0f;
    corner.y = (vid == 2 || vid == 3) ? 1.0f : 0.0f;

    // The texture coordinates start at our source x/y
    // and add the width/height depending on the corner.
    float2 tex_coord = input.source_rect.xy;
    tex_coord += input.source_rect.zw * corner;

    // Normalize the coordinates.
    uint width, height;
    image.GetDimensions(width, height);
    tex_coord /= float2(width, height);

    // The position of our image starts at the top-left of the grid cell and
    // adds the source rect width/height components.
    float2 image_pos = (cell_size * input.grid_pos) + input.cell_offset;
    image_pos += input.dest_size * corner;

    VSOut output;
    output.position = mul(projection_matrix, float4(image_pos.xy, 1.0f, 1.0f));
    output.tex_coord = tex_coord;
    return output;
}
