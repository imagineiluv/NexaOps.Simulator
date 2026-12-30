# MCP native workflow import preview

The existing C# TestBench stdio server exposes tb_import_native as a read-only
tool in both inspection and local-execution modes. It never saves a profile,
starts an emulator/simulator, connects to equipment, resolves source-internal
references, or calls a model.

Supply explicit root-relative source pairs:

- plcWorkflow: .workflow; plcMap: .xml (MC3E bit signal import).
- secsScenario: .yaml/.yml; secsSmd: .smd/.xml (HSMS).
- order: plcThenSecs or secsThenPlc when both pairs are supplied.
- secsOwner: tcHost or clientEquipment, and positive numeric secsT3Seconds
  (at most 86400), whenever SECS input is selected.
- Optional plcAddress / secsAddress: literal 127.0.0.1:port only.
  Defaults are 127.0.0.1:57930 and 127.0.0.1:57931 respectively.
- Optional profileId / profileName customize the draft's name.

For example, tool arguments:

    {
      "plcWorkflow": "workflows/start.workflow",
      "plcMap": "EQ01_PLC_MAP.xml",
      "secsScenario": "scenarios/start.scenario.yaml",
      "secsSmd": "example.smd",
      "order": "plcThenSecs",
      "secsOwner": "tcHost",
      "secsT3Seconds": 45
    }

Each explicit artifact is checked by the root/ancestor/device/reparse policy,
with an exact extension whitelist and at most 4 MiB actual I/O. The pure importer
applies its stricter 1 MiB UTF-8 text limit per artifact. UTF-8 and explicitly
BOM-declared UTF-16 are accepted; no guessed source encoding. Absolute paths,
network shares/drives, traversal, alternate streams and suspicious credential
names are rejected. No implicit MAP, SMD or workflow file is searched or opened.

The tool returns valid, workflowValid, requiresReview, bounded diagnostics,
source basenames and content hashes, ordered step origins, and draftJson
(a complete candidate profile string only when validated and bounded). The
canonical workflow is compiled/import-checked before the draft is returned.
A failed/unsupported import never returns a partial draft. A valid draft can
still be withheld with draftWithheldReason (output-limit, possible-credential-content,
canonical-validation-failed). Raw source text and absolute paths are never
returned. Obvious credential-like content is conservatively withheld; this is
not a general data-loss-prevention scanner. Use sanitized test fixtures, not
production credentials or confidential live equipment data.

Review unsupported operations and ownership/order/T3 diagnostics. The importer
does not flatten native repeat/branch/advanced semantics or infer implicit
handshakes and messages. For a valid draft, optionally call tb_validate_draft,
then ask the operator before tb_create_draft. Only a separate explicitly
approved, isolated loopback run may follow. Import is not execution approval.
