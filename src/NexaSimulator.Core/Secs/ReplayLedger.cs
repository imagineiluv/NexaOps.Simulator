using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexaGEM.Abstractions;

namespace NexaSimulator.Secs
{
    public sealed class ReplayReceipt
    {
        public Guid Id { get; set; }
        public string Endpoint { get; set; } = "";
        public string RequestHash { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
        public byte Stream { get; set; }
        public byte Function { get; set; }
        public bool Wait { get; set; }
        public string? ConnectionId { get; set; }
        public uint? SystemBytes { get; set; }
        public ushort? SessionId { get; set; }
        public bool WireWritten { get; set; }
        public bool PeerReplyObserved { get; set; }
        public string State { get; set; } = "Reserved";
        public string? Detail { get; set; }
        public byte? AckCode { get; set; }
        public DateTime? InitialUncertainUtc { get; set; }
        public string? InitialUncertainDetail { get; set; }
        public DateTime? ReplyObservedUtc { get; set; }

        public bool Resolved => State == "Written" || State == "ReplyReceived" || State == "Acknowledged" ||
            State == "Rejected" || State == "ErrorReply" || State == "Reconciled";
    }

    /// <summary>Fail-closed replay custody. A reservation is flushed before sending; recovery never resends.
    /// Only an exact request identity can resolve its receipt. No raw message body is persisted.</summary>
    public sealed class ReplayLedger : IDisposable
    {
        private readonly string? _path;
        private readonly object _gate = new object();
        private readonly Dictionary<Guid, FileStream> _leases = new Dictionary<Guid, FileStream>();
        private readonly List<ReplayReceipt> _memory = new List<ReplayReceipt>();

        // Hysteresis avoids rotating on every receipt; all unresolved receipts stay active.
        private const int KeepResolved = 256;
        private const int RotateAt = 512;
        private const int SegmentSize = 256;
        private readonly Dictionary<Guid, ArchivedReceipt> _archiveIndex = new Dictionary<Guid, ArchivedReceipt>();
        private readonly Dictionary<string, (long Length, DateTime Modified, int Count)> _verifiedSegments = new Dictionary<string, (long, DateTime, int)>(StringComparer.Ordinal);
        private List<ArchiveSegment> _segments = new List<ArchiveSegment>();

        private sealed class ArchivedReceipt
        {
            public string Segment { get; }
            public string Fingerprint { get; }
            public ArchivedReceipt(string segment, string fingerprint) { Segment = segment; Fingerprint = fingerprint; }
        }

        public sealed class ArchiveSegment
        {
            public string Name { get; set; } = "";
            public int Count { get; set; }
            public long Length { get; set; }
        }

        public sealed class LedgerSummary
        {
            public int Active { get; set; }
            public int Unresolved { get; set; }
            public int Archived { get; set; }
            public long ActiveBytes { get; set; }
            public long ArchiveBytes { get; set; }
        }

        private string ArchiveFolder => _path + ".archive";
        private string ArchiveManifest => _path + ".archives.json";

        private readonly Action<string>? _failpoint;
        public ReplayLedger(string? path) : this(path, null) { }
        internal ReplayLedger(string? path, Action<string>? failpoint)
        {
            _path = path == null ? null : Path.GetFullPath(path);
            _failpoint = failpoint;
        }

        public sealed class LedgerMarker
        {
            public int Version { get; set; } = 3;
            public string Snapshot { get; set; } = "";
            public string? Manifest { get; set; }
            public bool Pending { get; set; }
            public string? NextSnapshot { get; set; }
            public string? NextManifest { get; set; }
        }

        public ReplayReceipt? Pending(string endpoint) =>
            Use(rows => rows.FirstOrDefault(r => r.Endpoint == endpoint && !r.Resolved), false);

        public ReplayReceipt? PendingAny() => Use(rows => rows.FirstOrDefault(r => !r.Resolved), false);

        public void Begin(Guid id, string endpoint, LogEntry request)
        {
            lock (_gate)
            {
                FileStream? lease = AcquireEndpoint(endpoint);
                try
                {
                    Use(rows =>
                    {
                        if (_archiveIndex.ContainsKey(id) || rows.Any(r => r.Id == id || !r.Resolved))
                            throw new InvalidOperationException("Unresolved replay receipt; reconcile before another send.");
                        using var sha = SHA256.Create();
                        rows.Add(new ReplayReceipt
                        {
                            Id = id, Endpoint = endpoint, CreatedUtc = DateTime.UtcNow,
                            Stream = request.Stream, Function = request.Function, Wait = request.Wait,
                            RequestHash = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(request.ToText())))
                        });
                        return true;
                    });
                    if (lease != null) _leases.Add(id, lease);
                    lease = null;
                }
                finally { lease?.Dispose(); }
            }
        }

