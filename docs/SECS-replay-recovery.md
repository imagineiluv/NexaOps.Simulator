# SECS replay evidence and recovery

The simulator distinguishes unknown/legacy SEND, Attempted (transport about to write a data frame), LocalWriteCompleted (local write completed without throwing), and PeerObserved (received frame). Local write completion does not prove peer processing. A matching secondary requires connection epoch, Session/Device ID, System Bytes and message identity. Known ACK additionally requires valid structure, W=false and defined code. HCACK 4 means accepted but not completed and blocks subsequent replay until explicit reconciliation; no ACK proves physical production or movement.

The log writer adds a correlated WRITE-COMPLETE record after a data write. Exports retain epoch, connection boundary, Problem/raw malformed body, item-count Notes, and wire observation. A split body lacking unambiguous transaction identity is unresolved and cannot be replayed as apparently valid.

Scenario reply: S6F12 checks transport response identity; ackCode: 0 adds an explicit recognized business-code expectation. An expected negative code can pass a deliberate negative test, but remains a rejection. Receive/answer checks the actual correlated transport write and exact generated body rather than reply construction.

## Desktop replay custody

Before an actual log replay send, a receipt is reserved in replay-receipts.json in the configured log folder. It stores operation GUID, time, target, request fingerprint (not raw body), wire identity, observed write/reply, state and reconciliation detail. Writes are flushed to a temporary file then replaced atomically. An endpoint lease guards a live process from concurrent reconciliation or replay. A single unresolved receipt per configured log folder blocks all new replays, including aliases of the same peer; the receipt identifies the frozen session configuration. The initialization marker is flushed after the snapshot. A missing initialized snapshot fails closed and requires restoration/reconciliation rather than automatic reset. Process/window close does not authorize retries. After restart, unresolved receipts remain blocked; initiate a new replay only after reviewing and confirming the existing operation at the real peer. A late matching reply can resolve the original receipt while the connection exists. A reply from another connection cannot.

Do not delete the ledger to clear an unknown operation. Operator reconciliation is the explicit recovery step. The receipt is evidence, not a guaranteed exactly-once business transaction. Process crash and replay duplication protection is implemented; full power-loss certification, retention/load testing and physical-device acceptance remain separate gates.

## Synthetic acceptance

Run native Windows solution build and both test assemblies. tools/Test-GemLoopback.ps1 is an independent byte oracle against a dedicated loopback GEM fixture; tools/Test-SimulatorGemLoopback.ps1 drives the actual Simulator console with an exact ordered S1F13/14 then ALID 1001 SET/CLEAR synthetic scenario. Neither accepts external addresses. Use separate fresh synthetic fixture runs/ports.
