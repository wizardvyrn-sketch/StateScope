---
name: statescope-setup
description: Analyze a target system (Windows desktop apps, web apps, servers) and set StateScope up for it — decide how each part is observed, decide whether probes are needed, draft system.yaml / screens / model / scenarios, verify with validate / check / run, and triage "needs review" items after a run. Use when the user wants to start testing a system with StateScope, extend or fix its definitions, add probes, or understand why a run failed or needs review.
---

# Set StateScope up for a target system

Read `setup-guide.md` in this folder **before doing anything else** and follow its procedure (S-1 … S-8). It is the complete instruction set; this file only tells you where things are.

- **StateScope package**: the folder that contains `bin/host/statescope.exe` (ask the user where they unpacked it if it is not obvious). Commands below assume `statescope` means that executable.
- **Definition folder**: where the user keeps `system.yaml`, `screens/`, `model/`, `scenarios/` (usually inside their own project, under Git). Ask before creating one.
- **Exact schema**: run `statescope schema <dir>` and read the generated JSON Schemas when you are unsure of a field. Unknown fields are errors.
- **Working example**: `<package>/sample/statescope/` (a WPF + WinForms + web + server sample with planted bugs). Copy its patterns.
- **Probe parts**: `<package>/probes/csharp/StateScope.Probe.dll`, `<package>/probes/node/statescope-probe.js`; browser pages get `window.StateProbe` from the agent.

Hard rules (details in the guide): drafts are drafts — the user reviews every definition and every change to the target's code; ask before changing the target's code; never drive the user's desktop with synthetic input; never put real data, passwords or tokens into definitions, prompts or commits.
