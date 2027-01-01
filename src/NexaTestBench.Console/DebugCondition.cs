using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace NexaTestBench.ConsoleHost {

/// <summary>Bounded comparisons over a single read-only watch snapshot.</summary>
internal sealed class DebugCondition
{
    private delegate bool Predicate(IReadOnlyDictionary<string, decimal> snapshot);
    private readonly Predicate evaluate;
    public string Text { get; }
    private static readonly Regex Token = new(@"[\p{L}_][\p{L}\p{N}_.]*|-?[0-9]+(?:\.[0-9]+)?|==|!=|<=|>=|[<>()]|\S",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));

    public DebugCondition(string expression)
    {
        if (expression.Length > 256) throw new ArgumentException("Condition exceeds 256 characters.");
        Text = expression;
        var tokens = Token.Matches(expression).Cast<Match>().Select(m => m.Value).ToArray();
        int at = 0;
        evaluate = Or();
        if (at != tokens.Length) throw Invalid();

        static ArgumentException Invalid() => new("Expected a comparison of step.*, tag.* or var.* with a number or boolean. Use AND, OR, NOT and parentheses.");
        string Next() => at < tokens.Length ? tokens[at++] : throw Invalid();
        bool Take(string word)
        {
            if (at >= tokens.Length || !tokens[at].Equals(word,StringComparison.OrdinalIgnoreCase)) return false;
            at++;
            return true;
        }
        Predicate Or()
        {
            Predicate result = And();
            while (Take("OR"))
            {
                Predicate left = result, right = And();
                result = s => left(s) || right(s);
            }
            return result;
        }
        Predicate And()
        {
            Predicate result = Atom();
            while (Take("AND"))
            {
                Predicate left = result, right = Atom();
                result = s => left(s) && right(s);
            }
            return result;
        }
        Predicate Atom()
        {
            if (Take("NOT"))
            {
                Predicate inner = Atom();
                return s => !inner(s);
            }
            if (Take("("))
            {
                Predicate inner = Or();
                if (!Take(")")) throw Invalid();
                return inner;
            }
            string key = Next(), op = Next(), literal = Next();
            if (key is not ("step.index" or "step.completed" or "step.inbox") &&
                !(key.Length > 4 && (key.StartsWith("tag.",StringComparison.Ordinal) || key.StartsWith("var.",StringComparison.Ordinal)))) throw Invalid();
            if (op is not ("==" or "!=" or ">" or "<" or ">=" or "<=")) throw Invalid();
            decimal value;
            if (bool.TryParse(literal,out bool flag)) value = flag ? 1 : 0;
            else if (!decimal.TryParse(literal,NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value)) throw Invalid();
            return snapshot =>
            {
                if (!snapshot.TryGetValue(key,out decimal actual)) throw new KeyNotFoundException("Unavailable watch value: " + key);
                return op switch
                {
                    "==" => actual == value, "!=" => actual != value, ">" => actual > value, "<" => actual < value,
                    ">=" => actual >= value, _ => actual <= value
                };
            };
        }
    }

    public bool Matches(IReadOnlyDictionary<string,decimal> snapshot) => evaluate(snapshot);
}
}
