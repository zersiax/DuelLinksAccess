namespace DuelLinksAccess
{
    public enum DirectCommandOutcome
    {
        Pending,
        Accepted,
        Rejected,
    }

    public static class DuelZoneActionPolicy
    {
        public static bool IsLocalMonster(
            bool mainMonsterZone,
            bool sharedExtraMonsterZone,
            int owner,
            int localPlayer)
        {
            return mainMonsterZone
                || (sharedExtraMonsterZone && owner == localPlayer);
        }

        /// <summary>
        /// In hollow-engine PvP duels, DLL_DuelGetAttackTargetMask can stay
        /// non-zero even during Main Phase (to support drag-to-Battle-Phase
        /// prompts) and on monsters that cannot attack. Only short-circuit
        /// Enter straight into attack target selection during Battle Phase
        /// for a face-up local monster in Attack Position.
        /// </summary>
        public static bool ShouldInjectPvpAttack(
            bool isLocalMonster,
            bool isEngineHollow,
            bool isBattlePhaseInput,
            bool isFaceUp,
            bool isAttackPosition,
            int attackTargetMask)
        {
            return isLocalMonster
                && isEngineHollow
                && isBattlePhaseInput
                && isFaceUp
                && isAttackPosition
                && attackTargetMask != 0;
        }

        /// <summary>
        /// When OnTapLocator fails to open CardCommand in a hollow-engine PvP
        /// duel, allow a verified direct Action command for own Spell/Trap
        /// zones and for face-up local monsters during Main Phase.
        /// </summary>
        public static bool ShouldTryHollowDirectAction(
            bool isOwnSpellZone,
            bool isLocalMonster,
            bool isEngineHollow,
            bool isMainPhaseInput,
            bool isFaceUp)
        {
            if (!isEngineHollow) return false;
            if (isOwnSpellZone) return true;
            return isLocalMonster && isMainPhaseInput && isFaceUp;
        }

        /// <summary>
        /// When cmdMask is unavailable in a hollow-engine PvP duel, allow a
        /// verified direct Action command on the player's own Graveyard or
        /// Banished pile so graveyard/banished effects can be activated.
        /// </summary>
        public static bool ShouldTryHollowDirectPileAction(
            bool isOwnPileZone,
            bool isEngineHollow)
        {
            return isOwnPileZone && isEngineHollow;
        }

        /// <summary>
        /// True when the locate belongs to one of the two shared Extra Monster
        /// Zone slots (left = 5, right = 6).
        /// </summary>
        public static bool IsExtraMonsterLocate(int locate)
        {
            return locate == 5 || locate == 6;
        }

        /// <summary>
        /// Resolves the slot index used when dispatching Extra Deck commands.
        /// In hollow PvP duels, the server exposes the stack's SummonSp
        /// ComBit and command handler only at slot 0 (opening the summon
        /// picker); passing slot &gt; 0 dispatches the wrong Extra Deck card.
        /// </summary>
        public static int ResolveExtraDeckCommandSlot(
            int slotIndex,
            bool isEngineHollow)
        {
            return isEngineHollow ? 0 : slotIndex;
        }

        /// <summary>
        /// Prevents phase-advance calls from firing during phase transitions
        /// or animations before the engine opens MainPhase or BattlePhase
        /// input in both PvP and offline/tutorial duels, avoiding premature
        /// "Moving to ..." speech.
        /// </summary>
        public static bool CanAdvancePhaseDirect(
            bool isEngineHollow,
            bool isMainPhaseInput,
            bool isBattlePhaseInput)
        {
            _ = isEngineHollow;
            return isMainPhaseInput || isBattlePhaseInput;
        }

        /// <summary>
        /// Evaluates the server/engine response after dispatching a direct
        /// OnDoCardCommand (such as Extra Deck SummonSp or hollow-engine
        /// field Action) when cmdMask is unavailable.
        /// </summary>
        public static DirectCommandOutcome EvaluateDirectCommandOutcome(
            bool fieldActionEventFired,
            bool promptOpened,
            bool waitInputReceived,
            bool waitInputMatchesBefore,
            bool inputChangedToNonIdle)
        {
            if (fieldActionEventFired || promptOpened || inputChangedToNonIdle)
                return DirectCommandOutcome.Accepted;
            if (waitInputReceived)
            {
                return waitInputMatchesBefore
                    ? DirectCommandOutcome.Rejected
                    : DirectCommandOutcome.Accepted;
            }
            return DirectCommandOutcome.Pending;
        }
    }
}
