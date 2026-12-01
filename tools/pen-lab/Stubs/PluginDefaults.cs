using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx.Configuration;

namespace ArmorFragments
{
    // The settings the shell and hit code read, with the defaults the mod itself has: read from the mod's own source (the Config.Bind
    // lines of ArmorFragmentsPlugin.cs, embedded when the lab is built), so they cannot drift from the mod.
    internal static class ArmorFragmentsPlugin
    {
        public static string Source = "(not found: built-in defaults)";
        private static readonly Dictionary<string, string> Literals = Read();

        public static readonly ConfigEntry<float> ArmorResistance = F("ArmorResistance", 600f);
        public static readonly ConfigEntry<float> ArmorRicochetAngle = F("ArmorRicochetAngle", 70f);
        public static readonly ConfigEntry<float> ArmorRicochetMultiplier = F("ArmorRicochetMultiplier", 1f);
        public static readonly ConfigEntry<float> RicochetRandomness = F("RicochetRandomness", 50f);
        public static readonly ConfigEntry<float> RicochetFriction = F("RicochetFriction", 0.3f);
        public static readonly ConfigEntry<float> MaxDeflection = F("MaxDeflection", 6f);
        public static readonly ConfigEntry<int> MaxRicochets = I("MaxRicochets", 2);
        public static readonly ConfigEntry<float> FillerHE = F("FillerHE", 10f);
        public static readonly ConfigEntry<float> FillerAPHE = F("FillerAPHE", 3f);
        public static readonly ConfigEntry<float> DefaultShellBrittleness = F("DefaultShellBrittleness", 50f);
        public static readonly ConfigEntry<float> DefaultShellHardness = F("DefaultShellHardness", 100f);

        public static Dictionary<string, string> Settings()
        {
            return new Dictionary<string, string>
            {
                { "DeMarreK", EnergyModel.DeMarreK.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { "ArmorRicochetAngle", ArmorRicochetAngle.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { "RicochetRandomness", RicochetRandomness.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { "MaxRicochets", MaxRicochets.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { "Source", Source },
            };
        }

        private static Dictionary<string, string> Read()
        {
            Dictionary<string, string> map = new Dictionary<string, string>();
            using (Stream stream = typeof(ArmorFragmentsPlugin).Assembly.GetManifestResourceStream("ArmorFragmentsPlugin.cs"))
            {
                if (stream == null) return map;
                Source = "ArmorFragmentsPlugin.cs as of this build";
                using (StreamReader reader = new StreamReader(stream))
                {
                    string text = reader.ReadToEnd();
                    foreach (Match m in Regex.Matches(text, @"(\w+)\s*=\s*Config\.Bind\(\s*""[^""]+""\s*,\s*""[^""]+""\s*,\s*([^,\r\n]+?)\s*,"))
                        map[m.Groups[1].Value] = m.Groups[2].Value;
                }
            }
            return map;
        }

        private static ConfigEntry<float> F(string name, float fallback)
        {
            string literal;
            float value;
            if (Literals.TryGetValue(name, out literal) &&
                float.TryParse(literal.TrimEnd('f', 'F'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
                return new ConfigEntry<float>(value);
            return new ConfigEntry<float>(fallback);
        }

        private static ConfigEntry<int> I(string name, int fallback)
        {
            string literal;
            int value;
            if (Literals.TryGetValue(name, out literal) && int.TryParse(literal, out value)) return new ConfigEntry<int>(value);
            return new ConfigEntry<int>(fallback);
        }
    }

    // The part of the mod's GroupNames that PartTags reads (turret group names; not used by the lab).
    internal static class GroupNames
    {
        public static string Clean(string name) { return name; }
    }

    // The part of the mod's ArmorFaces that PartTags reads (the real class needs the game's fuselage code).
    internal static class ArmorFaces
    {
        public const int Count = 6;
        public static readonly string[] Keys = { "fr", "bk", "lt", "rt", "tp", "bm" };
    }
}
