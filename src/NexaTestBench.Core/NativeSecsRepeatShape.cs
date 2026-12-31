using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;

namespace NexaTestBench.Core
{
    /// <summary>One explicit native SMD exemplar mapped without flattening a homogeneous repeating List.</summary>
    public sealed record NativeSecsRepeatDraft(JsonNode Body, IReadOnlyList<Example> Rows);

    /// <summary>Shared offline adapter for callers importing an explicitly selected SMD definition. Does not read a file or run a scenario.</summary>
    public static class NativeSecsRepeatShape
    {
        public static bool TryMap(SmdItem source, int maximumRepeat, out NativeSecsRepeatDraft? draft, out string? problem)
        {
            draft = null;
            problem = null;
            if (source is null || maximumRepeat is < 1 or > SecsShape.RepeatLimit)
            {
                problem = "Explicit bounded native repeat policy required.";
                return false;
            }
            var rows = new List<Example>();
            int visited = 0;
            try
            {
                JsonNode body = Visit(source, "", 0);
                if (SecsShape.Read(JsonSerializer.SerializeToElement(body)) is not { HasRepeats: true } shape)
                    throw new InvalidOperationException("Selected native SMD does not contain an unambiguous named repeated List.");
                shape.Expand(rows);
                draft = new NativeSecsRepeatDraft(body, rows.ToArray());
                return true;
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException or OverflowException or SmdException)
            {
                problem = error.Message;
                return false;
            }

            JsonNode Visit(SmdItem node, string prefix, int depth)
            {
                if (++visited > SecsShape.ExpansionNodeLimit || depth > SecsShape.RepeatDepthLimit)
                    throw new InvalidOperationException("Native SMD exemplar exceeds the repeat node/depth bound.");
                if (node.IsList)
                {
                    if (node.Repeats)
                    {
                        if (string.IsNullOrWhiteSpace(node.Name) || node.Children.Count == 0 || node.Children.Count > maximumRepeat)
                            throw new InvalidOperationException("Native repeated List requires a named, nonempty exemplar within the explicit bound.");
                        string path = prefix + node.Name;
                        rows.Add(new Example(path + ".#", new[] { node.Children.Count.ToString(CultureInfo.InvariantCulture) }));
                        JsonNode? template = null;
                        for (int i = 0; i < node.Children.Count; i++)
                        {
                            JsonNode child = Visit(node.Children[i], path + "[" + (i + 1).ToString(CultureInfo.InvariantCulture) + "].", depth + 1);
                            if (template is null) template = child;
                            else if (!JsonNode.DeepEquals(template, child))
                                throw new InvalidOperationException("Native repeated List exemplars disagree in structure or field identity.");
                        }
                        return new JsonObject { ["repeat"] = node.Name, ["min"] = 0, ["max"] = maximumRepeat, ["item"] = template };
                    }
                    if (node.Fixed && node.Count != node.Children.Count)
                        throw new InvalidOperationException("Native fixed List count differs from its concrete children.");
                    return new JsonArray(node.Children.Select(child => (JsonNode?)Visit(child, prefix, depth + 1)).ToArray());
                }

                if (string.IsNullOrWhiteSpace(node.Name) || node.HasPlaceholder || node.Format is not ("A" or "B" or "BOOLEAN" or "U1" or "U2" or "U4" or "U8" or "I1" or "I2" or "I4" or "I8" or "F4" or "F8"))
                    throw new InvalidOperationException("Native repeat leaf has no literal, supported, uniquely named scalar format.");
                if (node.Format == "A")
                {
                    if (node.Fixed || node.Value.Length > 4096 || node.Value.EndsWith(" ", StringComparison.Ordinal) ||
                        (node.Count is int maximum && maximum > 0 && node.Value.Length > maximum))
                        throw new InvalidOperationException("Native repeated ASCII requires representable literal non-fixed text without trailing padding.");
                }
                else if (!node.Fixed || node.Count != 1)
                    throw new InvalidOperationException("Native repeated non-ASCII fields require one fixed scalar, not an array.");

                // Native parser/encoder is the authority for scalar bytes, including binary and boolean spelling.
                Item item = node.ToItem();
                string value = item.Format switch
                {
                    SecsFormat.ASCII => item.GetString(),
                    SecsFormat.Binary when item.Count == 1 => item.RawData.Span[0].ToString(CultureInfo.InvariantCulture),
                    SecsFormat.Boolean when item.Count == 1 => item.GetValue<bool>() ? "true" : "false",
                    _ => SmlText.ValueOf(item)
                };
                JsonValue descriptor = JsonValue.Create(node.Name + ":" + node.Format)!;
                SecsShape scalar = SecsShape.Read(JsonSerializer.SerializeToElement(descriptor)) ??
                    throw new InvalidOperationException("Native repeated scalar name/type is not representable.");
                if (scalar.ValueOf(value) is not string literal || !scalar.MatchesRepeatScalar(item) ||
                    !item.Equals(SmlText.Build(SmlText.FormatOf(node.Format), literal)))
                    throw new InvalidOperationException("Native repeated scalar cannot round-trip as the TestBench literal unchanged.");
                rows.Add(new Example(prefix + node.Name, new[] { value }));
                return descriptor;
            }
        }
    }
}
