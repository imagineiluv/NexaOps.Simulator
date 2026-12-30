using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>
    /// 프로젝트는 예전 형식(non-SDK)으로 둔다. 그래야 Visual Studio 2019가 .NET SDK 없이 연다.
    /// 예전 형식은 적힌 파일만 컴파일하므로, VS 밖에서 추가한 .cs 파일이 조용히 빠지지 않게 확인한다.
    /// </summary>
    public class ProjectFileTests
    {
        private static readonly XNamespace Ms = "http://schemas.microsoft.com/developer/msbuild/2003";

        /// <summary>솔루션 파일이 SDK 형식 프로젝트에 쓰는 종류. TestBench만 쓴다.</summary>
        private const string SdkKind = "{9A19103F-16F7-4668-BE54-9A1E7A4F7556}";

        public static IEnumerable<object[]> Projects() => SolutionProjects(false).Select(p => new object[] { p });

        private static string[] SolutionLines() => File.ReadAllLines(Path.Combine(TestSupport.RepoRoot(), "NexaOps.Simulator.sln"));

        private static IEnumerable<string> SolutionProjects(bool sdk) =>
            SolutionLines()
                .Where(l => l.StartsWith("Project(", StringComparison.Ordinal) && l.Contains(SdkKind) == sdk)
                .Select(l => l.Split(',')[1].Trim().Trim('"'))
                .Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.Ordinal);

        [Fact]
        public void Solution_contains_every_project()
        {
            var root = TestSupport.RepoRoot();
            var onDisk = new[] { "src", "tests", "tools" }
                .Where(d => Directory.Exists(Path.Combine(root, d)))
                .SelectMany(d => Directory.GetFiles(Path.Combine(root, d), "*.csproj", SearchOption.AllDirectories))
                .Select(f => f.Substring(root.Length + 1))
                .Where(p => !p.Split(Path.DirectorySeparatorChar).Any(part => part == "obj" || part == "bin"))
                // 에뮬레이터 쪽 시험 도우미(tools\NexaEmulator.PlcParityPeer)는 그 시험이 직접 빌드한다.
                .Where(p => !p.StartsWith(@"tools\", StringComparison.Ordinal) || p.StartsWith(@"tools\NexaTestBench.", StringComparison.Ordinal))
                .OrderBy(p => p, StringComparer.Ordinal);
            // TestBench는 .NET 10 SDK 형식이다. 솔루션에는 보이지만 두 시뮬레이터와 섞이지 않게 종류를 따로 적는다.
            var testBench = SolutionProjects(true).ToArray();
            Assert.NotEmpty(testBench);
            Assert.All(testBench, p => Assert.Equal("Microsoft.NET.Sdk",
                (string?)XDocument.Load(Path.Combine(root, p)).Root!.Attribute("Sdk")));
            Assert.Equal(onDisk, SolutionProjects(false).Concat(testBench).OrderBy(p => p, StringComparer.Ordinal));
            // TestBench만 빌드하는 솔루션(NexaTestBench.slnx)에도 제품과 시험이 모두 있다.
            var own = XDocument.Load(Path.Combine(root, "NexaTestBench.slnx"))
                .Descendants("Project")
                .Select(e => ((string)e.Attribute("Path")!).Replace('/', Path.DirectorySeparatorChar))
                .Where(p => p.StartsWith(@"src\NexaTestBench.", StringComparison.Ordinal) ||
                            p.StartsWith(@"tests\NexaTestBench.", StringComparison.Ordinal))
                .OrderBy(p => p, StringComparer.Ordinal);
            Assert.Equal(testBench.Where(p => !p.StartsWith(@"tools\", StringComparison.Ordinal)), own);
        }

        /// <summary>
        /// TestBench는 저장소에 없는 파일과 .NET 10 SDK가 있어야 빌드된다. 그것이 없는 PC에서도 두 시뮬레이터가 빌드되게
        /// Debug와 Release에서는 빌드하지 않고, 구성 TestBench에서만 빌드한다. MSBuild는 빌드하지 않는 프로젝트를 복원하지도 않는다.
        /// </summary>
        [Fact]
        public void TestBench_is_built_only_in_its_own_solution_configuration()
        {
            var lines = SolutionLines().Select(l => l.Trim()).ToArray();
            foreach (var line in lines.Where(l => l.StartsWith("Project(", StringComparison.Ordinal) && l.Contains(".csproj")))
            {
                var id = line.Split(',')[2].Trim().Trim('"');
                var built = lines.Where(l => l.StartsWith(id + ".", StringComparison.Ordinal) && l.Contains(".Build.0 = "))
                    .Select(l => l.Substring(id.Length + 1).Split('|')[0]).OrderBy(c => c, StringComparer.Ordinal);
                Assert.Equal(line.Contains(SdkKind) ? new[] { "TestBench" } : new[] { "Debug", "Release" }, built);
                Assert.Equal(3, lines.Count(l => l.StartsWith(id + ".", StringComparison.Ordinal) && l.Contains(".ActiveCfg = ")));
            }
        }

        [Fact]
        public void TestBench_samples_are_not_copied_by_legacy_plc_packaging()
        {
            var path = Path.Combine(TestSupport.RepoRoot(), "src", "NexaEmulator.Desktop", "NexaEmulator.Desktop.csproj");
            var wildcard = XDocument.Load(path).Descendants(Ms + "Content")
                .Single(item => (string?)item.Attribute("Include") == @"..\..\samples\**\*.*");
            var excludes = ((string)wildcard.Attribute("Exclude")!).Split(';');
            Assert.Contains(@"..\..\samples\secs\**\*.*", excludes);
            Assert.Contains(@"..\..\samples\testbench\**\*.*", excludes);
        }
        [Theory]
        [MemberData(nameof(Projects))]
        public void Project_is_classic_and_targets_net48_with_csharp9(string project)
        {
            var root = XDocument.Load(Path.Combine(TestSupport.RepoRoot(), project)).Root!;
            Assert.Null(root.Attribute("Sdk"));
            Assert.Equal(Ms, root.Name.Namespace);
            Assert.Equal("v4.8", (string?)root.Descendants(Ms + "TargetFrameworkVersion").Single());
            Assert.DoesNotContain(root.Descendants(Ms + "LangVersion"), e => e.Value != "9.0");
        }

        [Theory]
        [MemberData(nameof(Projects))]
        public void Project_compiles_every_source_file_in_its_folder(string project)
        {
            var path = Path.Combine(TestSupport.RepoRoot(), project);
            var dir = Path.GetDirectoryName(path)!;
            var listed = XDocument.Load(path).Descendants(Ms + "Compile")
                .Select(c => Path.GetFullPath(Path.Combine(dir, (string)c.Attribute("Include")!)))
                .ToList();
            var onDisk = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Substring(dir.Length).StartsWith(@"\bin\", StringComparison.OrdinalIgnoreCase) &&
                            !f.Substring(dir.Length).StartsWith(@"\obj\", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFullPath)
                .ToList();

            Assert.Empty(onDisk.Except(listed, StringComparer.OrdinalIgnoreCase));
            Assert.All(listed, f => Assert.True(File.Exists(f), f + " 없음"));
        }

        [Theory]
        [MemberData(nameof(Projects))]
        public void Project_has_a_lock_file_with_its_package_versions(string project)
        {
            var path = Path.Combine(TestSupport.RepoRoot(), project);
            var lockFile = Path.Combine(Path.GetDirectoryName(path)!, "packages.lock.json");
            Assert.True(File.Exists(lockFile), "packages.lock.json이 없다. 한 번 복원해 만들고 함께 커밋한다: " + lockFile);
            var text = File.ReadAllText(lockFile);
            foreach (var package in XDocument.Load(path).Descendants(Ms + "PackageReference"))
            {
                var name = (string)package.Attribute("Include")!;
                var version = (string)package.Attribute("Version")!;
                // 잠금 파일은 바로 참조한 패키지를 "requested": "[버전, )"로 적는다.
                var entry = "\"" + name + "\": {";
                var at = text.IndexOf(entry, StringComparison.Ordinal);
                Assert.True(at >= 0, name + "이 잠금 파일에 없다. 복원해 잠금 파일을 새로 만든다.");
                var next = text.IndexOf('}', at);
                Assert.Contains("\"requested\": \"[" + version + ", )\"", text.Substring(at, next - at));
            }
        }

        [Fact]
        public void NexaGEM_bundle_has_one_exact_source_revision()
        {
            var root = TestSupport.RepoRoot();
            var folder = Path.Combine(root, "lib", "NexaGEM");
            var names = new[] { "NexaGEM.Abstractions.dll", "NexaGEM.SecsCore.dll" };
            Assert.Equal(names, Directory.GetFiles(folder, "*.dll").Select(Path.GetFileName).OrderBy(n => n).ToArray());
            var versions = names.Select(n => System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(folder, n)).ProductVersion).ToArray();
            var version = Assert.Single(versions.Distinct())!;
            Assert.Matches(@"^0\.1\.0\+[0-9a-f]{40}$", version);
            var readme = File.ReadAllText(Path.Combine(root, "lib", "README.md"));
            Assert.Contains("0.1.0, 커밋 " + (char)96 + version.Substring("0.1.0+".Length), readme);
        }

        [Fact]
        public void Lib_dlls_match_the_hashes_in_their_readme()
        {
            var root = TestSupport.RepoRoot();
            var readme = File.ReadAllText(Path.Combine(root, "lib", "README.md"));
            foreach (var dll in Directory.GetFiles(Path.Combine(root, "lib"), "*.dll", SearchOption.AllDirectories))
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                using var stream = File.OpenRead(dll);
                var hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
                Assert.True(readme.Contains(hash), Path.GetFileName(dll) + "의 SHA-256 " + hash + "이 lib\\README.md에 없다.");
            }
        }

        [Theory]
        [InlineData("MCProtocolTestSet", 2)]
        [InlineData("QoderSecs", 1)]
        public void Tool_files_match_the_hashes_in_their_readme(string tool, int count)
        {
            var folder = Path.Combine(TestSupport.RepoRoot(), "tools", tool);
            var readme = File.ReadAllText(Path.Combine(folder, "README.md"));
            Assert.True(File.Exists(Path.Combine(folder, "LICENSE.txt")), "MIT 라이선스 파일이 실행 파일 옆에 있어야 한다.");
            var files = Directory.GetFiles(folder).Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".config", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Equal(count, files.Count);
            foreach (var file in files)
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                using var stream = File.OpenRead(file);
                var hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
                Assert.True(readme.Contains(hash), Path.GetFileName(file) + "의 SHA-256 " + hash + "이 tools\\" + tool + "\\README.md에 없다.");
            }
        }
    }
}
