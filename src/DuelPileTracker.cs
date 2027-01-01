using System.Collections.Generic;

namespace DuelLinksAccess
{
    /// <summary>
    /// Tracks card identities and stack-zone membership (Graveyard, Banished,
    /// Extra Deck) from the RunEffect event stream as a secondary cache
    /// alongside Engine.pvpWork.currentEngineData.
    /// </summary>
    public sealed class DuelPileTracker
    {
        private const int MaxValidCardDbId = 99999;

        private readonly Dictionary<int, int> _uidToCardId = new();
        private readonly Dictionary<(int Player, int Locate), List<(int UniqueId, int CardDbId)>>
            _piles = new();

        public void Reset()
        {
            _uidToCardId.Clear();
            _piles.Clear();
        }

        public void RememberCardId(int uniqueId, int cardDbId)
        {
            if (uniqueId <= 0 || cardDbId <= 0 || cardDbId > MaxValidCardDbId)
                return;

            _uidToCardId[uniqueId] = cardDbId;

            // Backfill any already-tracked pile entry with matching uid.
            foreach (var list in _piles.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].UniqueId == uniqueId && list[i].CardDbId == 0)
                        list[i] = (uniqueId, cardDbId);
                }
            }
        }

        public int TryGetCardId(int uniqueId)
        {
            if (uniqueId <= 0) return 0;
            return _uidToCardId.TryGetValue(uniqueId, out int cardId) ? cardId : 0;
        }

        public void ObserveCardMove(
            int uniqueId,
            DuelPosition from,
            DuelPosition to,
            int knownCardDbId)
        {
            if (knownCardDbId > 0)
                RememberCardId(uniqueId, knownCardDbId);

            int cardId = knownCardDbId > 0 && knownCardDbId <= MaxValidCardDbId
                ? knownCardDbId
                : TryGetCardId(uniqueId);

            if (IsTrackedPile(from.Locate))
                RemoveFromPile(from.Player, from.Locate, uniqueId);

            if (IsTrackedPile(to.Locate))
            {
                var key = (to.Player, to.Locate);
                if (!_piles.TryGetValue(key, out var list))
                {
                    list = new List<(int UniqueId, int CardDbId)>();
                    _piles[key] = list;
                }

                if (uniqueId > 0)
                {
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (list[i].UniqueId == uniqueId)
                            list.RemoveAt(i);
                    }
                }

                list.Add((uniqueId, cardId));
            }
        }

        public int GetCount(int player, int locate)
        {
            return _piles.TryGetValue((player, locate), out var list) ? list.Count : 0;
        }

        public bool TryGetSlot(
            int player,
            int locate,
            int slot,
            out int uniqueId,
            out int cardDbId)
        {
            uniqueId = 0;
            cardDbId = 0;
            if (slot < 0) return false;
            if (!_piles.TryGetValue((player, locate), out var list) || slot >= list.Count)
                return false;

            var entry = list[slot];
            uniqueId = entry.UniqueId;
            cardDbId = entry.CardDbId > 0 ? entry.CardDbId : TryGetCardId(entry.UniqueId);
            return true;
        }

        public static bool IsTrackedPile(int locate)
        {
            return locate == DuelPosition.Grave
                || locate == DuelPosition.Banished
                || locate == DuelPosition.ExtraDeck;
        }

        private void RemoveFromPile(int player, int locate, int uniqueId)
        {
            if (uniqueId <= 0) return;
            if (!_piles.TryGetValue((player, locate), out var list)) return;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].UniqueId == uniqueId)
                    list.RemoveAt(i);
            }
        }
    }
}
