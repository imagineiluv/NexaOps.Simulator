# Native MAP binding v1 — single PLC acceptance contract

This is the single-link native MAP profile, execution, and evidence contract. This is binding-
specific work, not the general impact-analysis/MCP roadmap.

## Authoritative profile representation

A canonical v1 profile refers to one explicit native MAP:

```json
{
  "links": [
    {
      "id": "plc",
      "kind": "mc3e",
      "signals": true,
      "nativeDefinition": "EQ01_PLC_MAP.xml"
    }
  ],
  "nativePlcBindings": {
    "version": 1,
    "references": [
      {
        "alias": "Data.LOT",
        "linkId": "plc",
        "deviceId": "EQ01",
        "block": "LOT_START_REQ",
        "item": "LOT_ID",
        "kind": "typed"
      }
    ]
  }
}
```

Only this native MAP defines address, representation, offset, points and scale.
The alias is used by existing scenario fields (`sig`, `plcItem`, wave, initial
and safety signal references). The explicit `kind` is the intended scenario
operation (single native discrete signal, or typed word/word bit); it is not
a second representation definition. No address/width/scale lives in a canonical
reference. Reject unknown manifest keys, duplicate JSON keys/aliases, unsupported
versions, missing or invalid identities, or nonempty legacy `signals`/`plcItems`
in a canonical profile. A legacy profile without this manifest remains unchanged.

For the initial runtime release, require exactly one signal-carrying profile link
and identify it by exact ID, with kind mc3e, an explicit local relative MAP
filename and an exact device identity. No per-user native definition override,
generated/default MAP, guessed source, IO alias, or missing MAP fallback is allowed.
Even if additional links are inactive in certain modes, canonical multi-PLC bind
execution is refused until per-link routing/safety/polling tests exist. The Phase A
resolver *does* distinguish same Block.Item on independently identified links, but
that is not evidence of multi-link execution support.

## Admission and effective revision

- `ProfileFile.ReadWithNativeMap(raw, authorizedSources)` is the pure validation
  entry point. Parse strict manifest, verify that each source identity exactly
  matches the one profile link's relative nativeDefinition/device, capture through
  NativeMapBindingResolver, build the effective existing signal/typed dictionaries
  once, validate all existing ProfileRules against that effective model, then freeze
  these derived dictionaries (prevent public OrderedDictionary mutation for bound
  profiles). Retain Profile.Written as exact original JSON, not expanded JSON.
  Expose immutable Profile.NativeMapBindings snapshot; plain Read(raw) on a bound
  profile without sources must fail closed, not manufacture a valid Profile or
  open an irrelevant bit-address repair.
- A caller must explicitly resolve a relative profile companion MAP under an
  authorized local profile/workspace directory, without UNC, reparse, traversal,
  environment substitutions, absolute/customer path in evidence, or credential
  material. Desktop reuses existing local path checks; Console/MCP reuses
  McpWorkspace containment and bounded raw reads. Avoid decoding/reserializing
  before hashing: exact source bytes are authoritative.
- `profileRevision` retains SHA256(raw Profile.Written). Independent
  `effectiveBindingRevision` is the immutable NativeMapBindingSnapshot revision
  derived from the raw MAP SHA and sorted resolved fields. Same profile bytes
  with a changed MAP address, representation, comments, identity, missing source,
  or malformed companion invalidates old approval. Fresh reads compare
  NativeMapBindingSnapshot.IsCurrent; execution **never** replaces bound addresses.
- UI explicit reload/re-preview captures new MAP only while disconnected and
  requires approval; disk polling detects exact bytes even unchanged timestamp/
  size and never auto-adopts MAP updates. At pre-connect/pre-run and after every
  confirmation, re-read source identities and bytes; stale sources block starts
  without a network operation, preserving prior connected state/evidence and
  existing explicit safe cleanup. Also gate group/repeat/retest entry and between
  independent cases. Do not disconnect equipment automatically.
- Framework export/import node properties include optional effectiveBindingRevision
  for bound profiles only (existing profileRevision unchanged). Import requires
  exact current profile/plan/effective revision.
- Canonical MCP single-case and group plans expose both revisions; run/retest
  requires a matching existing approved preview and exact effective revision,
  freshness verified before socket creation and again at admission. Existing
  legacy MCP shape behavior retained; no auto retry/resend. CLI bound execution
  likewise requires explicit revision acceptance, not an implicit new mapping.

## Evidence and migration

Store relative MAP identity, exact SHA, link/device, alias, Block/Item, resolved
address, representation, points, multiplier, original/normalized offset, device
code, and effective revision as the immutable historical binding DTO. RecordFile
must persist that DTO with the raw profile; version bound records independently
(old /0.1 remains readable). Restore from persisted DTO with structural validation
and fingerprint recomputation only; do not read live MAP, and mark historical
profile as evidence-only (not runnable by using the record as a profile).
RunBook.Same, RunSession.Holds, record-load lookup, comparison and current/retest
eligibility include effective revision; same Written but changed MAP never
coalesces sessions. Historical display and trace analysis still work with deleted
MAP. A fresh replay/run uses a new explicit current profile and approval.

Migration is an explicit preview of exact legacy alias + native item selection,
resolved field definition and affected scenarios. Existing typed items compare
canonical native device/address/bit offset, representation, points and scale;
legacy single-bit signals compare canonical physical bit address. A legacy
D018608 *word* stored under signals is invalid, not a compatible bit: first
explicitly review type/value conversion (as in LegacyMapRepair); no auto-migration.
Show type/value mismatch or changed address as a blocker requiring manual review.
Save a new user-authorized JSON copy, never overwrite original or MAP, and remove
duplicated legacy definitions only after confirmed valid conversion; no run.

Affected-scenario list is scoped to aliases used by sig/plcItem/see/wave and
initial/safety signal references. Render before/after addresses/types and mark
"Not run / review required", not a test pass. Generic impact graph is out of scope.

## Source ownership / run gate

1. Core: Profile/Shape/File/Rules, manifest parser, read-only effective dictionary,
   edit/migration validation. Only after PLC array candidate merges.
2. Desktop: BenchViewModel.Open/Reload/CheckFreshProfile, link/run admission,
   explicit native profile save/preview UI. No network until source recheck.
3. Console: CliRun/McpWorkspace/McpHost/ScenarioGroupPreview and diagnosis identity.
   Coordinate with correlation/SECS owner; never widen MCP transport permissions.
4. Runs: ScenarioWorkflowCompiler, RecordFile, RunBook/RunSession and comparison;
   coordinate existing tests.
5. Final integration: native Core/Desktop/Console/Runs, packaged loopback with
   typed ASCII and bit field, changed MAP mutation refusal fake link factory.
   Only then publish single-link support. Multi-link runtime requires distinct
   filtered signal/typed polls, route/SafetyOn/See/Off semantics and independent
   device tests; do not remove the single-link guard as a shortcut.

Desktop: Native Settings Import > MAP single reference preview > Save MAP reference copy. Choose the original MAP and explicit native tags, check the alias/type and affected cases, then create a new JSON beside the original MAP. CLI: use --list to preview profile and effective binding revisions; supply --profile-revision and --binding-revision for execution. MCP: tb_plan previews both; tb_run_start requires both matching hashes and an explicit confirmation in the same session.