        public void MarkAttempt(Guid id, LogEntry observed)
        {
            Mutate(id, r =>
            {
                if (observed.ConnectionId == null || !observed.SystemBytes.HasValue || observed.Direction != LogDirection.Sent ||
                    observed.Stream != r.Stream || observed.Function != r.Function || observed.Wait != r.Wait)
                    throw new InvalidOperationException("Replay identity unavailable.");
                if (r.ConnectionId != null && (r.ConnectionId != observed.ConnectionId || r.SystemBytes != observed.SystemBytes))
                    throw new InvalidOperationException("Replay identity changed.");
                r.ConnectionId = observed.ConnectionId;
                r.SystemBytes = observed.SystemBytes;
                r.SessionId = observed.SessionId;
                if (!r.Resolved) r.State = "Attempted";
            });
        }

        public void MarkWritten(Guid id) => Mutate(id, r =>
        {
            r.WireWritten = true;
            if (!r.Resolved && r.State != "MalformedReply" && r.State != "AcceptedPending") r.State = r.Wait ? "Waiting" : "Written";
        });

        public void MarkUnknown(Guid id, string reason) => Mutate(id, r =>
        {
            if (!r.Resolved && r.State != "AcceptedPending")
            {
                if (r.State != "MalformedReply") r.State = "Unknown";
                r.Detail = reason;
                if (!r.InitialUncertainUtc.HasValue)
                {
                    r.InitialUncertainUtc = DateTime.UtcNow;
                    r.InitialUncertainDetail = reason;
                }
            }
        });

        /// <summary>Record the actual T3 outcome even if a correlated reply races it; do not downgrade durable resolution.</summary>
        public void NoteTimeout(Guid id, string reason) => Mutate(id, r =>
        {
            r.InitialUncertainUtc = r.InitialUncertainUtc ?? DateTime.UtcNow;
            r.InitialUncertainDetail = r.InitialUncertainDetail ?? reason;
            if (!r.Resolved && r.State != "AcceptedPending" && r.State != "MalformedReply")
            {
                r.State = "Unknown";
                r.Detail = reason;
            }
        });

        public void Reconcile(Guid id, string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reconciliation evidence is required.", nameof(reason));
            lock (_gate)
            {
                var existing = Find(id) ?? throw new InvalidOperationException("Unknown receipt.");
                if (existing.Resolved) return;
                using var lease = AcquireEndpoint(existing.Endpoint);
                Mutate(id, r => { if (!r.Resolved) { r.State = "Reconciled"; r.Detail = reason; } });
            }
        }

        public void EndOperation(Guid id)
        {
            lock (_gate)
            {
                if (_leases.TryGetValue(id, out var lease))
                {
                    _leases.Remove(id);
                    lease.Dispose();
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                foreach (var lease in _leases.Values) lease.Dispose();
                _leases.Clear();
            }
        }

        private FileStream? AcquireEndpoint(string endpoint)
        {
            if (_path == null) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var sha = SHA256.Create();
            var id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(endpoint))).Replace("-", "");
            try { return new FileStream(_path + "." + id + ".lease", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) { throw new InvalidOperationException("An operation is still active for this endpoint.", ex); }
        }

        public ReplayReceipt? ObserveReply(LogEntry response)
        {
            if (response.Direction != LogDirection.Received || response.ConnectionId == null) return null;
            var original = SecsPairs.OriginalHeader(response);
            if (original.HasValue && (!original.Value.Wait || (response.SessionId.HasValue && response.SessionId != original.Value.SessionId))) return null;
            var sb = original?.SystemBytes ?? response.SystemBytes;
            if (!sb.HasValue) return null;
            return Use(rows =>
            {
                var candidates = rows.Where(r => !r.Resolved && r.State != "AcceptedPending" && r.Wait && r.ConnectionId == response.ConnectionId &&
                    r.SystemBytes == sb && r.SessionId == (original?.SessionId ?? response.SessionId) && r.Stream == (original?.Stream ?? response.Stream) &&
                    (original.HasValue ? r.Function == original.Value.Function : response.Function == 0 || response.Function == r.Function + 1)).ToArray();
                if (candidates.Length != 1) return null;
                var receipt = candidates[0];
                receipt.PeerReplyObserved = true;
                receipt.ReplyObservedUtc = DateTime.UtcNow;
                if (response.Problem != null || response.Notes.Count != 0 || response.Wait)
                    receipt.State = "MalformedReply";
                else if (original.HasValue || response.Function == 0)
                    receipt.State = "ErrorReply";
                else if (AckReceipt.Name(response.Stream, response.Function) is string ackName)
                {
                    var message = new SecsMessage(response.Stream, response.Function, false, sb.Value, response.Body?.Item);
                    if (!AckReceipt.TryRead(message, out var code))
                        receipt.State = "MalformedReply";
                    else
                    {
                        receipt.AckCode = code;
                        receipt.State = ackName == "HCACK" && code == 4 ? "AcceptedPending" : code == 0 ? "Acknowledged" : "Rejected";
                    }
                }
                else receipt.State = "ReplyReceived";
                return receipt;
            }, writeOnlyWhenFound: true);
        }

