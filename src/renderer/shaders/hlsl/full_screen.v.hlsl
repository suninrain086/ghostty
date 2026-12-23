struct VSIn
{
    uint vertex_id : SV_VertexID;
};

float4 main(VSIn input) : SV_Position
{
    float4 position;
    position.x = (input.vertex_id == 2) ? 3.0f : -1.0f;
    position.y = (input.vertex_id == 0) ? -3.0f : 1.0f;
    // No depth testing, so any depth inside the clip volume works.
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

    return position;
}
