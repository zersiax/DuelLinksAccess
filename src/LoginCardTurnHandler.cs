using System;
using MelonLoader;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Il2CppYgomGame.Menu;

namespace DuelLinksAccess
{
    /// <summary>
    /// The login "pick a card" bonus (LoginCardTurnViewController): a row of
    /// face-down card buttons with no text. The player picks one; it turns
    /// over and labelText names the reward. Then a tap anywhere closes it.
    ///
    /// Left/Right choose a card, Enter turns it (the card button's own click,
    /// else OnCard(n)). After the pick, Enter taps the screen to close, Tab
    /// reads the result again. Not verified live yet: the bonus shows only
    /// on some login days.
    /// </summary>
    public class LoginCardTurnHandler
    {
        private LoginCardTurnViewController _vc;
        private int _focus;
        private string _lastLabel;
        private bool _picked;

        /// <summary>True while the card pick screen is on top.</summary>
        public bool IsActive => _vc != null;

        /// <summary>Called each frame from Main.UpdateHandlers().</summary>
        public void Update()
        {
            var vc = FindVc();
            if (vc == null)
            {
                _vc = null;
                return;
            }
            if (_vc == null || _vc.Pointer != vc.Pointer)
            {
                _vc = vc;
                _focus = 0;
                _picked = false;
                _lastLabel = null;
                DebugLogger.Log(LogCategory.Handler, "LoginCard", $"Card pick screen, {CardCount()} cards");
                ScreenReader.Say(Loc.Get("logincard_intro", CardCount()));
            }

            WatchLabel();
            ProcessInput();
        }

        private static LoginCardTurnViewController FindVc()
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                foreach (var key in new[] { "dialog", "dialogbase", "content" })
                {
                    Il2CppYgomSystem.UI.ViewControllerManager mgr;
                    if (!named.TryGetValue(key, out mgr) || mgr == null) continue;
                    var top = mgr.GetStackTopViewController();
                    if (top == null) continue;
                    var vc = top.TryCast<LoginCardTurnViewController>();
                    if (vc != null && vc.gameObject.activeInHierarchy) return vc;
                    // Another dialog over it: leave it to DialogHandler.
                    if (key == "dialog" && top.gameObject.activeInHierarchy) return null;
                }
            }
            catch { }
            return null;
        }

        /// <summary>Reads labelText whenever it changes (the reward after a pick).</summary>
        private void WatchLabel()
        {
            string text;
            try { text = LabelExtractor.StripRichText(_vc.labelText?.text)?.Trim(); }
            catch { return; }
            if (string.IsNullOrEmpty(text) || text == _lastLabel) return;
            _lastLabel = text;
            if (_picked) ScreenReader.Say(Loc.Get("logincard_result", text));
            else ScreenReader.SayQueued(text);
        }

        private int CardCount()
        {
            try { return _vc.cards?.Length ?? 0; }
            catch { return 0; }
        }

        private void ProcessInput()
        {
            int count = CardCount();
            if (InputManager.TryConsumeKeyDown(KeyCode.LeftArrow) || InputManager.TryConsumeKeyDown(KeyCode.UpArrow))
                Move(-1, count);
            else if (InputManager.TryConsumeKeyDown(KeyCode.RightArrow) || InputManager.TryConsumeKeyDown(KeyCode.DownArrow))
                Move(1, count);
            else if (InputManager.TryConsumeKeyDown(KeyCode.Return) || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                || InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                if (_picked) TapToClose();
                else Pick(count);
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                ScreenReader.Say(_picked && !string.IsNullOrEmpty(_lastLabel)
                    ? Loc.Get("logincard_result", _lastLabel)
                    : Loc.Get("logincard_intro", count));
            }
        }

        private void Move(int delta, int count)
        {
            if (_picked || count == 0) return;
            _focus = (_focus + delta + count) % count;
            ScreenReader.Say(Loc.Get("logincard_card", _focus + 1, count));
        }

        private void Pick(int count)
        {
            if (count == 0 || _focus >= count) return;
            try
            {
                var card = _vc.cards[_focus];
                var btn = card != null ? card.GetComponentInChildren<Button>() : null;
                if (btn != null && btn.interactable) btn.onClick.Invoke();
                else _vc.OnCard(_focus);
                _picked = true;
                DebugLogger.Log(LogCategory.Handler, "LoginCard", $"Picked card {_focus} (button={btn != null})");
                ScreenReader.Say(Loc.Get("logincard_turning", _focus + 1));
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[LoginCard] Pick error: {ex.Message}");
                ScreenReader.Say(Loc.Get("deck_operation_error"));
            }
        }

        /// <summary>The tap that closes the screen after the reward is shown.</summary>
        private void TapToClose()
        {
            try
            {
                var target = _vc.touchMask != null && _vc.touchMask.activeInHierarchy
                    ? _vc.touchMask : _vc.gameObject;
                var btn = target.GetComponent<Button>();
                if (btn != null) btn.onClick.Invoke();
                else ExecuteEvents.Execute(target, new PointerEventData(EventSystem.current), ExecuteEvents.pointerClickHandler);
                DebugLogger.Log(LogCategory.Handler, "LoginCard", $"Tap on {target.name}");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[LoginCard] Tap error: {ex.Message}");
            }
        }
    }
}
