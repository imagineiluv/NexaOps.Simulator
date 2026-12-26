using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop.ViewModels
{
    internal sealed class LogVariables
    {
        private static readonly Regex Token = new Regex(@"\{(?<key>[A-Za-z_][A-Za-z_0-9]*)(?::(?<arg>[^{}]{1,32}))?\}");
        private readonly Random _random = new Random();
        public string Text { get; set; } = "";
        public DateTime Clock { get; set; } = DateTime.Now;

        public string Expand(string value, int pass)
        {
            if (!value.Contains("{")) return value;
            var result = Token.Replace(value, match =>
            {
                var key = match.Groups["key"].Value;
                var arg = match.Groups["arg"].Value;
                if (key == "SEQ" && arg.All(c => c == '0'))
                    return pass.ToString(arg == "" ? "0" : arg, CultureInfo.InvariantCulture);
                if (key == "NOW" && Regex.IsMatch(arg, @"^[yMdHhmsf:/ ._-]+$"))
                    return Clock.ToString(arg, CultureInfo.InvariantCulture);
                if (key == "RAND" && int.TryParse(arg, out var max) && max > 0)
                    return _random.Next(max).ToString(CultureInfo.InvariantCulture);
                var values = Text.Split('\n').Select(l => l.TrimEnd('\r').Split(new[] { '=' }, 2))
                    .Where(p => p.Length == 2 && p[0].Trim() == key).ToArray();
                if (values.Length != 1 || arg != "") throw new FormatException("입력 변수 확인 필요 · " + key);
                return values[0][1];
            });
            if (result.Contains("{") || result.Contains("}")) throw new FormatException("입력 변수의 괄호를 확인하세요.");
            return result;
        }
    }

    /// <summary>원본의 잎 항목만 바꾼다. 형식, 숫자 배열 길이, 리스트 순서는 유지한다.</summary>
    public sealed class LogField : INotifyPropertyChanged
    {
        private readonly NamedItem _source;
        private readonly Action _changed;
        internal LogVariables Variables { get; set; } = new LogVariables();
        internal Action<LogField, string, string>? BeforeEdit { get; set; }
        internal bool Dynamic => Modified && Value.Contains("{");
        private string _value;

        internal LogField(NamedItem source, string path, string name, string? key, Action changed)
        {
            _source = source;
            _changed = changed;
            Name = name.Length == 0 ? path : name;
            Path = path;
            Key = key;
            Original = _value = SmlText.ValueOf(source.Item);
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public string Name { get; }
        public string Path { get; }
        public string Type => SmlText.TagOf(_source.Item.Format);
        public string Original { get; }
        public bool Modified => Value != Original;
        public bool Invalid => Error != null;
        public string? Error { get; private set; }
        internal string? Key { get; }
        internal NamedItem Current { get; private set; } = null!;

        public string Value
        {
            get => _value;
            set
            {
                if (_value == value) return;
                BeforeEdit?.Invoke(this, _value, value);
                _value = value;
                Validate();
            }
        }

        internal void Validate()
        {
            Error = null;
            Current = _source;
            if (Modified)
            {
                try
                {
                    var item = Parse(Value);
                    Current = new NamedItem(item, _source.Name);
                }
                catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is ArgumentException)
                {
                    Error = Name + " (" + Type + ") · " + (ex is FormatException && ex.Message.StartsWith("입력")
                        ? ex.Message : "형식 또는 허용 범위를 확인하세요.");
                }
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            _changed();
        }

        internal Item Parse(string text, int pass = 1)
        {
            text = Variables.Expand(text, pass);
            var format = _source.Item.Format;
            var item = SmlText.Build(format, text);
            if (format == SecsFormat.ASCII || format == SecsFormat.JIS8)
            {
                if (item.GetString() != text)
                    throw new FormatException("입력한 문자를 이 형식으로 보낼 수 없습니다.");
            }
            else if (item.Count != _source.Item.Count)
                throw new FormatException("입력할 값은 " + _source.Item.Count + "개입니다.");
            return item;
        }
    }

    internal sealed class LogDraft
    {
        private readonly LogEntry _original;
        private readonly List<LogField> _fields = new List<LogField>();
        private readonly Dictionary<NamedItem, LogField> _leaves = new Dictionary<NamedItem, LogField>();
        private readonly Action _changed;

        public LogDraft(LogEntry original, SmdItem? definition, Action changed)
        {
            _original = original;
            _changed = changed;
            if (original.Body != null) Visit(original.Body, definition, "1", null);
        }

        public IReadOnlyList<LogField> Fields => _fields;

        private bool Command => _original.Stream == 2 && _original.Function == 41;

        private void Visit(NamedItem node, SmdItem? definition, string path, string? parameter)
        {
            if (node.Item.Format != SecsFormat.List)
            {
                var name = parameter ?? (node.Name.Length > 0 ? node.Name : definition?.Name ?? string.Empty);
                if (Command && path == "1.1") name = "RCMD";
                if (_original.Stream == 6 && _original.Function == 11 && name.Length == 0)
                    name = path == "1.1" ? "DATAID" : path == "1.2" ? "CEID" : "";
                var key = parameter != null ? "CP:" + parameter : name.Length == 0 ? null : path + ":" + name;
                var field = new LogField(node, path, name, key, _changed);
                _fields.Add(field);
                _leaves.Add(node, field);
                return;
            }

            // S2F41의 CPNAME은 키로 보존하며, CPVAL만 편집한다.
            var pair = Command && path.StartsWith("1.2.", StringComparison.Ordinal) && path.Count(c => c == '.') == 2 &&
                node.Children.Count == 2 && node.Children[0].Item.Format == SecsFormat.ASCII;
            for (var i = 0; i < node.Children.Count; i++)
            {
                if (pair && i == 0) continue;
                SmdItem? child = null;
                if (definition?.Format == "L")
                    child = definition.Children.ElementAtOrDefault(definition.Repeats ? 0 : i);
                Visit(node.Children[i], child, path + "." + (i + 1), pair ? node.Children[0].Item.GetString() : null);
            }
        }

        public LogEntry Snapshot(LogField? replace = null, string? value = null, int pass = 0)
        {
            if (replace == null && !_fields.Any(f => f.Modified)) return _original;
            return _original.WithBody(Rebuild(_original.Body!, replace, value, pass), _original.Problem, _original.Notes);
        }

        private NamedItem Rebuild(NamedItem node, LogField? replace, string? value, int pass)
        {
            if (node.Item.Format != SecsFormat.List)
            {
                if (!_leaves.TryGetValue(node, out var f)) return node;
                if (f == replace) return new NamedItem(f.Parse(value!), node.Name);
                if (pass > 0 && f.Dynamic) return new NamedItem(f.Parse(f.Value, pass), node.Name);
                return f.Modified && f.Error is null ? f.Current : node;
            }
            var children = node.Children.Select(child => Rebuild(child, replace, value, pass)).ToArray();
            return new NamedItem(Item.L(children.Select(c => c.Item).ToArray()), node.Name, children);
        }
    }
}