        public ReplayReceipt? Find(Guid id) => Use(rows => rows.FirstOrDefault(r => r.Id == id) ?? FindArchived(id), false);

        /// <summary>Validated full receipt history, read on demand. Archived rows contain no raw message body.</summary>
        public IReadOnlyList<ReplayReceipt> ReadHistory() => Use<IReadOnlyList<ReplayReceipt>>(rows =>
            rows.Concat(_segments.SelectMany(ReadSegment)).OrderByDescending(r => r.CreatedUtc).ThenBy(r => r.Id).ToArray(), false);

        public LedgerSummary Summary() => Use(rows => new LedgerSummary
        {
            Active = rows.Count, Unresolved = rows.Count(r => !r.Resolved), Archived = _archiveIndex.Count,
            ActiveBytes = _path == null ? 0 : new FileInfo(_path).Length,
            ArchiveBytes = _segments.Sum(segment => segment.Length)
        }, false);

        private ReplayReceipt? FindArchived(Guid id)
        {
            if (!_archiveIndex.TryGetValue(id, out var location)) return null;
            return ReadSegment(_segments.Single(segment => segment.Name == location.Segment)).Single(row => row.Id == id);
        }

        private void Mutate(Guid id, Action<ReplayReceipt> mutation) => Use(rows =>
        {
            var row = rows.SingleOrDefault(r => r.Id == id);
            if (row == null)
            {
                var archived = FindArchived(id) ?? throw new InvalidOperationException("Unknown receipt.");
                var fingerprint = Fingerprint(archived);
                mutation(archived);
                if (fingerprint != Fingerprint(archived)) throw new InvalidOperationException("Archived receipt is immutable.");
            }
            else mutation(row);
            return true;
        });

