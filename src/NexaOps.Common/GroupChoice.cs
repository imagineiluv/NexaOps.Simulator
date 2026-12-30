using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NexaOps.Common
{
    /// <summary>
    /// 워크플로우·시나리오 목록에서 고르는 그룹 하나: 전체, 이름 있는 그룹, 그룹 없음. 두 제품이 같이 쓴다.
    /// 그룹 이름은 대소문자를 가리지 않는다.
    /// </summary>
    public sealed class GroupChoice
    {
        private const string NoneKey = "-";

        private GroupChoice(string? name, bool isAll, int count)
        {
            Name = name;
            IsAll = isAll;
            Count = count;
        }

        /// <summary>그룹을 가리지 않는다.</summary>
        public static GroupChoice All { get; } = new GroupChoice(null, true, 0);

        /// <summary>그룹 이름. 전체와 그룹 없음이면 null.</summary>
        public string? Name { get; }

        public bool IsAll { get; }

        /// <summary>목록에 있는 수.</summary>
        public int Count { get; }

        /// <summary>목록에 보일 글: <c>LOT 진행 (3)</c>.</summary>
        public string Text => (IsAll ? "전체" : Name ?? "그룹 없음") + " (" + Count.ToString(CultureInfo.InvariantCulture) + ")";

        /// <summary>기억할 글. 전체면 null이다. 이름 앞에 =을 붙여 "-"라는 그룹과 그룹 없음을 가른다.</summary>
        public string? Saved => IsAll ? null : Name is null ? NoneKey : "=" + Name;

        /// <summary><see cref="Saved"/>로 적은 글을 읽는다. 알 수 없는 글이면 전체.</summary>
        public static GroupChoice Parse(string? saved)
        {
            if (saved == NoneKey) return Of(null);
            return saved != null && saved.StartsWith("=", StringComparison.Ordinal) && Clean(saved.Substring(1)) is string name ? Of(name) : All;
        }

        /// <summary>이 그룹만 보이는 것. null이면 그룹 없음.</summary>
        public static GroupChoice Of(string? group) => new GroupChoice(Clean(group), false, 0);

        /// <summary>이 그룹에 드는지.</summary>
        public bool Accepts(string? group) => IsAll || SameName(Name, group);

        /// <summary>같은 것을 고르는지(수는 보지 않는다).</summary>
        public bool Matches(GroupChoice other) => other != null && IsAll == other.IsAll && SameName(Name, other.Name);

        /// <summary>
        /// 고를 목록: 전체, 이름 순의 그룹, 그룹 없음(있을 때만). 이름 있는 그룹이 하나도 없으면 고를 것이 없으므로 빈 목록.
        /// </summary>
        public static IReadOnlyList<GroupChoice> List(IEnumerable<string?> groups)
        {
            var all = groups.Select(Clean).ToList();
            var names = Names(all);
            if (names.Count == 0) return new GroupChoice[0];
            var list = new List<GroupChoice> { new GroupChoice(null, true, all.Count) };
            list.AddRange(names.Select(name => new GroupChoice(name, false, all.Count(g => SameName(g, name)))));
            var none = all.Count(g => g is null);
            if (none > 0) list.Add(new GroupChoice(null, false, none));
            return list;
        }

        /// <summary>쓰고 있는 그룹 이름을 겹치지 않게 이름 순으로. 대소문자만 다르면 앞의 것을 쓴다.</summary>
        public static IReadOnlyList<string> Names(IEnumerable<string?> groups) =>
            groups.Select(Clean).Where(g => g != null).Select(g => g!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// <summary>그룹 이름을 다듬는다: 앞뒤 빈칸을 떼고 이어진 빈칸과 줄바꿈을 한 칸으로. 남는 글이 없으면 null(그룹 없음).</summary>
        public static string? Clean(string? text)
        {
            var words = (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? null : string.Join(" ", words);
        }

        public static bool SameName(string? a, string? b) => string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);

        public override string ToString() => Text;
    }
}
