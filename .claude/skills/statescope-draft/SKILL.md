---
name: statescope-draft
description: Draft StateScope definition files (screens/*.yaml, model/*.yaml, scenarios/*.yaml) for a target system from element trees captured with `statescope explore`, the system's specs and UI code. Use when the user asks to draft, extend or fix a StateScope model, screen rules or scenarios, or to set up StateScope for a new system.
---

# Draft StateScope definitions

StateScope judges runs deterministically against a human-reviewed model. Your drafts are **only drafts**: the user reviews them before they are used (concept §5.1, R-3). Never mark a draft as reviewed yourself.

## Inputs (ask which ones may be sent to you — 2.6-4)

1. Element trees from `statescope explore <defs> --terminal <name> --launch --seconds 120` (saved under `<defs>/runs/explore/`, one file per screen). They may contain real screen values: do not copy values into the definitions unless they are fixed UI labels.
2. `statescope lint-ids <dir>` output: elements without a stable AutomationId. Propose IDs or probe calls (`StateProbe.Screen(...)`, `StateProbe.Report(...)`) for the ones the model needs.
3. Specs / UI code the user chose to share. Record in your answer which inputs you used.

When the target needs more than reading its screens (choosing adapters, values not shown on screen, adding probes), follow the `statescope-tailor` skill and `docs/tailoring.md` first; this skill covers writing the definition files.

## Output rules

- Every file starts with `schema: 1`. Field names are camelCase. Unknown fields are errors.
- Generate the JSON Schemas with `statescope schema <dir>` when you need the exact fields (the C# types in `src/StateScope.Core/Definitions/` are the source of truth).
- Keys are `element.attribute`; attributes: `exists`, `visible`, `enabled`, `value`, `text`, `checked`, `count`, `items`, `selected`. The element name is the AutomationId (UIA) or `data-testid` / `id` (web) unless `screens/<terminal>.yaml` maps it under `elements:`.
- Screen rules: prefer the window title (`title:` regex) or a probe; use `exists:` only with few elements (searching the tree is slow on large screens — S-1).
- States are checked top to bottom; the first match wins. Put more specific states first.
- Expect values: scalar = exact text match; or `{ pattern, min, max, ignore, contains, notContains, duplicates, empty, isNull }`. Lists compare by item text; `min`/`max` on a list is its count.
- Forbidden: exactly one of `dialog`, `process` (crashed/exited), `screen`, `expect`, `log` per entry.
- Dialogs (UIA, 1.37A): name them in `screens` `dialogs:` by `title`, `class` (`^#32770$` = standard dialog / MessageBox) and `text` (body text) — any combination; an unmatched untitled window is reported as `untitled <class>`. Elements inside an unowned dialog need `in: <dialog id>`. To answer a standard dialog, add `<name>: { button: <id>, in: <dialog id> }` (1 OK, 2 Cancel, 6 Yes, 7 No; an OK-only MessageBox uses 2) and set `win32Dialogs: true` on that terminal in `system.yaml` — ask the user before turning it on (it lets the agent post `WM_COMMAND` to the target's dialog buttons). If an input or button handler opens a modal, the action comes back pending; model the dialog as a state (`{ screen: Main, dialog: <id> }`).
- Constraints: `when: { terminal, enters | changes | event | adds | removes }`, `then: { terminal, reaches? | event?, expect?, within }` (`expect` = value conditions on the then-terminal regardless of its screen, 1.9A; prefer it over `reaches` when the other terminal may be on any screen), `data: { value: term.el.attr, in | notIn | equalTo: term.el.attr }`. Times are whole seconds in spirit (2.4-4).
- Scenarios: `setup.reset` may only name commands from `system.yaml`; steps use `on`, `do: { click | type | select }`, `reach: { terminal?, state, within, expect? }`, `capture: { var: el.attr }` (use as `${var}` later), `wait`, `continueOnFailure`.

## Finish

1. Run `statescope validate <defs>` and fix every error.
2. List for the user: what you assumed, which states may be incomplete (likely to show up as "needs review"), and which elements need IDs or probes.
3. Suggest a first `statescope run <defs> --scenario <one>` and reviewing `report.html`.
