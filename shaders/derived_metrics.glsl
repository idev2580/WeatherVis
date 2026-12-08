#[compute]
#version 450

// Derived values for one block of grids (A-21). Mirrors the CPU reference
// (Core/DerivedMetrics.cs, Core/DerivedCompute.cs):
//   input  [grids, members, h, w]   truth [grids, h, w]   output [grids, h, w]
// Each invocation computes a 4x4 pixel block; an 8x8 workgroup covers 32x32
// pixels; gl_GlobalInvocationID.z is the grid index. NaN in any input of a
// pixel makes it NaN (missing = gray).

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) restrict readonly buffer InputBuf { float v[]; } src;
layout(set = 0, binding = 1, std430) restrict readonly buffer TruthBuf { float v[]; } truth;
layout(set = 0, binding = 2, std430) restrict writeonly buffer OutputBuf { float v[]; } dst;

layout(push_constant, std430) uniform Params {
    uint h;
    uint w;
    uint members;
    uint grids;
    uint kind;   // DerivedKind: 1 squared_error, 2 mean, 3 variance, 4 crps
    uint pad0;
    uint pad1;
    uint pad2;
} p;

const uint KIND_SQUARED_ERROR = 1u;
const uint KIND_MEAN = 2u;
const uint KIND_VARIANCE = 3u;
const uint KIND_CRPS = 4u;

float nan_value() { return uintBitsToFloat(0x7fc00000u); }

float member(uint base, uint k, uint grid) { return src.v[base + k * grid]; }

float compute_pixel(uint g, uint cell) {
    uint grid = p.h * p.w;
    uint base = g * p.members * grid + cell;
    uint m = p.members;

    for (uint k = 0u; k < m; k++)
        if (isnan(member(base, k, grid))) return nan_value();

    if (p.kind == KIND_SQUARED_ERROR) {
        float y = truth.v[g * grid + cell];
        if (isnan(y)) return nan_value();
        float d = member(base, 0u, grid) - y;
        return d * d;
    }

    float sum = 0.0;
    for (uint k = 0u; k < m; k++) sum += member(base, k, grid);
    float mean = sum / float(m);
    if (p.kind == KIND_MEAN) return mean;

    if (p.kind == KIND_VARIANCE) {
        float s = 0.0;
        for (uint k = 0u; k < m; k++) {
            float d = member(base, k, grid) - mean;
            s += d * d;
        }
        return s / float(m);
    }

    if (p.kind == KIND_CRPS) {
        // Empirical CRPS: mean|x_i - y| - 0.5 * mean|x_i - x_j|.
        float y = truth.v[g * grid + cell];
        if (isnan(y)) return nan_value();
        float t1 = 0.0;
        float t2 = 0.0;
        for (uint i = 0u; i < m; i++) {
            float xi = member(base, i, grid);
            t1 += abs(xi - y);
            for (uint j = i + 1u; j < m; j++)
                t2 += abs(xi - member(base, j, grid));
        }
        // sum over i<j counts each pair once: 0.5 * (2 * t2) / m^2.
        return t1 / float(m) - t2 / (float(m) * float(m));
    }
    return nan_value();
}

void main() {
    uint g = gl_GlobalInvocationID.z;
    if (g >= p.grids) return;
    uint x0 = gl_GlobalInvocationID.x * 4u;
    uint y0 = gl_GlobalInvocationID.y * 4u;
    uint grid = p.h * p.w;
    for (uint dy = 0u; dy < 4u; dy++) {
        uint row = y0 + dy;
        if (row >= p.h) break;
        for (uint dx = 0u; dx < 4u; dx++) {
            uint col = x0 + dx;
            if (col >= p.w) break;
            uint cell = row * p.w + col;
            dst.v[g * grid + cell] = compute_pixel(g, cell);
        }
    }
}
