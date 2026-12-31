# Client dual-peer demo — TC + equipment replacement

This fictional scenario pack is for a **client under test**. TestBench, not another separately launched simulator, acts as both the upper TC host and the equipment PLC. The message names, command values, CEID, addresses and behavior below define a deliberately small synthetic contract. They are **not a customer specification, factory integration result, or physical safety system**.

## Topology / connect the local client

```
 TestBench (TC host, HSMS active)  ---- TCP 127.0.0.1:57931 ---->  client (HSMS equipment, passive)
 TestBench (equipment, MC3E server) <--- TCP 127.0.0.1:57930 ----- client (MC3E client)
                         both TestBench links belong to one canonical Framework workflow run
```

| Interface | TestBench endpoint | Client test configuration |
|---|---|---|
| Equipment PLC | MC3E listener `127.0.0.1:57930` | Mitsubishi MC3E client, binary, connect only to local loopback |
| Upper TC | HSMS active host, dials `127.0.0.1:57931` | HSMS passive equipment, Session/Device ID 0; configure the client's own T3 to 3 s for H03 |

Use an isolated development client process; never route production PLC/TC connections or change real device configuration. TestBench's HSMS adapter performs Select and S1F13/S1F14 automatically; the scenario observes the resulting communication-ready state. Its PLC server uses the synthetic bit map below. If your client waits for a PLC to appear, enable its normal reconnect behavior; fresh scenarios open TestBench's PLC listener and then the TC link.

Do **not** start the separate native NexaEmulator or NexaSimulator on these same ports; TestBench is replacing both peers for this workflow. Native sample patterns used for this demo are `samples/workflows/EQ01_PLC/lot-start-reply.workflow`, `samples/secs/scenarios/lot.scenario.yaml`, and the existing combined-protocol `mirror.json` test. No customer SMD/MAP or actual client logic is supplied; adapt the synthetic contract only after reviewing your test client's own authorized specification.

## Load and run

1. In TestBench WPF open `samples/testbench/client-plc-tc-demo.json` (packaged copy: `profiles/client-plc-tc-demo.json`); select **client**. Inspect the effective links and confirm both resolved hosts are `127.0.0.1`. A persisted link override may change the effective endpoint: do not execute unless both are loopback.
2. Configure the isolated client using the endpoint map above. Start only the local client and then the selected TestBench scenario with the normal operator confirmation. Reset the **synthetic client state** before each case; the profile's `fresh` resets the TestBench connection session, not the external client's application state.
3. Read-only profile validation/plan (no sockets):

   ```powershell
   NexaTestBench.Console.exe samples/testbench/client-plc-tc-demo.json --list
   ```

4. For a guarded MCP run, start `NexaTestBench.Console.exe mcp --root <absolute path to Simulator repo> --allow-local-run`, call `tb_validate`, then `tb_plan` or `tb_workflow_export` with `profile=samples/testbench/client-plc-tc-demo.json`, `mode=client`, `scenario=H01`. The export is the canonical Framework document, not a standalone real-device program. After explicit approval, `tb_run_start` takes those fields, `confirm=true`, `timeoutSeconds=60`, and enforces literal loopback (including effective settings); the MCP run does not use machine overrides. Poll `tb_run_status` and inspect `tb_result`/wire evidence. Repeat with the individual H02–H06 IDs, not a parallel run sharing these ports.

## Synthetic wire contract

The client test build must understand these example values. This demo intentionally uses no proprietary recipe, lot, carrier, material, or site-specific fields.

### PLC bit map (all initial values OFF)

| Signal | Address | Writer / owner |
|---|---|---|
| StartRequest | M100 | Client |
| Ready | M101 | TestBench equipment peer |
| Done | M102 | TestBench equipment peer |
| Fault | M103 | TestBench equipment peer |
| StopRequest | M104 | Client |
| Stopped | M105 | TestBench equipment peer |
| ResetRequest | M106 | Client |

`StopRequest`/`Stopped` are demo coordination flags, not PLC safety signals. The tests do not prove an E-stop, interlock, motion stop, power isolation, or recovery safety. Do not connect actual hardware.

