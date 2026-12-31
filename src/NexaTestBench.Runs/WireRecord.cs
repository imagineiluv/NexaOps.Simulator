using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Runs
{
    /// <summary>시나리오 하나를 시험하는 동안 오간 메시지와 신호를 모두 파일에 남긴다. 제품의 로그와 한 건씩 비교하는 데 쓴다.</summary>
    /// <remarks>
    /// 한 줄에 하나씩 JSON으로 적는다. 첫 줄은 무엇을 시험했는지이고, <c>begin</c> 줄은 시나리오의 첫 메시지나 신호 단계를 시작한 때다.
    /// 그 앞에 테스터가 바꾼 신호는 시작 상태를 맞춘 것이라, 비교할 때 뺄 수 있게 표시를 남긴다.
    /// 적지 못해도 시험은 이어 가고, 까닭을 <see cref="Problem"/>에 남긴다. <see cref="LinkDesk"/>와 같은 스레드에서만 쓴다.
    /// </remarks>
    public sealed class WireRecord : IDisposable
    {
        public const string Schema = "nexa-wire/0.1";

        private static readonly JsonSerializerOptions Written = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new ShortNumbers() } };
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        private readonly LinkDesk _desk;
        private readonly ScenarioRun _run;
        private readonly DateTimeOffset _now;
        private readonly long _stamp;
        private StreamWriter? _file;
        private bool _begun;

        /// <param name="path">새로 만들 파일. 폴더가 없으면 만든다. 있는 파일에는 쓰지 않는다.</param>
        public WireRecord(string path, LinkDesk desk, ScenarioRun run)
        {
            (Path, _desk, _run) = (path, desk, run);
            // 벽시계는 시험 중에 맞춰질 수 있다. 시작한 때에 지난 시간을 더해 간격이 흔들리지 않게 한다.
            (_now, _stamp) = (desk.Time.GetLocalNow(), desk.Time.GetTimestamp());
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
                _file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), Utf8) { AutoFlush = true };
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
            {
                Problem = wrong.Message;
                return;
            }

            ScenarioPlan plan = run.Plan;
            Write(new { kind = "record", schema = Schema, profile = plan.Profile.Id, mode = plan.Mode.Id, scenario = plan.Scenario.Id, name = plan.Scenario.Name, tester = TesterVersion.Current });
            desk.Passed += Add;
            run.Changed += Begin;
        }

        /// <summary>결과 폴더에 쓸 이름.</summary>
        public static string NameOf(Scenario scenario) => $"wire-{RunBook.Safe(scenario.Id)}.jsonl";

        public string Path { get; }

        /// <summary>끝까지 적지 못한 까닭. 다 적었으면 null.</summary>
        public string? Problem { get; private set; }

        public void Dispose()
        {
            _desk.Passed -= Add;
            _run.Changed -= Begin;
            Close();
        }

        private void Begin()
        {
            if (_begun || _run.Position is not int index || _run.Plan.Scenario.Steps[index] is { Message: null, Signal: null, PlcItem: null }) return;
            _begun = true;
            Write(new { kind = "begin", at = At(_desk.Time.GetTimestamp()) });
        }

        private void Add(LinkTraffic traffic)
        {
            ScenarioPlan plan = _run.Plan;
            // 다른 프로그램의 연결이 같이 열려 있을 수 있다.
            if (traffic.Item.Setup.Profile != plan.Profile || traffic.Item.Setup.Mode.Id != plan.Mode.Id) return;
            (string at, string link) = (At(traffic.Stamp), traffic.Item.Setup.Link.Id);
            Write(traffic switch
            {
                SignalTurned turned => new { kind = "signal", at, link, signal = turned.Signal, on = turned.On },
                MessagePassed { Sent: var sent, Message: FrameMessage frame } => new { kind = "frame", at, link, sent, hex = Bcl.ToHexString(frame.Frame.ToBytes()) },
                // Actual inbound envelopes carry local connection/operation provenance. TX is intentionally
                // unchanged: a local send attempt may have SystemBytes=0 before the transport allocates it.
                MessagePassed { Sent: false, Message: HsmsMessage { Message: var secs, SessionEpoch: Guid epoch, OperationId: Guid operation } } =>
                    new { kind = "secs", at, link, sent = false, code = $"S{secs.Stream}F{secs.Function}", wait = secs.ReplyExpected, number = secs.SystemBytes, body = secs.Root?.ToString() ?? string.Empty, sessionEpoch = epoch, operationId = operation },
                MessagePassed { Sent: false, Message: HsmsMessage { Message: var secs, SessionEpoch: Guid epoch } } =>
                    new { kind = "secs", at, link, sent = false, code = $"S{secs.Stream}F{secs.Function}", wait = secs.ReplyExpected, number = secs.SystemBytes, body = secs.Root?.ToString() ?? string.Empty, sessionEpoch = epoch },
                MessagePassed { Sent: var sent, Message: HsmsMessage { Message: var secs } } =>
                    new { kind = "secs", at, link, sent, code = $"S{secs.Stream}F{secs.Function}", wait = secs.ReplyExpected, number = secs.SystemBytes, body = secs.Root?.ToString() ?? string.Empty },
                MessagePassed { Sent: var sent, Message: JsonMessage json } => new { kind = "json", at, link, sent, topic = json.Topic, text = json.Text },
                _ => throw new InvalidOperationException($"적는 방법이 없는 일입니다: {traffic.GetType().Name}"),
            });
        }

        private string At(long stamp) => (_now + _desk.Time.GetElapsedTime(_stamp, stamp)).ToString("O", CultureInfo.InvariantCulture);

        private void Write(object line)
        {
            try
            {
                _file?.WriteLine(JsonSerializer.Serialize(line, line.GetType(), Written));
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
            {
                Problem = wrong.Message;
                Close();
            }
        }

        private void Close()
        {
            try
            {
                _file?.Dispose();
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
            {
                Problem ??= wrong.Message;
            }

            _file = null;
        }
    }
}
