# Manual duel skill activation design

## Problem

In Yu-Gi-Oh! Duel Links, manually activated character skills are triggered from a button anchored to the local duelist's portrait. Keyboard-only players had no shortcut to access or activate manual skills during a duel, nor a way to review the opponent's skill once revealed.

## Runtime behavior

- `K` accesses the local duelist's main skill on demand. No automatic availability announcement is spoken during the turn.
- During Draw Phase, drawing is manual (`Space` to draw, `K` to activate a Draw-Phase skill before drawing; Duel Links' native 10-second inactivity timer still runs untouched if neither is pressed). While `SkillDialogViewController`, `reqEnterSkillSequence`, `reqActivateSkill`, or `TouchPhase.WaitActivateSkill` is active, pending draw requests/swipes/fallbacks are suppressed so the engine cannot consume the draw out from under `DrawOperationMultiDraw`. While `DrawOperationMultiDraw` owns Draw Phase, `K` only triggers `DuelHUD.skillActivation` (and never bypasses it via `EmotionalCommand.OnSkill()` or `EngineDirect`, or after a draw animation has begun).
- When the skill is currently activatable, the adapter triggers the game's native skill UI (`DuelHUD.skillActivation` first, then `EmotionalCommand.directSkillButton`, then `EmotionalCommand.OnSkill()`, with `Engine.DLL_DuelSkillActivate` only as a last-resort fallback in single-player when the local engine is not hollow).
- Triggering the native UI opens `SkillDialogViewController` for two-step confirmation:
  - `DuelHandler.HandleSkillDialog()` takes immediate ownership (suppressing `DialogHandler`'s generic scan delay) and reads the skill name, full description, and any related card count.
  - `Enter` or `Space` calls `SkillDialogViewController.Activate()`.
  - `Escape` or `Backspace` calls `SkillDialogViewController.Close()`.
  - `V` or `Tab` re-reads the skill details; `Left` and `Right` inspect related cards (`mrks`) when present.
- When the skill is not currently available, `K` announces its name and that it is not available right now (or `No skill equipped`).
- `Shift+K` reads the opponent's skill only after the opponent has actually activated and revealed it during the duel. Hidden opponent skills are never read from `EngineInitializer`.
- Optional Harmony postfixes on `DuelClient.InvokeSetAvailableSkill` and `DuelClient.InvokeActivateSkill`, together with `ViewType.RunCommand` (`p1 = player`, `p2 = Cutin (0) | Cutin2 (10) | ShiningDraw (14) | Cutin3 (22)`, `skillId = p3 & 0xFFFF`, since the upper 16 bits of `p3` pack player seat and cutin/voice flags), keep local availability and opponent reveal state synchronized and log actual activations to the duel event feed and event log (`J`).
- Multi-effect skills (such as *Deck Master: "Dark Magician Girl"*) open the same `SelectEffectDialog` used by multi-effect cards. `DuelHandler.HandleSelectEffectDialog()` detects `YgomTabButton` / `YgomButton` tabs under `tabParent`, allows switching with `Up`/`Down` or `Left`/`Right`, announces unavailable (already-used) effects instead of calling `OnClickOk()`, and respects mandatory choices (`cancelIdx < 0`).

## Scope

This design covers the duelist's main skill. Event-specific EX Skills (such as Turbo Duel / Action Duel skills) are intentionally out of scope for now.

## Tests

Portable unit tests in `tests/DuelLinksAccess.Tests/DuelSkillPolicyTests.cs` cover trigger selection across solo and PvP (hollow engine), blocking while a skill animation is already running, opponent skill privacy before and after activation, reset behavior across duels, and `SkillDialogActionPolicy` announcement and cooldown guards. `LocalizationCatalogTests` verifies all new `Loc` keys and format strings.

Runtime verification in both solo and PvP duels remains necessary to confirm UI button precedence and `SkillDialogViewController` lifecycle timing against live game builds.