### SECS application messages

| Message | Direction | Example body |
|---|---|---|
| S2F41 W | TC → client | `L[ A(RCMD=DEMO_START/DEMO_STOP/DEMO_RESET), L[] ]` |
| S2F42 | client → TC | `L[ B(HCACK=0), L[] ]` |
| S6F11 W | client → TC | `L[ U4(DATAID=1), U4(CEID=9001), L[] ]` |
| S6F12 | TC → client | `B(ACKC6=0)` normally, `1` negative case |

These are a representative demonstration structure and arbitrary command/event IDs, **not a customer's GEM compliance profile**. The client must preserve SECS transaction correlation; TestBench checks message values and the original request/reply System Bytes on real loopback proof. H03 requires the client to set W and wait for reply (see limitations).

## Cases and observable outcomes

| ID | Injected condition / flow | Expected client behavior (PASS if observed) |
|---|---|---|
| H01 | TC `DEMO_START`; PLC StartRequest, Ready, Done; TC event ACK=0 | Connect/read PLC, accept start, drive request, report completion exactly once, clear start; equipment clears Ready/Done. |
| H02 | Equipment returns Fault instead of Ready/Done | Drive StopRequest, clear StartRequest; observe simulated Stopped; no S6F11 during this run/observation window. |
| H03 | TC receives completion but intentionally does not send S6F12 | Observe expected client stop/clear within 8 s after the received report and no duplicate completion during the observation window. **This is a T3-withheld-ACK stimulus, not proof of the client's actual timer.** Require the client's own T3 configuration, the received S6F11 wire record `wait: true`, and timeout event/log to confirm. The generic profile can assert only the upper bound and resulting actions. |
| H04 | TC peer explicitly disconnects its HSMS session after PLC start | Client drives StopRequest and clears StartRequest on the still-connected PLC path; simulated Stopped stays ON and Ready/Done OFF. |
| H05 | TC replies with negative demo ACKC6=1 | Client drives StopRequest/clears StartRequest; no duplicate completion observed. This is the demo's policy, not a universal GEM requirement. |
| H06 | TC issues explicit DEMO_STOP then DEMO_RESET while Ready | Client coordinates stop/reset; flags clear after simulated equipment response. No unsolicited production-resume/completion during the 1 s final window. A new H01 is a separate operator-triggered cycle. |

An abnormal *stimulus* can yield PASS only when the expected response is observed. Wrong/unexpected message values, missing expected PLC edges and timeouts yield fail/stopped per the existing runner; stopped cancellation is not pass. The `see.count` checks count received S6F11 in the entire run plus a 1 s observation window, not an unlimited production guarantee. If the client lacks this synthetic application behavior, adapt the profile to the authorized client design; never interpret this example as a customer requirement.

## Evidence and limits

- `ClientDemoTests` verifies all 6 profile plans compile to actual Framework nodes with `client` as the only public mode and both link roles. The synthetic test-only opposite peer executes H01 over real in-process local MC3E + HSMS TCP, *not* an actual client product or physical PLC. A primary sent by TestBench may show a placeholder number before the transport assigns System Bytes; the acceptance test inspects the received primary and sent secondary on each receiving peer. Deterministic fake client tests check H02–H06 injected stimuli and responses, positive/negative ACK correlation, and wrong-response or wrong-PLC-edge failure.
- Native emulator `.workflow` and native SECS `.scenario.yaml` do not become one interchangeable file; the TestBench profile coordinates their equivalent local PLC/HSMS roles as one Framework workflow without starting those additional native programs.
- No customer-specific client code or protocol specification is included. Negative-case contract validation with synthetic peers demonstrates only the TestBench stimulus / expected-observation behavior; actual client implementation and error policy must be verified separately with the development build.

Optional native definitions: client-plc-tc-demo.map.xml (M100-M106) and client-plc-tc-demo.smd (S2F41/42, S6F11/12). These are synthetic loopback catalogs, referenced by the profile, and shipped next to it. Blank selection generates a local copy of the example; actual runtime uses the profile definitions. No equipment connection is opened merely by loading the files.
