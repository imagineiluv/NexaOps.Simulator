# 클라이언트 dual-peer companion (H07–H15) · 합성 확장 예제

The original [H01–H06 demo](client-plc-tc-demo.md) is unchanged. Open
`client-plc-tc-extended-demo.json` in TestBench WPF, or use CLI `--list`,
`tb_validate` and `tb_plan` before a guarded local run. Select the **client**
mode; client is the sole target. TestBench simultaneously supplies both the TC
(HSMS active, 127.0.0.1:57931) and PLC (MC3E listener, 127.0.0.1:57930).
Run one sample at a time; H01–H06 and H07–H15 intentionally share the same ports.
Verify effective settings are loopback before starting, including persisted overrides.
Reset the synthetic client application state before each case; `fresh` resets only
the harness connections.

**가상 계약:** no 클라이언트/customer implementation, proprietary 클라이언트 maps, actual
equipment, or official GEM compliance claim. Every example payload, ID, command,
status, signal and policy is a fictional demonstration; do not copy it into
a production system. Use only an isolated local synthetic/development peer.
The PLC map M100–M106 is identical to H01–H06. Stop/reset flags are logical
test flags, not a physical safety system.

| ID | Fixture stimulus | What the plan observes |
|---|---|---|
| H07 | HSMS open, S1F1→F2, S1F5→F6, S2F31→F32 | Exact demo model/status/time ACK; no production report |
| H08 | DEMO_LOCAL, then DEMO_START | HCACK=0 then 2; Start/Ready/Done OFF; report zero |
| H09 | DEMO_REMOTE, DEMO_LOT_VALIDATE_LOT001, DEMO_TRACK_IN_LOT001, DEMO_START, DEMO_TRACK_OUT_LOT001 | Five ACKs, start edge, Ready/Done stimuli, exact demo completion and clear |
| H10 | Fault ON/OFF | ALID=98001, ALCD=128/0 set/clear, ACKC5=0 to each; two reports, zero completion |
| H11 | DEMO_LOT_VALIDATE_LOT999, DEMO_TRACK_IN_LOT999 | Negative demo ACK=2 each; no production report |
| H12 | Report ACK, explicitly disconnect/reopen TC, receive report again | Same DATAID/CEID with fresh transaction, two reports, both ACKs, no extra report |
| H13 | Delayed Ready (2 s after observed start), then Done | Start release and one expected completion; missing report fails |
| H14 | Withhold Ready and Done | Client test peer's StopRequest and StartRequest clear; simulated Stopped, no completion |
| H15 | Fault and ACKC5=1; explicit DEMO_RESET | Stop and reset signals distinct, clear alarm ACK, no completion |

The HSMS adapter owns Select and S1F13/F14 establishment (observed by
`see.open`), and automatically answers *inbound* S1F1. H07 instead sends
an outbound S1F1 with the supported empty-list demonstration format and expects
an exact model response; S1F5/F6 and S2F31/F32 have simple fixture bodies
(`SFCD:B = 1`, `L[A(DEMO_IDLE)]`, `TIME:A = 20261230000000`,
`TIACK:B = 0`). It does not validate a real clock, actual online state, or
normative body semantics. The S2F41/F42 definitions use a fictional RCMD string
and B-byte ACK value. LOT IDs are embedded in the fictional command strings
for the teaching example, not defined as standard LOT validation messages.
S6F11 uses DATAID=701 and CEID=9901, and the fixture S5F1 uses ALID=98001;
all IDs are arbitrary demo values.

The runner judges observations, not presumed client internals. A PASS means the
required steps were observed and the bounded count check succeeded. `see.count`
counts incoming messages by SxFy over this run, not by application transaction
identifier; individual expected message steps check the fixture values. The final
one-second observation window is not an invariant over all future time, nor does
a final OFF state prove there was never a transient edge. H12 requires re-report
with the same fixture values and two transaction-specific ACKs; this is **not**
proof of application-side deduplication, persistence, or exactly-once effects.
H14 verifies a bounded observed response, not the client's internal timeout or timer.
For actual timing/state/authorization claims use the isolated client's own log and
authorized spec. H03 in the original pack separately demonstrates withholding
a TC ACK.

## Verification

`ClientExtendedDemoTests` compiles each profile into real Framework workflow
nodes and exercises the deterministic peer through the actual runner. H09 and
H10 also run synthetic opposite peers over actual local TCP HSMS/MC3E; the
test examines received primary and corresponding transmitted secondary System
Bytes/W-bit, as well as the PLC evidence. This is not a real client/product test.
