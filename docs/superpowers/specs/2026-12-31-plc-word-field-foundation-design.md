# P0 typed PLC word value foundation — design

## Intent / branch boundaries

TestBench still interprets profile signals as Boolean bits. Native emulator MC 3E can already read/write words and has DeviceAddress/McDeviceInfo and ItemCodec. Do not widen the profile or wire semantics until all runtime layers implement typed values. The requested first deliverable is a reusable strict offline representation/codec that can be used later by the TestBench adapters, with independent tests.

Main is 8e4a4d5; roadmap branch fa37366 is 21 ahead / 106 behind of main, same ancestor 3d25847. The roadmap modifies PlcServerLink, SocketLink, RunValues, MessageWork, ScenarioRun, ScenarioRun.Steps, ScenarioWorkflowCompiler, old CLI/MCP and WPF code, and their tests. It introduces debug compare/set, watch provenance and resume behavior. Those files are explicitly out of scope. Roadmap #191 addresses extraction/interchange and #193 impact analysis: no competing authoring format, schema, MCP endpoints or import mapping. Do not modify issue records. No actual equipment, sockets, driver writes, automatic retry, or publish of typed execution features.

Approaches:
1. Broaden legacy signals to allow words directly: rejected because the bool runtime would misinterpret them and overlap ongoing work.
2. Add a duplicate MC3E client or codec: rejected; existing shared NexaLogic and Emulator native codec already define wire/value semantics.
3. Build a disjoint, strict reusable word field using existing DeviceAddress, McDeviceInfo, Mc3EBinary limits and ItemCodec; later adapt the runtime only with coordinated integration. Chosen.

Implementation files: new NexaEmulator.Core/Tags/PlcWordField.cs and new NexaEmulator.Tests/PlcWordFieldTests.cs; add compile entries only to NexaEmulator.Core.csproj and NexaEmulator.Tests.csproj. No profile/runtime changes. .NET Framework 4.8, C# 9, existing libraries only.

## Offline contract

PlcWordField.Parse(string address, ItemRepresentation representation, int wordCount, double multiplier=1) returns immutable device/start/width/representation/multiplier. Existing DeviceAddress.TryParse defines radix (W/SW hex; D/R/ZR decimal for MAP display; leading zeros normalized). Only native-supported non-bit device; validate 24-bit range and inclusive last word; count <= Mc3EBinary.MaximumWords. Word-bit address W1000.0, native bit devices, malformed addresses and unsupported device codes refuse. Only I/SI (one or two words) and A (1..limit words) accepted; A requires multiplier 1. Numeric scaled values require finite positive multiplier, invariant numeric input and exact round-trip through native codec; reject rounding/truncation/overflow. ASCII accepts printable chars only, no trailing user spaces (ambiguous with native padding), max 2 chars per word, embedded spaces preserved, native low-byte-first and NUL padding. Decode exact count only; reject invalid wire control/non-ASCII bytes and embedded NUL followed by non-space text rather than normalizing corrupt data; canonical trailing spaces/NUL padding trimmed according to existing ItemCodec. Encode delegates ItemCodec.Encode, Decode delegates ItemCodec.Decode; do not implement transport or write memory.

## Acceptance matrix

| Input | Expected output / refusal |
|---|---|
| D1000 I 1: 0,65535 | exact 0/FFFF; -1,65536 reject |
| W1000 SI 1: -32768,32767 | 8000/7FFF; outside range reject |
| D1000 I/SI 2: 0x11223344 numeric decimal, -2147483648 | words 3344,1122; signed min 0000,8000; exact round-trip; overflow rejects |
| ZR100 I 1 | native MAP decimal 100; W1000 parses hex 0x1000; D1000 decimal |
| D1023 A 10: LOT-001 | 4F4C,2D54,3030,0031 then zeros; round-trip; max 20 chars accepted; 21 refused |
| A field embedded spaces, odd width, empty | preserve embedded spaces, low-byte-first odd byte NUL, empty zero-filled |
| A field non-ASCII Korean, NUL/control, trailing user spaces | refuse, no lossy conversion |
| A wire embedded NUL/non-ASCII/control or incorrect word count | refuse, no silent payload masking |
| Numeric scale 0.1: 12.3 => 123; 12.34 | exact first; second refused rather than rounded; signed negative exact test |
| invalid multiplier, I/SI width 0 or 3, A word count 0/max+1, D16777215 width2 | refuse before allocation/encoding |
| B1A0, M100, W1000.0, D-1, unknown device, D16777216 | refuse as not a valid word-field |
| existing native EQ01 and MAIN_MAP metadata | D/ W/ ZR parsed with native radix, LOT_NO D1023 width10 A matches values; WORD-BIT remains unsupported |
| current TestBench bool profile and CLI/MCP | unchanged; word field helper has no dependency on runtime execution |

## Later coordinated integration gates (not delivered by this foundation)

Bind typed definitions only after the authoring/interchange owner agrees. TestBench client/server must use same native core on loopback, both DIAL/LISTEN exact read/write and ACK, no resend on unknown outcome, exact response size/end code, no background hash alias, shared memory parity. WORD-BIT requires native masked read/modify/write atomicity (no lost neighboring bits across peers), distinct from Boolean bit devices. Workflow steps must explicitly distinguish read/assert/write, string and numeric values and widths, provenance & event timing, safety/residual Boolean unchanged. Profile editor/import and MCP may expose typed fields only after all runtime layers and both transports pass. No test currently on real equipment or actual customer MAP.