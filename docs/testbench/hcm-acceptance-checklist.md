# HCM development-build acceptance checklist

This is a test contract checklist, not confirmation that a customer HCM has passed. TestBench is the TC and equipment PLC replacement, and HCM is the only system under test. Use a development process on an isolated test PC. Do not point at production equipment, live TC, or a local proxy that forwards to production. The examples in samples/testbench are fictional, and do not define customer protocol rules.

## Inputs to record before execution

- HCM build version/commit, configuration fingerprint, isolated VM or PC and test date.
- Approved customer-side PLC MAP / IOConfig, SECS SMD and message sequence specification, local only. Do not add these files to the public repository.
- Which participant owns every write/edge, protocol role, byte layout, device ID, T3/T5/T6/T7/T8 and expected reply semantics. Configure HCM independently so pass cannot derive from TestBench's own stimulus alone.
- Effective endpoints, both literal loopback or isolated lab addresses reviewed by the operator. MCP remains loopback-only. Never point an external endpoint at actual machinery. Reset the test instance between cases and preserve original evidence.
- TC/HCM/PLC clock and timestamps, monotonic durations, actual wire evidence, and required application event logs. A delayed ACK stimulus is not proof of an HCM timer firing without the HCM event.

## Case families and acceptance

| Case family | Observe from both peers and HCM | Reject / investigate |
|---|---|---|
| HSMS connection and Select | actual socket + Select response; reconnect behavior | send data before selected, ambiguous connection |
| GEM initialization | actual configured S1F13/F14, S1F1/F2, status event/query and time setting where specified | invented fixed order, unconfirmed secondary, wrong state |
| Control state | offline/local/remote authorization, explicit RCMD acceptance/rejection | motion/production command accepted against HCM's approved policy |
| Production | configured LOT validation, Track In/Out and PLC handshake / TC event, binding to the specific load | duplicate/missing completion, wrong lot or edge ownership |
| Alarm | report plus matching acknowledgement, separation of processing and communication states | silent suppression of alarm or premature clear |
| Fault and delayed reply | observed waiting, error state, correlation and safe coordination signals | automatic resend of unknown outcome or assumed successful reply |
| Reconnect / restart | explicit recovery, retained evidence, no duplicate or lost test event | implicit replay/automatic start, stale state, incorrect identity |
| STOP and RESET | expected simulated coordination flags, no unsolicited restart on reset | interpreting test flags as safety-certified motion stop |

These checks are application-specific. A synthetic peer or profile passing does not prove actual GEM compliance, customer acceptance, PLC interlock integrity or a physical E-stop. Where the actual system is missing, report NOT RUN, not PASS. A failing assertion may indicate a stimulus or expectation defect; diagnose with the original wire logs before changing the scenario.

## Evidence package

Record case ID, expected result and actual outcome; exact profile/config/HCM fingerprint; start/end and duration; sent/received wire evidence with correlation (System Bytes for SECS) and PLC before/after/transition; HCM application logs; failure type and source step. Record timeout, stopped, manual pending and missing evidence separately. Do not include secrets or customer data in public artifacts. Preserve failed results; a repeat is a new run after a verified reset and operator approval.
