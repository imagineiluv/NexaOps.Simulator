using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;

namespace NexaTestBench.Core
{
    /// <summary>Concrete wire shape and scalar examples; repeat metadata is deliberately not a wire field.</summary>
    public sealed record SecsExpansion(SecsShape Body, IReadOnlyList<Example> WireExamples);

    public sealed partial class SecsShape
    {
        public const int RepeatLimit = 64;
        public const int RepeatDepthLimit = 16;
        public const int ExpansionNodeLimit = 2048;
        private const int ScalarCharsLimit = 4096;
        private const int TotalCharsLimit = 1024 * 1024;
        private static readonly Regex Identifier = new(@"^[\p{L}_][\p{L}\p{N}_]{0,63}\z", RegexOptions.CultureInvariant);
        private static readonly Regex Indexed = new(@"^(?:[\p{L}_][\p{L}\p{N}_]{0,63}\[[1-9][0-9]?\]\.)+[\p{L}_][\p{L}\p{N}_]{0,63}\z", RegexOptions.CultureInvariant);
        private static readonly Regex CountText = new(@"^(?:0|[1-9][0-9]?)\z", RegexOptions.CultureInvariant);

        public static bool IsIndexedField(string name) => Indexed.IsMatch(name);
        public static bool IsCountField(string name) => name.EndsWith(".#", StringComparison.Ordinal);

        private bool ValidRepeatTemplate()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            int nodes = 0;
            if (!Visit(this, "", 0)) return false;
            try { DefaultRepeatRows(); return true; }
            catch (InvalidOperationException) { return false; }

            bool Visit(SecsShape node, string prefix, int depth)
            {
                if (++nodes > ExpansionNodeLimit || depth > RepeatDepthLimit) return false;
                if (node.RepeatItem is SecsShape child)
                    return names.Add(prefix + node.RepeatName + ".#") && Visit(child, prefix + node.RepeatName + "[].", depth + 1);
                if (node.Items is { } list) return list.All(part => Visit(part, prefix, depth + 1));
                // Legacy fixed fields outside repeats may contain spaces. Reserved separators are not permitted
                // in this new shape grammar, so independently named paths cannot collide with generated ones.
                return node.Name is string field && field.Length <= 128 && field.IndexOfAny(new[] { '.', '[', ']', '#', '\r', '\n', '\0' }) < 0 &&
                    (prefix.Length == 0 || Identifier.IsMatch(field)) && names.Add(prefix + field);
            }
        }

        /// <summary>Expand the explicitly supplied count rows for this one message occurrence. Count rows never enter WireExamples.</summary>
        public SecsExpansion Expand(IReadOnlyList<Example> rows)
        {
            if (!HasRepeats) return new(this, rows);
            var wire = new List<Example>();
            int index = 0, nodes = 0, chars = 0;
            SecsShape body = Visit(this, "", 0);
            if (index != rows.Count) throw new InvalidOperationException("Unexpected additional SECS repeat item rows.");
            return new(body, wire);

            Example Next(string name)
            {
                if (index >= rows.Count || rows[index].Name != name || rows[index].Values.Count == 0)
                    throw new InvalidOperationException("Expected SECS item row: " + name);
                Example row = rows[index++];
                foreach (string value in row.Values)
                {
                    if (value.Length > ScalarCharsLimit || chars > TotalCharsLimit - value.Length)
                        throw new InvalidOperationException("SECS repeat example size exceeds its bound: " + name);
                    chars += value.Length;
                }
                return row;
            }

            SecsShape Visit(SecsShape node, string prefix, int depth)
            {
                if (++nodes > ExpansionNodeLimit || depth > RepeatDepthLimit)
                    throw new InvalidOperationException("SECS repeat expansion exceeds its node/depth bound.");
                if (node.RepeatItem is SecsShape template)
                {
                    string path = prefix + node.RepeatName;
                    Example count = Next(path + ".#");
                    if (count.Values.Count != 1 || !CountText.IsMatch(count.Value) ||
                        !int.TryParse(count.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int length) ||
                        length < node.MinimumRepeat || length > node.MaximumRepeat)
                        throw new InvalidOperationException($"SECS repeat count outside [{node.MinimumRepeat},{node.MaximumRepeat}] or not one explicit integer: {path}.#");
                    var children = new List<SecsShape>(length);
                    for (int n = 1; n <= length; n++)
                        children.Add(Visit(template, path + "[" + n.ToString(CultureInfo.InvariantCulture) + "].", depth + 1));
                    return new SecsShape(children.ToArray());
                }
                if (node.Items is { } list) return new SecsShape(list.Select(part => Visit(part, prefix, depth + 1)).ToArray());
                string name = prefix + node.Name;
                Example actual = Next(name);
                var scalar = new SecsShape(name, node.Type!);
                foreach (string written in actual.Values)
                    if (!scalar.ValidRepeatLiteral(written))
                        throw new InvalidOperationException("SECS repeat field value is not a bounded literal of type " + scalar.Type + ": " + name);
                wire.Add(actual);
                return scalar;
            }
        }

