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
    Order = NativeImportOrder.PlcThenSecs,  // explicitly concatenate; OR use ExplicitStepOrder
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

Each source pair must be present together. Either PLC-only or SECS-only is allowed; when both are present either choose `Order` as `PlcThenSecs` / `SecsThenPlc`, OR leave Order unspecified and supply `ExplicitStepOrder`. The source role (`TcHost` or `ClientEquipment`) is required for SECS: the draft always targets **client only**, with the PLC and TC simulated by TestBench. A native client-owned send becomes a client observation, whereas TC-owned send becomes the TC stimulus. Source direction is checked against the SMD.

The result carries `IsSuccess`, `RequiresReview`, nullable `DraftJson`, `Diagnostics` (`Severity`, `Code`, `Source`, `Location`, `Message`), `Sources` (`Kind`, basename, SHA-256 of explicitly supplied UTF-8 text) and ordered `Steps` (`StepIndex`, `Source`, `Location`, `Owner`, `SourceSha256`). Each generated row's `src` also includes both the native source and MAP/SMD reference hashes. The draft must pass the existing `ProfileFile.Read` validator; any error yields **no draft and no partial steps**. Warnings are explicit review items, not silently accepted equivalence. The API returns summaries rather than logging native file content or exposing full paths. Source-provided message values deliberately remain in the local draft where required for execution; they must not be published or sent outside the authorized workspace.

## Explicit cross-protocol order

Use the Desktop importer order “PLC / SECS 교차 순서 직접 지정” and enter one source location per line; a blank sequence preview lists every required locator without returning a draft. MCP tb_import_native accepts explicitStepOrder as an array of strings, mutually exclusive with order. Example, with a typed client write trigger followed by a ready node, a native SECS report/reply, then a PLC result:

```text
plc-workflow:metadata.extensions.nexa.plcemu.trigger
plc-workflow:node:ready
secs-scenario:steps[0].primary
secs-scenario:steps[0].secondary
plc-workflow:node:done
```

Every generated source locator must appear exactly once, preserving the original within-source order. A native SECS primary/reply transaction stays adjacent; missing, duplicate, unknown or reversed locations fail closed. Selecting both concatenation and an explicit order also fails. The list is not inferred from filenames, arrows or missing data. New explicit interleaving refuses repeated same-direction SECS primary/reply pairs with the same SxFy (even if literals differ), until received-occurrence and SystemBytes correlation is verified; existing concatenation behavior is unchanged and is not a proof that repeated pairs are safe.

## Supported conversion subset

| Native source | Representable behavior | Deliberate limits |
|---|---|---|
| PLC canonical workflow v2 | Single connected exact linear `in→out` graph. Manual trigger, or one explicitly client-triggered literal equality occurrence (legacy bit trigger ON only). One literal `TAG.ITEM = value` per `plc.write` node. | Native autonomous startup/interval/repeated raw same-value writes, source:any, queues, multi/atomic writes, branches, waits, delays, calls, variables, loops and arbitrary extensions are not flattened. A client equality trigger is a single observation, with a review warning. A manual-only stimulus with no client observation is not a valid test profile. Compact PLC documents must be expanded in the native editor. |
| MAP XML | Explicit Block + direct Item / referenced ItemGroup, one unscaled BIT per supported bit device, or explicit native typed word field (including ASCII and single packed word-bit). Native MAP parser and existing typed field codec validate address/radix/representation/width/scaling and exact canonical values. | Unknown or fallback representations, multi-bit fields, overlapping aliases, unknown references, IOConfig aliases and unknown item/block attributes are rejected. |
| SECS scenario YAML | Bounded flat manual, connected or first-received sequence; explicit connected wait, `send` + optional exact paired `reply`, `receive` + explicit paired `answer`. Literal leaf `set` override. Source role, SMD direction, W-bit and opposite paired secondary validated; actual T3 supplied for reply-expected pairs. | Periodic/repeated/conditional/nested steps, delay, multiple links, dynamic `{...}` values, implicit auto replies, native `ackCode` checks and ambiguous references are rejected. Single-run connected/receive triggers carry a review warning; TestBench's HSMS communication-ready state is stronger than transport-only Selected. |
| SMD XML | Unique named definition (or unique SxFy), fixed list shape, uniquely named scalar A/B/BOOLEAN/U/I/F exemplars; explicit `values:true` or shape-only numeric incoming fields captured with `vary/renew`. Literal B hex converted to decimal without changing wire value. | Homogeneous named repeating Lists in native outgoing sends/replies can be translated as exact literal fixtures; bounded native repeating receives/reply matching when observed by TestBench (explicit nativeShape; see below). Dynamic surrogate sends and repeat-field overrides, scalar vectors, duplicate ambiguous leaf names, ambiguous same-SxFy shapes/match policies, variable numeric array length, fixed ASCII and unsupported fields are rejected. Incoming shape-only bounded ASCII maximum-length is not emulated; reject. TestBench trailing ASCII padding comparison/one-way incoming W=false need wire review. |

