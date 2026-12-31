using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.ConsoleHost
{
    /// <summary>명령줄에 적은 것.</summary>
    internal sealed record CliOptions
    {
        public const string Usage = @"시나리오를 창 없이 시험하고 결과를 파일로 남깁니다.

NexaTestBench.Console <프로필.json> [--mode <시험 방식>] [--scenario <번호,번호>] [--out <폴더>]

  --mode <시험 방식>    프로필에 적은 id나 이름. 시험 방식이 하나면 적지 않아도 됩니다.
  --scenario <번호>     시험할 시나리오. 쉼표로 여럿 적습니다. 적지 않으면 모두 시험합니다.
  --out <폴더>          결과를 저장할 폴더. 비어 있거나 없는 폴더여야 합니다.
  --wait <초>           연결과, 제한 시간이 없는 단계를 기다릴 시간. 적지 않으면 60초입니다.
  --prepared            먼저 할 일과 시험 중에 할 일을 다른 사람이나 스크립트가 합니다.
                        적지 않으면 그런 일이 있는 시나리오는 시험하지 않습니다.
  --allow <주소>        로그 재생을 이 PC가 아닌 곳으로 보낼 때, 보내도 되는 주소. 여러 번 적습니다.
  --go-on               NG가 나와도 다음 시나리오로 넘어갑니다.
  --profile-revision <sha> --binding-revision <sha>  Required explicit revisions for canonical MAP execution.
  --group <name> --list  Read-only named group preview; does not execute.
  --ungrouped --list    Read-only preview of cases with no group.
  --skip-scenario <ids> Exclude exact comma-separated case IDs from group preview.
  --list                시험 방식과 시나리오만 보이고 끝냅니다. 통신하지 않습니다.

이미 남은 통신 로그 두 개를 비교하려면 NexaTestBench.Console compare --help를,
통신 로그를 시나리오로 바꾸려면 NexaTestBench.Console replay --help를 보세요.

실제 설비에 보내는 시험 방식(프로필의 caution)은 시험하지 않습니다. 창에서 시험하세요.

종료 코드: 0 모두 OK
           1 NG 있음
           2 NG는 없지만 중단이나 미실행 있음
           3 시험하지 못했거나 결과를 저장하지 못함
           4 자동으로 판정한 것은 모두 OK이고 사람이 볼 단계만 남음";

        public string Profile { get; private init; } = string.Empty;
        public string? Mode { get; private init; }
        public IReadOnlyList<string> Scenarios { get; private init; } = Array.Empty<string>();
        public string? Out { get; private init; }
        public TimeSpan Wait { get; private init; } = TimeSpan.FromSeconds(60);
        public bool Prepared { get; private init; }
        public bool GoOn { get; private init; }

        /// <summary>로그 재생을 보내도 되는, 이 PC가 아닌 주소.</summary>
        public IReadOnlyList<string> Allowed { get; private init; } = Array.Empty<string>();

        public bool List { get; private init; }
        public string? ProfileRevision {get;private init;}
        public string? BindingRevision {get;private init;}
        public string? Group { get; private init; }
        public bool Ungrouped { get; private init; }
        public bool HasGroup => Group != null || Ungrouped;
        public IReadOnlyList<string> SkipScenarioIds { get; private init; } = Array.Empty<string>();

        /// <summary>적은 것을 읽는다. 모르는 것이 하나라도 있으면 시작하지 않고 까닭을 돌려준다.</summary>
        public static (CliOptions? Options, string? Problem) Read(IReadOnlyList<string> args)
        {
            var options = new CliOptions();
            for (int at = 0; at < args.Count; at++)
            {
                string name = args[at];
                if (name is "--prepared" or "--go-on" or "--list" or "--ungrouped")
                {
                    options = name switch { "--prepared" => options with { Prepared = true }, "--go-on" => options with { GoOn = true }, "--ungrouped" => options with { Ungrouped = true }, _ => options with { List = true } };
                    continue;
                }

                if (!name.StartsWith('-'))
                {
                    if (options.Profile.Length > 0) return (null, $"프로필은 하나만 적으세요: {name}");
                    options = options with { Profile = name };
                    continue;
                }

                if (name is not ("--mode" or "--scenario" or "--out" or "--wait" or "--allow" or "--group" or "--skip-scenario" or "--profile-revision" or "--binding-revision")) return (null, $"모르는 옵션입니다: {name}");
                if (at + 1 >= args.Count || args[at + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[at + 1])) return (null, $"{name} 뒤에 값을 적으세요.");
                string value = args[++at];
                switch (name)
                {
                    case "--mode":
                        options = options with { Mode = value };
                        break;
                    case "--profile-revision":
                        if(options.ProfileRevision is not null)return (null,"Specify one profile revision.");
                        options=options with {ProfileRevision=value};break;
                    case "--binding-revision":
                        if(options.BindingRevision is not null)return (null,"Specify one binding revision.");
                        options=options with {BindingRevision=value};break;
                    case "--group":
                        if (options.Group is not null) return (null, "Specify one --group.");
                        options = options with { Group = value };
                        break;
                    case "--skip-scenario":
                        string[] ids = value.SplitTrimmed(',', keepEmpty: true);
                        if (ids.Any(string.IsNullOrWhiteSpace)) return (null, "Specify exact nonempty case IDs.");
                        options = options with { SkipScenarioIds = options.SkipScenarioIds.Concat(ids).ToArray() };
                        break;
                    case "--scenario":
                        options = options with { Scenarios = options.Scenarios.Concat(value.SplitTrimmed(',')).ToArray() };
                        if (options.Scenarios.Count == 0) return (null, "--scenario 뒤에 시나리오의 번호를 적으세요.");
                        break;
                    case "--out":
                        options = options with { Out = value };
                        break;
                    case "--allow":
                        options = options with { Allowed = options.Allowed.Concat(new[] { value }).ToArray() };
                        break;
                    default:
                        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) || seconds is not (> 0 and <= 86_400))
                            return (null, "--wait에는 0보다 크고 86400보다 크지 않은 초를 적으세요.");
                        options = options with { Wait = TimeSpan.FromSeconds(seconds) };
                        break;
                }
            }

            if (options.Group is not null && options.Ungrouped) return (null, "Choose --group or --ungrouped, not both.");
            if (options.SkipScenarioIds.Count > 0 && !options.HasGroup) return (null, "--skip-scenario requires a group preview.");
            if (options.HasGroup && (!options.List || options.Scenarios.Count > 0 || options.Out != null || options.Allowed.Count > 0 ||
                options.Prepared || options.GoOn || options.Wait != TimeSpan.FromSeconds(60)))
                return (null, "Group selection is read-only with --list; execution options are not allowed. Run one explicitly approved case separately.");
            return options.Profile.Length == 0 ? (null, "프로필 파일을 적으세요.") : (options, null);
        }
    }
}
