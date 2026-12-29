using System.Collections.Generic;
using System.Linq;
using NexaGEM.Abstractions;

namespace NexaSimulator.Secs
{
    /// <summary>주고받은 본문이 SMD 정의와 맞는지 본다. 값은 시킬 때만 비교한다.</summary>
    public static class SmdCheck
    {
        private static readonly IReadOnlyList<string> Same = new string[0];

        /// <summary>가장 맞는 정의와 다른 점. 정의가 하나도 없으면 정의는 null. 보낸 쪽을 모르면 방향은 보지 않는다.</summary>
        /// <param name="values">참이면 정의에 적힌 값과도 비교한다(빈 값, 자리표시, 되풀이되는 리스트 안의 값은 빼고).</param>
        public static (SmdMessage? Definition, IReadOnlyList<string> Differences) Find(
            SmdFile file, byte stream, byte function, Item? body, EquipmentRole? sender, bool values = false)
        {
            SmdMessage? best = null;
            var fewest = Same;
            foreach (var candidate in file.Messages.Where(m =>
                         m.Stream == stream && m.Function == function && (sender is null || m.IsSentBy(sender.Value))))
            {
                var differences = Compare(body, candidate.Body, values);
                if (best is not null && differences.Count >= fewest.Count) continue;
                best = candidate;
                fewest = differences;
                if (fewest.Count == 0) break;
            }

            return (best, fewest);
        }

        /// <summary>
        /// 로그에 방향이 없을 때 보낸 쪽을 짐작한다. SMD에 정의가 있으면 그 방향, 없으면 표준 메시지의 방향이다.
        /// S1F13은 양쪽이 보내지만 본문이 달라서(호스트는 빈 리스트, 장비는 MDLN과 SOFTREV) 본문으로 가린다.
        /// 응답은 요청을 보낸 쪽의 반대편이다. 양쪽 모두 보낼 수 있거나 모르는 메시지면 null.
        /// </summary>
        public static (EquipmentRole? Sender, bool FromSmd) GuessSender(SmdFile file, byte stream, byte function, Item? body = null)
        {
            if (stream == 9) return (EquipmentRole.Equipment, false); // S9 오류는 장비만 보낸다.
            if (function % 2 == 0)
            {
                if (function == 0) return (null, false);
                var (asked, fromSmd) = GuessSender(file, stream, (byte)(function - 1));
                return (asked is null ? null : Other(asked.Value), fromSmd);
            }

            if (stream == 1 && function == 13 && body?.Format == SecsFormat.List && (body.Count == 0 || body.Count == 2))
                return (body.Count == 0 ? EquipmentRole.Host : EquipmentRole.Equipment, false);

            var defined = file.Messages.Where(m => m.Stream == stream && m.Function == function).ToList();
            var same = defined.Where(m => Compare(body, m.Body).Count == 0).ToList();
            if (same.Count > 0) defined = same;
            if (defined.Count > 0)
                return (OneSide(defined.Any(m => m.IsSentBy(EquipmentRole.Host)), defined.Any(m => m.IsSentBy(EquipmentRole.Equipment))), true);
            if (stream == 1 && function == 13) return (null, false); // 종류 목록에는 장비가 보내는 예시만 있다.
            var kind = SecsKinds.Find(stream, function);
            return (kind is null ? null : OneSide(kind.Direction != "H<-E", kind.Direction != "H->E"), false);
        }

        internal static EquipmentRole Other(EquipmentRole role) => role == EquipmentRole.Host ? EquipmentRole.Equipment : EquipmentRole.Host;

        private static EquipmentRole? OneSide(bool host, bool equipment) =>
            host == equipment ? (EquipmentRole?)null : host ? EquipmentRole.Host : EquipmentRole.Equipment;

        /// <summary>다른 점을 적는다. 같으면 비어 있다.</summary>
        public static IReadOnlyList<string> Compare(Item? item, SmdItem? definition, bool values = false)
        {
            if (item is null || definition is null)
            {
                if (item is not null) return new[] { "정의에는 본문이 없는데 본문이 있다." };
                return definition is null ? Same : new[] { "정의에는 본문이 있는데 본문이 없다." };
            }

            var differences = new List<string>();
            Compare(item, definition, definition.Path, differences, values);
            return differences;
        }

        private static void CompareValue(Item item, SmdItem definition, string path, List<string> differences)
        {
            if (definition.Value.Length == 0 || definition.HasPlaceholder) return;
            Item expected;
            try
            {
                expected = definition.ToItem();
            }
            catch (SmdException)
            {
                return; // 정의의 값이 형식에 맞지 않는다. 편집 화면이 알린다.
            }

            if (!expected.Equals(item))
                differences.Add(path + ": 값이 " + SmlText.ValueOf(item) + "이다(정의는 " + definition.Value + ").");
        }

        private static void Compare(Item item, SmdItem definition, string path, List<string> differences, bool values)
        {
            var format = definition.SecsFormat;
            if (format is null) return;
            if (item.Format != format.Value)
            {
                differences.Add(path + ": 형식이 " + definition.Format + "이 아니라 " + SmlText.TagOf(item.Format) + "이다.");
                return;
            }

            if (format.Value != SecsFormat.List)
            {
                var count = definition.Count ?? 0;
                if (count > 0 && (definition.Fixed ? item.Count != count : item.Count > count))
                    differences.Add(path + ": 길이가 " + item.Count + "이다(정의는 " + (definition.Fixed ? string.Empty : "최대 ") + count + ").");
                else if (values) CompareValue(item, definition, path, differences);
                return;
            }

            // 되풀이되는 가변 리스트가 아니면 항목 수가 정의와 같아야 한다.
            var repeats = definition.Repeats;
            if (!repeats && item.Count != definition.Children.Count)
            {
                differences.Add(path + ": 항목이 " + item.Count + "개다(정의는 " + definition.Children.Count + "개).");
                return;
            }

            for (var i = 0; i < item.Count; i++)
            {
                var child = SmlText.ChildFor(definition, i);
                if (child is not null)
                    Compare(item.Items[i], child, path + "/" + (child.Name.Length > 0 ? child.Name : child.Format) + "[" + (i + 1) + "]", differences, values && !repeats);
            }
        }
    }
}