        /// <summary>Minimum-count examples for an empty editor draft; no existing counts or values are overwritten.</summary>
        public IReadOnlyList<Example> DefaultRepeatRows()
        {
            var rows = new List<Example>();
            int nodes = 0;
            Visit(this, "", 0);
            return rows;

            void Visit(SecsShape node, string prefix, int depth)
            {
                if (++nodes > ExpansionNodeLimit || depth > RepeatDepthLimit)
                    throw new InvalidOperationException("Minimum SECS repeat expansion exceeds its bound.");
                if (node.RepeatItem is SecsShape template)
                {
                    string path = prefix + node.RepeatName;
                    rows.Add(new Example(path + ".#", new[] { node.MinimumRepeat.ToString(CultureInfo.InvariantCulture) }));
                    for (int n = 1; n <= node.MinimumRepeat; n++)
                        Visit(template, path + "[" + n.ToString(CultureInfo.InvariantCulture) + "].", depth + 1);
                }
                else if (node.Items is { } list)
                    foreach (SecsShape part in list) Visit(part, prefix, depth + 1);
                else rows.Add(new Example(prefix + node.Name, new[]
                {
                    node.Type![0] == 'A' ? "VALUE1"[..Math.Min(6, node.Length ?? 6)] : node.Type == "BOOLEAN" ? "true" : "1"
                }));
            }
        }

        private bool ValidRepeatLiteral(string written)
        {
            if (written.Length > ScalarCharsLimit || ValueOf(written) is not string value) return false;
            try
            {
                string tag = Type![0] == 'A' ? "A" : Type;
                Item item = SmlText.Build(SmlText.FormatOf(tag), tag == "A" ? value.PadRight(Length ?? 0) : value);
                return MatchesRepeatScalar(item);
            }
            catch (Exception error) when (error is FormatException or OverflowException or InvalidOperationException or ArgumentException) { return false; }
        }

        /// <summary>Strict repeated-body leaf validation, including primitive scalar cardinality and fixed ASCII length.</summary>
        public bool MatchesRepeatScalar(Item item)
        {
            if (Type is not string type || item.Format != SmlText.FormatOf(type[0] == 'A' ? "A" : type)) return false;
            if (type[0] == 'A')
                return item.Count <= ScalarCharsLimit && (Length is not int length || item.Count == length) &&
                    item.GetString().All(ch => ch is >= ' ' and <= '~');
            if (item.Count != 1) return false;
            return item.Format switch
            {
                SecsFormat.F4 => !float.IsNaN(item.GetValue<float>()) && !float.IsInfinity(item.GetValue<float>()),
                SecsFormat.F8 => !double.IsNaN(item.GetValue<double>()) && !double.IsInfinity(item.GetValue<double>()),
                _ => true
            };
        }

        /// <summary>Observe actual repetition counts and indexed scalar identities using the same native SML parser as the simulator.</summary>
        public IReadOnlyList<KeyValuePair<string, string>>? ObserveRepeatSml(string text)
        {
            if (!HasRepeats || text.Length > TotalCharsLimit) return null;
            try
            {
                var notes = new List<string>();
                NamedItem parsed = SmlText.Read(text, notes);
                if (LostText(parsed)) return null;
                Item root = parsed.Item;
                if (notes.Count != 0) return null;
                var observed = new List<KeyValuePair<string, string>>();
                int nodes = 0;
                return Visit(this, root, "", 0) ? observed : null;

                bool LostText(NamedItem item) => item.HasLostText || item.Children.Any(LostText);

                bool Visit(SecsShape node, Item actual, string prefix, int depth)
                {
                    if (++nodes > ExpansionNodeLimit || depth > RepeatDepthLimit) return false;
                    if (node.RepeatItem is SecsShape template)
                    {
                        if (actual.Format != SecsFormat.List || actual.Count < node.MinimumRepeat || actual.Count > node.MaximumRepeat) return false;
                        string path = prefix + node.RepeatName;
                        observed.Add(new(path + ".#", actual.Count.ToString(CultureInfo.InvariantCulture)));
                        for (int n = 0; n < actual.Count; n++)
                            if (!Visit(template, actual.Items[n], path + "[" + (n + 1).ToString(CultureInfo.InvariantCulture) + "].", depth + 1)) return false;
                        return true;
                    }
                    if (node.Items is { } list)
                    {
                        if (actual.Format != SecsFormat.List || actual.Count != list.Count) return false;
                        for (int n = 0; n < list.Count; n++)
                            if (!Visit(list[n], actual.Items[n], prefix, depth + 1)) return false;
                        return true;
                    }
                    if (!node.MatchesRepeatScalar(actual)) return false;
                    string value = actual.Format switch
                    {
                        SecsFormat.ASCII => actual.GetString().TrimEnd(' '),
                        SecsFormat.Binary => actual.RawData.Span[0].ToString(CultureInfo.InvariantCulture),
                        SecsFormat.Boolean => actual.GetValue<bool>() ? "true" : "false",
                        SecsFormat.F4 => actual.GetValue<float>().ToString(CultureInfo.InvariantCulture),
                        SecsFormat.F8 => actual.GetValue<double>().ToString(CultureInfo.InvariantCulture),
                        SecsFormat.I1 or SecsFormat.I2 or SecsFormat.I4 or SecsFormat.I8 => actual.GetValueAt<long>(0).ToString(CultureInfo.InvariantCulture),
                        _ => actual.GetValueAt<ulong>(0).ToString(CultureInfo.InvariantCulture)
                    };
                    observed.Add(new(prefix + node.Name, value));
                    return true;
                }
            }
            catch (Exception error) when (error is FormatException or OverflowException or ArgumentException or InvalidOperationException or SmdException) { return null; }
        }
    }
}