        private T Use<T>(Func<List<ReplayReceipt>, T> action, bool write = true, bool writeOnlyWhenFound = false)
        {
            lock (_gate)
            {
                if (_path == null) return action(_memory);
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                using var exclusive = OpenMarker(_path + ".lock", out var created);
                var exists = File.Exists(_path);
                var initialized = !created;
                if (initialized && exclusive.Length == 0)
                    throw new IOException("Existing replay ledger marker is empty or truncated. Restore and reconcile before sending.");
                var legacyArchive = false;
                LedgerMarker? marker = null;
                if (initialized && exclusive.Length <= 2)
                {
                    if (exclusive.ReadByte() != 0x4E || exclusive.Length == 2 && exclusive.ReadByte() != 0x41)
                        throw new IOException("Replay ledger initialization marker is invalid.");
                    legacyArchive = exclusive.Length == 2;
                }
                else if (initialized)
                {
                    if (exclusive.Length > 4096) throw new IOException("Replay ledger marker is invalid.");
                    var markerBytes = new byte[(int)exclusive.Length];
                    int at = 0;
                    while (at < markerBytes.Length)
                    {
                        var read = exclusive.Read(markerBytes, at, markerBytes.Length - at);
                        if (read == 0) throw new IOException("Truncated replay ledger marker.");
                        at += read;
                    }
                    try { marker = JsonSerializer.Deserialize<LedgerMarker>(Encoding.UTF8.GetString(markerBytes)); }
                    catch (JsonException ex) { throw new IOException("Invalid replay ledger marker.", ex); }
                    if (marker == null || marker.Version != 3 || !ValidHash(marker.Snapshot) ||
                        marker.Manifest != null && !ValidHash(marker.Manifest) ||
                        marker.Pending && (!ValidHash(marker.NextSnapshot) || marker.NextManifest != null && !ValidHash(marker.NextManifest)) ||
                        !marker.Pending && (marker.NextSnapshot != null || marker.NextManifest != null))
                        throw new IOException("Replay ledger marker is invalid or unsupported.");
                }
                if (initialized && !exists)
                    throw new IOException("Initialized replay ledger is missing. Restore and reconcile before sending.");
                var manifestExists = File.Exists(ArchiveManifest);
                if (created && manifestExists)
                    throw new IOException("Replay archive exists but its ledger marker is missing. Restore and reconcile before sending.");
                if (legacyArchive && !manifestExists)
                    throw new IOException("Initialized replay archive manifest is missing. Restore before sending.");
                var snapshotBytes = exists ? File.ReadAllBytes(_path) : Encoding.UTF8.GetBytes("[]");
                var snapshotHash = Hash(snapshotBytes);
                var manifestHash = manifestExists ? Hash(File.ReadAllBytes(ArchiveManifest)) : null;
                if (marker != null && !(marker.Snapshot == snapshotHash && marker.Manifest == manifestHash) &&
                    !(marker.Pending && marker.NextSnapshot == snapshotHash && marker.NextManifest == manifestHash))
                    throw new IOException("Replay ledger snapshot/manifest is stale or inconsistent. Restore a consistent backup and reconcile before sending.");
                var rows = JsonSerializer.Deserialize<List<ReplayReceipt>>(Encoding.UTF8.GetString(snapshotBytes).TrimStart('\uFEFF'))
                    ?? throw new IOException("Invalid replay ledger.");
                if (rows.Any(r => r == null || r.Id == Guid.Empty) || rows.GroupBy(r => r.Id).Any(g => g.Count() != 1))
                    throw new IOException("Invalid or duplicate receipt ID in active snapshot.");
                RefreshArchive();
                // Legacy markers migrate only after validating the existing snapshot/archive. A pending
                // publication may recover only either exact old or exact new pair; neither permits guessing.
                if (marker == null || marker.Pending)
                {
                    if (!exists) WriteAtomic(_path, snapshotBytes);
                    marker = new LedgerMarker { Snapshot = snapshotHash, Manifest = manifestHash };
                    WriteMarker(exclusive, marker);
                }
                RemoveArchivedDuplicates(rows);
                var result = action(rows);
                if (write && (!writeOnlyWhenFound || result != null))
                {
                    Rotate(rows, exclusive, marker);
                    var next = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rows));
                    var nextHash = Hash(next);
                    if (nextHash != marker.Snapshot)
                        Publish(exclusive, marker, nextHash, marker.Manifest, () => WriteAtomic(_path, next), "snapshot-published");
                }
                return result;
            }
        }

        private static FileStream OpenMarker(string path, out bool created)
        {
            try
            {
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                created = true;
                return stream;
            }
            catch (IOException) when (File.Exists(path))
            {
                created = false;
                return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
        }

        private static bool ValidHash(string? hash) => hash != null && hash.Length == 64 &&
            hash.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f');

        private static void WriteMarker(FileStream exclusive, LedgerMarker marker)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(marker));
            exclusive.Position = 0;
            exclusive.SetLength(0);
            exclusive.Write(bytes, 0, bytes.Length);
            exclusive.Flush(flushToDisk: true);
        }

        private void Publish(FileStream exclusive, LedgerMarker marker, string snapshot, string? manifest,
            Action write, string stage)
        {
            // Record both exact pairs before changing one atomically replaced file. Interruption before
            // finalization can recover the old or new pair, but restoring a stale committed backup cannot.
            marker.Pending = true;
            marker.NextSnapshot = snapshot;
            marker.NextManifest = manifest;
            WriteMarker(exclusive, marker);
            write();
            _failpoint?.Invoke(stage);
            marker.Snapshot = snapshot;
            marker.Manifest = manifest;
            marker.Pending = false;
            marker.NextSnapshot = null;
            marker.NextManifest = null;
            WriteMarker(exclusive, marker);
        }

        private void RemoveArchivedDuplicates(List<ReplayReceipt> rows)
        {
            // A process can stop after publishing archive+manifest but before replacing the active snapshot.
            // Only exact resolved duplicates may be removed. Unresolved or conflicting copies fail closed.
            foreach (var row in rows)
                if (_archiveIndex.TryGetValue(row.Id, out var old) && (!row.Resolved || Fingerprint(row) != old.Fingerprint))
                    throw new IOException("Conflicting active and archived replay receipt: " + row.Id);
            rows.RemoveAll(row => _archiveIndex.ContainsKey(row.Id));
        }

        private void Rotate(List<ReplayReceipt> rows, FileStream exclusive, LedgerMarker marker)
        {
            var count = rows.Count(r => r.Resolved);
            if (count <= RotateAt) return;
            var older = rows.Where(r => r.Resolved && !_leases.ContainsKey(r.Id))
                .OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id).Take(count - KeepResolved).ToArray();
            if (older.Length == 0) return;
            Directory.CreateDirectory(ArchiveFolder);
            var next = new List<ArchiveSegment>(_segments);
            for (var i = 0; i < older.Length; i += SegmentSize)
            {
                var page = older.Skip(i).Take(SegmentSize).ToArray();
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(page));
                var name = Hash(bytes) + ".json";
                var segment = new ArchiveSegment { Name = name, Count = page.Length, Length = bytes.Length };
                var target = Path.Combine(ArchiveFolder, name);
                // A crash before manifest publication leaves an orphan; deterministic names allow safe reuse.
                if (!File.Exists(target)) WriteAtomic(target, bytes);
                else ReadSegment(segment);
                if (next.Any(old => old.Name == name)) throw new IOException("Duplicate archive segment.");
                next.Add(segment);
            }
            // Archive and manifest become durable before active rows are removed.
            var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(next));
            Publish(exclusive, marker, marker.Snapshot, Hash(manifestBytes), () => WriteAtomic(ArchiveManifest, manifestBytes), "manifest-published");
            RefreshArchive();
            _failpoint?.Invoke("archive-published");
            RemoveArchivedDuplicates(rows);
        }

        private void RefreshArchive()
        {
            var manifestExists = File.Exists(ArchiveManifest);
            var segments = manifestExists
                ? JsonSerializer.Deserialize<List<ArchiveSegment>>(File.ReadAllText(ArchiveManifest)) ?? throw new IOException("Invalid replay archive manifest.")
                : new List<ArchiveSegment>();
            if (segments.Any(segment => segment == null)) throw new IOException("Invalid null replay archive manifest segment.");
            if (manifestExists && segments.Count == 0)
                throw new IOException("Replay archive manifest is empty.");
            if (segments.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count() != segments.Count ||
                _verifiedSegments.Keys.Any(old => !segments.Any(s => s.Name == old)))
                throw new IOException("Replay archive manifest has duplicate or missing segments.");
            foreach (var segment in segments)
            {
                ValidateSegmentName(segment);
                var info = new FileInfo(Path.Combine(ArchiveFolder, segment.Name));
                if (!info.Exists || info.Length != segment.Length)
                    throw new IOException("Missing or truncated replay archive segment: " + segment.Name);
                if (_verifiedSegments.TryGetValue(segment.Name, out var known) &&
                    known.Length == info.Length && known.Modified == info.LastWriteTimeUtc && known.Count == segment.Count) continue;
                // Validate hash/content on initial open or metadata change. Cold history is never reread per mutation.
                var records = ReadSegment(segment);
                foreach (var receipt in records)
                {
                    var fingerprint = Fingerprint(receipt);
                    if (_archiveIndex.TryGetValue(receipt.Id, out var old) &&
                        (old.Segment != segment.Name || old.Fingerprint != fingerprint))
                        throw new IOException("Duplicate/conflicting archived replay receipt: " + receipt.Id);
                    _archiveIndex[receipt.Id] = new ArchivedReceipt(segment.Name, fingerprint);
                }
                _verifiedSegments[segment.Name] = (info.Length, info.LastWriteTimeUtc, segment.Count);
            }
            _segments = segments;
        }

        private static void ValidateSegmentName(ArchiveSegment segment)
        {
            if (segment.Name == null || segment.Name.Length != 69 ||
                !segment.Name.EndsWith(".json", StringComparison.Ordinal) ||
                segment.Name.Take(64).Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) ||
                segment.Count < 1 || segment.Count > SegmentSize || segment.Length < 1)
                throw new IOException("Invalid replay archive segment manifest.");
        }

        private IReadOnlyList<ReplayReceipt> ReadSegment(ArchiveSegment segment)
        {
            ValidateSegmentName(segment);
            var bytes = File.ReadAllBytes(Path.Combine(ArchiveFolder, segment.Name));
            if (bytes.LongLength != segment.Length || Hash(bytes) + ".json" != segment.Name)
                throw new IOException("Corrupt replay archive segment: " + segment.Name);
            var rows = JsonSerializer.Deserialize<ReplayReceipt[]>(Encoding.UTF8.GetString(bytes)) ?? throw new IOException("Invalid replay archive segment.");
            if (rows.Length != segment.Count || rows.Any(r => r == null || !r.Resolved || r.Id == Guid.Empty) ||
                rows.Select(r => r.Id).Distinct().Count() != rows.Length)
                throw new IOException("Invalid or unresolved receipts in replay archive segment.");
            return rows;
        }

        private static string Fingerprint(ReplayReceipt row) => Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row)));
        private static string Hash(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static void WriteAtomic(string path, byte[] bytes)
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}