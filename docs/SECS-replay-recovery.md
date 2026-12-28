# SECS replay evidence and recovery

The simulator distinguishes unknown/legacy SEND, Attempted (transport about to write a data frame), LocalWriteCompleted (local write completed without throwing), and PeerObserved (received frame). Local write completion does not prove peer processing. A matching secondary requires connection epoch, Session/Device ID, System Bytes and message identity. Known ACK additionally requires valid structure, W=false and defined code. HCACK 4 means accepted but not completed and blocks subsequent replay until explicit reconciliation; no ACK proves physical production or movement.

The log writer adds a correlated WRITE-COMPLETE record after a data write. Exports retain epoch, connection boundary, Problem/raw malformed body, item-count Notes, and wire observation. A split body lacking unambiguous transaction identity is unresolved and cannot be replayed as apparently valid.

Scenario reply: S6F12 checks transport response identity; ackCode: 0 adds an explicit recognized business-code expectation. An expected negative code can pass a deliberate negative test, but remains a rejection. Receive/answer checks the actual correlated transport write and exact generated body rather than reply construction.

## Desktop replay custody

Before an actual log replay send, a receipt is reserved in replay-receipts.json in the configured log folder. It stores operation GUID, time, target, request fingerprint (not raw body), wire identity, observed write/reply, state and reconciliation detail. Writes are flushed to a temporary file then replaced atomically. An endpoint lease guards a live process from concurrent reconciliation or replay. A single unresolved receipt per configured log folder blocks all new replays, including aliases of the same peer; the receipt identifies the frozen session configuration. The initialization marker is flushed after the snapshot. A missing initialized snapshot fails closed and requires restoration/reconciliation rather than automatic reset. Process/window close does not authorize retries. After restart, unresolved receipts remain blocked; initiate a new replay only after reviewing and confirming the existing operation at the real peer. A late matching reply can resolve the original receipt while the connection exists. A reply from another connection cannot.

Do not delete the ledger to clear an unknown operation. Operator reconciliation is the explicit recovery step. The receipt is evidence, not a guaranteed exactly-once business transaction. Process crash and replay duplication protection is implemented; full power-loss certification, retention/load testing and physical-device acceptance remain separate gates.

## Synthetic acceptance

Run native Windows solution build and both test assemblies. tools/Test-GemLoopback.ps1 is an independent byte oracle against a dedicated loopback GEM fixture; tools/Test-SimulatorGemLoopback.ps1 drives the actual Simulator console with an exact ordered S1F13/14 then ALID 1001 SET/CLEAR synthetic scenario. Neither accepts external addresses. Use separate fresh synthetic fixture runs/ports.

## Phase 3: commercial-readiness hardening

The bundled two netstandard2.0 GEM assemblies are rebuilt from the exact NexaGEM source 995181f111060cef06b53e68654c7874ce4ef395 (the reviewed merged phase 3 source plus the control-session fix of NexaGEM PR #18) using the documented no-symbol build. Both product versions and SHA-256 hashes are recorded in lib/README.md and checked by tests. The Simulator's independent invalid-secondary guard remains defense in depth. No new package dependency or GEM control DLL was introduced.

Resolved receipt history is automatically compacted when the active resolved count exceeds 512. It retains the newest 256 resolved rows, plus every unresolved or AcceptedPending row. Older resolved rows are stored in immutable hash-named segments (at most 256 per file); the manifest and segment lengths/hashes/counts are validated and the active index is bounded. No receipt is silently deleted. The history dialog loads all durable metadata on demand, deduplicates exact operation IDs and exports the displayed history. Current-window late responses update the original operation row without replacing its initial T3 outcome or duration. If UI events race with row creation, reopen the history dialog to load authoritative durable metadata. Historic metadata-only rows cannot reconstruct payloads that were intentionally not retained.

The version-3 ledger marker binds the active snapshot and archive manifest hashes. Publication records the exact old/new pair before an atomic file replacement; after publication the marker is finalized. A simulated interruption may safely recover either exact pair and deduplicate only identical resolved rows. An existing empty or truncated marker is never treated as new initialization; an archive with missing marker also fails closed. Missing/corrupt marker-referenced files, mismatched stale snapshots/manifests and conflicting duplicate IDs block replay. An unsupported marker version also blocks replay, including downgrading to a previous binary. Do not delete the marker or roll back only one file. Backups must include a consistent ledger snapshot, marker, archive manifest and all segments while no operation is active. Restoring an entire older backup is indistinguishable from legitimate older state without an external authority: reconcile actual peer outcomes before allowing any replay. These are deterministic interrupted-publication tests, not physical power-loss certification or tamper protection. The ordinary dated SECS raw logs still follow their configured retention policy; receipt metadata survives it, but may not reconstruct missing raw body evidence.

The desktop shows a persistent warning when the independent raw log writer has failed; it does not imply logging resumed after the one-time notification. Offline practice remains independent of real sessions and the durable receipt ledger.

## Synthetic benchmark (Windows native .NET Framework 4.8)

Reproduce with tools/Test-ReplayPerformance.ps1 -ConfirmSynthetic -Cycles 50 against a built checkout (CoreBin and ConsoleConfig may select an older exact build). The harness pre-seeds 1,000 or 10,000 resolved synthetic receipts, then executes 50 real reservation/attempt/write/ACK/release cycles through the production ledger. It checks no pending receipt, reads full history after reopen, measures first migration, median/p95 operation time, allocated managed bytes and peak working set; the 90-second loop bound limits workload. The parser uses synthetic split header/body rows with exact identities. This is a controlled benchmark on one Windows development PC, not a production load or hardware test.

| Metric | Exact 36c72df baseline (1k / 10k) | Phase 3 candidate (1k / 10k) |
| --- | ---: | ---: |
| Median cycle | 67.4 / 338.2 ms | 49.2 / 41.9 ms |
| P95 cycle | 82.7 / 407.0 ms | 72.6 / 57.0 ms |
| 50 cycles | 3.431 / 17.197 s | 2.610 / 2.622 s |
| Managed allocation | 695.6 / 7918.2 MiB | 204.5 / 332.8 MiB |
| Peak working set | 50.7 / 135.0 MiB | 52.3 / 81.8 MiB |
| Active snapshot | 402,037 / 3,858,037 B | 142,762 / 143,536 B |
| First cycle including migration | 158.4 / 438.3 ms | 298.1 / 537.8 ms |
| Split log parse (1k / 10k rows) | 33 / 890 ms | 36 / 283 ms |

Phase 3 preserved 1,050 / 10,050 exact receipts (306 active + 744 / 9,744 archived, zero unresolved in this positive benchmark), reopened in 21 / 135 ms and read complete metadata histories on demand in 8 / 68 ms. The 10k p95 improved about 7.1x and allocation fell about 95.8%. Total durable data was about 487 KB / 4.68 MB instead of 402 KB / 3.86 MB: history is retained and the new metadata is intentional. Migration adds one-time latency. The benchmark does not claim that a full 10,000-operation sequence, physical disk power failure, simultaneous customer equipment or multi-day sustained load is certified. Schedule retention, backup and higher-volume soak separately before a customer release.