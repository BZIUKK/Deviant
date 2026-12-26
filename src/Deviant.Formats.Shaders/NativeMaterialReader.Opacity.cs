namespace Deviant.Formats.Shaders;

public sealed partial class NativeMaterialReader
{
    // Some forward passes copy coverage to a local after applying decals and
    // lighting. Prove that each intervening call preserves the material's alpha.
    private static bool ForwardsPixelOpacity(IReadOnlyList<Token> source, IReadOnlyList<Token> main,
        string result, CancellationToken token)
    {
        int read = -1, start = -1;
        for (int i = 1; i + 3 < main.Count; i++)
        {
            if (main[i].Text != result) continue;
            if (main[i + 1].Text == "=" && main[i + 2].Text == "ComputeHypershade") start = i;
            if (main[i + 1].Text != "." || main[i + 2].Text != "transparency") continue;
            if (read >= 0 || i < 3 || main[i - 3].Text != "float" || main[i - 1].Text != "=" ||
                main[i + 3].Text != ";") return false;
            read = i;
        }
        if (start < 1 || read <= start || !IsIdentifier(main[start - 1].Text) ||
            main.Any(t => t.Text is "if" or "else" or "return" or "discard" or "switch" or "for" or "while" or "?"))
            return false;
        string type = main[start - 1].Text, alias = main[read - 2].Text;
        if (!IsIdentifier(alias) || main.Count(t => t.Text == alias) != 2) return false;
        var outputs = TopLevelVec4Outputs(source);
        if (outputs.Count != 1 || main.Any(t => IsPixelOutput(t.Text, outputs))) return false;
        var output = outputs.Single();
        int alphaWrites = 0;
        for (int i = 0; i + 3 < source.Count; i++)
        {
            if (source[i].Text != output) continue;
            if (IsAssignmentOperator(source[i + 1].Text) || IncrementAt(source, i + 1) ||
                IncrementAt(source, i - 2)) return false;
            if (source[i + 1].Text != ".")
            {
                if (source[i + 1].Text != ";") return false;
                continue;
            }
            var channel = source[i + 2].Text;
            if (!channel.Contains('a') && !channel.Contains('w')) continue;
            if (source[i + 3].Text != "=" || ++alphaWrites != 1) return false;
            if (i + 4 < source.Count && source[i + 4].Text == "saturate" && !HasScalarSaturate(source))
                return false;
        }
        if (alphaWrites != 1) return false;

        // A field read or write on another member cannot replace transparency.
        // A whole-struct call can, even with no assignment at the call site.
        int calls = 0;
        for (int i = start + 1; i < read; i++)
        {
            if (main[i].Text != result) continue;
            if (main[i + 1].Text == ".") continue;
            token.ThrowIfCancellationRequested();
            bool replacement = main[i + 1].Text == "=";
            int open = replacement ? i + 3 : i - 1;
            if (!replacement)
            {
                if (main[i - 1].Text is not ("(" or ",")) return false;
                while (open > start && main[open].Text is not ("(" or ";" or ")")) open--;
            }
            if (open <= start || main[open].Text != "(" || ++calls > 16 ||
                !TryArguments(main, open, out var args, out var close) || close >= read ||
                main[close + 1].Text != ";") return false;
            int argument = args.FindIndex(a => a.Count == 1 && a[0].Text == result);
            if (argument < 0 || args.SelectMany(a => a).Count(t => t.Text == result) != 1 ||
                !PreservesOpacity(source, main[open - 1].Text, type, args.Count, argument, replacement, outputs))
                return false;
            i = close;
        }

        var forwarded = HelperPixelAlphaWrites(source, main, result, outputs,
            (expression, use) => use > read && expression.Count == 1 && expression[0].Text == alias);
        return forwarded is { Writes: 1, Qualified: true };
    }

    private static bool HasScalarSaturate(IReadOnlyList<Token> source)
    {
        var overloads = ReadShaderFunctions(source).Where(f => f.Name == "saturate" &&
            f.ReturnType == "float" && f.ParameterTypes is ["float"]).ToArray();
        if (overloads is not [var scalar]) return false;
        string value = scalar.ParameterNames[0];
        var body = Concat(scalar.Body);
        return body == $"returnisnan({value})?0.0:clamp({value},0.0,1.0);" ||
            body == $"returnclamp({value},0.0,1.0);";
    }

    private static bool PreservesOpacity(IReadOnlyList<Token> source, string name, string type,
        int arity, int argument, bool replacement, IReadOnlySet<string> outputs)
    {
        // Resolve by material type as well as arity. The scalar/vector overload
        // of a lighting function can have the same name and number of inputs.
        bool matched = false;
        for (int i = 1; i + 2 < source.Count; i++)
        {
            if (source[i].Text != name || source[i + 1].Text != "(" ||
                !TryArguments(source, i + 1, out var parameters, out int end) ||
                end + 1 >= source.Count || source[end + 1].Text != "{" || parameters.Count != arity) continue;
            var parameter = parameters[argument];
            if (parameter.Count < 2 || parameter[^2].Text != type) continue;
            if (matched || parameter.Count > 3 || parameter.Count == 3 &&
                parameter[0].Text is not ("const" or "in" or "inout")) return false;
            matched = true;
            string variable = parameter[^1].Text;
            var body = Block(source, end + 1, out _);
            if (body is null || body.Any(t => IsPixelOutput(t.Text, outputs))) return false;
            if (replacement && (source[i - 1].Text != type || body.Count < 3 ||
                body[^3].Text != "return" || body[^2].Text != variable || body[^1].Text != ";" ||
                body.Count(t => t.Text == "return") != 1)) return false;
            if (!replacement && parameter[0].Text != "inout") continue;
            for (int j = 0; j < body.Count; j++)
            {
                if (body[j].Text != variable || replacement && j == body.Count - 2) continue;
                if (j + 2 >= body.Count || body[j + 1].Text != "." ||
                    body[j + 2].Text == "transparency") return false;
            }
        }
        return matched;
    }

    private static bool HasVertexColorVarying(IReadOnlyList<Token> source)
    {
        string? varying = null;
        for (int i = 0; i + 3 < source.Count; i++)
        {
            if (source[i].Text != "Surface" || source[i + 1].Text != "." ||
                source[i + 2].Text != "fVertexColor" || !IsAssignmentOperator(source[i + 3].Text)) continue;
            if (varying is not null || source[i + 3].Text != "=" || i + 5 >= source.Count ||
                source[i + 5].Text != ";") return false;
            varying = source[i + 4].Text;
        }
        if (varying is null || source.Count(t => t.Text == varying) != 2) return false;
        for (int i = 0; i + 9 < source.Count; i++)
            if (source[i].Text == "layout" && source[i + 1].Text == "(" && source[i + 2].Text == "location" &&
                source[i + 3].Text == "=" && source[i + 4].Text == "3" && source[i + 5].Text == ")" &&
                source[i + 6].Text == "in" && source[i + 7].Text == "vec4" && source[i + 8].Text == varying &&
                source[i + 9].Text == ";")
                return true;
        return false;
    }
}
