# Native workflow import — safe offline TestBench draft

`NexaTestBench.Core.NativeWorkflowImporter` converts an explicitly supplied subset of native PLC `.workflow` + MAP XML and/or SECS `.scenario.yaml` + SMD XML into one editable `nexa-scenario/0.1` profile for the client under test. This is a **draft converter**, not a new PLC/SECS runtime and not an authorization to run. The existing TestBench Framework runner owns real execution after a separate review.

## In-memory API for WPF/MCP callers

Read the user-selected files yourself using the caller's existing bounded project-path policy; do not recursively follow paths from source documents. Pass only the file basename and text. Each artifact is limited to 1 MiB of UTF-8 text. Core never reads a file, opens a socket, writes to disk or invokes either native engine.

```csharp
using NexaTestBench.Core;

var request = new NativeWorkflowImportRequest
{
    PlcWorkflow = new NativeImportArtifact("local.workflow", selectedPlcText),
    PlcMap = new NativeImportArtifact("local-map.xml", selectedMapText),
    SecsScenario = new NativeImportArtifact("local.scenario.yaml", selectedScenarioText),
    SecsSmd = new NativeImportArtifact("local.smd", selectedSmdText),
    Order = NativeImportOrder.PlcThenSecs,  // explicitly choose; no inferred interleaving
    SecsOwner = NativeSecsOwner.TcHost,    // source native SECS owner, not target of test
    SecsT3Seconds = 3,                      // actual native link T3, required for W/reply pairs
    PlcAddress = "127.0.0.1:57930",
    SecsAddress = "127.0.0.1:57931",
};
NativeWorkflowImportResult result = NativeWorkflowImporter.Import(request);
if (result.IsSuccess)
{
    ProfileDraft? draft = ProfileDraft.Read(result.DraftJson!);
    // Open as unsaved local draft; show all warnings, sources and step origins.
    // Do not auto-save, auto-execute, upload private source material or silently remove warnings.
}
```

Each source pair must be present together. Either PLC-only or SECS-only is allowed; when both are present `Order` must be `PlcThenSecs` or `SecsThenPlc`. The source role (`TcHost` or `ClientEquipment`) is required for SECS: the draft always targets **client only**, with the PLC and TC simulated by TestBench. A native client-owned send becomes a client observation, whereas TC-owned send becomes the TC stimulus. Source direction is checked against the SMD.

The result carries `IsSuccess`, `RequiresReview`, nullable `DraftJson`, `Diagnostics` (`Severity`, `Code`, `Source`, `Location`, `Message`), `Sources` (`Kind`, basename, SHA-256 of explicitly supplied UTF-8 text) and ordered `Steps` (`StepIndex`, `Source`, `Location`, `Owner`, `SourceSha256`). Each generated row's `src` also includes both the native source and MAP/SMD reference hashes. The draft must pass the existing `ProfileFile.Read` validator; any error yields **no draft and no partial steps**. Warnings are explicit review items, not silently accepted equivalence. The API returns summaries rather than logging native file content or exposing full paths. Source-provided message values deliberately remain in the local draft where required for execution; they must not be published or sent outside the authorized workspace.

## Supported conversion subset (initial phase)

| Native source | Representable behavior | Deliberate limits |
|---|---|---|
| PLC canonical workflow v2 | Single connected exact linear `in→out` graph. Manual trigger, or one explicitly client-triggered bit-ON occurrence. One literal `TAG.ITEM = 0/1` per `plc.write` node. | Native autonomous startup/interval/repeated raw same-value writes, source:any, queues, multi/atomic writes, word values, branches, waits, delays, calls, variables, loops and arbitrary extensions are not flattened. A client-ON trigger is a single transition observation, with a review warning. A manual-only stimulus with no client observation is not a valid test profile. Compact PLC documents must be expanded in the native editor. |
| MAP XML | Explicit Block + direct Item / referenced ItemGroup, one unscaled BIT per supported `SM/M/L` decimal or `X/Y/B` hexadecimal device, offset/range/alias validated. | Word/device/offset formats, multi-bit or scaled items, unknown references, IOConfig aliases and unknown item/block attributes are rejected. |
| SECS scenario YAML | Bounded flat manual, connected or first-received sequence; explicit connected wait, `send` + optional exact paired `reply`, `receive` + explicit paired `answer`. Literal leaf `set` override. Source role, SMD direction, W-bit and opposite paired secondary validated; actual T3 supplied for reply-expected pairs. | Periodic/repeated/conditional/nested steps, delay, multiple links, dynamic `{...}` values, implicit auto replies, native `ackCode` checks and ambiguous references are rejected. Single-run connected/receive triggers carry a review warning; TestBench's HSMS communication-ready state is stronger than transport-only Selected. |
| SMD XML | Unique named definition (or unique SxFy), fixed list shape, uniquely named scalar A/B/BOOLEAN/U/I/F exemplars; explicit `values:true` or shape-only numeric incoming fields captured with `vary/renew`. Literal B hex converted to decimal without changing wire value. | Vector/repeating lists, duplicate leaf names, ambiguous same-SxFy shapes/match policies, variable numeric array length, fixed ASCII and unsupported fields rejected. Incoming shape-only bounded ASCII maximum-length is not emulated; reject. TestBench trailing ASCII padding comparison/one-way incoming W=false need wire review. |

The draft uses literal IPv4 loopback addresses only, MC3E and HSMS only, distinct ports when both links are present. Cross-protocol order is the user's explicit concatenation decision; review if the real sequence needs interleaving. No invented production fields or customer policy. All generated row timestamps are 0; ordered steps are kept without introducing an artificial delay. Native received deadlines are translated only where corresponding client observation can use them; review client-side timing against wire evidence.

## Acceptance evidence

`tests/NexaTestBench.Core.Tests/NativeWorkflowImporterTests.cs` covers a minimal supported PLC + SECS combined source, explicit both order directions, role ownership, validated editable profile, wire literal values/source hashes, unknown MAP/SMD references, unsupported native semantics, malformed types, loopback and XML/YAML safety. The actual public `samples/workflows/EQ01_PLC/lot-start-reply.workflow` and `samples/secs/scenarios/{lot,alive}.scenario.yaml` produce explicit errors because their branches, delays, repeats and autonomous triggers are not representable. Do not describe those files as fully converted. A representable native single-path subset can use the actual public MAP/SMD definitions; that is separate from claiming their advanced native workflows were imported.

Keep the native editor/runtime for full native behavior. Importer's output is a reviewable validation draft using the existing TestBench schema rather than a lossy rewrite of a native execution model.
