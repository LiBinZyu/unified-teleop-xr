#ifndef RECORD3D_DEPTH_GRID
#define RECORD3D_DEPTH_GRID

float DepthCellCenter(int cell, int extent, int stride, bool flipped)
{
    if (flipped) cell = (extent + stride - 1) / stride - 1 - cell;
    float first = cell * stride;
    float center = 0.5 * (first + min(first + stride, extent) - 1);
    return flipped ? extent - 1 - center : center;
}

#endif
