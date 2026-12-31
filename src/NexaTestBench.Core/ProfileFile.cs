using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>프로필 파일을 읽은 결과. 잘못된 곳이 하나라도 있으면 <see cref="Profile"/>은 null이다.</summary>
    public sealed record ProfileReadResult(Profile? Profile, IReadOnlyList<string> Problems)
    {
        // Structural/JSON failures are not repairable. This flag never exposes an invalid runtime Profile.
        public bool CanRepair { get; init; }
    }

    /// <summary>프로필 파일을 검사하고 읽는다.</summary>
    /// <remarks>
    /// 잘못 적은 항목을 조용히 넘기면 제한 시간을 재지 않고도 OK가 되거나 안전 확인이 빠질 수 있다.
    /// 그래서 하나라도 틀리면 열지 않고 어디가 틀렸는지 알린다.
    /// </remarks>
    public static class ProfileFile
    {
        public const string Schema = "nexa-scenario/0.1";
        /// <summary>Preserve the established bundled sample order when additional demos are installed.</summary>
        public static IEnumerable<string> BundledPaths(string folder) =>
            Directory.EnumerateFiles(folder, "*.json")
                .OrderBy(path => Path.GetFileName(path).ToLowerInvariant() switch
                {
                    "indexer.json" => 0,
                    "sample-conveyor.json" => 1,
                    "sample-minimal.json" => 2,
                    _ => 3,
                })
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase);

        private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        public static ProfileReadResult Read(string json)
        {
            if (json is null) throw new ArgumentNullException(nameof(json));
            JsonElement root;
            try
            {
                using JsonDocument document = JsonDocument.Parse(json, Options);
                root = document.RootElement.Clone();
            }
            catch (JsonException error)
            {
                string where = error.LineNumber is long line ? $"{line + 1}번째 줄 근처에서 " : string.Empty;
                return new ProfileReadResult(null, new[] { $"파일: {where}JSON 형식이 맞지 않거나 같은 이름을 두 번 적었습니다." });
            }

            var problems = new ProblemList();
            Profile? profile = ProfileShape.Read(root, problems);
            if (profile is not null)
            {
                profile.Written = json;
                ProfileRules.Check(profile, problems);
            }

            return new ProfileReadResult(problems.Count == 0 ? profile : null, problems) { CanRepair = profile is not null && problems.Count > 0 };
        }

        /// <summary>프로필을 저장한다. 있던 파일은 이름 끝에 .bak을 붙여 하나 남긴다. 저장하지 못하면 까닭을 돌려주고 있던 파일은 그대로 둔다.</summary>
        public static string? Save(string path, string written)
        {
            string fresh = path + ".new";
            try
            {
                File.WriteAllText(fresh, written, Utf8);
                if (File.Exists(path)) File.Replace(fresh, path, path + ".bak");
                else File.Move(fresh, path);
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                try
                {
                    File.Delete(fresh);
                }
                catch (Exception left) when (left is IOException or UnauthorizedAccessException)
                {
                    // 다음에 저장할 때 덮어쓴다.
                }

                return FileTrouble.Of(error, "다시 저장");
            }
        }

        /// <summary>파일을 열어 검사한다. 파일을 읽지 못한 까닭도 문제로 알린다.</summary>
        public static ProfileReadResult Open(string path)
        {
            try
            {
                return Read(File.ReadAllText(path, Utf8));
            }
            catch (DecoderFallbackException)
            {
                return new ProfileReadResult(null, new[] { "파일: 글자가 UTF-8이 아닙니다. UTF-8로 다시 저장한 뒤 여세요." });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return new ProfileReadResult(null, new[] { $"파일: 읽을 수 없습니다. {FileTrouble.Of(error, "다시 열기", reading: true)}" });
            }
        }
    }

    internal sealed class ProblemList : List<string>
    {
        public void Say(string where, string text) => Add($"{where}: {text}");
    }
}
