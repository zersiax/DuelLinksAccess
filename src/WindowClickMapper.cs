using System;

namespace DuelLinksAccess
{
    /// <summary>
    /// Converts a position in the rendered picture into a position in the
    /// game window, for real mouse clicks.
    ///
    /// The two differ in fullscreen: the game renders at its configured
    /// resolution (e.g. 1600x900) and the picture is scaled to the window
    /// (e.g. 3840x2400), keeping its shape and adding black bars.
    /// </summary>
    public static class WindowClickMapper
    {
        /// <summary>
        /// Maps a render position (origin bottom left, as Unity reports it)
        /// to a client position (origin top left, as Windows expects it).
        /// </summary>
        public static (int X, int Y) ToClient(float x, float y,
            int renderWidth, int renderHeight, int clientWidth, int clientHeight)
        {
            float fromTop = renderHeight - y;
            if (renderWidth <= 0 || renderHeight <= 0 || clientWidth <= 0 || clientHeight <= 0)
                return ((int)x, (int)fromTop);

            float scale = Math.Min(clientWidth / (float)renderWidth,
                clientHeight / (float)renderHeight);
            float barX = (clientWidth - renderWidth * scale) / 2f;
            float barY = (clientHeight - renderHeight * scale) / 2f;
            return ((int)Math.Round(barX + x * scale), (int)Math.Round(barY + fromTop * scale));
        }
    }
}
