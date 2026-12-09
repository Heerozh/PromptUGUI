#ifndef PUGUI_UI_CLIP_INCLUDED
#define PUGUI_UI_CLIP_INCLUDED

// RectMask2D clipping the way the running engine's UI/Default does it (the canvas shader-graph passes
// spell the same lines): a coverage ramp at the clip rect's edge, and RectMask2D.softness, which the
// canvas renderer hands to every material as _UIMaskSoftnessX / _UIMaskSoftnessY. An edge that differs
// from UI/Default's shows as a 1px seam where a picture and a plain Image meet the same mask edge.
//
// Unity has drawn two edges. From 2020.1 the ramp lay inside the clip rect: no coverage at the edge, full
// coverage half the softness plus one pixel in, so with no softness the last pixel inside faded. The fix
// for UUM-150815 (6000.3.27f1, 6000.6.7f1, 6000.7.0b5, 7000.0.0a7) moved the ramp out by half a pixel, so
// the edge itself is half covered, and with no softness cuts at the pixel centre: a pixel centred exactly
// on the edge stays at the left / bottom edge and goes at the right / top one. _PuguiClipHalfPixelBias
// says which edge this engine draws (1 = the fixed one); ClipEdgeBias publishes it from the C# side,
// because a shader cannot tell 6000.7.0b4 from b5. Left unset it reads 0, the older edge.
//
// Vertex stage: OUT.mask = PuguiClipMask(v.vertex.xy, OUT.vertex, _ClipRect);
// Fragment stage, under UNITY_UI_CLIP_RECT: col.a *= PuguiClipCoverage(IN.mask, _ClipRect);

float _UIMaskSoftnessX;
float _UIMaskSoftnessY;
float _PuguiClipHalfPixelBias;

// xy = the vertex against the clip rect's centre (doubled), zw = the ramp's slope, 1 / (softness + 4 *
// pixelSize), pixelSize being UI/Default's half pixel; both in canvas units.
float4 PuguiClipMask(float2 canvasXY, float4 positionCS, float4 clipRect)
{
    float2 pixelSize = positionCS.w;
    pixelSize /= abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));
    float4 r = clamp(clipRect, -2e10, 2e10);
    return float4(canvasXY * 2 - r.xy - r.zw,
                  0.25 / (0.25 * float2(_UIMaskSoftnessX, _UIMaskSoftnessY) + abs(pixelSize.xy)));
}

// How much of this fragment the clip rect keeps, 0..1.
half PuguiClipCoverage(float4 mask, float4 clipRect)
{
    float2 softness = float2(_UIMaskSoftnessX, _UIMaskSoftnessY);
    float2 halfPixelBias = _PuguiClipHalfPixelBias * (0.5 - 0.5 * softness * mask.zw);
    half2 m = saturate((clipRect.zw - clipRect.xy - abs(mask.xy)) * mask.zw + halfPixelBias);
    half2 hardThreshold = 0.5 + 1e-3 * step(0, mask.xy);
    m = lerp(m, step(hardThreshold, m), _PuguiClipHalfPixelBias * step(softness, 0));
    return m.x * m.y;
}

#endif
