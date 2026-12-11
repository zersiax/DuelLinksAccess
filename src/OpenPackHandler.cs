using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.EventSystems;
using Il2CppYgomGame.OpenPack;

namespace DuelLinksAccess
{
    /// <summary>
    /// Pack opening (OpenPackViewController, content stack). The screen is
    /// a 3D scene driven by taps and swipes: the pack is opened, then each
    /// card is shown and flicked away. Nothing on it is a UI button.
    ///
    /// Enter taps the screen the way a sighted player does
    /// (OpenPackViewController.OnPointerClick); S presses Skip All
    /// (OnSkipAll), which jumps to the list of every card obtained. Each
    /// card is read as it comes up (OpenPack3DManager.currentCard: mrk,
    /// rarity, novelty = new to the collection).
    /// </summary>
    public class OpenPackHandler
    {
        private OpenPackViewController _vc;
        private bool _announcedIntro;
        private OpenPackViewController.STEP _lastStep;
        private int _lastCardIndex = -1;
        private int _lastCardMrk;
        private float _tapCheckAt = -1f;
        private OpenPackViewController.STEP _stepAtTap;

        /// <summary>True while the pack opening screen is on top.</summary>
        public bool IsActive => _vc != null;

        /// <summary>Called each frame from Main.UpdateHandlers().</summary>
        public void Update()
        {
            var vc = FindVc();
            if (vc == null)
            {
                if (_vc != null) Reset();
                return;
            }
            if (_vc == null || _vc.Pointer != vc.Pointer)
            {
                Reset();
                _vc = vc;
                DebugLogger.Log(LogCategory.Handler, "OpenPack", "Pack opening screen found");
            }

            WatchProgress();
            ProcessInput();
        }

        private void Reset()
        {
            _vc = null;
            _announcedIntro = false;
            _lastCardIndex = -1;
            _lastCardMrk = 0;
            _tapCheckAt = -1f;
        }

        private static OpenPackViewController FindVc()
        {
            try
            {
                // Which stack the game pushes it on is not verified yet.
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                foreach (var key in new[] { "dialog", "dialogbase", "content" })
                {
                    Il2CppYgomSystem.UI.ViewControllerManager mgr;
                    if (!named.TryGetValue(key, out mgr) || mgr == null) continue;
                    var top = mgr.GetStackTopViewController();
                    if (top == null) continue;
                    var vc = top.TryCast<OpenPackViewController>();
                    if (vc != null && vc.gameObject.activeInHierarchy) return vc;
                    // Another dialog over it: leave it to DialogHandler.
                    if (key == "dialog" && top.gameObject.activeInHierarchy) return null;
                }
                return null;
            }
            catch { return null; }
        }

        /// <summary>
        /// Announces the intro once the pack is in place, each card as it
        /// comes up, and the end of the pack.
        /// </summary>
        private void WatchProgress()
        {
            OpenPackViewController.STEP step;
            try { step = _vc.currentStep; }
            catch { return; }

            if (step != _lastStep)
            {
                DebugLogger.Log(LogCategory.Handler, "OpenPack", $"Step {_lastStep} -> {step}");
                _lastStep = step;
                if (step == OpenPackViewController.STEP.EndOpenPack)
                    ScreenReader.SayQueued(Loc.Get("openpack_done"));
            }

            if (!_announcedIntro && step >= OpenPackViewController.STEP.WaitInput)
            {
                _announcedIntro = true;
                ScreenReader.Say(Loc.Get("openpack_intro", CardCount()));
            }

            if (_tapCheckAt > 0f && Time.unscaledTime >= _tapCheckAt)
            {
                _tapCheckAt = -1f;
                if (step == _stepAtTap && step == OpenPackViewController.STEP.WaitInput)
                {
                    DebugLogger.Log(LogCategory.Handler, "OpenPack", "Tap did not open the pack (still WaitInput)");
                    ScreenReader.Say(Loc.Get("openpack_tap_no_effect"));
                }
            }

            var mgr = _vc.menuManager;
            if (mgr == null) return;
            int index;
            OpenCardBase2 card;
            try
            {
                index = mgr.currentCardIndex;
                card = mgr.currentCard;
            }
            catch { return; }
            if (card == null || !IsCardShown(step)) return;

            int mrk;
            try { mrk = card.mrk; }
            catch { return; }
            if (index == _lastCardIndex && mrk == _lastCardMrk) return;
            _lastCardIndex = index;
            _lastCardMrk = mrk;
            ScreenReader.Say(Loc.Get("openpack_card", index + 1, CardCount(), DescribeCard(card, verbose: false)));
        }

