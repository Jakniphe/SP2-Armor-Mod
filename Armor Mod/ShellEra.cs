namespace ArmorFragments
{
    // The technology a shell was made with: the shell builder's Era. Everything that is the era's rather than the design's comes from this
    // table, so a shell of one era behaves like that era's shells.
    //
    //  - Quality: how well the steel and the shell were made (ArmorMaterial: toughness, random flaws, casing fragments).
    //  - HeatK: a shaped charge's penetration in charge diameters (HEAT: penetration = HeatK x caliber, the same at any range or speed).
    //    Fitted to the published penetration of each era's rounds (the middle of them):
    //      WWII      1.35  7.5 cm Gr.38 Hl/A 1.08, Hl/B 1.16, Hl/C 1.53, PIAT 1.20, bazooka M6 1.27 and M6A3 1.5-1.7,
    //                      57/75 mm recoilless 1.33, Panzerfaust 1.34-1.48
    //      Cold War  3.4   RPG-2 2.2, PG-7V 3.1, M28A2 3.1, 106 mm M344A1 3.8, M72A2 4.5, Carl Gustaf FFV551 4.8
    //      Modern    5.0   125 mm 3BK29 4.8
    //    WWI had no service shaped charges: its value continues the trend for a shell built anyway.
    //  - BreakupCD: how far a jet flies, in charge diameters, before it breaks up and goes less deep (HeatJet). About 6-8 for low-quality
    //    charges and 12-20 for high-quality ones (Wikipedia, High-explosive anti-tank warhead): WWII 6.5, Cold War 10, Modern 15, WWI 5.
    //  - FillerStrength: the era's usual filler against TNT (TNT and picric acid 1.0, WWII TNT with some RDX mixes 1.05, Composition B and
    //    octol 1.35, HMX mixes 1.6). It is the explosive's energy, so a burst throws its casing sqrt(strength) times as fast (Gurney), and
    //    the faster burst breaks it into smaller pieces (DetonationCloud).
    //  - Which eras a type has: HEAT from WWII (no shaped-charge shells were in service before), APCR / HVAP from WWII (the first, the
    //    German PzGr 40, in 1940), sabot rounds from WWII (the British 6-pounder's APDS, 1944; long finned rods,
    //    APFSDS, from the Cold War: the Soviet 115 mm, 1961), HESH from the Cold War (adopted after 1945). HESH's filler is a plastic explosive: Cold War RDX with a plasticiser (PE4, C-4: 1.3), Modern a plastic-bonded HMX mix (1.45).
    internal enum ShellEra
    {
        WWI = 0,
        WWII = 1,
        ColdWar = 2,
        Modern = 3,
    }

    internal static class ShellEras
    {
        public const ShellEra Default = ShellEra.WWII;

        private static readonly string[] Names = { "WWI", "WWII", "Cold War", "Modern" };
        private static readonly string[] Years = { "1914-18", "1939-45", "1946-91", "1992 on" };
        private static readonly float[] Qualities = { 55f, 80f, 92f, 100f };
        private static readonly float[] HeatKs = { 0.8f, 1.35f, 3.4f, 5.0f };
        private static readonly float[] FillerStrengths = { 1.0f, 1.05f, 1.35f, 1.6f };
        private static readonly float[] BreakupCDs = { 5f, 6.5f, 10f, 15f };

        public static float HeshFillerStrength(ShellEra era) { return era >= ShellEra.Modern ? 1.45f : 1.3f; }

        // The first era a type of shell has (its type number, ShellDesign.TypeIndex).
        public static ShellEra First(int shellType)
        {
            switch (shellType)
            {
                case 1: case 2: case 4: return ShellEra.WWII;   // HEAT, APCR / HVAP, sabot
                case 3: return ShellEra.ColdWar;                // HESH
                default: return ShellEra.WWI;
            }
        }

        // The names of the eras from 'first' on.
        public static string[] NamesFrom(ShellEra first)
        {
            string[] names = new string[Names.Length - (int)first];
            System.Array.Copy(Names, (int)first, names, 0, names.Length);
            return names;
        }

        public static int Count
        {
            get { return Names.Length; }
        }

        public static ShellEra Clamp(int index)
        {
            return (ShellEra)UnityEngine.Mathf.Clamp(index, 0, Names.Length - 1);
        }

        public static string Name(ShellEra era) { return Names[(int)era]; }
        public static string YearsOf(ShellEra era) { return Years[(int)era]; }
        public static float Quality(ShellEra era) { return Qualities[(int)era]; }
        public static float HeatK(ShellEra era) { return HeatKs[(int)era]; }
        public static float FillerStrength(ShellEra era) { return FillerStrengths[(int)era]; }
        public static float BreakupCD(ShellEra era) { return BreakupCDs[(int)era]; }

        public static string[] AllNames()
        {
            return (string[])Names.Clone();
        }
    }
}
