using UnityEngine;

namespace ElectricTrainsLan
{
    internal static class PlayerColors
    {
        // The host allocates a unique seat from 0 to 7, retained on reconnect.
        private static readonly Color32[] Palette =
        {
            new Color32(255, 213, 80, 255),
            new Color32(65, 224, 255, 255),
            new Color32(130, 241, 130, 255),
            new Color32(255, 140, 180, 255),
            new Color32(198, 160, 255, 255),
            new Color32(255, 155, 74, 255),
            new Color32(125, 170, 255, 255),
            new Color32(255, 99, 99, 255)
        };

        internal static Color For(int id) => id >= 0 && id < Palette.Length ? Palette[id] : Color.white;
    }
}
