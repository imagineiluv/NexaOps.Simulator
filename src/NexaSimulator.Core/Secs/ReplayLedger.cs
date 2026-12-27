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

        public ReplayLedger(string? path) => _path = path == null ? null : Path.GetFullPath(path);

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
                        if (rows.Any(r => r.Id == id || !r.Resolved))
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
            if (!r.Resolved) { if (r.State != "MalformedReply" && r.State != "AcceptedPending") r.State = "Unknown"; r.Detail = reason; }
        });

        public void Reconcile(Guid id, string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reconciliation evidence is required.", nameof(reason));
            lock (_gate)
            {
                var existing = Find(id) ?? throw new InvalidOperationException("Unknown receipt.");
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

        public ReplayReceipt? Find(Guid id) => Use(rows => rows.FirstOrDefault(r => r.Id == id), false);

        private void Mutate(Guid id, Action<ReplayReceipt> mutation) => Use(rows =>
        {
            var row = rows.Single(r => r.Id == id);
            mutation(row);
            return true;
        });

        private T Use<T>(Func<List<ReplayReceipt>, T> action, bool write = true, bool writeOnlyWhenFound = false)
        {
            lock (_gate)
            {
                if (_path == null) return action(_memory);
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                using var exclusive = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                var exists = File.Exists(_path);
                var initialized = exclusive.Length != 0;
                if (initialized && (exclusive.Length != 1 || exclusive.ReadByte() != 0x4E))
                    throw new IOException("Replay ledger initialization marker is invalid.");
                if (initialized && !exists)
                    throw new IOException("Initialized replay ledger is missing. Restore and reconcile before sending.");
                var rows = exists
                    ? JsonSerializer.Deserialize<List<ReplayReceipt>>(File.ReadAllText(_path)) ?? throw new IOException("Invalid replay ledger.")
                    : new List<ReplayReceipt>();
                if (!initialized)
                {
                    // Publish the empty/validated snapshot before recording initialization. Any crash after
                    // the marker is flushed must retain a snapshot, otherwise future sends fail closed.
                    if (!exists) SaveSnapshot(rows);
                    exclusive.Position = 0;
                    exclusive.WriteByte(0x4E);
                    exclusive.Flush(flushToDisk: true);
                }
                var result = action(rows);
                if (write && (!writeOnlyWhenFound || result != null)) SaveSnapshot(rows);
                return result;
            }
        }

        private void SaveSnapshot(List<ReplayReceipt> rows)
        {
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rows));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }
                if (File.Exists(_path)) File.Replace(temporary, _path!, null);
                else File.Move(temporary, _path!);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
