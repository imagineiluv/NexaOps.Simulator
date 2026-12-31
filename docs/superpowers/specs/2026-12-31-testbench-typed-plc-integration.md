# Typed native PLC MAP fields (P0 integration)

## Purpose
Existing native MAP XML remains the source of definitions. Import ordinary single bit-device fields into legacy `signals`, and typed native word fields into a separate `plcItems` map. This avoids flattening D/W/ZR/ASCII fields into bool signals. Existing profiles and existing safety/reset bit semantics are unchanged.

A field e.g. `"Lot":{"address":"D2001","representation":"A","points":10}` is explicit. Step `"plcItem":"Lot","plcValue":"LOT-001"` has one canonical string value (including explicitly set empty ASCII); receive requires a bounded deadline. No direction or value is inferred from a MAP. The existing PLC connection is reused. No XML source modification, no implicit production endpoint or automatic connect. Native codec handles ranges, low-byte/low-word order, exact numeric scale, no lossy value/truncation; canonical EXP/DBL/SDBL/H/B values are used. Multi-bit native arrays and ambiguous overlapping aliases are rejected, not silently coerced. Word-bit supports one bit at e.g. W1000.1, with independent bit offsets.

## Execution and evidence
- Listener/server local writes use the native McStationMemory under TestBench's existing gate, with native WriteWordsMasked for word-bit updates (adjacent bits preserved).
- Dial/client word reads/writes use the existing TcpSession and Mc3EBinary framing, positive end code and exact length. Remote word-bit writes are rejected before network activity: a read-modify-write over TCP does not protect against other independent writers, even if the local session is serialized.
- Listener receives immutable native before/after values captured under the command gate, emitted after successful response send; no local write notification. Complete same-value wire writes are legitimate receive events. Partial writes count only if the field changed.
- Dial client polls coalesced word spans. Initial baseline/reconnect baseline is not a new event; only observed changes can satisfy a receive. Polling cannot prove an identical remote re-write. Locally written values are suppressed from remote receive evidence; typed poll/write/readback use one additional operation gate so an older snapshot cannot consume the marker before the actual write. A replaced session aborts rather than sending or confirming a previous command on the new session.
- Typed writes require safety precheck, successful write and exact readback in the same TCP session (or the same native server memory lock), with no automatic resend or typed reset; no truthiness or SafetyOn reinterpretation. Unknown result stops. Typed receive observations are bounded and overflow stops rather than falsely passing. Exact expected/actual retained in RunRecord ValueChecks; legacy wire comparison/replay does not replay typed events.
- Tests are synthetic isolated loopback only; never real machinery.

## Verification plan
1. Existing EQ01/MAIN MAP load, imported profile save & reopen, exact native metadata and file unchanged; no legacy signals for all-word MAP; unsupported rows distinctly marked.
2. Native codec range/scale/ASCII and native low-order words; reject corrupt or truncated values.
3. Native vendor server and TestBench server/client operations; W1000 mask preserves neighbors; reject remote mask without any wire write.
4. Both-mode ScenarioRun: D2001 LOT-001, D1023 MAIN-002, W1000.1, ZR102=65536, B1A0 ON/OFF; exact checks and no residual bool.
5. Full locked Windows suites and package verification; merge only after verified exact integrated tree and no conflicts with concurrent roadmap.

Architecture: TestBench.Core explicitly references NexaEmulator.Core (the native address/ItemCodec contract), as it already references NexaSimulator.Core for SECS. No dependency points back from either existing native core into TestBench; the module-boundary test allows only these two explicit native core dependencies in addition to its existing common infrastructure. Desktop/Console and their lock files include that same assembly; no additional external library or driver version is introduced.
