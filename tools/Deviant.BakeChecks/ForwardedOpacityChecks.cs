using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Deviant.Formats.Shaders;

internal static class ForwardedOpacityChecks
{
    private const string Shader = """
        layout(location = 0) out vec4 pixel;
        layout(location = 3) in vec4 tint;
        struct Attributes { float transparency; float roughness; };
        struct Geometry { vec4 fVertexColor; };
        Geometry ReadSurface() {
            Geometry Surface;
            Surface.fVertexColor = tint;
            return Surface;
        }
        Attributes ComputeHypershade(Geometry Surface) {
            Attributes result;
            result.transparency = Surface.fVertexColor.a;
            return result;
        }
        void Adjust(inout Attributes arg) { arg.roughness = 0.15; }
        Attributes Filter(Attributes arg) {
            arg.roughness = max(arg.roughness, 0.01);
            return arg;
        }
        void Write(vec3 color, float coverage) {
            pixel.rgb = color;
            pixel.a = clamp(coverage, 0.0, 1.0);
        }
        void main() {
            Geometry surface = ReadSurface();
            Attributes data = ComputeHypershade(surface);
            Adjust(data);
            data = Filter(data);
            data.roughness = 0.3;
            float alpha = data.transparency;
            Write(vec3(1.0), alpha);
        }
        """;

    internal static void Run()
    {
        void Check(string from, string to, bool supported = false)
        {
            string text = Shader.Replace(from, to, StringComparison.Ordinal);
            if (!Shader.Contains(from, StringComparison.Ordinal)) throw new InvalidDataException("Unused mutation.");
            var graph = Parse(text);
            if (supported && (graph.Opacity is not { Operation: MaterialExpressionOperation.Swizzle,
                    Components: "a" or "w", Arguments: [{ Input: MaterialInput.VertexColor }] } || graph.AlphaCutoff is not null))
                throw new InvalidDataException("Expected forwarded vertex alpha. " + string.Join(", ", graph.Diagnostics));
            if (!supported && graph.Opacity is not null)
                throw new InvalidDataException($"Incorrectly accepted changed alpha in {to}.");
        }
        Check("0.15", "0.25", true);
        Check("arg.roughness = 0.15", "arg.transparency = 0.15");
        Check("arg.roughness = 0.15", "arg = replacement");
        Check("inout Attributes", "out Attributes");
        Check("return arg;", "return other;");
        Check("data = Filter(data)", "data = Filter(other)");
        Check("data.roughness = 0.3", "data.transparency *= 0.3");
        Check("data.roughness = 0.3", "Unknown(data)");
        Check("data.transparency;", "data.transparency * 0.5;");
        Check("Write(vec3(1.0)", "Change(alpha); Write(vec3(1.0)");
        Check("Write(vec3(1.0)", "if (enabled) Write(vec3(1.0)");
        Check("pixel.rgb = color;", "pixel.a = 1.0;");
        Check("clamp(coverage,", "clamp(1.0 - coverage,");
        Check("Surface.fVertexColor = tint;", "Surface.fVertexColor = tint.bgra;");
        Check("location = 3", "location = 4");
        Check("arg.roughness = max", "arg.transparency = max");
        Check("arg.roughness = max", "if (enabled) return other; arg.roughness = max");
        Check("arg.roughness = max", "Touch(arg); arg.roughness = max");
        Check("void Adjust(", "void Adjust(inout Attributes other) { other.transparency = 0.0; } void Adjust(");
        Check("void Adjust(", "void Adjust(float other) {} void Adjust(", true);
        Check("arg.roughness = 0.15", "pixel.a = 1.0");
        Check("arg.roughness = 0.15", "Touch(pixel)");
        Console.WriteLine("Forwarded vertex alpha and changed shader checks passed.");
    }

    private static MaterialSurfaceGraph Parse(string text)
    {
        var id = new ResourceIdentity("generated", 1);
        var revision = new SourceRevision(id.IndexContentId, "fixture");
        var bytes = Encoding.UTF8.GetBytes(text);
        var payload = new byte[99]; // Empty slot, program and constant tables.
        payload[0] = 3;
        "COM_CONT"u8.CopyTo(payload.AsSpan(4));
        payload[12] = 6;
        "LOADCONT"u8.CopyTo(payload.AsSpan(20));
        payload[28] = 2;
        "SHADCUST"u8.CopyTo(payload.AsSpan(32));
        payload[40] = 91;
        var origin = new DecodedExtent(id, 0, 0);
        var frame = new NativeObjectFrame(id, 0, 2133, 1, origin, new(id, 0, 52), new(id, 52, payload.Length),
            new byte[52], payload, 1, 1, 0, 3);
        var extent = new SourceExtent("generated", 0, bytes.Length);
        var shader = new StoredGlslSource(id, revision, 0, text, bytes, ReadOnlyMemory<byte>.Empty,
            Convert.ToHexString(SHA256.HashData(bytes)), "", extent, [extent], new(id, 0, bytes.Length), origin, [], true);
        var result = new NativeMaterialReader().Parse(frame, revision, new(id, revision, [shader], [], [extent], []));
        return result.Value?.SurfaceGraph ?? throw new InvalidDataException(string.Join(", ", result.Diagnostics));
    }
}
