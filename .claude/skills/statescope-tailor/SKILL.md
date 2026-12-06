---
name: statescope-tailor
description: Tailor StateScope to a new or changed target system — decide how each part of the target is observed (adapters, screen IDs, element selectors), decide whether probes are needed and design them, write probe code (C# SDK, browser window.StateProbe, the Node probe, or a new one over the pipe protocol), and verify it end to end. Use when the user wants to set StateScope up for a target, add or fix probes, observe something that is not visible from outside, or adapt the setup to a target's quirks (stdout logs, SPAs, servers).
---

# Tailor StateScope to a target

The rules are in `docs/tailoring.md` (Japanese). Read it first; this file is the checklist. A concise English version of the whole procedure (with a validated syntax reference) is `docs/ai/setup-guide.md`; it ships in the distribution package with the `statescope-setup` skill. Definition syntax is the `statescope-draft` skill and `docs/spec/04-definitions.md`.

## Steps (show the user the result of each)

1. **T-1 Know the target**: fill the structure table (`docs/tailoring.md` §2.1): processes and how they start, UI technology, what decides the screen ID, stable element names, where logs go (file / stdout), APIs, internal state not on screen, **whether you may change the target's code**, how to reset data, secrets. Ask instead of guessing.
2. **T-2 Terminals**: one per window / browser page / server process / data source; one per person when sync between people matters; control panels used by scenarios are terminals too.
3. **T-3 Reading**: pick the adapter per terminal (§3.1 table). List what cannot be read from outside (§3.2: no screen ID, no stable names, value not on screen, timing of events, canvas, need to tell server-side from screen-side faults).
4. **T-4 Probes** — only for items from step 3 that the model will use, and **only after the user agrees to change the target's code**:
   - Rules P-1..P-8 (§4.2): never throw, never block, never keep the process alive, no-op without an agent, never change behaviour, bounded queue, no secrets, resend latest values on reconnect.
   - Report where the decision is made, before it is distributed (§4.3). Keys are `element.attribute` matching the model; value types match what they are compared with (booleans for screen `exists`); report initial values at start; put filter conditions into event names (the model cannot filter on event data); emit events on changes only.
   - Parts: C# `src/StateScope.Probe`; browser `window.StateProbe?.…` (injected by the web adapter); Node `probes/node/statescope-probe.js` (copy into the target); other languages: write one over the pipe protocol (§5.2) — `\\.\pipe\statescope-probe`, one JSON per line, write-only (Node needs `allowHalfOpen: true`).
   - The agent maps a probe connection to the terminal whose launched (or attached) process is the connecting process or an ancestor of it. Probes from processes the agent did not start are dropped.
5. **T-5 Write** the definitions (statescope-draft) and the probe code. Keep target changes as a patch file and list where each call was added. Use the arrangements in §6 (stdout logs via `cmd /c … >> file`, `${defs}` paths, CSS selector lists as OR, per-row elements, `then.expect`, `quiet` longer than the target's detection interval).
6. **T-6 Verify** (§7): `validate` → `check --launch` → agent log shows `probe pid=… -> terminal <name>` and one `probe connected` per process start → record has the probe values and `probe.event` lines → baseline runs pass twice → known / planted bugs fail in the intended scenario → `rejudge` after model changes. Explain every false positive and miss.
7. **T-7 Report**: assumptions, what the user should review (the patch, tentative choices), what cannot be observed without probes, and what was not verified.

## Never

- Never change the target's code without the user's consent. Never add probes "just in case".
- Never put real data, tokens or passwords into definitions, probe values or prompts; use fictitious test values.
- Never mark a draft as reviewed.
