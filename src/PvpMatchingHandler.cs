using System;
using Il2CppYgomGame.Menu;
using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// PvP matchmaking screen (PvpMenuMatchingViewController). It shows an
    /// animation, one line of status text that changes while searching, and
    /// a Cancel button.
    ///
    /// Reads every status change, and the elapsed time at intervals so that
    /// a long search does not seem like a hang. Escape cancels the search,
    /// Tab repeats the status.
    /// </summary>
    public sealed class PvpMatchingHandler
    {
        private const float PollInterval = 0.25f;
        private const float ElapsedInterval = 30f;

        private PvpMenuMatchingViewController _view;
        private float _nextPoll;
        private float _startedAt;
        private float _nextElapsed;
        private string _status;
        private string _progress;

        /// <summary>True while the matchmaking screen is on top.</summary>
        public bool IsActive => _view != null;

        /// <summary>Called every frame by Main, before the generic handlers.</summary>
        public void Update()
        {
            float now = Time.unscaledTime;
            if (now >= _nextPoll)
            {
                _nextPoll = now + PollInterval;
                Refresh(now);
            }
            if (_view == null) return;

            if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                || InputManager.TryConsumeKeyDown(KeyCode.Backspace))
            {
                Cancel();
                return;
            }
            if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
                ScreenReader.Say(Describe(now));
        }

        private void Refresh(float now)
        {
            // An error or confirmation dialog on top belongs to DialogHandler
            var view = GameStateTracker.CurrentScreen == GameScreen.Dialog
                ? null : FindView();
            if (view == null)
            {
                _view = null;
                return;
            }

            if (_view == null || _view.Pointer != view.Pointer)
            {
                _startedAt = now;
                _nextElapsed = now + ElapsedInterval;
                _status = null;
                _progress = null;
                ScreenReader.SayQueued(Loc.Get("pvp_matching_opened"));
            }
            _view = view;

            string status = ReadText(view.m_AnnounceText);
            if (status != _status)
            {
                _status = status;
                if (!string.IsNullOrEmpty(status)) ScreenReader.SayQueued(status);
            }

            string progress = view.m_Progress != null && view.m_Progress.activeInHierarchy
                ? ReadText(view.m_ProgressCount) : null;
            if (progress != _progress)
            {
                _progress = progress;
                if (!string.IsNullOrEmpty(progress)) ScreenReader.SayQueued(progress);
            }

            if (now >= _nextElapsed)
            {
                _nextElapsed += ElapsedInterval;
                ScreenReader.SayQueued(Loc.Get("pvp_matching_elapsed",
                    Mathf.RoundToInt(now - _startedAt)));
            }
        }

        private string Describe(float now)
        {
            string elapsed = Loc.Get("pvp_matching_elapsed",
                Mathf.RoundToInt(now - _startedAt));
            return string.IsNullOrEmpty(_status) ? elapsed : $"{_status} {elapsed}";
        }

        /// <summary>Presses the game's Cancel button, if it is offered right now.</summary>
        private void Cancel()
        {
            try
            {
                var button = _view.m_AbortButton;
                if (button == null || !button.gameObject.activeInHierarchy
                    || !button.interactable)
                {
                    ScreenReader.Say(Loc.Get("duel_cannot_cancel"));
                    return;
                }
                _view.OnClickAbortButton();
                ScreenReader.Say(Loc.Get("pvp_matching_cancelling"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "PvpMatching",
                    $"Cancel failed: {ex.Message}");
                ScreenReader.Say(Loc.Get("duel_action_error"));
            }
        }

        private static string ReadText(UnityEngine.UI.Text text)
        {
            if (text == null || !text.gameObject.activeInHierarchy) return null;
            return LabelExtractor.StripRichText(text.text)
                ?.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static PvpMenuMatchingViewController FindView()
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                foreach (string name in new[] { "content", "base" })
                {
                    if (!named.TryGetValue(name, out var manager)) continue;
                    var view = manager?.GetStackTopViewController()
                        ?.TryCast<PvpMenuMatchingViewController>();
                    if (view?.gameObject != null) return view;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "PvpMatching",
                    $"Lookup failed: {ex.Message}");
            }
            return null;
        }
    }
}
