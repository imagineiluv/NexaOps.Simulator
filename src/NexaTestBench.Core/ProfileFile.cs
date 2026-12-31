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

    // These diagnostics contain only revisions and logical field identities, never absolute paths.
    public enum NativeMapSourceState { NotCanonical, Current, BytesChanged, BindingsChanged, Missing, UnsafeLocation, Invalid, Unavailable, Historical }
    public sealed record NativeMapFieldChange(string Alias,string Before,string After);
    public sealed record NativeMapSourceInspection(NativeMapSourceState State,string? StoredMapSha256,string? ObservedMapSha256,
        string? StoredBindingRevision,string? ObservedBindingRevision,IReadOnlyList<NativeMapFieldChange> Changes);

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

        public static ProfileReadResult Read(string json)=>ReadCore(json,null,null,null);
        public static ProfileReadResult ReadWithNativeMap(string json,IEnumerable<NativeMapBindingSource> sources)=>ReadCore(json,sources,null,null);
        public static ProfileReadResult ReadAtPath(string json,string profilePath)=>ReadCore(json,null,profilePath,null);
        public static ProfileReadResult ReadHistoricalMap(string json,NativeMapBindingEvidence evidence)=>ReadCore(json,null,null,evidence);
        public static string? RequiredNativeMapIdentity(string json)
        {
            using var doc=JsonDocument.Parse(json,Options);
            return NativeMapProfileManifest.Read(doc.RootElement)?.Identity;
        }
        // Bounded workspace adapters supply already-authorized exact bytes, not an arbitrary path.
        public static ProfileReadResult ReadWithNativeMapBytes(string json,string identity,byte[] bytes)
        {
            try
            {
                using var doc=JsonDocument.Parse(json,Options);
                var manifest=NativeMapProfileManifest.Read(doc.RootElement);
                if(manifest is null||manifest.Identity!=identity)throw new InvalidOperationException("Exact native MAP identity required.");
                return ReadWithNativeMap(json,new[]{new NativeMapBindingSource(manifest.LinkId,manifest.DeviceId,identity,bytes)});
            }
            catch(Exception e) when(e is ArgumentException or JsonException or InvalidOperationException)
            {return new ProfileReadResult(null,new[]{"Canonical MAP companion is invalid."});}
        }
        public static bool IsNativeMapCurrentFromBytes(Profile profile,string identity,byte[] bytes)
        {
            if(profile.IsHistoricalNativeMapSnapshot||profile.NativeMapBindings is not { } snapshot)return false;
            try
            {
                using var doc=JsonDocument.Parse(profile.Written,Options);
                var m=NativeMapProfileManifest.Read(doc.RootElement);
                return m is not null&&m.Identity==identity&&snapshot.IsCurrent(new[]{new NativeMapBindingSource(m.LinkId,m.DeviceId,identity,bytes)});
            }
            catch(Exception e) when(e is ArgumentException or JsonException or InvalidOperationException){return false;}
        }
        public static bool IsSourceCurrent(Profile profile,string profilePath)
        {
            try
            {
                // Fail before profile byte I/O if the companion or profile path itself has become linked, remote, or stale.
                if(profile.NativeMapBindings is not null&&!IsNativeMapCurrent(profile,profilePath))return false;
                using var input=new FileStream(profilePath,FileMode.Open,FileAccess.Read,FileShare.Read);
                const int maximum=16*1024*1024;
                if(input.Length<1||input.Length>maximum)return false;
                var bytes=new byte[checked((int)input.Length)];input.ReadExactly(bytes);
                if(input.ReadByte()!=-1)return false;
                int offset=bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
                return Utf8.GetString(bytes,offset,bytes.Length-offset)==profile.Written&&IsNativeMapCurrent(profile,profilePath);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return false;}
        }
        /// <summary>Read-only local diagnostic. It does not update a Profile, admit a connection or return any absolute paths.
        /// Capture from the same explicit companion and bounded local reader used by runtime admission.</summary>
        public static NativeMapSourceInspection InspectNativeMap(Profile profile,string profilePath)
        {
            var snapshot=profile.NativeMapBindings;
            string? storedMap=snapshot?.Fields.FirstOrDefault()?.MapSha256,observedMap=null,observedRevision=null;
            NativeMapSourceInspection Result(NativeMapSourceState state,IReadOnlyList<NativeMapFieldChange>? changes=null)=>
                new(state,storedMap,observedMap,snapshot?.EffectiveBindingRevision,observedRevision,changes??Array.Empty<NativeMapFieldChange>());
            if(profile.IsHistoricalNativeMapSnapshot)return Result(NativeMapSourceState.Historical);
            if(snapshot is null)return Result(NativeMapSourceState.NotCanonical);
            try
            {
                using var doc=JsonDocument.Parse(profile.Written,Options);
                var manifest=NativeMapProfileManifest.Read(doc.RootElement);
                if(manifest is null)return Result(NativeMapSourceState.Invalid);
                var source=manifest.ReadLocal(profilePath);
                observedMap=source.MapSha256;
                if(snapshot.IsCurrent(new[]{source}))
                {
                    observedRevision=snapshot.EffectiveBindingRevision;
                    return Result(NativeMapSourceState.Current);
                }
                var candidate=manifest.Capture(new[]{source});
                observedRevision=candidate.EffectiveBindingRevision;
                return CompareNativeMapSnapshots(snapshot,candidate);
            }
            catch(NativeMapLocalPathException){return Result(NativeMapSourceState.UnsafeLocation);}
            catch(FileNotFoundException){return Result(NativeMapSourceState.Missing);}
            catch(DirectoryNotFoundException){return Result(NativeMapSourceState.Missing);}
            catch(Exception e) when(e is UnauthorizedAccessException or IOException){return Result(NativeMapSourceState.Unavailable);}
            catch(Exception e) when(e is ArgumentException or InvalidOperationException or JsonException or NotSupportedException)
            {return Result(NativeMapSourceState.Invalid);}
        }

        /// <summary>Compare the exact captured candidate shown in the explicit reload confirmation; no I/O.</summary>
        public static NativeMapSourceInspection CompareNativeMapSnapshots(NativeMapBindingSnapshot? stored,NativeMapBindingSnapshot? candidate)
        {
            var before=(stored?.Evidence().Fields??Array.Empty<NativeMapFieldEvidence>()).ToDictionary(f=>f.Alias,StringComparer.Ordinal);
            var after=(candidate?.Evidence().Fields??Array.Empty<NativeMapFieldEvidence>()).ToDictionary(f=>f.Alias,StringComparer.Ordinal);
            string Describe(NativeMapFieldEvidence f)=>$"{f.Address} / {f.Representation} / Points={f.Points} / ×{f.Multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)}"+(f.ReadOnly?" / read-only":"");
            var changes=new List<NativeMapFieldChange>();
            foreach(string alias in before.Keys.Union(after.Keys,StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal))
            {
                before.TryGetValue(alias,out var a);after.TryGetValue(alias,out var b);
                if(a is not null&&b is not null&&(a with {MapSha256=""})==(b with {MapSha256=""}))continue;
                changes.Add(new(alias,a is null?"—":Describe(a),b is null?"—":Describe(b)));
            }
            var state=stored is null&&candidate is null?NativeMapSourceState.NotCanonical:
                changes.Count>0?NativeMapSourceState.BindingsChanged:
                stored?.EffectiveBindingRevision==candidate?.EffectiveBindingRevision?NativeMapSourceState.Current:NativeMapSourceState.BytesChanged;
            return new(state,stored?.Fields.FirstOrDefault()?.MapSha256,candidate?.Fields.FirstOrDefault()?.MapSha256,
                stored?.EffectiveBindingRevision,candidate?.EffectiveBindingRevision,changes.AsReadOnly());
        }

        public static bool IsNativeMapCurrent(Profile profile,string profilePath)
        {
            if(profile.IsHistoricalNativeMapSnapshot)return false;
            if(profile.NativeMapBindings is not { } snapshot)return true;
            try
            {
                using var doc=JsonDocument.Parse(profile.Written,Options);
                var manifest=NativeMapProfileManifest.Read(doc.RootElement);
                return manifest is not null&&snapshot.IsCurrent(new[]{manifest.ReadLocal(profilePath)});
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or NotSupportedException)
            {return false;}
        }
        private static ProfileReadResult ReadCore(string json,IEnumerable<NativeMapBindingSource>? sources,string? profilePath,NativeMapBindingEvidence? historical)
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

            NativeMapBindingSnapshot? snapshot=null;
            NativeMapProfileManifest? manifest=null;
            try
            {
                manifest=NativeMapProfileManifest.Read(root);
                if(manifest is not null)
                {
                    snapshot=historical is not null?NativeMapBindingResolver.Restore(historical):
                        sources is not null?manifest.Capture(sources):
                        profilePath is not null?manifest.Capture(new[]{manifest.ReadLocal(profilePath)}):
                        throw new InvalidOperationException("Canonical MAP source required; open the local profile and its explicit companion XML.");
                    if(!manifest.Matches(snapshot))throw new InvalidOperationException("Native MAP evidence differs from the exact profile references.");
                }
                else if(historical is not null)throw new InvalidOperationException("Historical MAP evidence requires a canonical profile.");
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                // Never return system paths or raw XML/customer details from file-access failures.
                return new ProfileReadResult(null,new[]{error is InvalidOperationException?error.Message:"Canonical MAP companion is unavailable or invalid."});
            }
            var problems = new ProblemList();
            Profile? profile = ProfileShape.Read(root, problems,snapshot,historical is not null);
            if (profile is not null)
            {
                profile.Written = json;
                ProfileRules.Check(profile, problems);
            }

            return new ProfileReadResult(problems.Count == 0 ? profile : null, problems) { CanRepair = manifest is null && profile is not null && problems.Count > 0 };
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
                return ReadAtPath(File.ReadAllText(path, Utf8),path);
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
