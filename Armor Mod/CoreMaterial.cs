namespace ArmorFragments
{
    // What a sub-caliber shell's core is made of.
    internal enum CoreMaterial
    {
        TungstenCarbide = 0,   // cemented carbide: very hard, brittle (WWII APCR, HVAP and early APDS)
        TungstenAlloy = 1,     // tungsten heavy alloy: dense and tough (later APDS, APFSDS)
        DepletedUranium = 2,   // uranium alloy: densest, tough, its debris burns
        Steel = 3,             // hardened steel: a cheap core, as an AP shell's nose
    }

    // The cores' numbers: density for the mass, hardness and toughness for the shatter law (ArmorMaterial.ShatterChance), and how a core of
    // the material gets through armor.
    //
    // Two ways a core goes in:
    //  - Rigid (carbide, steel): the core is harder than the pressure at its nose, so it pushes through whole until it breaks, as a steel
    //    shell does. Its depth follows de Marre (EnergyModel.DeMarrePenetrationMm) on its own mass and diameter, with a factor on the de Marre
    //    constant (below 1 it gets through more). Carbide's factor is fitted to the recorded penetration of seven WWII APCR / HVAP rounds
    //    (5 cm PzGr 40, 7.5 cm PzGr 40 and 40/42, 8.8 cm PzGr 40 and 40/43, 76 mm M93, 90 mm T30E16) with the whole round's drag and a core
    //    40% of the caliber wide and 42% of a 3.5-caliber round long: 0.69 to 0.76 (the US rounds 0.70 to 0.75 with their 45 to 50% cores),
    //    so 0.74. It agrees with the German trial figure for
    //    the 7.5 cm PzGr 40 (a core 28 mm wide and 111 mm long; 143 mm at 30 degrees at 100 m). Steel is a steel AP shell (1). Above about
    //    1 km/s a carbide core shatters on the plate instead (the shatter law), which ends its rigid run.
    //  - Eroding (tungsten alloy, uranium): these are softer than the pressure at their nose, so the nose flattens and wears away as it goes
    //    in, and the depth is set by the core's length, from the Lanz-Odermatt equation (Lanz & Odermatt; constants as published on
    //    longrods.ch) for rolled armor of LoPlateBhn:
    //        P = L x a / tanh(b0 + b1 x L/D) x sqrt(core density / plate density) x exp(-s^2 / v^2)
    //        s^2 = (c0 + c1 x BHN) x BHN / core density                   (v in km/s, density in kg/m3)
    //    tungsten a 0.994, c0 134.5, c1 -0.148; uranium a 0.825, c0 90.0, c1 -0.0849; b0 0.283, b1 0.0656. A short core goes about its own
    //    length at 1.15 km/s (tungsten alloy, L/D 3: 1.08 times it); a rod 20 times as long as it is wide, 0.9 times its length at
    //    1.6 km/s. (The equation was fitted for L/D 4 and up, 1 to 3.5 km/s.) Carbide outdoes them below about 1 km/s because it stays
    //    rigid; faster, it shatters more and more (most hits at 1.3 km/s), and they win.
    // Tungsten alloy and uranium cores don't break up as carbide does; they flatten and wear away as they go in.
    //
    // The era a material came into service (FirstEras): carbide in WWII (the German PzGr 40, 1940), tungsten alloy and uranium in the Cold
    // War (tungsten alloy APDS and APFSDS from the 1970s, uranium from about 1980), steel in any.
    internal static class CoreMaterials
    {
        private static readonly string[] Names = { "T carbide", "Tungsten alloy", "Uranium (DU)", "Steel" };   // short: the dropdown's box is narrow
        private static readonly ShellEra[] FirstEras = { ShellEra.WWII, ShellEra.ColdWar, ShellEra.ColdWar, ShellEra.WWI };
        private static readonly float[] Densities = { 14500f, 17500f, 18600f, 7850f };   // kg/m3
        private static readonly float[] Bhns = { 1300f, 350f, 300f, 600f };            // Brinell, or its flow pressure for carbide
        private static readonly float[] Toughnesses = { 0.05f, 1f, 1f, -1f };           // 0..1; -1 = as shell steel of its hardness
        private static readonly float[] Shatters = { 1f, 0f, 0f, 1f };                // 1: can break up (the shatter law); 0: only deforms
        private static readonly float[] KFactors = { 0.74f, 1f, 1f, 1f };             // rigid cores: on the de Marre constant
        private static readonly float[] Erodes = { 0f, 1f, 1f, 0f };                  // 1: Lanz-Odermatt (its length), 0: de Marre (rigid)
        private static readonly float[] LoA = { 0f, 0.994f, 0.825f, 0f };
        private static readonly float[] LoC0 = { 0f, 134.5f, 90.0f, 0f };
        private static readonly float[] LoC1 = { 0f, -0.148f, -0.0849f, 0f };

        private const float LoB0 = 0.283f, LoB1 = 0.0656f;
        private const float LoPlateBhn = 280f;
        private const float LoPlateDensity = 7850f;

        public const CoreMaterial Default = CoreMaterial.TungstenCarbide;

        public static CoreMaterial Clamp(int value)
        {
            if (value < 0 || value >= Names.Length) return Default;
            return (CoreMaterial)value;
        }

        public static string Name(CoreMaterial m) { return Names[(int)m]; }
        public static string[] AllNames() { return (string[])Names.Clone(); }
        public static bool InEra(CoreMaterial m, ShellEra era) { return era >= FirstEras[(int)m]; }

        // The materials there were in an era, in order.
        public static System.Collections.Generic.List<CoreMaterial> OfEra(ShellEra era)
        {
            var list = new System.Collections.Generic.List<CoreMaterial>();
            for (int i = 0; i < Names.Length; i++) if (InEra((CoreMaterial)i, era)) list.Add((CoreMaterial)i);
            return list;
        }
        public static float Density(CoreMaterial m) { return Densities[(int)m]; }
        public static float Bhn(CoreMaterial m) { return Bhns[(int)m]; }
        public static float Toughness(CoreMaterial m) { return Toughnesses[(int)m]; }
        public static bool CanShatter(CoreMaterial m) { return Shatters[(int)m] > 0.5f; }
        public static float KFactor(CoreMaterial m) { return KFactors[(int)m]; }
        public static bool Eroding(CoreMaterial m) { return Erodes[(int)m] > 0.5f; }

        // Lanz-Odermatt (above): the rolled armor (mm, along its path, square to the plate) an eroding core 'lengthMm' long and 'diameterMm'
        // wide gets through at 'speed' m/s.
        public static float ErodingPenetrationMm(CoreMaterial m, float lengthMm, float diameterMm, float speed)
        {
            int i = (int)m;
            float density = Densities[i];
            float v = UnityEngine.Mathf.Max(speed, 1f) / 1000f;
            float ld = UnityEngine.Mathf.Max(lengthMm, 0f) / UnityEngine.Mathf.Max(diameterMm, 0.1f);
            float s2 = (LoC0[i] + LoC1[i] * LoPlateBhn) * LoPlateBhn / density;
            return UnityEngine.Mathf.Max(lengthMm, 0f) * LoA[i] / MathTanh(LoB0 + LoB1 * ld) *
                   UnityEngine.Mathf.Sqrt(density / LoPlateDensity) * UnityEngine.Mathf.Exp(-s2 / (v * v));
        }

        private static float MathTanh(float x)
        {
            return (float)System.Math.Tanh(x);
        }
    }
}
