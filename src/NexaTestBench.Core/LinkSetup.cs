using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>연결에서 테스터가 하는 일.</summary>
    public enum LinkRole
    {
        /// <summary>연결하지 않는다.</summary>
        None,

        /// <summary>시험 대상의 접속을 기다린다.</summary>
        Listen,

        /// <summary>시험 대상에 접속한다.</summary>
        Dial,

        /// <summary>시험 대상과 같은 중계 서버에 접속한다.</summary>
        Join,
    }

    /// <summary>통신 설정 하나. 단위가 있으면 0보다 큰 수만 받는다.</summary>
    public sealed record LinkOption(string Name, string Value, string? Unit)
    {
        public string Label => Unit is null ? Name : $"{Name} ({Unit})";

        public double? Number => double.TryParse(Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number) && Bcl.IsFinite(number) ? number : null;
    }

    /// <summary>잘못 적은 설정. <see cref="Field"/>는 host, port 또는 통신 설정의 이름이다.</summary>
    public sealed record LinkProblem(string Field, string Text);

    /// <summary>시험 방식 하나에서 쓰는 연결과, 사람이 바꿀 수 있는 주소와 설정.</summary>
    /// <remarks>테스터가 기다릴지 접속할지는 시험 방식의 target으로 정해진다. 사람이 고르지 않는다.</remarks>
    public sealed partial class LinkSetup
    {
        public const string HostField = "host", PortField = "port", UserField = "user", PasswordField = "password", TlsField = "tls";
        public const string On = "on";
        public const string ThisComputer = "127.0.0.1", AnyComputer = "0.0.0.0";

        private readonly string _firstHost, _firstPort;
        private readonly IReadOnlyList<LinkOption> _firstOptions;

        private LinkSetup(Profile profile, TestMode mode, ProfileLink link)
        {
            Profile = profile;
            Mode = mode;
            Link = link;
            string[] mine = new[] { link.Client, link.Server }.Where(end => !mode.Target.Contains(end)).ToArray();
            Mine = mine.FirstOrDefault();
            Real = new[] { link.Client, link.Server }.FirstOrDefault(mode.Target.Contains);
            Role = !ScenarioPlan.InUse(link, mode) ? LinkRole.None : link.Via is not null ? LinkRole.Join : mine[0] == link.Server ? LinkRole.Listen : LinkRole.Dial;

            string address = Role == LinkRole.None ? string.Empty : link.Address?.For(mode) ?? string.Empty;
            int colon = address.LastIndexOf(':');
            (_firstHost, _firstPort) = colon < 0 ? (address, string.Empty) : (address[..colon], address[(colon + 1)..]);
            _firstOptions = link.OptionsFor(mode);
            if(link.Kind=="hsms" && Role!=LinkRole.None && !_firstOptions.Any(o=>o.Name==LinkOptionNames.SecsRole))
                _firstOptions=_firstOptions.Concat(new[]{new LinkOption(LinkOptionNames.SecsRole,Role==LinkRole.Listen?"equipment":"host",null)}).ToArray();
            (Host, Port, Options) = (_firstHost, _firstPort, _firstOptions);
        }

        public Profile Profile { get; }
        public TestMode Mode { get; }
        public ProfileLink Link { get; }
        public LinkRole Role { get; }

        /// <summary>테스터가 대신하는 참여자.</summary>
        public string? Mine { get; }

        /// <summary>시험 대상인 참여자.</summary>
        public string? Real { get; }

        public string Host { get; private set; }
        public string Port { get; private set; }
        public IReadOnlyList<LinkOption> Options { get; private set; }

        /// <summary>중계 서버에 로그인하고 TLS로 접속할 수 있는 통신인지 알려 준다.</summary>
        public bool CanLogIn => Role == LinkRole.Join && Link.Kind == "mqtt";

        /// <summary>중계 서버에 로그인할 이름. 로그인하지 않으면 빈 글자.</summary>
        public string User { get; private set; } = string.Empty;

        /// <summary>중계 서버의 비밀번호. 프로필, 연결 기록, 시험 기록에 적지 않는다.</summary>
        public string Password { get; private set; } = string.Empty;

        public bool UsesTls { get; private set; }

        /// <summary>이 연결로 JSON 메시지를 주고받는지 알려 준다. 한 연결에는 한 형식만 쓴다.</summary>
        public bool CarriesJson => Profile.Scenarios.SelectMany(scenario => scenario.Steps).Any(step =>
            step.Message is string name && Profile.Messages[name].Kind == "json" && ScenarioPlan.LinksOf(Profile, Mode, step).Contains(Link));

        public string Key => $"{Profile.Id}/{Mode.Id}/{Link.Id}";
        public string Address => $"{Host}:{Port}";
        public string KindName => Link.KindName ?? (Link.Kind is string kind ? ProfileRules.LinkKinds[kind] : string.Empty);
        public bool IsChanged => Changes.Count > 0;

        /// <summary>사람이 바꾼 값만 모은다. 프로필을 고쳐 다시 열어도 나머지는 새 프로필의 값을 쓴다.</summary>
        public IReadOnlyDictionary<string, string> Changes
        {
            get
            {
                var changes = new Dictionary<string, string>();
                if (Host != _firstHost) changes[HostField] = Host;
                if (Port != _firstPort) changes[PortField] = Port;
                if (User.Length > 0) changes[UserField] = User;
                if (Password.Length > 0) changes[PasswordField] = Password;
                if (UsesTls) changes[TlsField] = On;
                foreach ((LinkOption now, LinkOption first) in Options.Zip(_firstOptions))
                    if (now != first) changes[now.Name] = now.Value;
                return changes;
            }
        }

        /// <summary>숨기지 않은 연결을 프로필에 적은 순서로 만든다.</summary>
        public static IReadOnlyList<LinkSetup> For(Profile profile, TestMode mode) =>
            profile.Links.Where(link => !mode.Hide.Contains(link.Client) && !mode.Hide.Contains(link.Server)).Select(link => new LinkSetup(profile, mode, link)).ToArray();

        public string ValueOf(string field) => field switch
        {
            HostField => Host,
            PortField => Port,
            UserField => User,
            PasswordField => Password,
            TlsField => UsesTls ? On : string.Empty,
            _ => Options.FirstOrDefault(option => option.Name == field)?.Value ?? string.Empty,
        };

        /// <summary>값을 바꾼다. 프로필에 없는 설정의 이름은 쓰지 않는다.</summary>
        public void Set(string field, string value)
        {
            if (field is UserField or PasswordField or TlsField)
            {
                if (!CanLogIn) return;
                // 비밀번호의 앞뒤 빈칸도 비밀번호다.
                if (field == PasswordField) Password = value;
                else if (field == UserField) User = value.Trim();
                else UsesTls = value == On;
                return;
            }

            value = value.Trim();
            if (field == HostField) Host = value;
            else if (field == PortField) Port = value;
            else Options = Options.Select(option => option.Name == field ? option with { Value = value } : option).ToArray();
        }

        /// <summary>프로필에 적힌 값으로 되돌린다.</summary>
        public void Reset() => (Host, Port, Options, User, Password, UsesTls) = (_firstHost, _firstPort, _firstOptions, string.Empty, string.Empty, false);

        /// <summary>연결하기 전에 주소 형식, 포트 범위, 두 번 쓴 포트, 설정 값을 검사한다.</summary>
        public IReadOnlyList<LinkProblem> Problems(IEnumerable<LinkSetup> all)
        {
            if (Role == LinkRole.None) return Array.Empty<LinkProblem>();
            var problems = new List<LinkProblem>();
            if (Profile.FlowLocalOnly && Host != ThisComputer)
                problems.Add(new(HostField, "분기 / 반복 초안은 이 PC(127.0.0.1)에만 연결할 수 있습니다."));
            if (!IsHost(Host)) problems.Add(new(HostField, "주소를 확인하세요. 예: 192.0.2.20"));
            if (PortNumber is not int port) problems.Add(new(PortField, "1에서 65535 사이로 적으세요."));
            else if (Role == LinkRole.Listen && all.FirstOrDefault(other => other != this && other.Role == LinkRole.Listen && other.PortNumber == port) is { } twin)
                problems.Add(new(PortField, $"{Korean.Josa(twin.Link.Name, "이", "가")} 쓰는 번호입니다."));

            if (User.Length == 0 && Password.Length > 0) problems.Add(new(UserField, "사용자 이름도 적으세요."));
            if (User.Length > 0 && Password.Length == 0) problems.Add(new(PasswordField, "비밀번호도 적으세요."));

            foreach ((LinkOption now, LinkOption first) in Options.Zip(_firstOptions))
            {
                if (now.Name == LinkOptionNames.SecsRole && now.Value is not ("host" or "equipment"))
                    problems.Add(new(now.Name, "SECS role must be host or equipment."));
                else if (now.Unit is not null)
                {
                    if (now.Number is not > 0) problems.Add(new(now.Name, "0보다 큰 수로 적으세요."));
                }
                else if (now.Value.Length == 0) problems.Add(new(now.Name, "값을 적으세요."));
                else if (Digits().IsMatch(first.Value) && !(Digits().IsMatch(now.Value) && now.Number <= ushort.MaxValue)) problems.Add(new(now.Name, "0에서 65535 사이의 숫자로 적으세요."));
            }

            return problems;
        }

        public int? PortNumber => Digits().IsMatch(Port) && int.TryParse(Port, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= ushort.MaxValue ? port : null;

        /// <summary>시험 대상 프로그램의 설정과 맞출 값.</summary>
        public IReadOnlyList<(string Name, string Value)> Matches()
        {
            string host = !IsHost(Host) ? "–" : Role == LinkRole.Listen && Host == AnyComputer ? "이 PC의 IP 주소" : Host;
            string port = PortNumber is null ? "–" : Port;
            return Link.MatchesFor(Mode).Select(item => (item.Name, item.Value.Replace("{host}", host, StringComparison.Ordinal).Replace("{port}", port, StringComparison.Ordinal))).Select(item => ((string Name, string Value))item).ToArray();
        }

        private static bool IsHost(string text) =>
            HostName().IsMatch(text) && (!NumbersOnly().IsMatch(text) || (text.Split('.').Length == 4 && IPAddress.TryParse(text, out _) && text.Split('.').All(part => part == "0" || !part.StartsWith('0'))));

        private static readonly Regex HostNamePattern = new(@"^[A-Za-z0-9.-]+\z", RegexOptions.CultureInvariant);

        private static Regex HostName() => HostNamePattern;

        private static readonly Regex NumbersOnlyPattern = new(@"^[0-9.]+\z", RegexOptions.CultureInvariant);

        private static Regex NumbersOnly() => NumbersOnlyPattern;

        private static readonly Regex DigitsPattern = new(@"^[0-9]+\z", RegexOptions.CultureInvariant);

        private static Regex Digits() => DigitsPattern;
    }

    /// <summary>화면에 보일 연결의 설명.</summary>
    public static class LinkText
    {
        /// <summary>테스터가 누구를 대신해 무엇을 하는지 한 문장으로 적는다.</summary>
        public static string RoleOf(LinkSetup setup)
        {
            if (setup.Role == LinkRole.None) return setup.Link.Note ?? "테스터가 양쪽을 모두 대신하므로 연결할 상대가 없습니다.";
            string mine = setup.Profile.NameOf(setup.Mine!), real = setup.Profile.NameOf(setup.Real!);
            return setup.Role switch
            {
                LinkRole.Listen => $"{Korean.Josa(real, "이", "가")} 접속합니다. 테스터는 {Korean.Josa(mine, "을", "를")} 대신해 기다립니다.",
                LinkRole.Dial => $"테스터가 {Korean.Josa(mine, "을", "를")} 대신해 {real}에 접속합니다.",
                _ => $"테스터와 {Korean.Josa(real, "이", "가")} 같은 {setup.Link.Via}에 접속합니다.",
            };
        }

        /// <summary>연결을 시작할 때 기록에 남길 말.</summary>
        public static string StartOf(LinkSetup setup) => setup.Role == LinkRole.Listen
            ? $"{setup.Port} 포트에서 {setup.Profile.NameOf(setup.Real!)}의 접속을 기다립니다."
            : $"{setup.Address}에 {(setup.UsesTls ? "TLS로 " : string.Empty)}접속합니다.";
    }
}
