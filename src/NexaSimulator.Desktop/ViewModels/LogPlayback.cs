using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop.ViewModels
{
    // 확인한 값만 전송하도록 첫 송신 전에 모든 회차를 검증한다.
    internal sealed class LogPlayback
    {
        internal readonly List<(SendLogRow Row, LogEntry Entry, string? Name, int Delay)> Requests =
            new List<(SendLogRow, LogEntry, string?, int)>();

        internal string Summary { get; }

        public LogPlayback(IReadOnlyList<SendLogRow> rows, string repeat, string delay, int timing, bool increment)
        {
            if (!int.TryParse(repeat, out var count) || count < 1 || count > 100)
                throw new FormatException("반복 횟수는 1~100 사이로 입력하세요.");
            if (!int.TryParse(delay, out var ms) || ms < 0 || ms > 600000)
                throw new FormatException("대기 시간은 0~600000 ms 사이로 입력하세요.");
            if (count > 1 && rows.Count > 10000 / count)
                throw new FormatException("반복 전송은 총 10,000건까지 가능합니다.");
            if (increment && count < 2) throw new FormatException("LOTID 증가에는 2회 이상 반복이 필요합니다.");

            var speed = timing == 2 ? 2.0 : timing == 3 ? 0.5 : 1.0;
            var lots = new Dictionary<SendLogRow, (LogField Field, string Prefix, string Digits, ulong Number)>();
            if (increment)
            {
                foreach (var row in rows.Where(r => r.Entry.Stream == 2 && r.Entry.Function == 41))
                {
                    var fields = row.Fields.Where(f => f.Key == "CP:LOTID").ToArray();
                    if (fields.Length == 0) continue;
                    if (fields.Length != 1 || fields[0].Type != "A")
                        throw new FormatException("LOTID가 중복되었거나 A 형식이 아닙니다.");
                    var field = fields[0];
                    if (field.Dynamic) throw new FormatException("LOTID 변수와 자동 증가는 동시에 사용할 수 없습니다.");
                    var start = field.Value.Length;
                    while (start > 0 && field.Value[start - 1] >= '0' && field.Value[start - 1] <= '9') start--;
                    var digits = field.Value.Substring(start);
                    if (!ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                        number > ulong.MaxValue - (ulong)(count - 1) ||
                        (number + (ulong)(count - 1)).ToString(CultureInfo.InvariantCulture).Length > digits.Length)
                        throw new FormatException("LOTID 끝에 반복 횟수를 담을 자릿수가 필요합니다. 예: LOT001");
                    lots.Add(row, (field, field.Value.Substring(0, start), digits, number));
                }
                if (lots.Count == 0) throw new FormatException("선택한 S2F41에 LOTID가 없습니다.");
            }

            for (var pass = 0; pass < count; pass++)
            {
                LogEntry? last = null;
                foreach (var row in rows)
                {
                    var entry = row.Resolve(pass + 1);
                    var wait = Requests.Count == 0 ? 0 : ms;
                    if (last != null && timing != 0)
                    {
                        var gap = SecsPairs.Between(last.Time, entry.Time);
                        if (!gap.HasValue || gap.Value.TotalMilliseconds / speed > int.MaxValue)
                            throw new FormatException("로그 시각 또는 순서를 확인하거나 고정 간격을 선택하세요.");
                        wait = (int)Math.Round(gap.Value.TotalMilliseconds / speed);
                    }
                    if (pass > 0 && lots.TryGetValue(row, out var lot))
                    {
                        var next = (lot.Number + (ulong)pass).ToString(CultureInfo.InvariantCulture);
                        entry = row.Resolve(pass + 1, lot.Field, lot.Prefix + next.PadLeft(lot.Digits.Length, '0'));
                    }
                    Requests.Add((row, entry, row.Name, wait));
                    last = entry;
                }
            }
            Summary = rows.Count + "건 × " + count + "회 = 총 " + Requests.Count + "건 · " +
                (timing == 0 ? "고정 간격 " + ms + " ms" : "로그 " + speed + "배속 · 회차 간 " + ms + " ms") +
                (increment ? "\n회차마다 LOTID +1 (" + lots.Count + "건)" : "");
        }
    }
}
