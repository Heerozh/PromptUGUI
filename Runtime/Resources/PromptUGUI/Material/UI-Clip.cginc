#ifndef PUGUI_UI_CLIP_INCLUDED
#define PUGUI_UI_CLIP_INCLUDED

// RectMask2D clipping the way the running engine's UI/Default does it (the canvas shader-graph passes
// spell the same lines): a coverage ramp at the clip rect's edge, and the mask's softness, which the
// canvas renderer hands to every material. An edge that differs from UI/Default's shows as a 1px seam
// where a picture and a plain Image meet the same mask edge.
//
// Unity has drawn two edges. From 2020.1 the ramp lay inside the clip rect: no coverage at the edge, full
// coverage half the softness plus one pixel in, so with no softness the last pixel inside faded. The fix
// for UUM-150815 (6000.3.27f1, 6000.6.7f1, 6000.7.0b5, 7000.0.0a7) moved the ramp out by half a pixel, so
// the edge itself is half covered, and with no softness cuts at the pixel centre: a pixel centred exactly
// on the edge stays at the left / bottom edge and goes at the right / top one. _PuguiClipHalfPixelBias
// says which edge this engine draws (1 = the fixed one); ClipEdgeBias publishes it from the C# side,
// because a shader cannot tell 6000.7.0b4 from b5. Left unset it reads 0, the older edge.
//
// The softness comes per axis, _UIMaskSoftnessX / _UIMaskSoftnessY, up to Unity 7, which gives each side
// of a mask its own (RectMask2D.edgeSoftness) and hands the four over as _UIMaskSoftness: left, bottom,
// right, top. The per-axis pair is still set there, to the wider side of each axis, so a mask soft on one
// side only would fade the other as well. Unity 7's UI/Default clips through UnityUI.cginc's
// UnityGet2DSoftClipping, the fixed edge worked out side by side; once _UIMaskSoftness holds a softness the
// library does the same, with that function's vertex data: the canvas position and the pixel size. Older
// engines never set it, and with no softness at all both ways cut the same edge.
//
// Vertex stage: OUT.mask = PuguiClipMask(v.vertex.xy, OUT.vertex, _ClipRect);
// Fragment stage, under UNITY_UI_CLIP_RECT: col.a *= PuguiClipCoverage(IN.mask, _ClipRect);

float _UIMaskSoftnessX;
float _UIMaskSoftnessY;
float4 _UIMaskSoftness;
float _PuguiClipHalfPixelBias;

// Whether the engine has handed over a softness per side (Unity 7).
bool PuguiClipBySide()
{
    return any(_UIMaskSoftness > 0);
}

// By axis: xy = the vertex against the clip rect's centre (doubled), zw = the ramp's slope, 1 / (softness +
// 4 * pixelSize), pixelSize being UI/Default's half pixel. By side: xy = the vertex, zw = pixelSize. All in
// canvas units.
float4 PuguiClipMask(float2 canvasXY, float4 positionCS, float4 clipRect)
{
    float2 pixelSize = positionCS.w;
    pixelSize /= abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));
    if (PuguiClipBySide())
        return float4(canvasXY, abs(pixelSize.xy));
    float4 r = clamp(clipRect, -2e10, 2e10);
    return float4(canvasXY * 2 - r.xy - r.zw,
                  0.25 / (0.25 * float2(_UIMaskSoftnessX, _UIMaskSoftnessY) + abs(pixelSize.xy)));
}

// How much of this fragment the clip rect keeps, 0..1.
half PuguiClipCoverage(float4 mask, float4 clipRect)
{
    if (PuguiClipBySide())
    {
        // UnityGet2DSoftClipping, spelled out because an older engine's UnityUI.cginc does not have it. A
        // soft side ramps from half a pixel outside it to half its softness plus half a pixel inside; a side
        // without softness cuts at the pixel centre, keeping a centre on the left / bottom side and dropping
        // one on the right / top side. Dropping it takes the same allowance for rounding as the path below,
        // since the interpolated position can come out a hair inside. Unity 7's UI/Default has no such
        // allowance, so there a plain Image keeps or drops that one pixel by its rounding; the library always
        // drops it, and can differ from a plain Image by that pixel.
        float4 r = clamp(clipRect, -2e10, 2e10);
        float4 distance = float4(mask.xy - r.xy, r.zw - mask.xy);
        float4 pixelSize = mask.zwzw;
        half4 soft = saturate((distance + pixelSize) / (0.5 * _UIMaskSoftness + 2 * pixelSize));
        half4 hard = half4((half2)(distance.xy >= 0), (half2)(distance.zw >= 2e-3 * pixelSize.zw));
        half4 side = lerp(hard, soft, (half4)(_UIMaskSoftness > 0));
        return min(side.x, side.z) * min(side.y, side.w);
    }
    float2 softness = float2(_UIMaskSoftnessX, _UIMaskSoftnessY);
    float2 halfPixelBias = _PuguiClipHalfPixelBias * (0.5 - 0.5 * softness * mask.zw);
    half2 m = saturate((clipRect.zw - clipRect.xy - abs(mask.xy)) * mask.zw + halfPixelBias);
    half2 hardThreshold = 0.5 + 1e-3 * step(0, mask.xy);
    m = lerp(m, step(hardThreshold, m), _PuguiClipHalfPixelBias * step(softness, 0));
    return m.x * m.y;
}

#endif
