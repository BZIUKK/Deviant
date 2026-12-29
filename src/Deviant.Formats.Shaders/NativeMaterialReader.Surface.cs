using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Deviant.Formats.Textures;

namespace Deviant.Formats.Shaders;

public sealed partial class NativeMaterialReader
{
    private static Value ExpressionValue(MaterialExpression expression) => new(ValueKind.Expression, Node: expression);
    private static MaterialExpression ConstantNode(params float[] values) =>
        new(MaterialExpressionOperation.Constant, (MaterialValueType)values.Length, [], Constants: values);
    private static Value InputValue(MaterialInput input) => ExpressionValue(new(MaterialExpressionOperation.Input,
        input is MaterialInput.Uv0 or MaterialInput.Uv1 or MaterialInput.Uv2 or MaterialInput.Uv3 ? MaterialValueType.Vector2 :
        input == MaterialInput.VertexColor ? MaterialValueType.Vector4 : input is MaterialInput.ViewDepth or MaterialInput.SceneViewDepth ? MaterialValueType.Scalar : MaterialValueType.Vector3,
        [], Input: input));
    private static MaterialExpression? ToNode(Value value)
    {
        if (value.Node is not null) return value.Node;
        if (value.Kind == ValueKind.Lanes)
        {
            var lanes = value.Lanes!.Select(ToNode).ToArray();
            return lanes.Any(lane => lane?.ValueType != MaterialValueType.Scalar) ? null :
                new(MaterialExpressionOperation.Construct, (MaterialValueType)lanes.Length, lanes.Select(lane => lane!).ToArray());
        }
        if (value.Kind == ValueKind.Constant) return ConstantNode(value.Numbers!);
        if (value.Kind == ValueKind.ViewNormal)
            return Binary("*", InputValue(MaterialInput.ViewNormal), new(ValueKind.Constant, [value.Numbers?[0] ?? 1])).Node;
        if (value.Kind != ValueKind.Coordinates) return null;
        var node = InputValue((MaterialInput)((int)MaterialInput.Uv0 + value.UvSet)).Node!;
        if (value.Scale != Vector2.One) node = new(MaterialExpressionOperation.Multiply, MaterialValueType.Vector2, [node, ConstantNode(value.Scale.X, value.Scale.Y)]);
        if (value.Offset != Vector2.Zero) node = new(MaterialExpressionOperation.Add, MaterialValueType.Vector2, [node, ConstantNode(value.Offset.X, value.Offset.Y)]);
        return node;
    }
    private static Value ConstructValue(int width, IReadOnlyList<Value> arguments)
    {
        if (arguments.Count == 1 && arguments[0].Width == width) return arguments[0];
        if (arguments.Any(value => value.Kind == ValueKind.Lanes))
        {
            var lanes = arguments.SelectMany(value => value.Kind == ValueKind.Lanes ? value.Lanes! :
                Enumerable.Range(0, value.Width).Select(i => ReadLane(value, i))).ToArray();
            if (lanes.Length == 1) lanes = Enumerable.Repeat(lanes[0], width).ToArray();
            return lanes.Length == width ? JoinLanes(lanes) : Value.Unknown;
        }
        if (arguments.All(value => value.Kind == ValueKind.Constant))
        {
            var numbers = arguments.SelectMany(value => value.Numbers!).ToArray();
            if (numbers.Length == 1) numbers = Enumerable.Repeat(numbers[0], width).ToArray();
            return numbers.Length == width ? new(ValueKind.Constant, numbers) : Value.Unknown;
        }
        var nodes = arguments.Select(ToNode).ToArray();
        if (nodes.Any(node => node is null)) return Value.Unknown;
        var total = nodes.Sum(node => (int)node!.ValueType);
        if (total != width && !(arguments.Count == 1 && total == 1)) return Value.Unknown;
        return ExpressionValue(new(MaterialExpressionOperation.Construct, (MaterialValueType)width, nodes.Select(node => node!).ToArray()));
    }
    private static Value ExpressionBinary(string operation, Value left, Value right)
    {
        var a = ToNode(left); var b = ToNode(right);
        if (a is null || b is null) return Value.Unknown;
        var width = Math.Max((int)a.ValueType, (int)b.ValueType);
        if (a.ValueType != b.ValueType && a.ValueType != MaterialValueType.Scalar && b.ValueType != MaterialValueType.Scalar) return Value.Unknown;
        var op = operation switch
        {
            "+" => MaterialExpressionOperation.Add, "-" => MaterialExpressionOperation.Subtract,
            "*" => MaterialExpressionOperation.Multiply, "/" => MaterialExpressionOperation.Divide,
            _ => (MaterialExpressionOperation?)null
        };
        return op.HasValue ? ExpressionValue(new(op.Value, (MaterialValueType)width, [a, b])) : Value.Unknown;
    }
    private static Value MatrixMultiply(Value left, Value right)
    {
        var matrix = left.Kind == ValueKind.Matrix2 ? left : right;
        var vector = left.Kind == ValueKind.Matrix2 ? right : left;
        var m = ToNode(matrix); var v = ToNode(vector);
        if (m is null || v?.ValueType != MaterialValueType.Vector2) return Value.Unknown;
        if (m.Arguments is [{ Constants: [1f] }, { Constants: [0f] }, { Constants: [0f] }, { Constants: [1f] }])
            return vector;
        MaterialExpression Component(MaterialExpression node, int index) =>
            new(MaterialExpressionOperation.Swizzle, MaterialValueType.Scalar, [node], Components: "rgba"[index].ToString());
        MaterialExpression Mul(int mi, int vi) => new(MaterialExpressionOperation.Multiply, MaterialValueType.Scalar, [Component(m, mi), Component(v, vi)]);
        var column = left.Kind == ValueKind.Matrix2;
        var x = new MaterialExpression(MaterialExpressionOperation.Add, MaterialValueType.Scalar, [Mul(0, 0), Mul(column ? 2 : 1, 1)]);
        var y = new MaterialExpression(MaterialExpressionOperation.Add, MaterialValueType.Scalar, [Mul(column ? 1 : 2, 0), Mul(3, 1)]);
        return ExpressionValue(new(MaterialExpressionOperation.Construct, MaterialValueType.Vector2, [x, y]));
    }
    private static Value PureCall(string name, IReadOnlyList<Value> arguments)
    {
        // Keep zero-rotation texture transforms out of the expression budget.
        if (arguments is [{ Kind: ValueKind.Constant, Numbers: [0f] }])
        {
            if (name == "sin") return new(ValueKind.Constant, [0f]);
            if (name == "cos") return new(ValueKind.Constant, [1f]);
        }
        if (name is "mix" or "clamp" or "pow" or "min" or "max" or "abs" or "sin" or "cos" or
            "floor" or "fract" or "step" or "smoothstep" or "saturate" or "sqrt" or "lessThan" or "greaterThanEqual")
        {
            var widths = arguments.Select(value => value.Width != 0 ? value.Width : (int)(ToNode(value)?.ValueType ?? 0)).ToArray();
            if (!ValidCallWidths(name, widths)) return Value.Unknown;
        }
        if (name == "lessThan" && arguments.Count == 2)
            return Binary("-", new(ValueKind.Constant, [1]), PureCall("step", [arguments[1], arguments[0]]));
        if (name == "greaterThanEqual" && arguments.Count == 2)
            return PureCall("step", [arguments[1], arguments[0]]);
        if (arguments.Any(value => value.Kind == ValueKind.Lanes) && name is
            "mix" or "clamp" or "pow" or "min" or "max" or "abs" or "sin" or "cos" or
            "floor" or "fract" or "step" or "smoothstep" or "saturate" or "sqrt" or "lessThan")
        {
            var laneWidth = arguments.Max(value => value.Width);
            if (arguments.Any(value => value.Width != laneWidth && value.Width != 1)) return Value.Unknown;
            return JoinLanes(Enumerable.Range(0, laneWidth).Select(i => PureCall(name,
                arguments.Select(value => ReadLane(value, value.Width == 1 ? 0 : i)).ToArray())).ToArray());
        }
        if (name == "sqrt" && arguments.Count == 1)
            return PureCall("pow", [arguments[0], new(ValueKind.Constant,
                Enumerable.Repeat(.5f, arguments[0].Width != 0 ? arguments[0].Width : (int)ToNode(arguments[0])!.ValueType).ToArray())]);
        if (name == "mat2" && arguments.Count == 4 && arguments.All(value => ToNode(value)?.ValueType == MaterialValueType.Scalar))
            return new(ValueKind.Matrix2, Node: new(MaterialExpressionOperation.Construct, MaterialValueType.Vector4, arguments.Select(value => ToNode(value)!).ToArray()));
        if (name == "normalize" && arguments.Count == 1 && arguments[0].Kind == ValueKind.ViewPosition)
        {
            var sign = arguments[0].Numbers?[0] ?? 1;
            // A dot product is invariant under view rotation, but a reflection's
            // projected XY coordinates are not. Keep both operands in view space.
            return Binary("*", InputValue(MaterialInput.ViewSpaceEyeDirection), new(ValueKind.Constant, [-sign]));
        }
        if (name == "saturate" && arguments.Count == 1) return PureCall("clamp", [arguments[0], new(ValueKind.Constant, [0]), new(ValueKind.Constant, [1])]);
        var operation = name switch
        {
            "mix" => MaterialExpressionOperation.Mix, "clamp" => MaterialExpressionOperation.Clamp,
            "pow" => MaterialExpressionOperation.Pow, "min" => MaterialExpressionOperation.Min, "max" => MaterialExpressionOperation.Max,
            "abs" => MaterialExpressionOperation.Abs, "dot" => MaterialExpressionOperation.Dot, "normalize" => MaterialExpressionOperation.Normalize,
            "sin" => MaterialExpressionOperation.Sin, "cos" => MaterialExpressionOperation.Cos, "floor" => MaterialExpressionOperation.Floor,
            "fract" => MaterialExpressionOperation.Fract, "step" => MaterialExpressionOperation.Step, "smoothstep" => MaterialExpressionOperation.Smoothstep,
            _ => (MaterialExpressionOperation?)null
        };
        if (!operation.HasValue || arguments.Any(value => ToNode(value) is null)) return Value.Unknown;
        var expected = operation.Value is MaterialExpressionOperation.Mix or MaterialExpressionOperation.Clamp or MaterialExpressionOperation.Smoothstep ? 3 :
            operation.Value is MaterialExpressionOperation.Pow or MaterialExpressionOperation.Min or MaterialExpressionOperation.Max or MaterialExpressionOperation.Dot or MaterialExpressionOperation.Step ? 2 : 1;
        if (arguments.Count != expected) return Value.Unknown;
        var nodes = arguments.Select(value => ToNode(value)!).ToArray();
        var width = nodes.Max(node => (int)node.ValueType);
        if (nodes.Any(node => (int)node.ValueType != width && node.ValueType != MaterialValueType.Scalar)) return Value.Unknown;
        if (operation == MaterialExpressionOperation.Dot && (nodes[0].ValueType != nodes[1].ValueType || width == 1)) return Value.Unknown;
        if (operation == MaterialExpressionOperation.Normalize && width == 1) return Value.Unknown;
        return ExpressionValue(new(operation.Value, operation == MaterialExpressionOperation.Dot ? MaterialValueType.Scalar : (MaterialValueType)width, nodes));
    }

