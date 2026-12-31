namespace DuelLinksAccess
{
    public static class CardProgressionFormatter
    {
        public static string Format(int level, int rank, int link)
        {
            if (link > 0) return $"{Loc.Get("deck_link")} {link}";
            if (rank > 0) return $"{Loc.Get("deck_rank")} {rank}";
            return $"{Loc.Get("deck_level")} {level}";
        }

        private const int UnknownStatSentinel = 65535;

        public static string FormatCombatStats(int attack, int defense, int link)
        {
            string atkText = FormatStat(attack);
            if (link > 0) return $"ATK {atkText}";
            return $"ATK {atkText} DEF {FormatStat(defense)}";
        }

        private static string FormatStat(int value)
        {
            if (value < 0 || value == UnknownStatSentinel) return "?";
            return value.ToString();
        }
    }
}
