using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>시험 기록 하나. 같은 프로필과 시험 방식으로 시험한 시나리오의 결과를 시험한 순서대로 모은다.</summary>
    /// <remarks>시험할 때 쓴 프로필을 같이 갖는다. 프로필을 고쳐 다시 열어도 이 기록의 시나리오, 기준, 결과는 바뀌지 않는다.</remarks>
    public sealed class RunSession
    {
        private readonly List<RunRecord> _runs = new();

        public RunSession(Profile profile, TestMode mode, DateTimeOffset createdAt)
        {
            (Profile, Mode, CreatedAt) = (profile, mode, createdAt);
            Equipment = profile.Equipment ?? string.Empty;
        }

        public Profile Profile { get; }
        public TestMode Mode { get; }
        public DateTimeOffset CreatedAt { get; }

        /// <summary>저장한 파일. 아직 저장하지 않았으면 null.</summary>
        public string? File { get; internal set; }

        /// <summary>마지막 저장이 실패해, 파일에 없는 내용이 있는지 알려 준다.</summary>
        public bool IsUnsaved { get; internal set; }

        /// <summary>같은 분에 만든 기록 가운데 몇 번째인지. 처음이면 1.</summary>
        public int Twin { get; internal set; } = 1;

        public string Equipment { get; set; }
        public string Tester { get; set; } = string.Empty;
        public string Memo { get; set; } = string.Empty;

        /// <summary>시험한 순서대로 적은 결과.</summary>
        public IReadOnlyList<RunRecord> Runs => _runs;

        /// <summary>다른 곳에서 가져온 기록인지 알려 준다. 이 PC에서 시험한 결과와 섞이지 않게 새 결과를 넣지 않는다.</summary>
        public bool Imported { get; internal set; }

        /// <summary>올해가 언제인지 아는 시계.</summary>
        internal TimeProvider Time { get; set; } = TimeProvider.System;

        /// <summary>기록의 이름. 같은 분에 만든 기록은 번호를 붙여 구별한다.</summary>
        public string Name => WhenOf(CreatedAt) + (Twin > 1 ? $" ({Twin})" : string.Empty);

        /// <summary>설비 번호와, 가져온 기록이면 그 사실. 둘 다 없으면 빈 글자.</summary>
        public string Detail => string.Join(" · ", new[] { Equipment, Imported ? "가져온 기록" : string.Empty }.Where(text => text.Length > 0));

        /// <summary>이름과 <see cref="Detail"/>. 여러 기록 가운데 하나를 고를 때 쓴다.</summary>
        public string FullName => Detail.Length > 0 ? $"{Name} · {Detail}" : Name;

        /// <summary>띄어 적은 낱말이 모두 이름, 설비 번호, 시험자, 메모 가운데 어딘가에 있는지 알려 준다. 대소문자는 가리지 않는다.</summary>
        public bool Matches(string words) => words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => new[] { FullName, Tester, Memo }.Any(text => text.Contains(word, StringComparison.CurrentCultureIgnoreCase)));

        /// <summary>날짜와 시각. 올해가 아니면 연도를 붙인다.</summary>
        public string WhenOf(DateTimeOffset at) => WhenOf(at, Time);

        /// <inheritdoc cref="WhenOf(DateTimeOffset)"/>
        public static string WhenOf(DateTimeOffset at, TimeProvider time) =>
            at.ToString(at.Year == time.GetLocalNow().Year ? "M월 d일 HH:mm" : "yyyy년 M월 d일 HH:mm", CultureInfo.InvariantCulture);

        /// <summary>이 시험 방식으로 시험할 시나리오.</summary>
        public IEnumerable<Scenario> Scenarios => Profile.ScenariosOf(Mode);

        public IReadOnlyList<RunRecord> RunsOf(Scenario scenario) => _runs.Where(run => run.Plan.Scenario.Id == scenario.Id).ToArray();

        public RunRecord? LastOf(Scenario scenario) => _runs.FindLast(run => run.Plan.Scenario.Id == scenario.Id);

        /// <summary>이 프로필과 시험 방식의 결과를 담는 기록인지 알려 준다. 프로필은 글자까지 같아야 한다.</summary>
        public bool Holds(Profile profile, TestMode mode) => Profile.Id == profile.Id && Profile.Written == profile.Written && Mode.Id == mode.Id;

        internal void Add(RunRecord record) => _runs.Add(record);
    }
}
