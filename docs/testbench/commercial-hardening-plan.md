# TestBench commercial hardening — Phase 1

## User-approved scope and design

TestBench must act as both the simulated equipment PLC and upper TC while the development client is the sole system under test. Keep the existing Simulator and Emulator standalone and the .NET Framework 4.8 / VS2019 build untouched. The TestBench product remains a .NET 10 native WPF/CLI tool in the existing src/tests/samples layout. Reuse the Framework workflow runner rather than creating a parallel execution engine.

### Approach
- Use one canonical TestBench profile plus a visual editor and an offline, strictly validated importer for representable native PLC/SECS source segments. Original files remain authoritative and untouched. An unsupported native construct is a diagnostic, never silently dropped or simulated incorrectly.
- Do not couple independent legacy desktop executables inside the WPF UI, auto-start a remote server, or approximate advanced protocol behavior. Keep the current offline dedicated legacy editors and configuration checks; add explicit import/compatibility review and only run approved local synthetic flows.
- Use the existing RunRecord/wire provenance and explicit failure states for timing, reporting and MCP. The model may suggest changes or make a draft, but may not self-certify a pass, resend a transaction automatically, reset equipment, or execute against external endpoints.

### Acceptance gates
1. Core native import: representative existing PLC workflow + MAP and SECS scenario + SMD, ownership/direction and explicit segment ordering, no file writes or network, all-or-nothing diagnostics on unrepresentable features.
2. WPF visual workflow editing: explicit edit/save, original data preservation, ordering and references, undo/redo, keyboard and scaling tests with real data, no connection side effect.
3. client scenarios: preserve H01–H06, extend with synthetic Initial/state/LOT/command/alarm/timeout/reconnect cases, actual loopback evidence with synthetic peers where applicable. Customer SMD/PLC MAP, approved client version and actual acceptance remain separate.
4. MCP: validated draft, bounded diagnosis with no raw leakage, recommendation and explicit approval for a fresh loopback-only retest, no unsafe retries. Verify in Simulator and NexaCoder default/owner opt-in paths.
5. Operations: measurable serial/repeat soak with failure and resource trend reports, short smoke first, full 24h separately when PC resources permit. Reproducible package verification; private dependencies excluded from source and artifact publication; hosted CI skip is not an executed pass.
6. Integration: exact current branch ancestry, native serial suite and existing VS2019 compatibility. Push only the validated candidate; no force/admin, no change to parallel developer branches. Do not claim real client/physical safety or 24h performance without matching evidence.

## Additional proposed scope (not included by default)
Specification-based case generation, log-to-scenario drafting, requirement coverage matrix and regression comparison dashboard; assess independently after phase 1.
