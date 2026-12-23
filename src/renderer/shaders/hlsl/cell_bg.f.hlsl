#include "common.hlsl"

// The background color of every cell, one packed RGBA8 per cell.
StructuredBuffer<uint> bg_cells : register(t9);

struct PSIn
{
    // Pixel center coordinates, origin at the top left.
    float4 frag_coord : SV_Position;
};

float4 cell_bg(float2 frag_coord)
{
    uint2 grid_size = unpack2u16(grid_size_packed_2u16);
    int2 grid_pos = int2(floor((frag_coord - grid_padding.wx) / cell_size));
    bool use_linear_blending = (bools & USE_LINEAR_BLENDING) != 0;

    float4 bg = float4(0.0f, 0.0f, 0.0f, 0.0f);

    // Clamp x position, extends edge bg colors in to padding on sides.
    if (grid_pos.x < 0) {
        if ((padding_extend & EXTEND_LEFT) != 0) {
            grid_pos.x = 0;
        } else {
            return bg;
        }
    } else if (grid_pos.x > int(grid_size.x) - 1) {
        if ((padding_extend & EXTEND_RIGHT) != 0) {
            grid_pos.x = int(grid_size.x) - 1;
        } else {
            return bg;
        }
    }

    // Clamp y position if we should extend, otherwise discard if out of bounds.
    if (grid_pos.y < 0) {
        if ((padding_extend & EXTEND_UP) != 0) {
            grid_pos.y = 0;
        } else {
            return bg;
        }
    } else if (grid_pos.y > int(grid_size.y) - 1) {
        if ((padding_extend & EXTEND_DOWN) != 0) {
            grid_pos.y = int(grid_size.y) - 1;
        } else {
            return bg;
        }
    }

    // Load the color for the cell.
    return load_color(
        unpack4u8(bg_cells[grid_pos.y * grid_size.x + grid_pos.x]),
        use_linear_blending);
}

float4 main(PSIn input) : SV_Target
{
    return cell_bg(input.frag_coord.xy);
}
