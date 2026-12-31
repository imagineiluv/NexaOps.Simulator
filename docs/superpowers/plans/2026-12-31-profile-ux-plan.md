# New profile and direct validation Implementation Plan
**Goal:** explicit blank/example entry and actionable profile validation.
**Architecture:** retain ProfileDraft/Workspace validation, distinct draft paths, existing WPF modal and form controls.
**Tech Stack:** C#, WPF, xUnit.
**Spec:** docs/superpowers/specs/2026-12-31-profile-ux-design.md
- [ ] Define regression tests for blank with no selected profile, example compatibility, active link/running lock, and T1 ambiguity navigation without changing the draft.
- [ ] Run RED in parent-coordinated native slot.
- [ ] Change only profile creation and editor field presentation; no runtime rule relaxation.
- [ ] Run targeted native UI tests and integrated regression with exact tree after parent slot.
- [ ] Review and commit local branch only; no remote without parent.