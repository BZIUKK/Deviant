Texture2D<float> surfaceSceneDepth : register(t63);

float main(PSInput input) : SV_Target
{
    if (input.c2.a > 0.5) discard;
    float projected = surfaceSceneDepth.Load(int3(int2(input.p.xy), 0));
    float sceneDepth = mProjection._43 / (projected + mProjection._33);
    if (sceneDepth - (-input.sp.z) < 0.0) discard;
    return 1.0;
}
