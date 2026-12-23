#include "common.hlsl"

// The position of the glyph in the texture (x, y)
struct VSIn
{
    uint2 glyph_pos : TEXCOORD0;

    // The size of the glyph in the texture (w, h)
    uint2 glyph_size : TEXCOORD1;

    // The left and top bearings for the glyph (x, y)
    int2 bearings : TEXCOORD2;

    // The grid coordinates (x, y) where x < columns and y < rows
    uint2 grid_pos : TEXCOORD3;

    // The color of the rendered text glyph.
    uint4 color : TEXCOORD4;

    // Which atlas this glyph is in.
    uint atlas : TEXCOORD5;

    // Misc glyph properties.
    uint glyph_bools : TEXCOORD6;

    uint vertex_id : SV_VertexID;
};

struct VSOut
{
    float4 position : SV_Position;
    nointerpolation uint atlas : TEXCOORD0;
    nointerpolation float4 color : TEXCOORD1;
    nointerpolation float4 bg_color : TEXCOORD2;
    float2 tex_coord : TEXCOORD3;
};

StructuredBuffer<uint> bg_colors : register(t9);

// Values `atlas` can take.
static const uint ATLAS_GRAYSCALE = 0u;
static const uint ATLAS_COLOR = 1u;

// Masks for the `glyph_bools` attribute
static const uint NO_MIN_CONTRAST = 1u;
static const uint IS_CURSOR_GLYPH = 2u;

VSOut main(VSIn input)
{
    uint2 grid_size = unpack2u16(grid_size_packed_2u16);
    uint2 cursor_pos = unpack2u16(cursor_pos_packed_2u16);
    bool cursor_wide = (bools & CURSOR_WIDE) != 0;
    bool use_linear_blending = (bools & USE_LINEAR_BLENDING) != 0;

    // Convert the grid x, y into world space x, y by accounting for cell size
    float2 cell_pos = cell_size * float2(input.grid_pos);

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

    VSOut out_data;
    out_data.atlas = input.atlas;

    //              === Grid Cell ===
    //      +X
    // 0,0--...->
    //   |
    //   . offset.x = bearings.x
    // +Y.               .|.
    //   .               | |
    //   |   cell_pos -> +-------+   _.
    //   v             ._|       |_. _|- offset.y = cell_size.y - bearings.y
    //                 | | .###. | |
    //                 | | #...# | |
    //   glyph_size.y -+ | ##### | |
    //                 | | #.... | +- bearings.y
    //                 |_| .#### | |
    //                   |       |_|
    //                   +-------+
    //                     |_._|
    //                       |
    //                  glyph_size.x
    //
    // In order to get the top left of the glyph, we compute an offset based on
    // the bearings. The Y bearing is the distance from the bottom of the cell
    // to the top of the glyph, so we subtract it from the cell height to get
    // the y offset. The X bearing is the distance from the left of the cell
    // to the left of the glyph, so it works as the x offset directly.

    float2 size = float2(input.glyph_size);
    float2 offset = float2(input.bearings);

    offset.y = cell_size.y - offset.y;

    // Calculate the final position of the cell which uses our glyph size
    // and glyph offset to create the correct bounding box for the glyph.
    cell_pos = cell_pos + size * corner + offset;
    out_data.position = mul(projection_matrix, float4(cell_pos.x, cell_pos.y, 0.0f, 1.0f));

    // Calculate the texture coordinate in pixels. This is NOT normalized
    // (between 0.0 and 1.0), and does not need to be, since the texture is
    // read with integer coordinates.
    out_data.tex_coord = float2(input.glyph_pos) + float2(input.glyph_size) * corner;

    // Get our color. We always fetch a linearized version to
    // make it easier to handle minimum contrast calculations.
    out_data.color = load_color(input.color, true);
    // Get the BG color
    out_data.bg_color = load_color(
        unpack4u8(bg_colors[input.grid_pos.y * grid_size.x + input.grid_pos.x]),
        true);
    // Blend it with the global bg color
    float4 global_bg = load_color(
        unpack4u8(bg_color_packed_4u8),
        true);
    out_data.bg_color += global_bg * float4(1.0f - out_data.bg_color.a, 1.0f - out_data.bg_color.a, 1.0f - out_data.bg_color.a, 1.0f - out_data.bg_color.a);

    // If we have a minimum contrast, we need to check if we need to
    // change the color of the text to ensure it has enough contrast
    // with the background.
    if (min_contrast > 1.0f && (input.glyph_bools & NO_MIN_CONTRAST) == 0) {
        // Ensure our minimum contrast
        out_data.color = contrasted_color(min_contrast, out_data.color, out_data.bg_color);
    }

    // Check if current position is under cursor (including wide cursor)
    bool is_cursor_pos = ((input.grid_pos.x == cursor_pos.x) || (cursor_wide && (input.grid_pos.x == (cursor_pos.x + 1)))) && (input.grid_pos.y == cursor_pos.y);

    // If this cell is the cursor cell, but we're not processing
    // the cursor glyph itself, then we need to change the color.
    if ((input.glyph_bools & IS_CURSOR_GLYPH) == 0 && is_cursor_pos) {
        out_data.color = load_color(unpack4u8(cursor_color_packed_4u8), use_linear_blending);
    }

    return out_data;
}
