using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Traces.Tests
{
    /// <summary>Indexer와 NexaGEM이 남기는 형식 그대로 로그 파일을 만든다. 시험마다 새 폴더를 쓰고 끝나면 지운다.</summary>
    internal sealed class Lab : IDisposable
    {
        public static readonly Profile Profile = ProfileFile.Open(Path.Combine(AppContext.BaseDirectory, "indexer.json")).Profile!;

        public static readonly TestMode Mode = Profile.Modes.First(mode => mode.Id == "all");

        public static readonly DateTimeOffset Start = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);

        private readonly TraceReader _reader = Reader();

        public string Root { get; } = Directory.CreateTempSubdirectory("nexa-traces-").FullName;

        public static TraceReader Reader(bool byTarget = true) => new(Profile, Mode, TimeZoneInfo.Utc) { LoggedByTarget = byTarget };

        public string Write(string name, Tape tape)
        {
            string folder = Path.Combine(Root, name);
            Directory.CreateDirectory(folder);
            if (tape.Wire.Count > 0) File.WriteAllLines(Path.Combine(folder, "wire-trace.jsonl"), tape.Wire.OrderBy(line => line.At).Select(line => line.Text));
            if (tape.Secs.Count > 0) File.WriteAllLines(Path.Combine(folder, "hsms-20261223.log"), tape.Secs.OrderBy(line => line.At).Select(line => line.Text));
            return folder;
        }

        public Trace Read(string name, Tape tape) => _reader.Read(new[] { Write(name, tape) });

        public TraceComparison Compare(Tape one, Tape other, CompareRules? rules = null) => TraceComparison.Run(Read("base", one), Read("test", other), rules ?? CompareRules.Of(Profile));

        public void Dispose() => Directory.Delete(Root, true);
    }

    /// <summary>로그 한 벌. 시각은 시작부터의 초다.</summary>
    internal sealed class Tape
    {
        public List<(double At, string Text)> Wire { get; } = new();

        public List<(double At, string Text)> Secs { get; } = new();

        private static DateTimeOffset Time(double at) => Lab.Start.AddSeconds(at);

        public Tape Frame(double at, bool toEquipment, Frame frame)
        {
            Wire.Add((at, JsonSerializer.Serialize(new { kind = "eqp", at = Time(at).ToString("O"), direction = toEquipment ? "ToEquipment" : "FromEquipment", generation = 1, hex = Convert.ToHexString(frame.ToBytes()) })));
            return this;
        }

        public Tape Command(double at, string name, string body) => Frame(at, true, new Frame("REQ", 0, "CTL", "0000", name, body));

        public Tape Answer(double at, string name, string body, byte result = 48) => Frame(at, false, new Frame("REP", result, "CTL", "0000", name, body));

        public Tape Signal(double at, string name, bool on, string owner = "Equipment")
        {
            Wire.Add((at, JsonSerializer.Serialize(new { kind = "pio", at = Time(at).ToString("O"), owner, signal = name, rawLevel = on, level = on })));
            return this;
        }

        public Tape Message(double at, bool sent, string code, uint number, string body)
        {
            Secs.Add((at, $"{Time(at).UtcDateTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {(sent ? "→" : "←")} {code} SB=0x{number:X8} (50B) {body}".TrimEnd()));
            return this;
        }

        public Tape Report(double at, uint number, string work, string glass, string lot, int ceid = 81, uint data = 0) =>
            Message(at, true, "S6F13 W", number, $"<L[3] <U1[1] {data % 256}> <U2[1] {ceid}> <L[1] <L[2] <U1[1] 10> <L[4] <A \"{work}\"> <A \"GlassCompleted\"> <A \"{glass}\"> <A \"{lot}\">>>>>");
    }

    /// <summary>글라스를 한 장씩 꺼내 놓고 보고하는 작업. 번호, 걸린 시간, 신호의 앞뒤를 씨앗마다 다르게 한다.</summary>
    internal sealed class Job
    {
        private readonly bool _noise;

        public Job(int seed, bool noise = true)
        {
            _noise = noise;
            _random = new Random(seed);
        }

        private readonly Random _random;

        public int Glasses { get; init; } = 10;

        /// <summary>가운데 글라스에 넣을 문제.</summary>
        public string? Defect { get; init; }

        public Tape Make()
        {
            var tape = new Tape();
            int first = _noise ? _random.Next(2000, 8000) : 1;
            uint number = _noise ? (uint)_random.Next(1, 1 << 20) : 1, data = _noise ? (uint)_random.Next(200) : 0;
            string lot = _noise ? $"LOT-{_random.Next(100, 999)}" : "LOT-A01";
            double at = 0;
            for (int glass = 0; glass < Glasses; glass++)
            {
                bool bad = glass == Glasses / 2;
                foreach (bool put in new[] { false, true })
                {
                    string slot = $"P01:{glass + 1:00}", stage = bad && put && Defect == "목적지" ? "ST02" : "ST01", name = put ? "RPUT" : "RGET";
                    string command = Command(glass, put);
                    tape.Command(at, name, $"{command}|L|{(put ? "ARM:L" : slot)}|{(put ? stage : "ARM:L")}|{lot}|{Glass(glass)}");
                    bool refused = bad && put && Defect == "거절";
                    if (!(bad && put && Defect == "답 없음")) tape.Answer(at + Near(0.4), name, $"{command}|{(refused ? "NAK" : "ACK")}", refused ? (byte)49 : (byte)48);
                    at += 0.6;
                    double moved = Near(3);
                    // 신호는 답과 상관없이 거의 같은 때 나온다.
                    tape.Signal(at + moved + (_noise ? _random.NextDouble() * 0.04 : 0), put ? "ReceiveAble" : "SendAble", glass % 2 == 0);
                    at += moved + 0.1;
                }

                double report = at + Near(0.3) + (bad && Defect == "보고 늦음" ? 2.5 : 0);
                if (bad && Defect == "순서") report = at - 3.4;
                if (!(bad && Defect == "빠짐"))
                {
                    Report(report, bad && Defect == "다른 글라스" ? Glass(glass - 1) : Glass(glass), bad && Defect == "CEID" ? 82 : 81);
                    if (bad && Defect == "두 번") Report(report + 0.2, Glass(glass), 81);
                }

                at += Near(1.4);

                void Report(double when, string id, int ceid)
                {
                    tape.Report(when, number, Command(glass, true), id, lot, ceid, data++);
                    tape.Message(when + Near(0.05), false, "S6F14", number++, "<U1[1] 0>");
                }
            }

            for (double beat = _noise ? _random.NextDouble() * 5 : 2; beat < at; beat += _noise ? 4 + _random.NextDouble() * 2 : 5)
            {
                tape.Message(beat, false, "S1F1 W", number, string.Empty);
                tape.Message(beat + 0.03, true, "S1F2", number++, "<L[2] <A \"IDX\"> <A \"1\">>");
            }

            return tape;

            double Near(double time) => _noise ? time * (0.75 + 0.5 * _random.NextDouble()) : time;

            string Glass(int index) => $"GLS-{first + index:0000}";

            string Command(int index, bool put) => $"FLD-{first * 2 + index * 2 + (put ? 1 : 0):0000}";
        }
    }
}
