# Authorized local package input

TestBench depends on NexaGEM.Aggregate version 0.1.0-local.20261215.
This is a proprietary/confidential input from NexaOps.Work; it is **not** part of the public source tree. Do not commit or redistribute it. Authorized developers can copy the existing package from the private Work repository at commit ca60881fdaaf114ea8c64ea74e8e1013b9740674 into `build/testbench/private/packages/`.

Expected filename: NexaGEM.Aggregate.0.1.0-local.20261215.nupkg
SHA-256: FDD523F473736B9641AE7A2F710E9BB66CBFE69D6073C8A9C821389E81CCE7DD

The package retains its original license and binary identity. Public CI optionally consumes it with an authorized read-only private repository token; no package, source credential, or release ZIP is uploaded by the workflow.

TestBench.Traces also references NexaOps.Logs.Core and NexaOps.Logs.Analysis. These libraries and nexalog remain in the private Work repository; their source is not redistributed. Authorized developers must copy the two source directories from the same pinned Work commit to `build/testbench/private/src/`, where they are ignored by Git. This preserves the existing trace behavior without making a second public copy of private nexalog source. Hosted CI copies the exact same inputs only when owner-authorized credentials are configured.

## Framework source pin

Authorized developers must check out NexaFramework in
`build/testbench/private/NexaFramework/` at the exact commit in `framework.commit`.
No git submodule checkout or private source is published in the Simulator repository.
The full `build/testbench/private/` directory is ignored by Git.

Use `tools/Build-TestBench.ps1` from the repository root after preparing the inputs.