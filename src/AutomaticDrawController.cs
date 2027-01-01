using System;

namespace DuelLinksAccess
{
    /// <summary>
    /// Coordinates the local player's Draw Phase using a manual draw flow
    /// matching the original game:
    ///   - The player presses Space to draw (or K to use a Draw-Phase skill
    ///     before drawing).
    ///   - The game's own 10-second inactivity timer still runs untouched when
    ///     neither key is pressed.
    ///   - A Space press performs the native DrawOperationMultiDraw swipe
    ///     gesture, with a timed engine-command fallback only if the requested
    ///     draw stalls.
    ///   - Any active skill sequence suppresses pending draw requests, swipes,
    ///     and fallbacks so Draw-Phase skills never race or softlock.
    ///   - Once a draw presentation reaches WaitDetail (whether from Space or
    ///     the game's native timer), the detail overlay is still advanced.
    /// </summary>
    public sealed class AutomaticDrawController
    {
        /// <summary>
        /// Seconds to wait after a Space request for the draw prompt to become
        /// touchable before falling back to the engine command.
        /// </summary>
        public const float GestureWaitSeconds = 3f;

        /// <summary>
        /// Seconds after a completed swipe to wait for the engine to leave
        /// Draw Phase before falling back to the engine command.
        /// </summary>
        public const float FallbackAfterGestureSeconds = 2.5f;

        /// <summary>
        /// Minimum delay after the initial Space press before a second Space
        /// press may force an immediate engine fallback when the gesture has
        /// not completed yet.
        /// </summary>
        public const float ManualRetrySeconds = 1.0f;

        private bool _inDrawPhase;
        private bool _drawRequested;
        private bool _gesturePending;
        private bool _gestureDone;
        private bool _detailPending;
        private bool _fallbackUsed;
        private float _requestTime;
        private float _gestureTime;

        /// <summary>
        /// Per-frame driver. Tracks Draw Phase entry (so WaitDetail still
        /// advances even if the game's native 10-second timer draws), cancels
        /// pending draw state during skill sequences, and dispatches the
        /// engine-command fallback only when an explicit Space request stalls.
        /// Returns true when the fallback fired.
        /// </summary>
        public bool Update(
            bool duelActive,
            bool localTurn,
            bool drawPhase,
            bool skillSequenceActive,
            bool drawAnimationRunning,
            float now,
            Action dispatchFallback)
        {
            if (!duelActive || !localTurn)
            {
                Reset();
                return false;
            }

            if (skillSequenceActive)
            {
                // A skill dialog or activation owns the Draw Phase. Drop any
                // queued draw request/swipe/fallback so the engine never
                // consumes the draw out from under DrawOperationMultiDraw.
                _drawRequested = false;
                _gesturePending = false;
                _gestureDone = false;
                _fallbackUsed = false;
                _inDrawPhase = drawPhase;
                return false;
            }

            if (!drawPhase)
            {
                // Draw already resolved — a late swipe on the lingering
                // prompt would replay the presentation. The detail prompt
                // can outlive the input state, so it stays pending.
                _inDrawPhase = false;
                _drawRequested = false;
                _gesturePending = false;
                _gestureDone = false;
                _fallbackUsed = false;
                return false;
            }

            if (!_inDrawPhase)
            {
                _inDrawPhase = true;
                _detailPending = true;
            }

            if (drawAnimationRunning)
            {
                // Never perform a late swipe while a draw animation is already
                // running (whether triggered by Space or the game's 10s timer).
                _gesturePending = false;
            }

            if (!_drawRequested || _fallbackUsed) return false;

            bool promptStalled = _gesturePending
                && !drawAnimationRunning
                && now - _requestTime >= GestureWaitSeconds;
            bool engineStalled = _gestureDone
                && now - _gestureTime >= FallbackAfterGestureSeconds;
            if (!promptStalled && !engineStalled) return false;

            return DispatchCommand(dispatchFallback);
        }

        /// <summary>
        /// Explicit draw request (Space). First press arms the native swipe
        /// gesture without calling the engine directly. A second press after
        /// <see cref="ManualRetrySeconds"/> forces an immediate engine fallback
        /// if the gesture has not started/completed yet.
        /// </summary>
        public bool RequestDraw(
            bool duelActive,
            bool localTurn,
            bool drawPhase,
            bool skillSequenceActive,
            bool drawAnimationRunning,
            float now,
            Action dispatchRetry = null)
        {
            if (!duelActive
                || !localTurn
                || !drawPhase
                || skillSequenceActive
                || drawAnimationRunning)
            {
                return false;
            }

            if (!_drawRequested)
            {
                _inDrawPhase = true;
                _drawRequested = true;
                _requestTime = now;
                _gesturePending = true;
                _gestureDone = false;
                _detailPending = true;
                _fallbackUsed = false;
                return true;
            }

            if (!_fallbackUsed
                && !_gestureDone
                && dispatchRetry != null
                && now - _requestTime >= ManualRetrySeconds)
            {
                return DispatchCommand(dispatchRetry);
            }

            return false;
        }

        /// <summary>
        /// Performs the swipe once the draw prompt is ready. `now` stamps
        /// the gesture so the engine fallback can detect a stalled swipe.
        /// </summary>
        public bool CompleteGesture(
            bool operationReady,
            bool skillSequenceActive,
            float now,
            Action complete)
        {
            if (!_gesturePending || !operationReady || skillSequenceActive)
                return false;
            if (complete == null) throw new ArgumentNullException(nameof(complete));

            _gesturePending = false;
            try
            {
                complete();
                _gestureDone = true;
                _gestureTime = now;
                return true;
            }
            catch
            {
                _gesturePending = true;
                throw;
            }
        }

        /// <summary>
        /// Advances the lingering card-detail prompt after the draw.
        /// </summary>
        public bool CompleteDetail(
            bool operationReady,
            bool skillSequenceActive,
            Action complete)
        {
            if (!_detailPending || !operationReady || skillSequenceActive)
                return false;
            if (complete == null) throw new ArgumentNullException(nameof(complete));

            _detailPending = false;
            try
            {
                complete();
                return true;
            }
            catch
            {
                _detailPending = true;
                throw;
            }
        }

        public void Reset()
        {
            _inDrawPhase = false;
            _drawRequested = false;
            _gesturePending = false;
            _gestureDone = false;
            _detailPending = false;
            _fallbackUsed = false;
        }

        private bool DispatchCommand(Action dispatch)
        {
            if (dispatch == null) throw new ArgumentNullException(nameof(dispatch));

            // The engine draw replaces the gesture; swiping afterwards
            // would replay the presentation.
            bool hadGesturePending = _gesturePending;
            _gesturePending = false;
            _detailPending = true;
            _fallbackUsed = true;
            try
            {
                dispatch();
                return true;
            }
            catch
            {
                _gesturePending = hadGesturePending;
                _fallbackUsed = false;
                throw;
            }
        }
    }
}
