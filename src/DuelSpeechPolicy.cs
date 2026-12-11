using System.Collections.Generic;

namespace DuelLinksAccess
{
    /// <summary>How a RunDialog prompt is treated by speech.</summary>
    public enum DuelPromptSpeech
    {
        /// <summary>Say it.</summary>
        Speak,
        /// <summary>Never say it.</summary>
        Drop,
        /// <summary>Say it only if the game then waits for the player.</summary>
        HoldForInput,
        /// <summary>Repeats an event; drop it when that event was spoken.</summary>
        Echo,
    }

    /// <summary>
    /// Decides which duel messages are worth speaking. During a duel the mod
    /// queues everything the game does on its own, and only the player's own
    /// key presses interrupt. A queue only stays useful when it is short, so
    /// duplicates and filler are removed here.
    /// </summary>
    public static class DuelSpeechPolicy
    {
        // Ids in the game's dialog text table; the same in every language.
        private const int TextCheckTheField = 206;
        private const int TextActivateCardOrEffect = 269;
        private const int TextIsActivated = 581;
        private const int TextIsNormalSummoned = 597;

        /// <summary>How long an announced event suppresses the game's echo of it.</summary>
        public const float EchoWindowSeconds = 15f;

        /// <summary>
        /// Classifies a prompt by the text ids it is built from.
        /// "Check the field?" prompts are shown and skipped by the game
        /// several times per phase, so they are never spoken.
        /// "Activate a card or effect?" prompts are mostly skipped too, but
        /// matter when the game stops and waits for an answer.
        /// </summary>
        public static DuelPromptSpeech ClassifyPrompt(IReadOnlyList<int> textIds)
        {
            if (textIds == null) return DuelPromptSpeech.Speak;
            bool echo = textIds.Count == 1;
            foreach (int id in textIds)
            {
                if (id == TextCheckTheField) return DuelPromptSpeech.Drop;
                if (id == TextActivateCardOrEffect) return DuelPromptSpeech.HoldForInput;
                echo &= id == TextIsActivated || id == TextIsNormalSummoned;
            }
            return echo ? DuelPromptSpeech.Echo : DuelPromptSpeech.Speak;
        }

        /// <summary>
        /// False for character lines made only of punctuation ("......", "!?"),
        /// which a screen reader reads as noise or not at all.
        /// </summary>
        public static bool HasSpeakableContent(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text)
                if (char.IsLetterOrDigit(c)) return true;
            return false;
        }
    }

    /// <summary>
    /// Remembers which cards were announced recently, by unique id, so the
    /// same event is not spoken twice.
    /// </summary>
    public sealed class RecentCardEvents
    {
        private readonly Dictionary<int, float> _times = new();

        /// <summary>Records that an event of this card was announced.</summary>
        public void Note(int uniqueId, float now)
        {
            if (uniqueId > 0) _times[uniqueId] = now;
        }

        /// <summary>Whether the card was announced within the given time.</summary>
        public bool WasAnnounced(int uniqueId, float now, float window) =>
            _times.TryGetValue(uniqueId, out float time) && now - time <= window;

        /// <summary>Forgets everything.</summary>
        public void Clear() => _times.Clear();
    }
}
