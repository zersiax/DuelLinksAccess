using System.Collections.Generic;

namespace DuelLinksAccess
{
    /// <summary>
    /// Tracks face-up/face-down state of cards on the field from the
    /// RunEffect event stream. Used in hollow-engine PvP duels where
    /// DLL_DuelGetCardFace returns 0 and CardRoot.isStatusVisible stays true
    /// on face-down set Spell/Trap cards.
    /// </summary>
    public sealed class DuelFaceTracker
    {
        private readonly Dictionary<int, bool> _byUid = new();
        private readonly Dictionary<(int Player, int Locate), (int UniqueId, bool IsFaceUp)>
            _bySlot = new();

        public void Reset()
        {
            _byUid.Clear();
            _bySlot.Clear();
        }

        public void ObserveCardMove(int uniqueId, DuelPosition from, DuelPosition to)
        {
            if (from.IsField)
            {
                var fromKey = (from.Player, from.Locate);
                if (_bySlot.TryGetValue(fromKey, out var existing)
                    && (uniqueId <= 0 || existing.UniqueId <= 0 || existing.UniqueId == uniqueId))
                {
                    _bySlot.Remove(fromKey);
                }
            }

            if (to.IsField)
            {
                _bySlot[(to.Player, to.Locate)] = (uniqueId, to.IsFaceUp);
                if (uniqueId > 0)
                    _byUid[uniqueId] = to.IsFaceUp;
            }
            else if (uniqueId > 0)
            {
                _byUid.Remove(uniqueId);
            }
        }

        public void ObserveCardSet(int player, int locate)
        {
            SetSlotFace(player, locate, isFaceUp: false);
        }

        public void ObserveFlipTurn(int player, int locate, bool isFaceUp)
        {
            SetSlotFace(player, locate, isFaceUp);
        }

        public void ObserveActivated(int uniqueId)
        {
            if (uniqueId <= 0 || !_byUid.ContainsKey(uniqueId))
                return;

            _byUid[uniqueId] = true;

            (int Player, int Locate)? matchedKey = null;
            foreach (var kvp in _bySlot)
            {
                if (kvp.Value.UniqueId == uniqueId)
                {
                    matchedKey = kvp.Key;
                    break;
                }
            }
            if (matchedKey.HasValue)
                _bySlot[matchedKey.Value] = (uniqueId, true);
        }

        public void ObserveRemoved(int uniqueId, int player, int locate)
        {
            if (uniqueId > 0)
                _byUid.Remove(uniqueId);

            if (locate >= 1 && locate <= 12)
            {
                var key = (player, locate);
                if (_bySlot.TryGetValue(key, out var existing)
                    && (uniqueId <= 0 || existing.UniqueId <= 0 || existing.UniqueId == uniqueId))
                {
                    _bySlot.Remove(key);
                }
            }
        }

        public bool? TryGetFaceUp(int uniqueId, int player, int locate)
        {
            if (uniqueId > 0 && _byUid.TryGetValue(uniqueId, out bool byUid))
                return byUid;

            if (_bySlot.TryGetValue((player, locate), out var bySlot)
                && (uniqueId <= 0 || bySlot.UniqueId <= 0 || bySlot.UniqueId == uniqueId))
            {
                return bySlot.IsFaceUp;
            }

            return null;
        }

        /// <summary>
        /// Visual fallback when no event has been observed for a card yet
        /// (for example, after resuming an in-progress PvP duel). Monster
        /// zones are locates 1-7 (main 1-3, EMZ 5-6); Spell/Trap zones are
        /// locates 8-12 (backrow 8-10, field spell 12).
        /// </summary>
        public static bool ResolveFallbackFaceUp(
            int locate, bool isMonsterVisible, bool isStatusVisible)
        {
            if (DuelPosition.IsMonsterLocate(locate))
                return isMonsterVisible;
            if (locate >= 8 && locate <= 12)
                return isStatusVisible;
            return isMonsterVisible || isStatusVisible;
        }

        public static bool ResolvePvpFaceUp(
            bool? trackedFaceUp, int locate, bool isMonsterVisible, bool isStatusVisible)
        {
            return trackedFaceUp ?? ResolveFallbackFaceUp(
                locate, isMonsterVisible, isStatusVisible);
        }

        private void SetSlotFace(int player, int locate, bool isFaceUp)
        {
            if (locate < 1 || locate > 12) return;

            var key = (player, locate);
            int uid = 0;
            if (_bySlot.TryGetValue(key, out var existing) && existing.UniqueId > 0)
            {
                uid = existing.UniqueId;
                _byUid[uid] = isFaceUp;
            }
            _bySlot[key] = (uid, isFaceUp);
        }
    }
}
