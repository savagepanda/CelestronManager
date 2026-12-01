// Night-vision display filter: turns everything into dim red so the screen does not ruin dark adaptation.
// Compile (Windows SDK): fxc /nologo /T ps_2_0 /E main /Fo NightVision.ps NightVision.fx
sampler2D input : register(s0);
float brightness : register(c0);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv); // premultiplied alpha
    float luma = dot(c.rgb, float3(0.299, 0.587, 0.114));
    float peak = max(c.r, max(c.g, c.b));
    // Use the brightest channel too, so blue/green accents stay visible once they are made red.
    float v = saturate(max(luma, peak * 0.8)) * brightness;
    return float4(v, 0, 0, c.a);
}