    private static bool ValidCallWidths(string name, IReadOnlyList<int> widths)
    {
        if (widths.Any(width => width is < 1 or > 4)) return false;
        return name switch
        {
            "mix" => widths.Count == 3 && widths[0] == widths[1] && (widths[2] == 1 || widths[2] == widths[0]),
            "clamp" => widths.Count == 3 && widths[1] == widths[2] && (widths[1] == 1 || widths[1] == widths[0]),
            "smoothstep" => widths.Count == 3 && widths[0] == widths[1] && (widths[0] == 1 || widths[0] == widths[2]),
            "step" => widths.Count == 2 && (widths[0] == 1 || widths[0] == widths[1]),
            "min" or "max" => widths.Count == 2 && (widths[1] == 1 || widths[0] == widths[1]),
            "pow" => widths.Count == 2 && widths[0] == widths[1],
            "lessThan" or "greaterThanEqual" => widths.Count == 2 && widths[0] > 1 && widths[0] == widths[1],
            _ => widths.Count == 1
        };
    }
    private void SeedScalarFields(List<Token> tokens, NativeShaderProgramLayout layout, Dictionary<string, Value> values,
        float[]? highlightSwitch = null)
    {
        if (!UseSerializedScalarInitialValues || layout.ScalarConstants.Count == 0) return;
        Value Initial(NativeMaterialScalar scalar) => new(ValueKind.Constant,
            highlightSwitch is not null && scalar.Name.StartsWith("CTRL_ON_OFF", StringComparison.Ordinal)
                ? highlightSwitch : [scalar.InitialValue]);
        // The serialized constants follow a 32-byte fixed prefix. Walk the
        // declaration once even for shaders with thousands of scalar fields.
        int start = tokens.FindIndex(item => item.Text == "S_MATERIAL");
        if (start < 1 || start + 1 >= tokens.Count || tokens[start - 1].Text != "struct" ||
            tokens[start + 1].Text != "{") return;
        int offset = 0;
        for (int cursor = start + 2; cursor + 2 < tokens.Count && tokens[cursor].Text != "}"; cursor += 3)
        {
            string type = tokens[cursor].Text;
            int length = type switch { "vec4" => 16, "float" or "uint" => 4, _ => 0 };
            if (length == 0 || length == 16 && offset % 16 != 0 || tokens[cursor + 2].Text != ";") return;
            if (offset >= 32)
            {
                int index = (offset - 32) / 4;
                if (index >= layout.ScalarConstants.Count) return;
                string field = tokens[cursor + 1].Text;
                if (type != "float") return;
                if (field != "c" + index.ToString(CultureInfo.InvariantCulture))
                {
                    // Some programs retain the authored field names. Require
                    // the complete scalar block to match the serialized order.
                    if (index != 0 || !NamedScalarLayoutMatches(tokens, cursor, layout)) return;
                    foreach (var scalar in layout.ScalarConstants)
                        values["Material." + scalar.Name] = Initial(scalar);
                    return;
                }
                values["Material." + field] = Initial(layout.ScalarConstants[index]);
            }
            offset += length;
        }
    }

