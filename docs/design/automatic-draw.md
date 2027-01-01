# Manual Draw Phase design

## Problem

When the local player entered Draw Phase, Duel Links waited for a manual draw gesture (or its native 10-second inactivity timer) and also presented Draw-Phase skill activation through `DuelHUD.skillActivation`. Previously, `AutomaticDrawController` auto-swiped immediately and fired a timed `Engine.CommandType.Draw` fallback even while `SkillDialogViewController` was open, causing two issues:

1. Players had almost no window to press `K` for Draw-Phase skills before the automatic draw fired.
2. When a player did open `SkillDialogViewController` in time, the background swipe/fallback consumed the draw in the engine while `DrawOperationMultiDraw` was waiting on the skill dialog. Confirming the skill then transitioned `DrawOperationMultiDraw` into `TouchPhase.WaitActivateSkill` waiting for a `RunCommand(End)` that never arrived, permanently softlocking the duel.

## Runtime behavior

`AutomaticDrawController` now keeps the Draw Phase **manual**, matching the original game:

- Entering Draw Phase does **not** automatically swipe or dispatch `Engine.CommandType.Draw`.
- The player presses `Space` to draw (performing the native `DrawOperationMultiDraw` swipe gesture) or `K` to activate a Draw-Phase skill before drawing.
- If the player presses neither key, the game's native 10-second inactivity timer (`neutralPhaseTimeLimit = 10f`) still performs the draw automatically, and `AutomaticDrawController` still advances the lingering `WaitDetail` card-detail overlay.
- Any active skill sequence (`IsSkillDialogActive`, `reqEnterSkillSequence`, `reqActivateSkill`, `TouchPhase.WaitActivateSkill`, `Step.WaitNoDeckDialog`, or `Step.WaitNoDeckRunCommand`) immediately cancels pending draw requests/swipes/fallbacks and blocks draw input until the sequence ends.
- The timed engine-command fallback (`Engine.CommandType.Draw`) only runs after an explicit `Space` request stalls (`GestureWaitSeconds` / `FallbackAfterGestureSeconds`, or a second `Space` press after `ManualRetrySeconds` when the gesture has not completed yet).

## Retry and failure rules

- Only the local player's active, non-skill-blocked, non-animating Draw Phase accepts `Space`.
- A single `Space` press arms the native swipe gesture without dispatching the engine command alongside it.
- A second `Space` press before `ManualRetrySeconds` does not force a duplicate engine dispatch.
- A thrown dispatch or gesture restores its guard so it can be retried.
- Leaving Draw Phase clears pending draw requests and swipe state while preserving `WaitDetail` completion for the lingering card-detail overlay.

## Tests

Unit tests in `tests/DuelLinksAccess.Tests/AutomaticDrawControllerTests.cs` cover manual-only Draw Phase waiting, `Space` request/swipe flow, timed and manual retry fallbacks, skill-sequence suppression and post-skill recovery, native 10-second auto-draw detail advancement, thrown dispatch/gesture retries, and state reset. Runtime verification in solo and PvP duels remains necessary because Unity objects and duel presentation timing are not available to the portable test project.
