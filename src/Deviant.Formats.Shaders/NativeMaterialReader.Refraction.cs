using Deviant.Assets;

namespace Deviant.Formats.Shaders;

public sealed partial class NativeMaterialReader
{
    private static bool IsRatioWriter(List<Token> module, List<Token> main, string result, bool discard,
        Dictionary<string, Value> values)
    {
        if (!discard || Function(module, "ExportPixel") is not { } export ||
            Concat(export) != "out_color0=vec4(1.0);" || !HasOrderedDepthTest(values)) return false;
        var code = Concat(main);
        return code.Contains($"floatfAlphaTestValue={result}.alphaTestValue;", StringComparison.Ordinal) &&
            code.EndsWith($"if({result}.transparency<fAlphaTestValue){{discard;}}ExportPixel();}}", StringComparison.Ordinal);
    }

    private static bool HasOrderedDepthTest(Dictionary<string, Value> values) =>
        FindOutput(values, "alphaTestValue").Numbers is [0f] &&
        ToNode(FindOutput(values, "transparency")) is
        {
            Operation: MaterialExpressionOperation.Subtract,
            Arguments: [
                { Operation: MaterialExpressionOperation.Multiply, Arguments: [
                    { Constants: [var scale] },
                    { Operation: MaterialExpressionOperation.Divide, Arguments: [
                        { Input: MaterialInput.SceneViewDepth }, { Constants: [var normalization] }] }] },
                { Input: MaterialInput.ViewDepth }]
        } && scale == normalization && scale > 0;

    // Recognize the complete screen-space operation, including which coordinate
    // feeds each sampler. The displacement itself is ordinary typed graph data.
    private static bool TryRefraction(List<Token> module, List<Token> main, List<Token> body,
        Dictionary<string, Value> values, string result, bool discard, out Value color)
    {
        color = Value.Unknown;
        int marker = body.FindIndex(t => t.Text.EndsWith("_OFFSETRESCALE", StringComparison.Ordinal));
        if (marker < 2 || !HasBindlessPassTextureArray(module) ||
            MutatesHypershadeResult(main, result) ||
            Function(module, "ExportPixel") is not { } export ||
            Concat(export) != "out_color0=uint(HDRToRGBE(fColor));out_color1.r=0.0;" ||
            Function(module, "computeAvgLuminanceFromEV100") is not { } ev || Concat(ev) != "returnpow(2.0,fEV100-3.0);" ||
            Function(module, "GetEmissiveIntensity") is not { } intensity ||
            !Concat(intensity).EndsWith("floatv0;v0=3.000000;MaterialAttributes.intensity=v0;returncomputeAvgLuminanceFromEV100(MaterialAttributes.intensity);", StringComparison.Ordinal) ||
            FindOutput(values, "intensity") is not { Kind: ValueKind.Constant, Numbers: [3f] }) return false;

        var tail = (discard ? $"if({result}.transparency<{result}.alphaTestValue){{discard;}}" : "") +
            $"floathEmissiveIntensity=g_P._fEmissive*g_P._fLocalSceneExposure*computeAvgLuminanceFromEV100({result}.intensity);" +
            $"vec3vfColor={result}.color*hEmissiveIntensity;ExportPixel(vfColor,{result}.transparency,gl_FragCoord.xy);}}";
        if (!Concat(main).EndsWith(tail, StringComparison.Ordinal) ||
            main.Count(t => t.Text == "discard") != (discard ? 1 : 0)) return false;

        string sample = body[marker].Text[..^"_OFFSETRESCALE".Length];
        int start = body.FindLastIndex(marker, t => t.Text == "{");
        int end = body.FindIndex(marker, t => t.Text == "}");
        if (start < 0 || start + 16 >= marker || end <= marker || end + 1 >= body.Count ||
            body.Any(t => t.Text is "if" or "for" or "while" or "switch" or "?")) return false;
        string vector = body[start + 1].Text;
        string scale = body[start + 15].Text;
        string output = body[end + 1].Text;
        if (!IsIdentifier(sample) || !IsIdentifier(vector) || !IsIdentifier(output) || !IsIdentifier(scale)) return false;
        const string size = "g_P._EyeData._vFrameBufferViewportSize.xy";
        const string factor = "g_P._EyeData._vFrameBufferScale.xy";
        string pattern =
            $"{vector}.xy=({vector}.xy*2.0-1.0)*{scale};" +
            $"vec2{sample}_UV=(Surface.fFragCoord.xy/{size});" +
            $"vec2{sample}_OFFSETRESCALE=({factor}*{size}/vec2(g_P._uNeoScaleY,g_P._uNeoScaleY));" +
            $"vec2{sample}_UVOFFSET=(-{vector}).xy*{factor}*vec2({sample}_OFFSETRESCALE.y/{sample}_OFFSETRESCALE.x,1.0);" +
            $"float{sample}_RATIO=texture(sampler2D(g_rb2DPassTextures[2+glslHack].rHandle.xy),{sample}_UV+{sample}_UVOFFSET).r;" +
            $"{sample}=texture(sampler2D(g_rb2DPassTextures[1+glslHack].rHandle.xy),{sample}_UV+{sample}_UVOFFSET*{sample}_RATIO);" +
            $"{sample}*=1.0/(GetEmissiveIntensity(Surface,SurfaceForHypershade,MaterialInstance,Material,g_P,RenderableObject)*g_P._fLocalSceneExposure);";
        if (Concat(body.Skip(start + 1).Take(end - start - 1)) != pattern ||
            !Concat(body.Skip(end + 1)).StartsWith($"{output}.rgb={sample}.rgb;MaterialAttributes.color={output};", StringComparison.Ordinal) ||
            body.Count(t => t.Text == "color") != 1 ||
            body.Count(t => t.Text == "g_rb2DPassTextures") != (discard ? 3 : 2)) return false;

        var offset = ToNode(ReadValue(vector + ".xy", values));
        if (offset?.ValueType != MaterialValueType.Vector2) return false;
        var arguments = new List<MaterialExpression> { offset };
        if (discard)
        {
            var delta = ToNode(FindOutput(values, "transparency"));
            if (delta is null || !HasOrderedDepthTest(values)) return false;
            arguments.Add(delta);
        }
        color = ExpressionValue(new(MaterialExpressionOperation.SceneRefraction, MaterialValueType.Vector3, arguments));
        return true;
    }
}
