// A blur of any small amount, for SoftFocusEffect.cs. Compiled to SoftFocus.ps by
// scripts/Build-Shader.py. Shader model 2, which WPF can also run without a graphics card.

sampler2D Picture : register(s0);

// One pixel of the screen in the picture: to the right in xy, down in zw.
float4 Pixel : register(c0);

// How far apart the samples are, in pixels.
float Distance : register(c1);

// The share of each neighbor in a row: 0 leaves the picture as it is, a third is the most.
float Share : register(c2);

float4 main(float2 at : TEXCOORD0) : COLOR
{
    float2 x = Pixel.xy * Distance;
    float2 y = Pixel.zw * Distance;
    float middle = 1 - 2 * Share;

    float4 corners = tex2D(Picture, at - x - y) + tex2D(Picture, at + x - y)
        + tex2D(Picture, at - x + y) + tex2D(Picture, at + x + y);
    float4 sides = tex2D(Picture, at - x) + tex2D(Picture, at + x)
        + tex2D(Picture, at - y) + tex2D(Picture, at + y);
    return corners * Share * Share + sides * Share * middle + tex2D(Picture, at) * middle * middle;
}
