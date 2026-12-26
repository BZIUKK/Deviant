// The viewport contains display-encoded color. Convert the sampled snapshot
// back to linear before the shared unlit output transfer.
Texture2D<float4> sceneSnapshot : register(t61);
Texture2D<float> refractionMask : register(t62);
SamplerState sceneClamp : register(s14);
SamplerState ratioMirror : register(s15);

float3 ReadRefractedColor(float2 pixel, float2 displacement)
{
    uint width, height;
    sceneSnapshot.GetDimensions(width, height);
    float2 uv = pixel / float2(width, height);
    float2 offset = -displacement * float2((float)height / width, 1.0);
    float ratio = refractionMask.SampleLevel(ratioMirror, uv + offset, 0);
    float3 c = sceneSnapshot.SampleLevel(sceneClamp, uv + offset * ratio, 0).rgb;
    return lerp(c / 12.92, pow((c + 0.055) / 1.055, 2.4), step(0.04045, c));
}
