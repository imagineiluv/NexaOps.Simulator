using System;
using System.Linq;
using System.Collections.Generic;
using NexaTestBench.Links;

namespace NexaTestBench.Desktop
{
    /// <summary>Projection of observed loopback events, not a real PLC telemetry source.</summary>
    internal sealed class RealityLineState
    {
        private sealed class Job
        {
            internal readonly string Product;
            internal LabelSuite.LineEvent? Reader;
            internal string? Verdict;
            internal Job(string product) { Product = product; }
        }

        private readonly Dictionary<string, Job> jobs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LabelSuite.LineEvent> devices = new(StringComparer.Ordinal);
        private readonly List<LabelSuite.LineEvent> events = new();
        internal static readonly string[] DeviceIds = { "pc-mock", "robot-mock", "conveyor-mock", "sensor-mock", "plc-mock", "printer", "reader" };
        public IReadOnlyDictionary<string, LabelSuite.LineEvent> Devices => devices;
        public IReadOnlyList<LabelSuite.LineEvent> Events => events;
        public LabelSuite.LineEvent? Latest { get; private set; }
        public int Good { get; private set; }
        public int Rejected { get; private set; }
        public int Pending => jobs.Count - Good - Rejected;

        public void Reset()
        {
            jobs.Clear(); devices.Clear(); events.Clear();
            Latest = null; Good = Rejected = 0;
        }

        public bool Observe(LabelSuite.LineEvent item)
        {
            if (item.Sequence != (Latest?.Sequence ?? 0) + 1 ||
                string.IsNullOrEmpty(item.Job) || string.IsNullOrEmpty(item.Product) ||
                !DeviceIds.Contains(item.Device) || events.Count >= 2000) return false;
            bool exists = jobs.TryGetValue(item.Job, out var job);
            if (exists && job!.Product != item.Product) return false;
            bool receipt = item.Device == "plc-mock" && item.State is "OK" or "NG";
            if (receipt)
            {
                if (!exists || job!.Verdict != null || item.Label == null || item.Value == null ||
                    job.Reader?.Label != item.Label || job.Reader?.Value != item.Value ||
                    (item.State == "OK") != String.Equals(item.Product, item.Value, StringComparison.Ordinal))
                    return false;
            }
            if (!exists)
            {
                // A run may omit the feed mock; PLC request is then the first actual event.
                if (!(item.Device == "pc-mock" && item.State == "dispatch") &&
                    !(item.Device == "plc-mock" && item.State == "request")) return false;
                job = new Job(item.Product); jobs.Add(item.Job, job);
            }
            if (item.Device == "reader") job!.Reader = item;
            if (receipt)
            {
                job!.Verdict = item.State;
                if (item.State == "OK") Good++; else Rejected++;
            }
            events.Add(item); devices[item.Device] = item; Latest = item;
            return true;
        }

        internal static string Title(string device) => device switch
        {
            "pc-mock" => "상위 PC", "robot-mock" => "로봇", "conveyor-mock" => "컨베이어",
            "sensor-mock" => "센서", "plc-mock" => "PLC", "printer" => "라벨 프린터", "reader" => "바코드 리더",
            _ => device
        };
        internal static string StateText(string state) => state switch
        {
            "dispatch" => "작업 발행", "load" => "제품 투입", "move" => "이송 중", "stop" => "정지",
            "present" => "도착 감지", "timeout" => "감지 시간 초과", "clear" => "센서 해제",
            "request" => "인쇄 요청", "pack" => "정상 배출", "reject" => "불량 배출",
            "판독 대기" => "인쇄 완료", "accepted" => "정상 수신", "rejected" => "불량 수신", _ => state
        };
        internal static string Level(string state) => state switch
        {
            "NG" or "불일치" or "reject" or "rejected" or "timeout" or "시간 초과" or "미판독" => "danger",
            "OK" or "일치" or "pack" or "accepted" => "success",
            "stop" or "clear" or "판독 대기" or "연결 해제" => "idle",
            _ => "active"
        };
    }
}
