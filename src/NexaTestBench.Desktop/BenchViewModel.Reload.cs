using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        private string? _reloadStatus, _observedRevision, _rejectedRevision;
        private bool _applyingReload, _probeAgain;
        private (ProfileSource Source, long Length, DateTime WrittenUtc)? _probe;
        private int _probeTicks;
        public bool ProfileReloadPending => _reloadStatus is not null;
        public string ProfileReloadStatus => _reloadStatus ?? "";
        public bool CanReloadProfile => CanEditProfile;

        private void ResetReloadObservation()
        {
            _observedRevision = _rejectedRevision = _reloadStatus = null;
            _probe = null; _probeAgain = false; _probeTicks = 0;
        }

        private void ShowReloadStatus(string? status)
        {
            if (_reloadStatus == status) return;
            _reloadStatus = status;
            if (status is not null) SetProfileLoadNotice(status);
            NotifyMany(nameof(ProfileReloadPending), nameof(ProfileReloadStatus), nameof(CanReloadProfile));
            RefreshStates();
        }

        private static string? ReadProfileText(ProfileSource source, out string? text)
        {
            text = null;
            try { text = BoundedProfileText(source.Path); return null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException or InvalidDataException)
            { return "프로필을 다시 읽을 수 없습니다. 기존 내용 유지: " + error.Message; }
        }

        // Normal timer ticks compare cheap metadata; periodically compare the contents too
        // (same-size/timestamp replacements), and always compare before new operations.
        internal void PollProfileDisk(bool allowAutomatic)
        {
            if (_disposing || _applyingReload || Profile is not { } source) return;
            bool changed = true;
            try
            {
                var file = new FileInfo(source.Path);
                var stamp = (Source: source, Length: file.Exists ? file.Length : -1L, WrittenUtc: file.LastWriteTimeUtc);
                changed = !_probe.HasValue || !_probe.Value.Equals(stamp);
                _probe = stamp;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { _probe = null; }
            bool periodic = ++_probeTicks >= 5;
            bool ready = allowAutomatic && ProfileReloadPending && _rejectedRevision is null &&
                CanReloadProfile && Record is null && _book.Unsaved.Count == 0;
            if (!changed && !periodic && !_probeAgain && !ready) return;
            _probeTicks = 0;
            _probeAgain = false;
            ObserveProfileDisk(allowAutomatic);
            _probeAgain = (changed || periodic) && ProfileReloadPending && _rejectedRevision is null;
        }

        // Called by the UI timer and synchronously before any new connection/run.
        // Two identical external reads are needed before an idle auto-reload.
        internal void ObserveProfileDisk(bool allowAutomatic)
        {
            if (_disposing || _applyingReload || Profile is not { } source) return;
            if (ReadProfileText(source, out string? text) is string error)
            {
                _observedRevision = _rejectedRevision = null;
                ShowReloadStatus(error);
                return;
            }
            if (source.Profile.NativeMapBindings is not null&&!ProfileFile.IsNativeMapCurrent(source.Profile,source.Path))
            {
                ShowReloadStatus("원본 MAP 변경 또는 읽기 실패. 연결을 끊고 연결 설정의 MAP 원본 진단에서 차이를 확인한 뒤 명시적으로 다시 읽으세요.");
                return;
            }
            if (text == source.Profile.Written)
            {
                ResetReloadObservationIfPending();
                return;
            }
            bool stable = text == _observedRevision;
            _observedRevision = text;
            if (text != _rejectedRevision)
                ShowReloadStatus("프로필 파일이 변경되었습니다. 리로드 필요 (연결·시험 중에는 기존 내용 유지).");
            if (allowAutomatic && stable && text != _rejectedRevision && CanReloadProfile &&
                Record is null && _book.Unsaved.Count == 0)
                TryApplyProfileReload(source, text!);
        }

        private void ResetReloadObservationIfPending()
        {
            bool clearNotice = _reloadStatus is not null && _profileLoadNotice;
            _observedRevision = _rejectedRevision = null;
            ShowReloadStatus(null);
            if (clearNotice) Notice = "프로필 파일이 현재 내용과 일치합니다.";
        }

        private bool CheckFreshProfile()
        {
            ObserveProfileDisk(false);
            if (!ProfileReloadPending) return true;
            SetProfileLoadNotice(ProfileReloadStatus);
            return false;
        }

        // A successful profile switch retires only profile-owned diagnostic notices; generic connection/run notices retain their lifetime.
        internal void ShowProfileDiagnostic(string text)=>SetProfileLoadNotice(text);

        // Preview never admits new MAP bytes or starts a connection. Stale source requires a separate explicit reload.
        internal bool ValidateCurrentPlan()
        {
            if(!CanChangeSelection||Profile is not { } source||Plan is null)return false;
            if(!CheckFreshProfile())return false;
            var read=source.Profile.NativeMapBindings is null?ProfileFile.Read(source.Profile.Written):ProfileFile.ReadAtPath(source.Profile.Written,source.Path);
            if(read.Profile is null){ShowProfileDiagnostic(string.Join(" | ",read.Problems));return false;}
            if(read.Profile.EffectiveBindingRevision!=source.Profile.EffectiveBindingRevision||!ProfileFile.IsSourceCurrent(source.Profile,source.Path))
            {ShowReloadStatus("원본 MAP 또는 프로필이 바뀌었습니다. 연결 설정에서 차이를 확인한 뒤 다시 읽으세요.");return false;}
            ShowProfileDiagnostic("프로필 검사 통과. 시험과 설비 연결은 하지 않았습니다.");return true;
        }

        internal bool ReloadProfile()
        {
            if (Profile is not { } source || !CanReloadProfile)
            { Notice = "연결과 시험을 종료한 뒤 프로필을 다시 읽으세요."; return false; }
            if (_book.Unsaved.Count > 0)
            { Notice = "저장하지 못한 시험 결과가 있습니다. 먼저 결과를 보존하세요."; return false; }
            if (ReadProfileText(source, out string? text) is string error)
            { ShowReloadStatus(error); return false; }
            if (text == source.Profile.Written && ProfileFile.IsNativeMapCurrent(source.Profile,source.Path))
            { ResetReloadObservationIfPending(); if(_profileLoadNotice||string.IsNullOrEmpty(Notice)) Notice = "프로필 파일 변경 없음."; return true; }
            _observedRevision = text;
            ShowReloadStatus("프로필 파일이 변경되었습니다. 리로드 필요.");
            return TryApplyProfileReload(source, text!, explicitlyRequested: true);
        }

        // New endpoints, identities, signal mappings and safety definitions must
        // never be silently adopted by a poll, even when all links are closed.
        private static bool RequiresConnectionReview(string original, string candidate)
        {
            var before=JsonNode.Parse(original)!;
            var after=JsonNode.Parse(candidate)!;
            if(new[] { "id", "participants", "modes", "links", "signals", "plcItems", "nativePlcBindings", "signalsOn", "safetyOn" }
                .Any(name=>!JsonNode.DeepEquals(before[name],after[name])))return true;
            // LinkDesk can send unsolicited replies after reconnect. A disk edit cannot
            // silently admit a new reply, remove it, or change its on-wire type or value.
            var oldMessages=before["messages"] as JsonObject;
            var newMessages=after["messages"] as JsonObject;
            var keys=(oldMessages?.Select(pair=>pair.Key)??Enumerable.Empty<string>())
                .Union(newMessages?.Select(pair=>pair.Key)??Enumerable.Empty<string>(),StringComparer.Ordinal);
            foreach(string key in keys)
            {
                var oldMessage=oldMessages?[key];var newMessage=newMessages?[key];
                if(oldMessage?["answer"] is null&&newMessage?["answer"] is null)continue;
                if(new[]{"kind","body","answer"}.Any(field=>!JsonNode.DeepEquals(oldMessage?[field],newMessage?[field])))return true;
            }
            return false;
        }
        private bool TryApplyProfileReload(ProfileSource source, string written, bool explicitlyRequested = false)
        {
            if (!ReferenceEquals(Profile, source) || !CanReloadProfile || _book.Unsaved.Count > 0) return false;
            var read = ProfileFile.ReadAtPath(written,source.Path);
            if (read.Profile is null)
            {
                _rejectedRevision = written;
                ShowReloadStatus("새 프로필에 오류가 있습니다. 기존 내용 유지: " + string.Join("\n", read.Problems));
                if(explicitlyRequested)OfferProfileRepair(source.Path,written,read);
                return false;
            }
            if (Profiles.Any(other => !ReferenceEquals(other, source) && other.Profile.Id == read.Profile.Id))
            {
                _rejectedRevision = written;
                ShowReloadStatus("다른 파일과 프로필 ID가 중복됩니다. 기존 내용 유지: " + read.Profile.Id);
                return false;
            }
            bool review=RequiresConnectionReview(source.Profile.Written,written)||source.Profile.EffectiveBindingRevision!=read.Profile.EffectiveBindingRevision;
            if (review)
            {
                _rejectedRevision=written;
                ShowReloadStatus("연결·시험 방식·신호 또는 자동 응답 설정이 변경되었습니다. 확인 후 다시 읽으세요.");
                if (!explicitlyRequested) return false;
            }
            if (explicitlyRequested && (review || Record is not null) &&
                !Confirm("프로필 다시 읽기", review
                    ? "연결 대상 또는 안전/시험/자동 응답 설정이 변경되었습니다. 새 설정을 확인한 뒤 연결하세요. 지금은 연결하지 않습니다." +
                    ((source.Profile.NativeMapBindings is not null||read.Profile.NativeMapBindings is not null)?"\n\n"+NativeDefinitionWorkspace.RevisionDetails(ProfileFile.CompareNativeMapSnapshots(source.Profile.NativeMapBindings,read.Profile.NativeMapBindings)):"")
                    : "현재 결과 표시는 새 프로필의 계획으로 바뀝니다. 저장된 시험 기록은 유지됩니다. 계속할까요?")) return false;
            if (!ReferenceEquals(Profile,source) || !CanReloadProfile || _book.Unsaved.Count > 0 ||
                ReadProfileText(source, out string? latest) is not null || latest != written || !ProfileFile.IsNativeMapCurrent(read.Profile,source.Path))
            {
                _observedRevision = null;
                ShowReloadStatus("읽는 동안 파일이 다시 변경되었습니다. 다음 확인에서 다시 읽습니다.");
                return false;
            }
            var next = new ProfileSource(source.Path, read.Profile);
            string? modeId = Mode?.Id, scenarioId = Scenario?.Id;
            _applyingReload = true;
            try
            {
                // Only disconnected old items reach this point. The existing desk
                // replacement releases old cached plan objects and does not start links.
                _profiles = Profiles.Select(other => ReferenceEquals(other, source) ? next : other).ToArray();
                _profile = next;
                _mode = next.Profile.Modes.FirstOrDefault(mode => mode.Id == modeId) ?? next.Profile.Modes.FirstOrDefault();
                ResetGroupContext();
                _scenario = Scenarios.FirstOrDefault(scenario => scenario.Id == scenarioId) ?? Scenarios.FirstOrDefault();
                _replayProfileId = _replayScenarioId = null;
                ReplayStatePath = null;
                ResetReloadObservation();
                _desk.Replace(source.Profile, next.Profile);
                ChangePlan();
                NotifyMany(nameof(Profiles), nameof(Profile), nameof(Modes), nameof(Mode), nameof(Scenarios), nameof(Scenario),
                    nameof(ProfileReloadPending), nameof(ProfileReloadStatus), nameof(CanReloadProfile), nameof(ReplayStatePath), nameof(HasReplayState));
                NotifyGroupContext();
                if(_profileLoadNotice||string.IsNullOrEmpty(Notice))Notice = "프로필 다시 읽음: " + next.DisplayPath + " (새 계획, 연결은 시작하지 않음)";
                return true;
            }
            finally { _applyingReload = false; }
        }
    }
}