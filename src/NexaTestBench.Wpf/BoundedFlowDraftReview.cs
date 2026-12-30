using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf
{
    internal sealed record BoundedFlowSourceRow(int Index, string Label, string Kind, bool Visible)
    {
        public int Number => Index + 1;
        public string Choice => $"{Number}번 · {Label}";
        public string Visibility => Visible ? "표시" : "숨김";
    }

    /// <summary>펼친 결과의 한 줄. 안에서는 0부터 세지만 화면에는 원본 단계 표처럼 1부터 센 번호를 보인다.</summary>
    internal sealed record BoundedFlowOutputRow(int SourceIndex, int Occurrence, int? OutputIndex, string State, string OccurrenceId, string Label)
    {
        public int SourceNumber => SourceIndex + 1;
        public string OutputNumber => OutputIndex is int index ? $"{index + 1}번" : "없음";

        public static BoundedFlowOutputRow Of(ScenarioFlowOccurrence row, IReadOnlyList<BoundedFlowSourceRow> source) =>
            new(row.SourceIndex, row.Occurrence, row.OutputIndex, TextOf(row.Disposition), row.OccurrenceId,
                row.SourceIndex >= 0 && row.SourceIndex < source.Count ? source[row.SourceIndex].Label : string.Empty);

        public static string TextOf(ScenarioFlowDisposition disposition) => disposition switch
        {
            ScenarioFlowDisposition.Selected => "선택",
            ScenarioFlowDisposition.NotSelected => "미선택",
            _ => "숨김",
        };
    }

    internal sealed record BoundedFlowMode(string Id, string Name)
    {
        public string Choice => $"{Name} ({Id})";
    }

    internal sealed record BoundedFlowOperation(ScenarioRepeatBlock? Repeat, ScenarioModeBranchBlock? Branch)
    {
        public string Description => Repeat is { } r
            ? $"반복: {Range(r.StartIndex, r.Count)} 단계를 {r.RepeatCount}회"
            : Branch is { } b
                ? $"분기: 시험 방식 {b.ModeEquals}에서 {Range(b.StartIndex, b.ThenCount)}, 다른 시험 방식에서 {Range((long)b.StartIndex + b.ThenCount, b.ElseCount)}"
                : string.Empty;

        private static string Range(long start, int count) => count == 1 ? $"{start + 1}번" : $"{start + 1}~{start + count}번";
    }

    /// <summary>Immutable source snapshot and explicit operation list. No file or connection access.</summary>
    internal sealed class BoundedFlowDraftReview
    {
        private readonly string _source;
        private readonly string _modeId;
        private readonly string _scenarioId;
        private readonly Func<string>? _currentSource;
        private readonly List<BoundedFlowOperation> _operations = new();
        private ScenarioFlowDraftResult? _preview;

        public BoundedFlowDraftReview(string profileJson, string modeId, string scenarioId, Func<string>? currentSource = null)
        {
            if (profileJson is null) throw new ArgumentNullException(nameof(profileJson));
            (_source, _modeId, _scenarioId, _currentSource) = (profileJson, modeId, scenarioId, currentSource);
            if (profileJson.Length > ScenarioFlowDraftCompiler.MaximumProfileBytes ||
                Encoding.UTF8.GetByteCount(profileJson) > ScenarioFlowDraftCompiler.MaximumProfileBytes)
            {
                SourceProblems = new[] { "원본 프로필이 1 MiB 제한을 초과합니다." };
                return;
            }
            SourceRevision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileJson))).ToLowerInvariant();
            ProfileReadResult parsed = ProfileFile.Read(profileJson);
            if (parsed.Profile is not Profile profile)
            {
                SourceProblems = parsed.Problems;
                return;
            }
            if (profile.FlowLocalOnly)
            {
                SourceProblems = new[] { "분기 / 반복 초안이 아닌 원본 프로필을 선택하세요." };
                return;
            }
            TestMode? mode = profile.Modes.FirstOrDefault(item => item.Id == modeId);
            Scenario? scenario = mode is null ? null : profile.ScenariosOf(mode).FirstOrDefault(item => item.Id == scenarioId);
            if (mode is null || scenario is null)
            {
                SourceProblems = new[] { "선택한 시험 방식 또는 시나리오가 원본 프로필과 일치하지 않습니다." };
                return;
            }
            SourceTitle = $"{profile.Name} · {mode.Name} ({mode.Id}) · {scenario.Name} ({scenario.Id})";
            var plan = new ScenarioPlan(profile, mode, scenario);
            SourceRows = Enumerable.Range(0, scenario.Steps.Count).Select(index =>
                new BoundedFlowSourceRow(index, StepText.NameOf(scenario.Steps[index], profile), StepText.ShortKindOf(plan.KindOf(index)), plan.Visible.Contains(index))).ToArray();
            Modes = profile.Modes.Select(item => new BoundedFlowMode(item.Id, item.Name)).ToArray();
        }

        public string SourceRevision { get; } = string.Empty;
        public string SourceTitle { get; } = string.Empty;
        public IReadOnlyList<string> SourceProblems { get; } = Array.Empty<string>();
        public IReadOnlyList<BoundedFlowSourceRow> SourceRows { get; } = Array.Empty<BoundedFlowSourceRow>();
        public IReadOnlyList<BoundedFlowMode> Modes { get; } = Array.Empty<BoundedFlowMode>();
        public IReadOnlyList<BoundedFlowOperation> Operations => _operations.AsReadOnly();

        public bool AddRepeat(int start, int count, int repeat)
        {
            if (_operations.Count >= ScenarioFlowDraftCompiler.MaximumSteps) return false;
            _operations.Add(new(new(start, count, repeat), null));
            Invalidate();
            return true;
        }

        public bool AddBranch(int start, int thenCount, int elseCount, string modeEquals)
        {
            if (_operations.Count >= ScenarioFlowDraftCompiler.MaximumSteps) return false;
            _operations.Add(new(null, new(start, thenCount, elseCount, modeEquals)));
            Invalidate();
            return true;
        }

        public void RemoveAt(int index)
        {
            if (index < 0 || index >= _operations.Count) return;
            _operations.RemoveAt(index);
            Invalidate();
        }

        public void Invalidate() => _preview = null;

        private bool SourceUnchanged()
        {
            if (_currentSource is null) return true;
            try { return string.Equals(_currentSource(), _source, StringComparison.Ordinal); }
            catch (Exception) { return false; }
        }

        public ScenarioFlowDraftResult Preview()
        {
            Invalidate();
            if (SourceProblems.Count != 0) return Refuse(SourceProblems);
            if (!SourceUnchanged()) return Refuse(new[] { "원본이 변경되었습니다. 창을 닫고 변경된 원본에서 다시 생성하세요." });
            ScenarioFlowDraftResult result = ScenarioFlowDraftCompiler.Compile(new(
                _source, _modeId, _scenarioId,
                _operations.Select(operation => operation.Repeat).OfType<ScenarioRepeatBlock>().ToArray(),
                _operations.Select(operation => operation.Branch).OfType<ScenarioModeBranchBlock>().ToArray()));
            if (result.IsSuccess && result.RequiresReview && result.SourceRevision == SourceRevision)
                _preview = result;
            return result;
        }

        public ScenarioFlowDraftResult? Accept()
        {
            if (!SourceUnchanged()) Invalidate();
            return _preview is { IsSuccess: true, RequiresReview: true } ? _preview : null;
        }

        private ScenarioFlowDraftResult Refuse(IReadOnlyList<string> problems) =>
            new(null, SourceRevision, _scenarioId, Array.Empty<ScenarioFlowOccurrence>(), problems);
    }
}