The draft uses literal IPv4 loopback addresses only, MC3E and HSMS only, distinct ports when both links are present. Cross-protocol order is an explicit concatenation decision or a complete explicit interleaving list. No invented production fields or customer policy. All generated row timestamps are 0; ordered steps are kept without introducing an artificial delay. Native received deadlines are translated only where corresponding client observation can use them; typed client triggers propose a bounded five-second deadline with a review warning; review client-side timing against wire evidence.

## Acceptance evidence

`tests/NexaTestBench.Core.Tests/NativeWorkflowImporterTests.cs` covers a minimal supported PLC + SECS combined source, explicit both order directions, role ownership, validated editable profile, wire literal values/source hashes, unknown MAP/SMD references, unsupported native semantics, malformed types, loopback and XML/YAML safety. The actual public `samples/workflows/EQ01_PLC/lot-start-reply.workflow` and `samples/secs/scenarios/{lot,alive}.scenario.yaml` produce explicit errors because their branches, delays, repeats and autonomous triggers are not representable. Do not describe those files as fully converted. A representable native single-path subset can use the actual public MAP/SMD definitions; that is separate from claiming their advanced native workflows were imported.

Keep the native editor/runtime for full native behavior. Importer's output is a reviewable validation draft using the existing TestBench schema rather than a lossy rewrite of a native execution model.

## Repeated SECS List exact fixtures

The native SMD model is the authority. A native send/answer with a named homogeneous repeated List maps the supplied literal exemplar to TestBench's explicit repeat descriptor and indexed items; counts (REPORTS.#) are metadata, never extra wire fields. The importer warns SECS.REPEAT_FIXTURE_REVIEW, applies a product safety limit of 64 repeats per list and the existing 128 import-field limit, and always requires review. Each configured fixture may choose a different count explicitly through the TestBench profile editor. No repetition count or item value is generated from an absent source.

Native dynamic surrogate sends cannot be represented without changing semantics. They return SECS.REPEAT_DYNAMIC_UNSUPPORTED, no draft. Repeated native name overrides return SECS.REPEAT_OVERRIDE_UNSUPPORTED; the indexed fixture rows can be edited explicitly in TestBench. Empty repeat exemplars lacking a template, arrays of scalar items, unknown attributes, mixed or unnamed repeated templates, and unresolved outgoing placeholders remain rejected.

## Native dynamic receive (selected SMD, observed wire)

A native repeating receive/reply that TestBench actually observes is represented by an explicit receive-only nativeShape step, without guessed item example rows or count. Native SmdCheck determines the body contract; each actual repetition is checked against the first homogeneous native template, 0..64 instances per repeated List and at most 16 levels/2048 nodes/1 MiB bounded actual text. Native scalar type, cardinality and ASCII length constraints apply. A values:true source checks explicit literal values only outside repeating subtrees; repeated values are unspecified by native semantics, shown in actual indexed evidence, not reported as exact value matches or reused in later commands. Empty/placeholder literal assertions outside repeats are rejected when values:true; shape-only native receives can omit or use placeholders because no value is evaluated. Unsupported scalar vectors remain a separate increment.

The importer retains the selected native message shape and source SHA256/name plus a canonical single-definition local snapshot digest, not the full original SMD. The snapshot strips unspecified repeated values and shape-only literals; only literals actually required by native values:true matching remain. Local validated profile and historical profile snapshots retain this contract for audit/reproducibility; actual wire records, planned criterion and MCP diagnosis contain no raw native snapshot. Snapshot digests detect changes, not authenticate sources. Editing a compatible native body does not generate new expected rows; changing an incompatible shape/contract blocks validation until reviewed.

Dynamic steps require an explicit matching local SECS role (host or equipment), actual opened-session role on incoming evidence, exact stream/function and W flag, direct automatic incoming HSMS observation, and an explicit concrete secondary for a W primary. A transport handshake, dynamic surrogate send, auto-answer configuration, manual/replay/capture/renew/key or silent mode narrowing is not imported. The native workflow source owner and role are still explicit. TestBench is the TC host surrogate in imported profiles.

To use a native repeating receive, import the existing source SMD and scenario (TC host receives/replies from client equipment); review SECS.REPEAT_DYNAMIC_REVIEW. The selected snapshot is visible through the local advanced profile editor, while normal workflow rehearsal shows native shape mode, repetition bound and values scope. There is no automatic save or run from MCP import. To send a chosen concrete repeat count, use the existing exact fixture form with explicit indexed examples rather than nativeShape.