    private static bool NamedScalarLayoutMatches(List<Token> tokens, int cursor, NativeShaderProgramLayout layout)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scalar in layout.ScalarConstants)
        {
            if (cursor + 2 >= tokens.Count || tokens[cursor].Text != "float" || tokens[cursor + 2].Text != ";" ||
                tokens[cursor + 1].Text != scalar.Name || !IsIdentifier(scalar.Name) || !names.Add(scalar.Name) ||
                !string.IsNullOrEmpty(scalar.Expression)) return false;
            cursor += 3;
        }
        return cursor < tokens.Count && tokens[cursor].Text == "}";
    }

    // Preserve the scalar's identity through constant nodes. A literal one or a
    // neighboring parameter with the same default must never count as the switch.
    private static float[]? HighlightSwitch(IReadOnlyList<NativeMaterialScalar> fields)
    {
        const string prefix = "CTRL_ON_OFF", suffix = "_inAlpha1";
        if (fields.Count is not (3 or 4)) return null;
        var control = fields.FirstOrDefault(f => f.Name.StartsWith(prefix, StringComparison.Ordinal));
        if (control is null || !control.Name.EndsWith(suffix, StringComparison.Ordinal) ||
            control.InitialValue != 1 || fields.Any(f => !string.IsNullOrEmpty(f.Expression))) return null;
        var tail = control.Name[prefix.Length..];
        if (tail.Length < suffix.Length || tail[..^suffix.Length].Any(c => !char.IsAsciiDigit(c))) return null;
        var names = fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        return names.Contains("CTRL_HIGHLIGHT" + tail) && names.Contains("CTRL_DESSAT" + tail) &&
            (fields.Count == 3 || names.Contains("CTRL_LINESIZE" + tail)) ? [control.InitialValue] : null;
    }

    private static bool HasHighlightCoverage(MaterialExpression opacity, float[] control)
    {
        // The switch drives mix(black, white, switch), optionally remapped from
        // zero to a positive gain, multiplied by a projected depth mask.
        static bool Zero(MaterialExpression n) => n.Constants is { Count: > 0 } values && values.All(x => x == 0);
        static bool SwitchMix(MaterialExpression n, float[] value) =>
            n is { Operation: MaterialExpressionOperation.Mix, Arguments: [var off, var on, var alpha] } &&
            Zero(off) && on.Constants is [1, 1, 1] && ReferenceEquals(alpha.Constants, value);
        if (opacity is not { Operation: MaterialExpressionOperation.Swizzle, Components: "r",
            Arguments: [{ Operation: MaterialExpressionOperation.Multiply, Arguments: [var gain, var mask] }] } ||
            mask is not { Operation: MaterialExpressionOperation.Swizzle, Components: "rrr" } ||
            !MaterialExpressionGraph.GetPostOrder(mask).Any(n => n.Input == MaterialInput.SceneViewDepth)) return false;
        if (SwitchMix(gain, control)) return true;
        if (gain is not { Operation: MaterialExpressionOperation.Swizzle, Components: "rrr", Arguments: [var ramp] } ||
            ramp is not { Operation: MaterialExpressionOperation.Mix, Arguments: [{ Constants: [0] }, { Constants: [> 0] }, var weight] } ||
            weight is not { Operation: MaterialExpressionOperation.Clamp, Arguments: [var ratio, { Constants: [0] }, { Constants: [1] }] } ||
            ratio is not { Operation: MaterialExpressionOperation.Divide, Arguments: [var delta, { Constants: [> 0] }] } ||
            delta is not { Operation: MaterialExpressionOperation.Subtract, Arguments: [var channel, { Constants: [0] }] })
            return false;
        return channel is { Operation: MaterialExpressionOperation.Swizzle, Components: "r", Arguments: [var mix] } &&
            SwitchMix(mix, control);
    }

    private static Value JoinLanes(IReadOnlyList<Value> lanes)
    {
        if (lanes.Count is < 1 or > 4) return Value.Unknown;
        if (lanes.Count == 1) return lanes[0];
        if (lanes.All(lane => lane.Kind == ValueKind.Constant && lane.Width == 1))
            return new(ValueKind.Constant, lanes.Select(lane => lane.Numbers![0]).ToArray());
        var nodes = lanes.Select(ToNode).ToArray();
        if (nodes.All(node => node?.ValueType == MaterialValueType.Scalar))
            return ExpressionValue(new(MaterialExpressionOperation.Construct, (MaterialValueType)nodes.Length,
                nodes.Select(node => node!).ToArray()));
        return new(ValueKind.Lanes, Lanes: lanes);
    }

    private static Value ReadLane(Value value, int lane)
    {
        if (value.Kind == ValueKind.Lanes)
            return lane >= 0 && lane < value.Width ? value.Lanes![lane] : Value.Unknown;
        return ReadValue("lane." + "rgba"[lane], new Dictionary<string, Value>(StringComparer.Ordinal) { ["lane"] = value });
    }

    private MaterialSurfaceGraph? ReadSurfaceGraph(IReadOnlyList<(StoredGlslSource Source, List<Token> Tokens)> sources,
        NativeShaderProgramLayout layout, TextureShaderSlotsDocument slots, CancellationToken token, bool hasNormalBinding = false)
    {
        var diagnostics = new List<string>();
        MaterialExpression? color = null, opacity = null, cutoff = null;
        var sawColor = false; var sawOpacity = false; var sawCutoff = false;
        bool? unlit = null;
        bool ratioWriter = false;
        var highlightSwitch = HighlightSwitch(layout.ScalarConstants);
        var conflicting = new HashSet<string>(StringComparer.Ordinal);
        var forwardedSources = new Dictionary<List<Token>, (bool Forwarded, bool Saturated)>();
        bool ForwardsOpacity(List<Token> source, List<Token> main, string result)
        {
            if (!forwardedSources.TryGetValue(source, out var forwarded))
                {
                var accepted = ForwardsPixelOpacity(source, main, result, token, out var saturated);
                forwardedSources[source] = forwarded = (accepted, accepted && saturated);
            }
            return forwarded.Forwarded;
        }

        var preferPixelCoverage = sources.Any(source =>
        {
            token.ThrowIfCancellationRequested();
            var main = Function(source.Tokens, "main");
            if (main is null) return false;
            foreach (var producer in new[] { "ComputeHypershade", "ComputeTransparencyHypershade" })
                if (HypershadeResultVariable(main, producer) is { } result &&
                    (DirectPixelAlphaConsumer(source.Tokens, main, result, producer) ||
                     producer == "ComputeHypershade" && ForwardsOpacity(source.Tokens, main, result) ||
                     ZeroAlphaConditionConsumesCoverage(source.Tokens, main, result, producer))) return true;
            return false;
        });
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var body = Function(source.Tokens, "ComputeHypershade"); if (body is null) continue;
            var main = Function(source.Tokens, "main"); if (main is null || !Calls(main, "ComputeHypershade")) continue;
            var resultVariable = HypershadeResultVariable(main);
            var directPixelAlpha = resultVariable is not null &&
                DirectPixelAlphaConsumer(source.Tokens, main, resultVariable);
            var forwardedOpacity = !directPixelAlpha && resultVariable is not null &&
                ForwardsOpacity(source.Tokens, main, resultVariable);
            var discardConsumesAlpha = resultVariable is not null &&
                DiscardConditionConsumesAlpha(main, resultVariable);
            var identityCalls = SourceIdentityCalls(source.Tokens);
            var functions = ReadShaderFunctions(source.Tokens);
            var colorSamplers = FindColorSamplers(functions);
            var values = new Dictionary<string, Value>(StringComparer.Ordinal);
            if (UsesField(body, 0, body.Count, "Surface", "fVsCameraDir") &&
                Calls(main, "ComputeSurface") && Function(source.Tokens, "ComputeSurface") is { } surface &&
                HasViewEyeDirection(surface))
                values["Surface.fVsCameraDir"] = InputValue(MaterialInput.ViewSpaceEyeDirection);
            SeedScalarFields(source.Tokens, layout, values, highlightSwitch);
            for (var i = 0; i < layout.ArrayConstants.Count; i++)
            {
                var field = "c" + i.ToString(CultureInfo.InvariantCulture);
                var qualified = MaterialFieldOffset(source.Tokens, field, "S_MATERIAL_INSTANCE", "float") == checked(i * 4);
                values["MaterialInstance." + field] = qualified && UseSerializedScalarInitialValues &&
                    NativeMaterialInstanceExpression.TryEvaluate(layout.ArrayConstants[i], JointWorldPositions,
                        out var initial, out _, token)
                    ? new(ValueKind.Constant, [initial]) : Value.Unknown;
            }
            var transparency = Function(source.Tokens, "ComputeTransparencyHypershade");
            var transparencyVariable = HypershadeResultVariable(main, "ComputeTransparencyHypershade");
            var transparencyOpacity = Value.Unknown;
            var transparencyCutoff = Value.Unknown;
            var consumesTransparency = false;
            var testsTransparency = false;
            var zeroAlphaCoverage = false;
            if (transparency is not null && transparencyVariable is not null && Calls(main, "ComputeTransparencyHypershade"))
            {
                var transparencyDepth = TryProjectionDepthSource(source.Tokens, transparency, ProjectionDepthNormalizationDistance, functions);
                EvaluateSurfaceBody(transparency, values, source.Source, identityCalls, token, transparencyDepth,
                    colorSamplers: colorSamplers);
                transparencyOpacity = FindOutput(values, "transparency");
                transparencyCutoff = FindOutput(values, "alphaTestValue");
                consumesTransparency = DirectPixelAlphaConsumer(source.Tokens, main, transparencyVariable, "ComputeTransparencyHypershade");
                testsTransparency = DiscardConditionConsumesAlpha(main, transparencyVariable, "ComputeTransparencyHypershade");
                zeroAlphaCoverage = ZeroAlphaConditionConsumesCoverage(source.Tokens, main, transparencyVariable,
                    "ComputeTransparencyHypershade");
                if (zeroAlphaCoverage)
                    transparencyOpacity = Binary("*", transparencyOpacity,
                        PureCall("step", [transparencyCutoff, transparencyOpacity]));
            }
            var normal = Function(source.Tokens, "ComputeNormalMap");
            if (normal is not null)
            {
                var normalDepth = TryProjectionDepthSource(source.Tokens, normal, ProjectionDepthNormalizationDistance, functions);
                EvaluateSurfaceBody(normal, values, source.Source, identityCalls, token, normalDepth);
            }
            var surfaceDepth = TryProjectionDepthSource(source.Tokens, body, ProjectionDepthNormalizationDistance, functions);
            if (hasNormalBinding)
            {
                values["Surface.fVsNormal"] = InputValue(MaterialInput.ViewShadingNormal);
                values["Surface.fWsNormal"] = InputValue(MaterialInput.WorldShadingNormal);
            }
            bool tangentDecode = Calls(body, "ComputeNormal") &&
                Function(source.Tokens, "ComputeNormal") is { } decoder && StandardNormalDecode(source.Tokens, decoder);
            var viewRotation = tangentDecode && Calls(body, "CONVERT_M4X4_TO_M3X3") &&
                HasRotationExtractor(functions);
            EvaluateSurfaceBody(body, values, source.Source, identityCalls, token, surfaceDepth, tangentDecode, colorSamplers, viewRotation);
            var localColor = FindOutput(values, "baseColor", "bcbaseColor", "diffuseColor", "color");
            var localOpacity = directPixelAlpha || forwardedOpacity || discardConsumesAlpha
                ? FindOutput(values, "transparency") : consumesTransparency || testsTransparency || zeroAlphaCoverage ? transparencyOpacity : Value.Unknown;
            if (forwardedOpacity && forwardedSources[source.Tokens].Saturated)
                localOpacity = PureCall("saturate", [localOpacity]);
            var localCutoff = discardConsumesAlpha ? FindOutput(values, "alphaTestValue") : testsTransparency ? transparencyCutoff : Value.Unknown;
            var selectedCoverage = !preferPixelCoverage || directPixelAlpha || forwardedOpacity || consumesTransparency || zeroAlphaCoverage;
            var terminal = ReadTerminalOutput(source.Tokens, main, body, resultVariable, values, identityCalls, source.Source);
            bool sourceUnlit = terminal is not null;
            if (resultVariable is not null && body.Any(t => t.Text == "g_rb2DPassTextures"))
            {
                if (IsRatioWriter(source.Tokens, main, resultVariable, discardConsumesAlpha, values))
                    ratioWriter = true;
                if (TryRefraction(source.Tokens, main, body, values, resultVariable, discardConsumesAlpha,
                    out var refraction))
                {
                    localColor = refraction;
                    sourceUnlit = true;
                    diagnostics.Add("MaterialPreviewUsesUnitExposure");
                }
            }
            if (body.Any(part => part.Text == "samplerCube") && ToNode(localColor) is { } baseNode &&
                UsesCube(baseNode, token))
            {
                // A debug pass can share the graph without consuming its gain.
                sawColor = true;
                if (resultVariable is not null && TryEmissiveOutput(source.Tokens, main, resultVariable, values, localColor, out var emissive))
                {
                    localColor = emissive;
                    sourceUnlit = true;
                    diagnostics.Add("MaterialPreviewUsesUnitExposure");
                }
                else if (!viewRotation || resultVariable is null ||
                    !ReferenceEquals(baseNode, ToNode(FindOutput(values, "diffuseColor"))) ||
                    !ExportsSkinDiffuse(source.Tokens, functions, main, resultVariable))
                    localColor = Value.Unknown;
            }
            if (terminal is not null)
            {
                var aliases = new Dictionary<string, Value>(StringComparer.Ordinal)
                { ["pixel"] = ExpressionValue(terminal) };
                localColor = ReadValue("pixel.rgb", aliases);
                localOpacity = ReadValue("pixel.a", aliases);
                localCutoff = Value.Unknown;
                selectedCoverage = true;
                sawColor = true; sawOpacity = true;
            }
            if (!selectedCoverage) { localOpacity = Value.Unknown; localCutoff = Value.Unknown; }
            sawColor |= values.Keys.Any(key => key.EndsWith(".baseColor", StringComparison.Ordinal) || key.EndsWith(".bcbaseColor", StringComparison.Ordinal) || key.EndsWith(".diffuseColor", StringComparison.Ordinal) || key.EndsWith(".color", StringComparison.Ordinal));
            sawOpacity |= selectedCoverage && values.Keys.Any(key => key.EndsWith(".transparency", StringComparison.Ordinal));
            sawCutoff |= selectedCoverage && !zeroAlphaCoverage && values.Keys.Any(key => key.EndsWith(".alphaTestValue", StringComparison.Ordinal));
            Merge("BaseColor", localColor, 3, ref color);
            Merge("Opacity", localOpacity, 1, ref opacity);
            if (ToNode(localColor) is not null)
            {
                if (unlit.HasValue && unlit.Value != sourceUnlit)
                { color = null; conflicting.Add("BaseColor"); diagnostics.Add("MaterialShadingSourcesDisagree"); }
                unlit ??= sourceUnlit;
            }
            if (selectedCoverage && (discardConsumesAlpha || testsTransparency)) Merge("AlphaCutoff", localCutoff, 1, ref cutoff);

            void Merge(string name, Value value, int width, ref MaterialExpression? agreed)
            {
                var node = ToNode(value);
                if (node is null) return;
                if ((int)node.ValueType != width) { diagnostics.Add($"Material{name}WidthUnsupported"); return; }
                try { ValidateGraph(node, source.Tokens, layout, slots, token); }
                catch (GraphException error) { diagnostics.Add($"Material{name}:{error.Message}"); return; }
                if (name == "Opacity" && forwardedOpacity &&
                    MaterialExpressionGraph.GetPostOrder(node, token: token).Any(part => part.Input == MaterialInput.VertexColor) &&
                    !HasVertexColorVarying(source.Tokens)) return;
                if (name == "Opacity" && highlightSwitch is not null && !HasHighlightCoverage(node, highlightSwitch))
                    highlightSwitch = null;
                if (conflicting.Contains(name)) return;
                if (agreed is not null && SemanticKey(agreed) != SemanticKey(node))
                { conflicting.Add(name); agreed = null; diagnostics.Add($"Material{name}SourcesDisagree"); return; }
                agreed ??= node;
            }
        }
        if (color?.Operation == MaterialExpressionOperation.SceneRefraction)
        {
            bool guarded = color.Arguments.Count == 2;
            if (guarded != ratioWriter || guarded && (opacity is null || cutoff?.Constants is not [0f] ||
                SemanticKey(opacity) != SemanticKey(color.Arguments[1])) || !guarded && (opacity is not null || cutoff is not null))
            {
                color = null;
                diagnostics.Add("MaterialRefractionCoverageUnavailable");
            }
            else
            {
                diagnostics.Add("MaterialSceneRefractionPreview");
                if (!guarded) sawOpacity = sawCutoff = false;
            }
        }
        if (color is null && opacity is null && cutoff is null && !sawColor && !sawOpacity && !sawCutoff) return null;
        if (sawColor && color is null) diagnostics.Add("MaterialBaseColorUnsupported");
        if (sawOpacity && opacity is null) diagnostics.Add("MaterialOpacityUnsupported");
        if (sawCutoff && cutoff is null) diagnostics.Add("MaterialAlphaCutoffUnsupported");
        // Unused alpha-test declarations occur even in stock opaque shaders.
        // This evidence is only admitted from the already verified *complete*
        // stored source set, including preprocessing text. An unknown include,
        // token paste or continuation can hide coverage-changing syntax.
        if (sawCutoff && cutoff is null && sources.Count > 0 &&
            HasVerifiedOpaqueCoverageDeclarations(sources, token))
            diagnostics.Add("MaterialCoverageDiscardAbsent");
        if (UseSerializedScalarInitialValues && layout.ScalarConstants.Count != 0) diagnostics.Add("MaterialPreviewUsesSerializedScalarInitialValues");
        if (UseSerializedScalarInitialValues && layout.ArrayConstants.Count != 0) diagnostics.Add("MaterialPreviewUsesSourceInstanceParameters");
        var inputs = new HashSet<MaterialInput>(); var textureSlots = new HashSet<int>();
        foreach (var output in new[] { color, opacity, cutoff }.OfType<MaterialExpression>())
        {
            var stack = new Stack<MaterialExpression>(); stack.Push(output); var visited = new HashSet<MaterialExpression>(ReferenceEqualityComparer.Instance);
            while (stack.Count > 0)
            {
                var node = stack.Pop(); if (!visited.Add(node)) continue;
                if (node.Input.HasValue) inputs.Add(node.Input.Value); if (node.TextureSlot.HasValue) textureSlots.Add(node.TextureSlot.Value);
                foreach (var argument in node.Arguments) stack.Push(argument);
            }
        }
        return new(color, opacity, cutoff, inputs.OrderBy(input => input).ToArray(), textureSlots.Order().ToArray(), diagnostics.Distinct(StringComparer.Ordinal).ToArray())
        {
            IsUnlit = unlit == true,
            IsHighlightOverlay = highlightSwitch is not null && color is not null && opacity is not null &&
                cutoff?.Constants is [> 0] && textureSlots.Count == 0 &&
                inputs.SetEquals([MaterialInput.ViewDepth, MaterialInput.SceneViewDepth])
        };
    }

    private static bool UsesCube(MaterialExpression node, CancellationToken token)
    {
        try
        {
            return MaterialExpressionGraph.GetPostOrder(node, MaximumExpressionNodes, token)
                .Any(item => item.Operation == MaterialExpressionOperation.CubeSample);
        }
        catch (ArgumentException) { throw new GraphException("MaterialExpressionNodeLimit"); }
    }

    private static bool HasRotationExtractor(ShaderFunction[] functions)
    {
        var helpers = functions.Where(f => f.Name == "CONVERT_M4X4_TO_M3X3").ToArray();
        if (helpers is not [{ ReturnType: "mat3x3", ParameterTypes: ["mat4"] } helper] ||
            helper.Body.Count < 2 || !IsIdentifier(helper.Body[1].Text)) return false;
        var input = helper.ParameterNames[0];
        var output = helper.Body[1].Text;
        return input != output && Concat(helper.Body) == $"mat3x3{output};" +
            $"{output}[0]={input}[0].xyz;{output}[1]={input}[1].xyz;{output}[2]={input}[2].xyz;return{output};";
    }

    private static bool ExportsSkinDiffuse(List<Token> source, ShaderFunction[] functions, List<Token> main, string result)
    {
        // Skin writes diffuse RGB to a separate target. Its fourth channel
        // carries the diffusion profile, not opacity or emissive intensity.
        var writers = functions.Where(f => f.Name == "ExportPixel").ToArray();
        if (writers is not [{ ReturnType: "void", ParameterTypes:
            ["vec3", "float", "uint", "vec3", "vec3", "float", "float", "vec3", "float", "float", "int"] } writer])
            return false;
        int call = main.FindIndex(t => t.Text == writer.Name);
        if (call < 0 || call + 1 >= main.Count || main[call + 1].Text != "(" ||
            main.Count(t => t.Text == writer.Name) != 1 || !TryArguments(main, call + 1, out var args, out _) ||
            args.Count != writer.ParameterNames.Length || Concat(args[4]) != result + ".diffuseColor" ||
            Concat(args[5]) != result + ".subSurfaceStrength" || Concat(args[6]) != result + ".skinDiffusionProfileID")
            return false;
        string rgb = writer.ParameterNames[4], strength = writer.ParameterNames[5], profile = writer.ParameterNames[6];
        return TopLevelVec4Outputs(source).Contains("out_color2") &&
            writer.Body.Count(t => t.Text == "out_color2") == 1 && writer.Body.Count(t => t.Text == rgb) == 1 &&
            Concat(writer.Body).Contains($"out_color2=vec4({rgb},PackSubSurfaceStrength_DiffusionProfile(" +
                $"clamp({strength},1.0/63.0,1.0),int({profile})));", StringComparison.Ordinal);
    }

    private static bool TryEmissiveOutput(List<Token> source, List<Token> main, string result,
        Dictionary<string, Value> values, Value color, out Value emissive)
    {
        emissive = Value.Unknown;
        var ev = Function(source, "computeAvgLuminanceFromEV100");
        if (ev is null || Concat(ev) != "returnpow(2.0,fEV100-3.0);" ||
            MutatesHypershadeResult(main, result, "ComputeHypershade") ||
            !TrySingleAssignment(main, "hEmissiveIntensity", out var gainType, out var gain, out var first) || gainType != "float" ||
            Concat(gain) != $"g_P._fEmissive*g_P._fLocalSceneExposure*computeAvgLuminanceFromEV100({result}.intensity)" ||
            !TrySingleAssignment(main, "vfColor", out var colorType, out var rgb, out var second) || colorType != "vec3" || second <= first ||
            main.Count(part => part.Text == "vfColor") != 2 || main.Count(part => part.Text == "hEmissiveIntensity") != 2 ||
            Concat(rgb) != $"{result}.color*hEmissiveIntensity" ||
            !Concat(main.Skip(second)).Contains("ExportPixel(max(vec3(0.0),vfColor),", StringComparison.Ordinal))
            return false;
        var intensity = FindOutput(values, "intensity");
        if (intensity is not { Kind: ValueKind.Constant, Width: 1 }) return false;
        float factor = MathF.Pow(2, intensity.Numbers![0] - 3);
        if (!float.IsFinite(factor)) return false;
        emissive = PureCall("max", [Binary("*", color, new(ValueKind.Constant, [factor])), new(ValueKind.Constant, [0])]);
        return true;
    }

    private static MaterialExpression? ReadTerminalOutput(List<Token> source, List<Token> main,
        List<Token> hypershade, string? resultVariable, Dictionary<string, Value> values,
        IReadOnlySet<string> identityCalls, StoredGlslSource evidenceSource)
    {
        if (resultVariable is null || MutatesHypershadeResult(main, resultVariable, "ComputeHypershade") ||
            main.Any(token => token.Text is "if" or "for" or "while" or "switch" or "?" or "discard" or "return" or "break" or "continue" or "do"))
            return null;
        var outputs = TopLevelVec4Outputs(source);
        if (outputs.Count != 1) return null;
        var owners = hypershade.Select((token, index) => (token, index))
            .Where(item => item.token.Text == "return" && item.index + 2 < hypershade.Count &&
                IsIdentifier(hypershade[item.index + 1].Text) && hypershade[item.index + 2].Text == ";")
            .Select(item => hypershade[item.index + 1].Text).Distinct(StringComparer.Ordinal).ToArray();
        if (owners.Length != 1) return null;
        var aliases = values.Where(value => value.Key.StartsWith("Material.", StringComparison.Ordinal) ||
            value.Key.StartsWith("MaterialInstance.", StringComparison.Ordinal))
            .ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal);
        foreach (var value in values.Where(value => value.Key.StartsWith(owners[0] + ".", StringComparison.Ordinal)))
            aliases[resultVariable + value.Key[owners[0].Length..]] = value.Value;
        var output = outputs.Single();
        MaterialExpression? result = null;
        int writes = 0;
        for (var index = 0; index < main.Count; index++)
        {
            if (main[index].Text != output) continue;
            var cursor = index + 1;
            string? component = null;
            if (cursor + 1 < main.Count && main[cursor].Text == ".")
            { component = main[cursor + 1].Text; cursor += 2; }
            if (cursor >= main.Count || main[cursor].Text is not ("=" or "+=" or "-=" or "*=" or "/=")) continue;
            if (++writes > 1 || main[cursor].Text != "=" || component is not (null or "rgba" or "xyzw")) return null;
            int end = cursor + 1;
            while (end < main.Count && main[end].Text != ";") end++;
            if (end == main.Count) return null;
            try { result = ToNode(new Expression(main.Skip(cursor + 1).Take(end - cursor - 1).ToList(), aliases, identityCalls).Read()); }
            catch (GraphException error) when (error.Message == "MaterialExpressionUnsupported") { return null; }
            if (result?.ValueType != MaterialValueType.Vector4) return null;
            var expressionStart = main[cursor + 1].Start;
            var expressionEnd = main[end - 1].End;
            var byteStart = Encoding.UTF8.GetByteCount(evidenceSource.Text!.AsSpan(0, expressionStart));
            var byteLength = Encoding.UTF8.GetByteCount(evidenceSource.Text.AsSpan(expressionStart, expressionEnd - expressionStart));
            result = result with { SourceExtent = new(evidenceSource.DecodedExtent.Container,
                checked(evidenceSource.DecodedExtent.Offset + byteStart), byteLength) };
        }
        return writes == 1 ? result : null;
    }

    private static string? HypershadeResultVariable(IReadOnlyList<Token> main, string functionName = "ComputeHypershade")
    {
        string? result = null;
        for (var index = 2; index + 1 < main.Count; index++)
        {
            if (main[index].Text != functionName || main[index + 1].Text != "(" || main[index - 1].Text != "=")
                continue;
            var candidate = main[index - 2].Text;
            if (!IsIdentifier(candidate) || result is not null) return null;
            result = candidate;
        }
        return result;
    }

    private static bool DirectPixelAlphaConsumer(IReadOnlyList<Token> source,
        IReadOnlyList<Token> main, string resultVariable, string producerFunction = "ComputeHypershade")
    {
        if (MutatesHypershadeResult(main, resultVariable, producerFunction)) return false;
        var pixelOutputs = TopLevelVec4Outputs(source);
        var alphaWrites = 0;
        var qualifiedWrite = false;
        for (var index = 0; index + 4 < main.Count; index++)
        {
            var target = main[index].Text;
            if (!IsPixelOutput(target, pixelOutputs)) continue;

            var alphaMutation = main[index + 1].Text == "." &&
                (main[index + 2].Text.Contains('a') || main[index + 2].Text.Contains('w')) ? index + 3 : index + 1;
            if (IncrementAt(main, alphaMutation)) { alphaWrites++; continue; }

            if (main[index + 1].Text == "." && (main[index + 2].Text.Contains('a') || main[index + 2].Text.Contains('w')) &&
                IsAssignmentOperator(main[index + 3].Text))
            {
                alphaWrites++;
                var rhsStart = index + 4;
                var end = FindStatementEnd(main, rhsStart);
                if (main[index + 2].Text is "a" or "w" && !IsConditionalWrite(main, index) && main[index + 3].Text == "=" &&
                    UsesField(main, rhsStart, end, resultVariable, "transparency"))
                    qualifiedWrite = true;
                continue;
            }

            if (!IsAssignmentOperator(main[index + 1].Text)) continue;
            alphaWrites++;
            if (main[index + 1].Text != "=" || IsConditionalWrite(main, index) || index + 3 >= main.Count ||
                main[index + 2].Text != "vec4" || main[index + 3].Text != "(") continue;

            var depth = 1;
            var argumentCount = 1;
            var lastArgumentStart = index + 4;
            var close = -1;
            for (var cursor = index + 4; cursor < main.Count; cursor++)
            {
                if (main[cursor].Text == "(") depth++;
                else if (main[cursor].Text == ")")
                {
                    depth--;
                    if (depth == 0) { close = cursor; break; }
                }
                else if (main[cursor].Text == "," && depth == 1)
                { argumentCount++; lastArgumentStart = cursor + 1; }
            }
            var statementEnd = FindStatementEnd(main, index + 2);
            if (close < 0 || close != statementEnd - 1) continue;
            if ((argumentCount == 2 || argumentCount == 4) &&
                UsesField(main, lastArgumentStart, close, resultVariable, "transparency"))
                qualifiedWrite = true;
        }
        var forwarded = HelperPixelAlphaWrites(source, main, resultVariable, pixelOutputs);
        alphaWrites += forwarded.Writes;
        qualifiedWrite |= forwarded.Qualified;
        return alphaWrites == 1 && qualifiedWrite;
    }

    private static (int Writes, bool Qualified) HelperPixelAlphaWrites(IReadOnlyList<Token> source,
        IReadOnlyList<Token> main, string resultVariable, IReadOnlySet<string> outputs,
        Func<IReadOnlyList<Token>, int, bool>? coverageArgument = null)
    {
        var writes = 0; var qualified = false;
        for (var call = 0; call + 1 < main.Count; call++)
        {
            var name = main[call].Text;
            if (!IsIdentifier(name) || main[call + 1].Text != "(" ||
                name is "vec2" or "vec3" or "vec4" or "float" or "int" or "bool" or "clamp" or "saturate" or
                    "if" or "for" or "while" or "switch") continue;
            if (!TryArguments(main, call + 1, out var arguments, out _)) continue;
            List<List<Token>>? parameters = null;
            for (var definition = 1; definition + 1 < source.Count; definition++)
            {
                if (source[definition].Text != name || source[definition - 1].Text != "void" ||
                    source[definition + 1].Text != "(" ||
                    !TryArguments(source, definition + 1, out var candidate, out var end) ||
                    end + 1 >= source.Count || source[end + 1].Text != "{") continue;
                if (parameters is not null) { parameters = null; break; }
                parameters = candidate;
            }
            if (parameters is null)
            {
                if (arguments.Any(argument => UsesField(argument, 0, argument.Count, resultVariable, "transparency"))) writes++;
                continue;
            }
            var body = Function(source, name);
            if (body is null) continue;
            var parameterNames = parameters.Select(parameter => parameter.Count == 0 ? "" : parameter[^1].Text).ToArray();
            var coverageParameter = -1;
            if (parameters.Count == arguments.Count)
                for (var index = 0; index < parameters.Count; index++)
                    if (parameters[index].Count >= 2 && parameters[index][^2].Text == "float" &&
                        (coverageArgument?.Invoke(arguments[index], call) ??
                            (arguments[index].Count == 3 && arguments[index][0].Text == resultVariable &&
                             arguments[index][1].Text == "." && arguments[index][2].Text == "transparency"))) coverageParameter = index;
            var safe = !IsConditionalWrite(main, call) &&
                !body.Any(token => token.Text is "if" or "else" or "for" or "while" or "switch" or "?" or "return" or "discard") &&
                parameterNames.All(parameter => IsIdentifier(parameter) && !outputs.Contains(parameter)) &&
                parameters.All(parameter => !parameter.Any(token => token.Text is "out" or "inout"));
            for (var index = 0; index + 1 < body.Count; index++)
            {
                if (parameterNames.Contains(body[index].Text, StringComparer.Ordinal) &&
                    (IsAssignmentOperator(body[index + 1].Text) || body[index + 1].Text is "++" or "--")) safe = false;
                if (body[index + 1].Text == "(" && IsIdentifier(body[index].Text) &&
                    body[index].Text is not ("vec2" or "vec3" or "vec4" or "float" or "clamp" or "saturate")) safe = false;
                if (body[index].Text is "float" or "vec2" or "vec3" or "vec4" && outputs.Contains(body[index + 1].Text)) safe = false;
                if (index + 2 < body.Count && body[index].Text is "+" or "-" && body[index + 1].Text == body[index].Text &&
                    (parameterNames.Contains(body[index + 2].Text, StringComparer.Ordinal) ||
                        index > 0 && parameterNames.Contains(body[index - 1].Text, StringComparer.Ordinal))) safe = false;
                if (body[index].Text is "++" or "--" && parameterNames.Contains(body[index + 1].Text, StringComparer.Ordinal)) safe = false;
            }
            for (var index = 0; index + 1 < body.Count; index++)
            {
                if (!IsPixelOutput(body[index].Text, outputs)) continue;
                var assignment = index + 1;
                var component = "";
                if (body[assignment].Text == "." && assignment + 2 < body.Count)
                { component = body[assignment + 1].Text; assignment += 2; }
                if (!IsAssignmentOperator(body[assignment].Text) ||
                    component.Length != 0 && !component.Contains('a') && !component.Contains('w')) continue;
                writes++;
                if (!safe || coverageParameter < 0 || body[assignment].Text != "=") continue;
                var end = FindStatementEnd(body, assignment + 1);
                var rhs = body.Skip(assignment + 1).Take(end - assignment - 1).ToList();
                if (component.Length == 0 && rhs.Count > 2 && rhs[0].Text == "vec4" &&
                    TryArguments(rhs, 1, out var channels, out var close) && close == rhs.Count - 1 && channels.Count is 2 or 4)
                    rhs = channels[^1];
                else if (component is not ("a" or "w")) continue;
                qualified |= IdentityCoverage(rhs, parameterNames[coverageParameter]);
            }
        }
        return (writes, qualified);
    }

    private static bool HasVerifiedOpaqueCoverageDeclarations(
        IReadOnlyList<(StoredGlslSource Source, List<Token> Tokens)> sources, CancellationToken token)
    {
        bool assigned = false;
        foreach (var source in sources)
        {
            if (!HasNoCoverageDiscard(source.Source.Text!, token)) return false;
            var tokens = source.Tokens;
            for (int i = 0; i + 1 < tokens.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                if (tokens[i].Text != "alphaTestValue") continue;
                if (tokens[i + 1].Text is "+=" or "-=" or "*=" or "/=" or "++" or "--" ||
                    i > 0 && tokens[i - 1].Text is "++" or "--") return false;
                if (tokens[i + 1].Text != "=") continue;
                // Exact stored scalar -1.0 declaration, not an inferred default.
                if (i + 4 >= tokens.Count || tokens[i + 2].Text != "-" ||
                    tokens[i + 3].Text != "1.0" || tokens[i + 4].Text != ";") return false;
                assigned = true;
            }
        }
        return assigned;
    }

    private static bool HasNoCoverageDiscard(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (text.Contains("##", StringComparison.Ordinal) ||
            text.Contains("\\", StringComparison.Ordinal)) return false;
        try
        {
            return !System.Text.RegularExpressions.Regex.IsMatch(text,
                @"(?<![A-Za-z0-9_])(?:discard|clip|demote(?:ToHelperInvocation)?(?:EXT)?|terminateInvocation(?:EXT)?|gl_SampleMask[A-Za-z0-9_]*|gl_ClipDistance[A-Za-z0-9_]*)(?![A-Za-z0-9_])|#\s*include\b",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
    }

    private static bool ZeroAlphaConditionConsumesCoverage(IReadOnlyList<Token> source,
        IReadOnlyList<Token> main, string resultVariable, string producerFunction)
    {
        if (MutatesHypershadeResult(main, resultVariable, producerFunction)) return false;
        var outputs = TopLevelVec4Outputs(source);
        for (var index = 0; index + 10 < main.Count; index++)
        {
            // This branch writes zero alpha rather than discarding. Preserve it as an opacity expression.
            if (main[index].Text != "if" || main[index + 1].Text != "(" ||
                main[index + 2].Text != resultVariable || main[index + 3].Text != "." || main[index + 4].Text != "transparency" ||
                main[index + 5].Text != "<" || main[index + 6].Text != resultVariable || main[index + 7].Text != "." ||
                main[index + 8].Text != "alphaTestValue" || main[index + 9].Text != ")") continue;
            var rejected = Block(main, index + 10, out var next);
            if (rejected is null || next >= main.Count || main[next].Text != "else") continue;
            var accepted = Block(main, next + 1, out _);
            if (accepted is null) continue;
            var zero = HelperPixelAlphaWrites(source, rejected, resultVariable, outputs,
                (expression, call) => AlphaAlias(expression, rejected, call, resultVariable, true));
            var coverage = HelperPixelAlphaWrites(source, accepted, resultVariable, outputs,
                (expression, call) => AlphaAlias(expression, accepted, call, resultVariable, false));
            var all = HelperPixelAlphaWrites(source, main, resultVariable, outputs);
            if (zero is { Writes: 1, Qualified: true } && coverage is { Writes: 1, Qualified: true } &&
                all.Writes == 2 && !main.Any(item => outputs.Contains(item.Text))) return true;
        }
        return false;
    }

    private static List<Token>? Block(IReadOnlyList<Token> tokens, int start, out int next)
    {
        next = start;
        if (start >= tokens.Count || tokens[start].Text != "{") return null;
        var depth = 1;
        for (var index = start + 1; index < tokens.Count; index++)
        {
            if (tokens[index].Text == "{") depth++;
            else if (tokens[index].Text == "}" && --depth == 0)
            { next = index + 1; return tokens.Skip(start + 1).Take(index - start - 1).ToList(); }
        }
        return null;
    }

    private static bool AlphaAlias(IReadOnlyList<Token> expression, IReadOnlyList<Token> body,
        int use, string resultVariable, bool zero)
    {
        if (zero && expression.Count == 1 && Number(expression[0].Text, 0)) return true;
        if (!zero && expression.Count == 3 && expression[0].Text == resultVariable &&
            expression[1].Text == "." && expression[2].Text == "transparency") return true;
        if (expression.Count != 1 || !IsIdentifier(expression[0].Text)) return false;
        var name = expression[0].Text;
        var declaration = -1;
        for (var index = 0; index < body.Count; index++)
        {
            if (body[index].Text != name) continue;
            if (index > 0 && body[index - 1].Text == "float" && index + 1 < body.Count && body[index + 1].Text == "=")
            {
                if (declaration >= 0 || index >= use || IsConditionalWrite(body, index)) return false;
                declaration = index;
            }
            else if (index > 0 && body[index - 1].Text is "float" or "vec2" or "vec3" or "vec4" ||
                index + 1 < body.Count && (IsAssignmentOperator(body[index + 1].Text) || IncrementAt(body, index + 1)) ||
                IncrementAt(body, index - 2)) return false;
        }
        if (declaration < 0) return false;
        for (var call = 0; call + 1 < use; call++)
            if (body[call + 1].Text == "(" && TryArguments(body, call + 1, out var arguments, out _) &&
                arguments.Any(argument => argument.Any(item => item.Text == name))) return false;
        var end = FindStatementEnd(body, declaration + 2);
        var initializer = body.Skip(declaration + 2).Take(end - declaration - 2).ToList();
        return zero ? initializer.Count == 1 && Number(initializer[0].Text, 0) :
            initializer.Count == 3 && initializer[0].Text == resultVariable && initializer[1].Text == "." && initializer[2].Text == "transparency";
    }

    private static bool IdentityCoverage(IReadOnlyList<Token> expression, string parameter)
    {
        if (expression.Count == 1) return expression[0].Text == parameter;
        if (expression.Count == 4 && expression[1].Text == "(" && expression[2].Text == parameter && expression[3].Text == ")")
            return expression[0].Text is "saturate" or "float";
        return expression.Count == 8 && expression[0].Text == "clamp" && expression[1].Text == "(" &&
            expression[2].Text == parameter && expression[3].Text == "," && Number(expression[4].Text, 0) &&
            expression[5].Text == "," && Number(expression[6].Text, 1) && expression[7].Text == ")";
    }

    private static bool TryArguments(IReadOnlyList<Token> tokens, int open,
        out List<List<Token>> arguments, out int close)
    {
        arguments = []; close = -1;
        var depth = 1; var start = open + 1;
        for (var index = start; index < tokens.Count; index++)
        {
            if (tokens[index].Text is "(" or "[") depth++;
            else if (tokens[index].Text is ")" or "]")
            {
                if (--depth != 0) continue;
                if (index > start) arguments.Add(tokens.Skip(start).Take(index - start).ToList());
                close = index; return true;
            }
            else if (tokens[index].Text == "," && depth == 1)
            { arguments.Add(tokens.Skip(start).Take(index - start).ToList()); start = index + 1; }
        }
        return false;
    }

    private static bool DiscardConditionConsumesAlpha(IReadOnlyList<Token> main, string resultVariable, string producerFunction = "ComputeHypershade")
    {
        if (MutatesHypershadeResult(main, resultVariable, producerFunction)) return false;
        for (var index = 0; index + 1 < main.Count; index++)
        {
            if (main[index].Text != "if" || main[index + 1].Text != "(") continue;
            var depth = 1;
            var close = -1;
            for (var cursor = index + 2; cursor < main.Count; cursor++)
            {
                if (main[cursor].Text == "(") depth++;
                else if (main[cursor].Text == ")" && --depth == 0) { close = cursor; break; }
            }
            if (close < 0 || !UsesField(main, index + 2, close, resultVariable, "transparency")) continue;
            if (!UsesField(main, index + 2, close, resultVariable, "alphaTestValue") &&
                !TestsLocalCutoff(main, index, close, resultVariable, producerFunction)) continue;
            var body = close + 1;
            if (body < main.Count && main[body].Text == "discard") return true;
            if (body + 3 < main.Count && main[body].Text == "{" && main[body + 1].Text == "discard" &&
                main[body + 2].Text == ";" && main[body + 3].Text == "}") return true;
        }
        return false;
    }

    // Depth and velocity passes can copy the threshold to a local before testing it.
    // Accept only a straight-line copy from the same material result, with no
    // intervening use (including a possible out argument) or conditional override.
    private static bool TestsLocalCutoff(IReadOnlyList<Token> main, int test, int close,
        string result, string producer)
    {
        if (close != test + 7 || main[test + 2].Text != result || main[test + 3].Text != "." ||
            main[test + 4].Text != "transparency" || main[test + 5].Text != "<" ||
            !IsIdentifier(main[test + 6].Text) || IsConditionalWrite(main, test)) return false;
        string name = main[test + 6].Text;
        bool produced = false, copied = false;
        for (int i = 0; i < test; i++)
        {
            if (main[i].Text == result && main[i + 1].Text == "=" && main[i + 2].Text == producer)
                produced = true;
            if (copied && main[i].Text is "{" or "}") return false;
            if (main[i].Text != name) continue;
            if (!produced || copied || i == 0 || i + 5 >= test ||
                main[i - 1].Text != "float" || main[i + 1].Text != "=" ||
                main[i + 2].Text != result || main[i + 3].Text != "." ||
                main[i + 4].Text != "alphaTestValue" || main[i + 5].Text != ";" ||
                IsConditionalWrite(main, i)) return false;
            copied = true;
        }
        return copied;
    }

    private static bool MutatesHypershadeResult(IReadOnlyList<Token> main, string resultVariable, string producerFunction = "ComputeHypershade")
    {
        for (var index = 0; index + 1 < main.Count; index++)
        {
            if (main[index].Text == resultVariable && (IncrementAt(main, index + 1) ||
                index > 0 && main[index - 1].Text is "++" or "--" || index > 1 && IncrementAt(main, index - 2))) return true;
            if (main[index].Text == resultVariable && main[index + 1].Text == "=")
            {
                var isResultInitialization = index + 3 < main.Count &&
                    main[index + 2].Text == producerFunction && main[index + 3].Text == "(";
                if (!isResultInitialization) return true;
            }
            if (index + 3 < main.Count && main[index].Text == resultVariable && main[index + 1].Text == "." &&
                IsIdentifier(main[index + 2].Text) &&
                (IsAssignmentOperator(main[index + 3].Text) || IncrementAt(main, index + 3))) return true;
        }
        return false;
    }

    private static bool IsAssignmentOperator(string value) =>
        value is "=" or "+=" or "-=" or "*=" or "/=";

    private static bool IncrementAt(IReadOnlyList<Token> tokens, int index) => index >= 0 && index < tokens.Count &&
        (tokens[index].Text is "++" or "--" || index + 1 < tokens.Count && tokens[index].Text is "+" or "-" &&
            tokens[index + 1].Text == tokens[index].Text);

    private static int FindStatementEnd(IReadOnlyList<Token> tokens, int start)
    {
        var parentheses = 0;
        var brackets = 0;
        for (var index = Math.Max(0, start); index < tokens.Count; index++)
        {
            var value = tokens[index].Text;
            if (value == "(") parentheses++;
            else if (value == ")") parentheses--;
            else if (value == "[") brackets++;
            else if (value == "]") brackets--;
            else if (value == ";" && parentheses == 0 && brackets == 0) return index;
        }
        return tokens.Count;
    }

    private static bool IsConditionalWrite(IReadOnlyList<Token> main, int writeIndex)
    {
        for (var index = 0; index < writeIndex; index++)
        {
            if ((main[index].Text is "if" or "for" or "while" or "switch") &&
                index + 1 < main.Count && main[index + 1].Text == "(")
            {
                var depth = 1;
                var close = -1;
                for (var cursor = index + 2; cursor < main.Count; cursor++)
                {
                    if (main[cursor].Text == "(") depth++;
                    else if (main[cursor].Text == ")" && --depth == 0) { close = cursor; break; }
                }
                if (close >= 0 && InControlBody(main, close + 1, writeIndex)) return true;
            }
            else if (main[index].Text == "else" && InControlBody(main, index + 1, writeIndex)) return true;
        }
        return false;
    }

    private static bool InControlBody(IReadOnlyList<Token> tokens, int bodyStart, int writeIndex)
    {
        if (bodyStart >= tokens.Count) return false;
        var end = bodyStart;
        if (tokens[bodyStart].Text == "{")
        {
            var depth = 1;
            for (end = bodyStart + 1; end < tokens.Count && depth > 0; end++)
            { if (tokens[end].Text == "{") depth++; else if (tokens[end].Text == "}") depth--; }
            end--;
        }
        else end = FindStatementEnd(tokens, bodyStart);
        return writeIndex >= bodyStart && writeIndex <= end;
    }

    private static HashSet<string> TopLevelVec4Outputs(IReadOnlyList<Token> source)
    {
        var outputs = new HashSet<string>(StringComparer.Ordinal);
        var braceDepth = 0;
        var parenthesisDepth = 0;
        for (var index = 0; index < source.Count; index++)
        {
            var token = source[index].Text;
            if (token == "{") { braceDepth++; continue; }
            if (token == "}") { braceDepth--; continue; }
            if (token == "(") { parenthesisDepth++; continue; }
            if (token == ")") { parenthesisDepth--; continue; }
            if (braceDepth == 0 && parenthesisDepth == 0 && token == "out" && index + 2 < source.Count &&
                source[index + 1].Text == "vec4" && IsIdentifier(source[index + 2].Text))
                outputs.Add(source[index + 2].Text);
        }
        return outputs;
    }

    private static bool IsPixelOutput(string target, IReadOnlySet<string> declaredOutputs) =>
        target == "gl_FragColor" || declaredOutputs.Contains(target);

    private static bool UsesField(IReadOnlyList<Token> tokens, int start, int end,
        string owner, string field)
    {
        for (var index = Math.Max(0, start); index + 2 < Math.Min(end, tokens.Count); index++)
            if (tokens[index].Text == owner && tokens[index + 1].Text == "." && tokens[index + 2].Text == field)
                return true;
        return false;
    }

    private static bool IsIdentifier(string text) => text.Length != 0 &&
        (char.IsLetter(text[0]) || text[0] == '_') &&
        text.All(character => char.IsLetterOrDigit(character) || character == '_');

    private static Value FindOutput(Dictionary<string, Value> values, params string[] fields)
    {
        foreach (var field in fields)
        {
            var found = values.Where(value => value.Key.EndsWith("." + field, StringComparison.Ordinal)).Select(value => value.Value).ToArray();
            if (found.Length == 1) return found[0];
            if (found.Length > 1) return Value.Unknown;
        }
        return Value.Unknown;
    }
    private static HashSet<string> SourceIdentityCalls(List<Token> tokens)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i + 9 < tokens.Count; i++)
            if (tokens[i - 1].Text is "float" or "vec2" or "vec3" or "vec4" && tokens[i + 1].Text == "(" &&
                tokens[i + 2].Text == tokens[i - 1].Text && tokens[i + 4].Text == ")" && tokens[i + 5].Text == "{" &&
                tokens[i + 6].Text == "return" && tokens[i + 7].Text == tokens[i + 3].Text && tokens[i + 8].Text == ";" && tokens[i + 9].Text == "}")
                result.Add(tokens[i].Text);
        return result;
    }
    // Some programs wrap a texture fetch in a local surface and return its RGB.
    // Match the complete function and parameter flow, never the generated name.
    private static Dictionary<string, int>? FindColorSamplers(ShaderFunction[] functions)
    {
        Dictionary<string, int>? samplers = null;
        foreach (var function in functions)
        {
            if (function.ReturnType != "vec3" || function.ParameterTypes is not ["vec2", "S_MATERIAL"] ||
                function.Body.Count != 51 || functions.Count(other => other.Name == function.Name) != 1) continue;
            var body = function.Body;
            string uv = function.ParameterNames[0], material = function.ParameterNames[1];
            string surface = body[1].Text, rgb = body[10].Text, sample = body[13].Text, field = body[25].Text;
            if (!IsIdentifier(surface) || !IsIdentifier(rgb) || !IsIdentifier(sample) ||
                new[] { uv, material, surface, rgb, sample }.Distinct(StringComparer.Ordinal).Count() != 5 ||
                !field.StartsWith('s') || !int.TryParse(field.AsSpan(1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var slot)) continue;
            string[] expected = [
                "S_SURFACE", surface, ";", surface, ".", "fUv0", "=", uv, ";",
                "vec3", rgb, ";", "vec4", sample, ";",
                sample, "=", "texture", "(", "sampler2D", "(", "g_rb2DTextures", "[", material, ".", field,
                "+", "glslHack", "]", ".", "rHandle", ".", "xy", ")", ",", surface, ".", "fUv0", ")", ";",
                rgb, ".", "rgb", "=", sample, ".", "rgb", ";", "return", rgb, ";"
            ];
            if (body.Select(t => t.Text).SequenceEqual(expected, StringComparer.Ordinal))
                (samplers ??= new(StringComparer.Ordinal)).Add(function.Name, slot);
        }
        return samplers;
    }

    private static bool HasViewEyeDirection(List<Token> surface)
    {
        string[] expected = ["Surface", ".", "fVsCameraDir", "=", "normalize", "(", "-", "Surface", ".", "fVsPosition", ")", ";"];
        var found = false;
        for (var i = 0; i + 3 < surface.Count; i++)
        {
            if (surface[i].Text != "Surface" || surface[i + 1].Text != "." || surface[i + 2].Text != "fVsCameraDir") continue;
            if (!IsAssignmentOperator(surface[i + 3].Text)) continue;
            if (found || IsConditionalWrite(surface, i) ||
                !surface.Skip(i).Take(expected.Length).Select(t => t.Text).SequenceEqual(expected)) return false;
            found = true;
        }
        return found;
    }

    // Fold only the exact two-arm copy emitted for scalar material switches.
    // Any dynamic input, extra statement or different target retains the
    // ordinary conservative conditional handling.
    private static bool TryConstantCopy(List<Token> body, int at, Dictionary<string, Value> values,
        out string target, out Value selected)
    {
        target = "";
        selected = Value.Unknown;
        if (at + 19 >= body.Count) return false;
        string T(int offset) => body[at + offset].Text;
        if (T(1) != "(" || T(3) != "==" || T(5) != ")" || T(6) != "{" || T(8) != "=" ||
            T(10) != ";" || T(11) != "}" || T(12) != "else" || T(13) != "{" || T(14) != T(7) ||
            T(15) != "=" || T(17) != ";" || T(18) != "}" || T(19) != ";" ||
            !IsIdentifier(T(7)) || !IsIdentifier(T(9)) || !IsIdentifier(T(16)) ||
            ReadValue(T(2), values) is not { Kind: ValueKind.Constant, Numbers: [var left] } ||
            ReadValue(T(4), values) is not { Kind: ValueKind.Constant, Numbers: [var right] }) return false;
        target = T(7);
        selected = ReadValue(left == right ? T(9) : T(16), values);
        return true;
    }

    private static void EvaluateSurfaceBody(List<Token> body, Dictionary<string, Value> values, StoredGlslSource source,
        IReadOnlySet<string> identityCalls, CancellationToken token, ProjectionDepthSource? projectionDepth = null,
        bool tangentDecode = false, IReadOnlyDictionary<string, int>? colorSamplers = null, bool viewRotation = false)
    {
        var scopes = new Stack<(bool Conditional, Dictionary<string, Dictionary<string, Value>> Locals)>();
        scopes.Push((false, new(StringComparer.Ordinal)));
        var pendingConditional = false; var statement = new List<Token>(); var statements = 0;
        for (var cursor = 0; cursor < body.Count; cursor++)
        {
            token.ThrowIfCancellationRequested(); var current = body[cursor];
            if (current.Text == "if" && !pendingConditional && !scopes.Peek().Conditional && statement.Count == 0 &&
                TryConstantCopy(body, cursor, values, out var target, out var selected))
            {
                statements += 2;
                if (statements > MaximumFunctionStatements) throw new GraphException("MaterialStatementLimit");
                foreach (var key in values.Keys.Where(key => key.StartsWith(target + ".", StringComparison.Ordinal)).ToArray())
                    values.Remove(key);
                values[target] = selected;
                cursor += 19;
                continue;
            }
            if (current.Text is "if" or "for" or "while" or "switch")
            {
                pendingConditional = true; statement.Clear();
                if (cursor + 1 < body.Count && body[cursor + 1].Text == "(")
                { cursor += 2; var depth = 1; for (; cursor < body.Count && depth > 0; cursor++) { if (body[cursor].Text == "(") depth++; if (body[cursor].Text == ")") depth--; } cursor--; }
                continue;
            }
            if (current.Text == "else") { pendingConditional = true; continue; }
            if (current.Text == "{")
            {
                if (scopes.Count >= MaximumExpressionDepth) throw new GraphException("MaterialScopeDepthLimit");
                scopes.Push((pendingConditional || scopes.Peek().Conditional, new(StringComparer.Ordinal))); pendingConditional = false; continue;
            }
            if (current.Text == "}")
            {
                if (scopes.Count <= 1) throw new GraphException("MaterialSurfaceScopeInvalid");
                foreach (var local in scopes.Pop().Locals)
                {
                    foreach (var key in values.Keys.Where(key => key == local.Key || key.StartsWith(local.Key + ".", StringComparison.Ordinal)).ToArray()) values.Remove(key);
                    foreach (var saved in local.Value) values[saved.Key] = saved.Value;
                }
                continue;
            }
            if (current.Text != ";") { statement.Add(current); continue; }
            if (++statements > MaximumFunctionStatements) throw new GraphException("MaterialStatementLimit");
            if (statement.Count == 0) continue;
            var declaration = statement.Count >= 2 && statement[0].Text is "float" or "vec2" or "vec3" or "vec4" or "mat2" or "S_SURFACE" or "S_MATERIAL_ATTRIBUTES" or "MaterialForNormalMap";
            if (declaration)
            {
                var name = statement[1].Text;
                if (scopes.Peek().Locals.ContainsKey(name)) throw new GraphException("MaterialSurfaceDeclarationAmbiguous");
                scopes.Peek().Locals[name] = values.Where(value => value.Key == name || value.Key.StartsWith(name + ".", StringComparison.Ordinal)).ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal);
            }
            var equals = statement.FindIndex(item => item.Text is "=" or "+=" or "-=" or "*=" or "/=");
            if (equals > 0)
            {
                var lhs = statement.Take(equals).ToList(); if (declaration) lhs.RemoveAt(0);
                var key = string.Concat(lhs.Select(item => item.Text));
                Value value;
                try
                {
                    value = projectionDepth is not null && key == projectionDepth.DepthVariable && statement[equals].Text == "="
                        ? new(ValueKind.PassDepthSample)
                        : new Expression(statement.Skip(equals + 1).ToList(), values, identityCalls,
                            projectionDepth?.LinearizeFunction, projectionDepth?.NormalizationDistance, tangentDecode, colorSamplers, viewRotation).Read();
                }
                catch (GraphException error) when (error.Message == "MaterialExpressionUnsupported") { value = Value.Unknown; }
                if (pendingConditional || scopes.Peek().Conditional) value = Value.Unknown;
                if (statement[equals].Text != "=") value = Binary(statement[equals].Text[..1], ReadValue(key, values), value);
                var node = ToNode(value);
                if (node is not null)
                {
                    var start = statement[equals + 1].Start; var end = statement[^1].End;
                    var offset = Encoding.UTF8.GetByteCount(source.Text!.AsSpan(0, start));
                    var length = Encoding.UTF8.GetByteCount(source.Text.AsSpan(start, end - start));
                    value = value with { Node = node with { SourceExtent = new(source.DecodedExtent.Container, source.DecodedExtent.Offset + offset, length) } };
                }
                var dot = key.LastIndexOf('.');
                if (dot > 0 && IsSwizzle(key[(dot + 1)..])) WriteComponents(key[..dot], key[(dot + 1)..], value, values);
                else
                {
                    foreach (var old in values.Keys.Where(old => old.StartsWith(key + ".", StringComparison.Ordinal)).ToArray()) values.Remove(old);
                    values[key] = value;
                }
            }
            statement.Clear(); pendingConditional = false;
        }
    }
    private static void WriteComponents(string target, string components, Value value, Dictionary<string, Value> values)
    {
        var indices = components.Select(c => "rgbaxyzw".IndexOf(c) % 4).ToArray();
        var previous = values.GetValueOrDefault(target, Value.Unknown);
        var width = Math.Max(previous.Width, indices.Max() + 1);
        if (width is < 1 or > 4 || value.Width != indices.Length) { values[target] = Value.Unknown; return; }
        var lanes = new Value[width];
        var aliases = new Dictionary<string, Value>(StringComparer.Ordinal) { ["old"] = previous, ["new"] = value };
        for (var i = 0; i < width; i++) lanes[i] = ReadValue("old." + "rgba"[i], aliases);
        for (var i = 0; i < indices.Length; i++) lanes[indices[i]] = value.Width == 1 ? value : ReadValue("new." + "rgba"[i], aliases);
        // Keep explicit lane values even if an unrelated lane is undefined.
        for (var i = 0; i < width; i++) values[target + "." + "rgba"[i]] = lanes[i];
        // Preserve the input graph on a contiguous vector assignment. Rebuilding
        // every lane adds a swizzle and a constructor per assignment.
        bool prefix = components is "rgb" or "xyz" or "rgba" or "xyzw" or "rg" or "xy";
        values[target] = prefix && width == value.Width ? value : JoinLanes(lanes);
        var rgb = prefix && value.Width == 3 ? value : JoinLanes(lanes.Take(3).ToArray());
        if (width >= 3) { values[target + ".rgb"] = rgb; values[target + ".xyz"] = rgb; }
    }
    private static void ValidateGraph(MaterialExpression root, List<Token> source, NativeShaderProgramLayout layout,
        TextureShaderSlotsDocument slots, CancellationToken token)
    {
        var stack = new Stack<(MaterialExpression Node, int Depth)>(); stack.Push((root, 0));
        var seen = new HashSet<MaterialExpression>(ReferenceEqualityComparer.Instance);
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested(); var (node, depth) = stack.Pop();
            if (depth > MaximumExpressionDepth) throw new GraphException("MaterialExpressionDepthLimit");
            if (!seen.Add(node)) continue;
            if (seen.Count > MaximumExpressionNodes) throw new GraphException("MaterialExpressionNodeLimit");
            if (node.Constants?.Any(value => !float.IsFinite(value)) == true) throw new GraphException("MaterialExpressionValueInvalid");
            if (node.TextureSlot is { } slot)
            {
                if (slot < 0 || slot >= slots.Slots.Count || !slots.Slots[slot].Reference.IsBound) throw new GraphException("MaterialSamplerSlotInvalid");
                if (MaterialFieldOffset(source, "s" + slot.ToString(CultureInfo.InvariantCulture)) != 32 + 4 * layout.AlignedScalarConstantCount + 4 * slot)
                    throw new GraphException("MaterialSamplerLayoutMismatch");
            }
            foreach (var child in node.Arguments) stack.Push((child, depth + 1));
        }
    }
    private static string SemanticKey(MaterialExpression root)
    {
        var cache = new Dictionary<MaterialExpression, string>(ReferenceEqualityComparer.Instance);
        string Key(MaterialExpression node)
        {
            if (cache.TryGetValue(node, out var value)) return value;
            var canonical = ((int)node.Operation).ToString(CultureInfo.InvariantCulture) + ":" + (int)node.ValueType + ":" + node.Input + ":" + node.TextureSlot + ":" + node.Components +
                ":" + string.Join(",", node.Constants?.Select(number => number.ToString("R", CultureInfo.InvariantCulture)) ?? []) + "(" + string.Join(";", node.Arguments.Select(Key)) + ")";
            value = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
            cache[node] = value; return value;
        }
        return Key(root);
    }
}
