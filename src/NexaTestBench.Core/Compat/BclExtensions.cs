using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench
{
    /// <summary>.NET Framework 4.8에 없는 메서드. 이름과 동작은 .NET의 것과 같다. NexaTestBench 이름공간에서는 using 없이 보인다.</summary>
    public static class BclExtensions
    {
        public static bool Contains(this string text, string value, StringComparison comparison) => text.IndexOf(value, comparison) >= 0;
        public static string ReplaceLineEndings(this string text, string to) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", to);
        public static bool Contains(this string text, char value) => text.IndexOf(value) >= 0;
        public static bool StartsWith(this string text, char value) => text.Length > 0 && text[0] == value;
        public static bool EndsWith(this string text, char value) => text.Length > 0 && text[text.Length - 1] == value;
        public static string[] Split(this string text, char separator, StringSplitOptions options) => text.Split(new[] { separator }, options);
        public static string[] Split(this string text, char separator, int count) => text.Split(new[] { separator }, count);
        public static string[] Split(this string text, char separator, int count, StringSplitOptions options) => text.Split(new[] { separator }, count, options);
        public static string[] Split(this string text, string separator) => text.Split(new[] { separator }, StringSplitOptions.None);
        public static string[] Split(this string text, string separator, StringSplitOptions options) => text.Split(new[] { separator }, options);

        public static string Replace(this string text, string from, string? to, StringComparison comparison)
        {
            if (comparison == StringComparison.Ordinal) return text.Replace(from, to);
            var result = new StringBuilder();
            int start = 0;
            for (int at; (at = text.IndexOf(from, start, comparison)) >= 0; start = at + from.Length) result.Append(text, start, at - start).Append(to);
            return result.Append(text, start, text.Length - start).ToString();
        }

        public static StringBuilder AppendJoin(this StringBuilder builder, string separator, IEnumerable<string?> values) => builder.Append(string.Join(separator, values));

        public static TValue? GetValueOrDefault<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> items, TKey key) => items.TryGetValue(key, out TValue value) ? value : default;
        public static TValue GetValueOrDefault<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> items, TKey key, TValue other) => items.TryGetValue(key, out TValue value) ? value : other;

        public static bool TryAdd<TKey, TValue>(this IDictionary<TKey, TValue> items, TKey key, TValue value)
        {
            if (items.ContainsKey(key)) return false;
            items.Add(key, value);
            return true;
        }

        public static bool Remove<TKey, TValue>(this Dictionary<TKey, TValue> items, TKey key, out TValue value) where TKey : notnull =>
            items.TryGetValue(key, out value!) && items.Remove(key);

        public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
        {
            key = pair.Key;
            value = pair.Value;
        }

        public static bool TryPop<T>(this Stack<T> items, out T value) => Try(items.Count, items.Pop, out value);
        public static bool TryPeek<T>(this Stack<T> items, out T value) => Try(items.Count, items.Peek, out value);
        public static bool TryDequeue<T>(this Queue<T> items, out T value) => Try(items.Count, items.Dequeue, out value);
        public static bool TryPeek<T>(this Queue<T> items, out T value) => Try(items.Count, items.Peek, out value);

        private static bool Try<T>(int count, Func<T> take, out T value)
        {
            value = count > 0 ? take() : default!;
            return count > 0;
        }

        public static IEnumerable<(TFirst First, TSecond Second)> Zip<TFirst, TSecond>(this IEnumerable<TFirst> first, IEnumerable<TSecond> second) => first.Zip(second, (left, right) => (left, right));
        public static IOrderedEnumerable<T> Order<T>(this IEnumerable<T> items) => items.OrderBy(item => item);
        public static IOrderedEnumerable<T> Order<T>(this IEnumerable<T> items, IComparer<T>? comparer) => items.OrderBy(item => item, comparer);
        public static IOrderedEnumerable<T> OrderDescending<T>(this IEnumerable<T> items) => items.OrderByDescending(item => item);
        public static IEnumerable<T> DistinctBy<T, TKey>(this IEnumerable<T> items, Func<T, TKey> key) => items.GroupBy(key).Select(group => group.First());
        public static T? MaxBy<T, TKey>(this IEnumerable<T> items, Func<T, TKey> key) => items.OrderByDescending(key).FirstOrDefault();
        public static T? MinBy<T, TKey>(this IEnumerable<T> items, Func<T, TKey> key) => items.OrderBy(key).FirstOrDefault();
        public static IEnumerable<(int Index, T Item)> Index<T>(this IEnumerable<T> items) => items.Select((item, index) => (index, item));
        public static IEnumerable<T> SkipLast<T>(this IEnumerable<T> items, int count) => items.Reverse().Skip(count).Reverse();
        public static IEnumerable<T> TakeLast<T>(this IEnumerable<T> items, int count) => items.Reverse().Take(count).Reverse();

        public static IEnumerable<T[]> Chunk<T>(this IEnumerable<T> items, int size)
        {
            var part = new List<T>(size);
            foreach (T item in items)
            {
                part.Add(item);
                if (part.Count < size) continue;
                yield return part.ToArray();
                part.Clear();
            }

            if (part.Count > 0) yield return part.ToArray();
        }

        public static string GetString(this Encoding encoding, ReadOnlySpan<byte> bytes) => encoding.GetString(bytes.ToArray());

        /// <summary>글을 나누고 앞뒤 빈칸을 뺀다.</summary>
        public static string[] SplitTrimmed(this string text, char separator, bool keepEmpty = false) =>
            text.Split(separator).Select(part => part.Trim()).Where(part => keepEmpty || part.Length > 0).ToArray();

        public static IOrderedEnumerable<T> OrderDescending<T>(this IEnumerable<T> items, IComparer<T>? comparer) => items.OrderByDescending(item => item, comparer);

        public static void ReadExactly(this Stream stream, byte[] bytes)
        {
            for (int at = 0; at < bytes.Length;)
            {
                int read = stream.Read(bytes, at, bytes.Length - at);
                if (read == 0) throw new EndOfStreamException();
                at += read;
            }
        }

        /// <summary>프로그램이 끝나기를 기다린다. 취소하면 기다리기만 그만둔다.</summary>
        public static async Task WaitForExitAsync(this System.Diagnostics.Process process, CancellationToken cancellationToken = default)
        {
            var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void End(object? sender, EventArgs e) => ended.TrySetResult(true);
            process.EnableRaisingEvents = true;
            process.Exited += End;
            try
            {
                if (!process.HasExited) await ended.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                process.Exited -= End;
            }
        }

        /// <summary>끝나기를 기다린다. 취소하거나 시간이 지나면 기다리기만 그만두고 작업은 그대로 둔다.</summary>
        public static async Task WaitAsync(this Task task, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            if (!task.IsCompleted)
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                if (await Task.WhenAny(task, Task.Delay(timeout, stop.Token)).ConfigureAwait(false) != task)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new TimeoutException();
                }

                stop.Cancel();
            }

            await task.ConfigureAwait(false);
        }

        public static Task WaitAsync(this Task task, CancellationToken cancellationToken) => task.WaitAsync(Timeout.InfiniteTimeSpan, cancellationToken);

        public static async Task<T> WaitAsync<T>(this Task<T> task, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            await ((Task)task).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            return await task.ConfigureAwait(false);
        }

        public static Task<T> WaitAsync<T>(this Task<T> task, CancellationToken cancellationToken) => task.WaitAsync(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    /// <summary>.NET Framework 4.8에 없는 정적 메서드.</summary>
    public static class Bcl
    {
        /// <summary><see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>로 잰 때부터 지난 시간.</summary>
        public static TimeSpan Since(long start) => TimeSpan.FromSeconds((System.Diagnostics.Stopwatch.GetTimestamp() - start) / (double)System.Diagnostics.Stopwatch.Frequency);

        /// <summary>PC를 켠 뒤로 흐른 밀리초. 날짜나 시각을 바꿔도 흔들리지 않는다.</summary>
        public static long TickCount64 => (long)(System.Diagnostics.Stopwatch.GetTimestamp() * (1000.0 / System.Diagnostics.Stopwatch.Frequency));

        /// <summary>초를 시간으로 바꾼다. .NET Framework의 TimeSpan.FromSeconds는 밀리초로 반올림하므로 계획한 시각이 조금씩 밀린다.</summary>
        public static TimeSpan Seconds(double seconds) => TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond));

        /// <summary>시간을 몇 배로 늘리거나 줄인다. .NET의 TimeSpan * double과 같다.</summary>
        public static TimeSpan Times(TimeSpan time, double factor) => TimeSpan.FromTicks((long)Math.Round(time.Ticks * factor));

        /// <summary>배열의 from부터 to 앞까지.</summary>
        public static T[] Part<T>(T[] items, int from, int to)
        {
            var part = new T[to - from];
            Array.Copy(items, from, part, 0, part.Length);
            return part;
        }

        public static byte[] FromHexString(string hex)
        {
            if (hex.Length % 2 != 0) throw new FormatException("16진수 글자의 수가 홀수입니다.");
            var bytes = new byte[hex.Length / 2];
            for (int at = 0; at < bytes.Length; at++)
                if (!byte.TryParse(hex.Substring(at * 2, 2), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out bytes[at])) throw new FormatException("16진수가 아닌 글자가 있습니다.");
            return bytes;
        }

        public static Encoding Latin1 { get; } = Encoding.GetEncoding(28591);

        public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        public static bool IsInteger(double value) => IsFinite(value) && Math.Truncate(value) == value;
        public static bool IsAsciiDigit(char value) => value is >= '0' and <= '9';
        public static int Clamp(int value, int low, int high) => Math.Max(low, Math.Min(high, value));
        public static double Clamp(double value, double low, double high) => value < low ? low : value > high ? high : value;

        public static string ToHexString(ReadOnlySpan<byte> bytes)
        {
            var text = new StringBuilder(bytes.Length * 2);
            foreach (byte value in bytes) text.Append(value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            return text.ToString();
        }

        public static byte[] Sha256(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return hash.ComputeHash(bytes);
        }

        public static byte[] Sha256(Stream stream)
        {
            using var hash = SHA256.Create();
            return hash.ComputeHash(stream);
        }

        /// <summary>같은 폴더 안에서 파일을 바꿔 놓는다. 있던 파일은 한 번에 바뀌므로 반쯤 쓴 파일이 남지 않는다.</summary>
        public static void Replace(string from, string to)
        {
            if (File.Exists(to)) File.Replace(from, to, null, ignoreMetadataErrors: true);
            else File.Move(from, to);
        }
    }

    /// <summary>값이 아니라 같은 개체인지로 견준다.</summary>
    public sealed class ReferenceEqualityComparer : IEqualityComparer<object?>
    {
        public static ReferenceEqualityComparer Instance { get; } = new();
        bool IEqualityComparer<object?>.Equals(object? left, object? right) => ReferenceEquals(left, right);
        int IEqualityComparer<object?>.GetHashCode(object? value) => RuntimeHelpers.GetHashCode(value);
    }
}
