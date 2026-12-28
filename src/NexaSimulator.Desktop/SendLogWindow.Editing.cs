using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexaSimulator.Desktop.ViewModels;

namespace NexaSimulator.Desktop
{
    public partial class SendLogWindow
    {
        private readonly LogVariables _variables = new LogVariables();
        private readonly Stack<List<EditChange>> _undo = new Stack<List<EditChange>>();
        private readonly Stack<List<EditChange>> _redo = new Stack<List<EditChange>>();
        private readonly Dictionary<string, List<string>> _recent = new Dictionary<string, List<string>>();
        private bool _restoring;
        private List<EditChange>? _batch;
        private LogField? SelectedField => FieldGrid.SelectedItem as LogField;

        private sealed class EditChange
        {
            public SendLogRow Row = null!;
            public LogField Field = null!;
            public string Before = "";
            public string After = "";
        }

        private void Prepare(SendLogRow row)
        {
            foreach (var field in row.Fields)
            {
                if (field.BeforeEdit != null) continue;
                field.Variables = _variables;
                field.BeforeEdit = (f, old, value) =>
                {
                    if (_restoring) return;
                    var change = new EditChange { Row = row, Field = f, Before = old, After = value };
                    _redo.Clear();
                    if (_batch != null) _batch.Add(change);
                    else _undo.Push(new List<EditChange> { change });
                };
            }
        }

        private void MultiEdit(Action edit)
        {
            _bulk = true;
            _batch = new List<EditChange>();
            try { edit(); }
            finally
            {
                if (_batch.Count > 0) _undo.Push(_batch);
                _batch = null;
                _bulk = false;
                Input.IsLocked = Practice || HasChanges;
                QueueDraft();
                ShowPicked();
                RefreshDetail();
            }
        }

        private void Restore(Stack<List<EditChange>> source, Stack<List<EditChange>> destination, bool undo)
        {
            if (source.Count == 0 || IsSending) return;
            var changes = source.Pop();
            _restoring = true;
            try
            {
                MultiEdit(() =>
                {
                    foreach (var change in undo ? changes.AsEnumerable().Reverse() : changes)
                        change.Field.Value = undo ? change.Before : change.After;
                });
                RowGrid.SelectedItem = changes[0].Row;
                FilterFields();
                destination.Push(changes);
                ShowState();
            }
            finally { _restoring = false; }
        }

        private void OnUndo(object sender, RoutedEventArgs e) => Restore(_undo, _redo, true);
        private void OnRedo(object sender, RoutedEventArgs e) => Restore(_redo, _undo, false);

        private void OnToggleSource(object sender, RoutedEventArgs e)
        {
            var hide = SourceTabs.IsVisible;
            SourceTabs.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            SourceColumn.MinWidth = hide ? 0 : 300;
            SourceColumn.Width = new GridLength(hide ? 0 : 33, GridUnitType.Star);
            ToggleSource.Content = hide ? "원문 펼치기" : "원문 접기";
            SourceDivider.IsEnabled = !hide;
        }

        private void OnVariablesChanged(object sender, RoutedEventArgs e)
        {
            _variables.Text = VariablesBox.Text;
            if (FieldGrid == null || _restoring) return;
            MultiEdit(() =>
            {
                foreach (var row in _rows.Where(r => r.Changes > 0))
                    foreach (var f in row.Fields.Where(f => f.Dynamic)) f.Validate();
            });
        }

        private void FilterFields()
        {
            if (FieldGrid == null) return;
            var search = SearchField.Text.Trim();
            FieldGrid.ItemsSource = Current?.Fields.Where(f => (OnlyEdited.IsChecked != true || f.Modified) &&
                (f.Name + " " + f.Path + " " + f.Value + " " + f.Original).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (FieldGrid.Items.Count > 0) FieldGrid.SelectedIndex = 0;
        }

        private void OnSearch(object sender, RoutedEventArgs e) { FilterFields(); RefreshDetail(); }

        private void OnResetField(object sender, RoutedEventArgs e)
        {
            if (SelectedField is LogField f) f.Value = f.Original;
            FilterFields();
        }

        private void OnValueBlur(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!(sender is TextBox box) || !(box.DataContext is LogField f) || !f.Modified || f.Invalid) return;
            var key = f.Name + "/" + f.Type;
            if (!_recent.TryGetValue(key, out var values)) _recent[key] = values = new List<string>();
            values.Remove(f.Value);
            values.Insert(0, f.Value);
            if (values.Count > 10) values.RemoveAt(10);
            Suggest();
        }

        private void Suggest()
        {
            if (Suggestions == null) return;
            var f = SelectedField;
            var list = new List<string>();
            if (f != null && _recent.TryGetValue(f.Name + "/" + f.Type, out var recent)) list.AddRange(recent);
            if (f?.Name == "RCMD") list.AddRange(new[] { "START", "STOP", "PAUSE", "RESUME" });
            Suggestions.ItemsSource = list.Distinct().ToList();
            Suggestions.IsEnabled = list.Count > 0;
        }

        private void OnSuggestion(object sender, SelectionChangedEventArgs e)
        {
            if (SelectedField != null && Suggestions.SelectedItem is string value)
            {
                SelectedField.Value = value;
                Suggestions.SelectedIndex = -1;
            }
        }

        private void OnHex(object sender, RoutedEventArgs e)
        {
            var f = SelectedField;
            if (f == null || f.Invalid || f.Dynamic || (f.Type != "B" && f.Type != "U1"))
            {
                ChangeSummary.Text = "B 또는 U1 항목을 선택하세요.";
                return;
            }
            var hex = f.Value.IndexOf("0x", StringComparison.OrdinalIgnoreCase) < 0;
            f.Value = string.Join(" ", f.Parse(f.Value).RawData.ToArray().Select(b => hex ? "0x" + b.ToString("X2") : b.ToString()));
        }

        private void OnPaste(object sender, RoutedEventArgs e)
        {
            try { PasteFields(Clipboard.GetText()); }
            catch (System.Runtime.InteropServices.ExternalException) { ChangeSummary.Text = "클립보드를 열 수 없습니다."; }
        }

        public void PasteFields(string text)
        {
            if (IsSending || Current == null || text.Length == 0) return;
            var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            var fields = FieldGrid.Items.Cast<LogField>().ToArray();
            var index = Math.Max(0, FieldGrid.SelectedIndex);
            var values = new Dictionary<LogField, string>();
            foreach (var line in lines)
            {
                var cells = line.Split('\t');
                var matches = cells.Length == 2 ? fields.Where(f => f.Name == cells[0] || f.Path == cells[0]).ToArray()
                    : cells.Length == 1 && index < fields.Length ? new[] { fields[index++] } : Array.Empty<LogField>();
                if (matches.Length != 1 || values.ContainsKey(matches[0]))
                {
                    ChangeSummary.Text = "항목 중복, 누락 또는 범위 초과 · 변경하지 않았습니다.";
                    return;
                }
                values[matches[0]] = cells.Last();
            }
            MultiEdit(() => { foreach (var pair in values) pair.Key.Value = pair.Value; });
        }
    }
}