        /// <summary>Steps in which a revealed card faces the player.</summary>
        private static bool IsCardShown(OpenPackViewController.STEP step)
        {
            return step == OpenPackViewController.STEP.BrowseCard
                || step == OpenPackViewController.STEP.CardDetail
                || step == OpenPackViewController.STEP.WhileCardDetail
                || step == OpenPackViewController.STEP.DraggingCard;
        }

        private void ProcessInput()
        {
            if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                || InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                Tap();
                return;
            }
            if (InputManager.TryConsumeKeyDown(KeyCode.S))
            {
                SkipAll();
                return;
            }
            if (InputManager.TryConsumeKeyDown(KeyCode.V))
            {
                var card = _vc.menuManager?.currentCard;
                ScreenReader.Say(card != null && _lastCardMrk != 0
                    ? DescribeCard(card, verbose: true)
                    : Loc.Get("openpack_no_card"));
                return;
            }
            if (InputManager.TryConsumeKeyDown(KeyCode.L))
            {
                ReadRevealedCards();
                return;
            }
            if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                ScreenReader.Say(Loc.Get("openpack_intro", CardCount()));
            }
        }

        /// <summary>A tap on the screen (opens the pack, sends the card away).</summary>
        private void Tap()
        {
            try
            {
                _stepAtTap = _vc.currentStep;
                _vc.OnPointerClick(new PointerEventData(EventSystem.current));
                _tapCheckAt = Time.unscaledTime + 1.5f;
                DebugLogger.Log(LogCategory.Handler, "OpenPack", $"Tap at step {_stepAtTap}");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[OpenPack] Tap error: {ex.Message}");
                ScreenReader.Say(Loc.Get("openpack_tap_no_effect"));
            }
        }

        /// <summary>Skip All: straight to the list of cards obtained.</summary>
        private void SkipAll()
        {
            try
            {
                var btn = _vc.SkipAllButton;
                if (btn != null && btn.gameObject.activeInHierarchy && btn.interactable)
                    btn.onClick.Invoke();
                else
                    _vc.OnSkipAll();
                ScreenReader.Say(Loc.Get("openpack_skipping"));
                DebugLogger.Log(LogCategory.Handler, "OpenPack", $"Skip all at step {_vc.currentStep}");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[OpenPack] Skip error: {ex.Message}");
                ScreenReader.Say(Loc.Get("deck_operation_error"));
            }
        }

        /// <summary>L: every card revealed so far, in order.</summary>
        private void ReadRevealedCards()
        {
            var cards = OpenedCards();
            int shown = Math.Min(cards.Count, _lastCardIndex + 1);
            if (shown <= 0)
            {
                ScreenReader.Say(Loc.Get("openpack_no_card"));
                return;
            }
            var parts = new List<string>();
            for (int i = 0; i < shown; i++)
                parts.Add(DescribeCard(cards[i], verbose: false));
            ScreenReader.Say(Loc.Get("openpack_revealed", shown, string.Join("; ", parts)));
        }

        private List<OpenCardBase2> OpenedCards()
        {
            var list = new List<OpenCardBase2>();
            try
            {
                var opened = _vc.menuManager?.openedCards;
                if (opened == null) return list;
                for (int i = 0; i < opened.Count; i++)
                    if (opened[i] != null) list.Add(opened[i]);
            }
            catch { }
            return list;
        }

        private int CardCount()
        {
            int n = OpenedCards().Count;
            if (n > 0) return n;
            try { return _vc.menuManager?.CardsInPack?.Count ?? 0; }
            catch { return 0; }
        }

        /// <summary>"Dark Magician, UR, new" (verbose: full card text).</summary>
        private static string DescribeCard(OpenCardBase2 card, bool verbose)
        {
            int mrk = card.mrk;
            string text = verbose ? CardFormatter.FormatVerbose(mrk) : CardFormatter.GetName(mrk);
            var parts = new List<string> { text };
            try
            {
                string rarity = card.rarity switch
                {
                    OpenPackViewController.RARITY.N => "N",
                    OpenPackViewController.RARITY.R => "R",
                    OpenPackViewController.RARITY.SR => "SR",
                    OpenPackViewController.RARITY.UR => "UR",
                    _ => null
                };
                if (rarity != null) parts.Insert(1, rarity);
                if (card.novelty) parts.Add(Loc.Get("openpack_new"));
            }
            catch { }
            return string.Join(", ", parts);
        }
    }
}
