using UnityEngine;

namespace ArmorFragments
{
    // Steel as the armor and shell models see it: its hardness (Brinell, BHN), the toughness that goes with that hardness, and its
    // quality. The player picks hardness on a soft-to-hard slider and quality on another; everything else follows.
    //
    //  - Harder steel resists more per millimeter, but it is less tough: a hard plate cracks and throws more spall, and against a shell
    //    much wider than the plate is thick it breaks instead of holding (it does worse than a softer plate there).
    //  - Quality is how well the steel was made (alloys, heat treatment, flaws). Poor steel is less tough at the same hardness and a
    //    little weaker; poor shells sometimes break where good ones would not.
    //  - A face-hardened plate is two layers: a very hard face on the plate's own (tougher) steel. The face breaks uncapped shot and
    //    makes shells skid; the back holds the plate together.
    //  - Shells: a harder nose holds its shape against harder plates; a tougher one does not shatter. An AP cap takes the first shock.
    //
    // The reference is rolled homogeneous armor (RHA, about 280 BHN, good quality) against a hardened armor-piercing nose (about 600 BHN):
    // the hit model's own numbers (resistance, ricochet angles) were tuned for that pair, and both read 100% in the older percent scale.
    internal static class ArmorMaterial
    {
        // ---- Armor plate ----
        public const float ReferenceBhn = 280f;      // rolled homogeneous armor
        public const float MinPlateBhn = 120f;       // structural (mild) steel
        public const float MaxPlateBhn = 550f;       // high-hardness armor
        public const float FaceBhn = 600f;           // the face of a face-hardened plate
        public const float DefaultPlateQuality = 80f;

        // ---- Shell ----
        public const float ReferenceShellBhn = 600f; // a hardened armor-piercing nose
        public const float MinShellBhn = 200f;       // a soft steel body (HE)
        public const float MaxShellBhn = 700f;
        public const float DefaultShellQuality = 80f;

        // What hardness a plate presents to a shell: its face if face-hardened.
        public static float FaceHardness(float bhn, bool faceHardened)
        {
            return faceHardened ? Mathf.Max(bhn, FaceBhn) : bhn;
        }

        // Plate toughness, 0..1: soft steel is tough, hard steel brittle; poor steel less tough.
        public static float PlateToughness(float bhn, float qualityPercent)
        {
            float q = Mathf.Clamp01(qualityPercent / 100f);
            return Mathf.Clamp(1.25f - bhn / 500f, 0.05f, 1f) * (0.4f + 0.6f * q);
        }

        // Shell toughness, 0..1: shell steel is alloyed and its body tougher than its nose, so it stays tougher than plate of the same hardness.
        public static float ShellToughness(float bhn, float qualityPercent)
        {
            float q = Mathf.Clamp01(qualityPercent / 100f);
            return Mathf.Clamp(1.2f - bhn / 700f, 0.05f, 1f) * (0.5f + 0.5f * q);
        }

        // How brittle a plate is, 0..1 (how much it shatters into spall). A face-hardened plate: its brittle face and its own steel, half and half.
        public static float PlateBrittleness(float bhn, float qualityPercent, bool faceHardened)
        {
            float own = 1f - PlateToughness(bhn, qualityPercent);
            if (!faceHardened) return own;
            float face = 1f - PlateToughness(FaceBhn, qualityPercent);
            return 0.5f * (own + face);
        }

        // How much a millimeter of this plate resists, against rolled armor of good quality (1). Harder resists more; against a shell much
        // wider than the plate is thick a hard plate breaks rather than holds, and loses up to half of that.
        //   thicknessToCaliber: the plate's thickness / the shell's caliber
        public static float ResistanceFactor(float bhn, float qualityPercent, float thicknessToCaliber)
        {
            float q = Mathf.Clamp01(qualityPercent / 100f);
            float reference = 0.85f + 0.15f * DefaultPlateQuality / 100f;
            float factor = Mathf.Pow(Mathf.Max(bhn, 50f) / ReferenceBhn, 0.6f) * (0.85f + 0.15f * q) / reference;

            float overmatched = Mathf.Clamp01(1f - thicknessToCaliber);
            float hardness = Mathf.Clamp01((bhn - ReferenceBhn) / (MaxPlateBhn - ReferenceBhn));
            return factor * (1f - 0.5f * overmatched * hardness);
        }

        // The older percent scales the hit model reads (100 = the reference pair).
        public static float PlatePercent(float bhn)
        {
            return bhn / ReferenceBhn * 100f;
        }

        public static float ShellPercent(float bhn)
        {
            return bhn / ReferenceShellBhn * 100f;
        }

        // ---- Shatter ----------------------------------------------------------------------------------------------------------
        //
        // Does the shell break up on the plate instead of going in whole? Its nose is pressed by
        //
        //     contact pressure = the face's flow pressure + 1/2 x steel density x speed^2 (x bending on an oblique hit)
        //
        // and holds up to its own flow pressure. A steel's Brinell hardness is that pressure (kgf/mm2: x 9.81 MPa), so the nose's
        // load is
        //
        //     overload = contact pressure / the nose's flow pressure
        //
        //  - The face: the plate's (its hard face if face-hardened). An AP cap sits between: soft steel that flows at its own pressure,
        //    so the nose meets the softer of the cap and the face. A cap spares the nose a hard face; on a plate softer than the cap it
        //    changes nothing, and at high speed the dynamic pressure, which no cap takes off, rules.
        //  - Bending: an oblique hit's side load grows with the dynamic pressure, x(1 + 0.3 sin angle).
        //  - A plate thinner than 0.8 calibers along the path gives way before the nose is fully loaded (x its share of that).
        //  - The nose breaks above an overload of 1.13 for a hardened AP nose (600 BHN, 80% quality); a tougher nose (softer or better
        //    steel), a blunt nose (x1.6 toughness: it spreads the load) and thicker walls (less filler) stand more. Breaks are certain
        //    1.5 x that overload.
        // A good uncapped AP nose starts breaking on rolled armor at about 1000 m/s (50% at about 1200) and on a face-hardened plate at
        // about 450 m/s (50% at about 790); a capped one on a face-hardened plate at about 975 m/s. Poor shells also fail now and then at
        // random. 0..1.
        //   thicknessToCaliber: the plate's thickness along the shell's path / the shell's caliber
        //   fillerFraction:     the shell's explosive share of its mass (thinner walls)
        //   bluntNose:          a bare blunt nose (under a windshield, APBC)
        public const float CapBhn = 300f;               // an AP cap's soft steel
        private const float SteelDensity = 7850f;       // kg/m3
        private const float BrinellPascal = 9.81e6f;    // 1 BHN (kgf/mm2) in pascals
        private const float NoseBreakOverload = 1.13f;  // the reference nose (600 BHN, 80% quality, solid, pointed)

        // A sub-caliber core of another material: density (kg/m3) in the dynamic pressure, its own toughness (0..1; below 0: shell steel of
        // its hardness), and canBreak false for a core that only deforms (tungsten alloy, uranium: only a poor one's flaws break it).
        // Cemented carbide (1300 BHN of flow pressure, toughness 0.05, 14.5 t/m3) starts breaking on rolled armor at about 1020 m/s square
        // to it (950 at 30 degrees) and on a face-hardened plate at about 780 m/s.
        public static float ShatterChance(float faceBhn, float shellBhn, float shellQualityPercent, bool apCap, bool bluntNose, float fillerFraction,
                                          float speed, float angleDegrees, float thicknessToCaliber,
                                          float density = SteelDensity, float toughness = -1f, bool canBreak = true)
        {
            float v = Mathf.Max(speed, 0f);
            float face = apCap ? Mathf.Min(faceBhn, CapBhn) : faceBhn;
            float bend = 1f + 0.3f * Mathf.Sin(Mathf.Clamp(angleDegrees, 0f, 90f) * Mathf.Deg2Rad);
            float contact = face * BrinellPascal + 0.5f * density * v * v * bend;
            float thick = Mathf.Clamp01(thicknessToCaliber / 0.8f);
            float overload = contact / (Mathf.Max(shellBhn, 50f) * BrinellPascal) * thick;

            float walls = Mathf.Clamp(1f - 1.5f * Mathf.Clamp01(fillerFraction), 0.2f, 1f);
            float own = toughness >= 0f ? toughness : ShellToughness(shellBhn, shellQualityPercent);
            float holds = own * (bluntNose ? 1.6f : 1f) * walls;
            float reference = ShellToughness(ReferenceShellBhn, DefaultShellQuality);
            float breaks = NoseBreakOverload * (0.6f + holds) / (0.6f + reference);
            float chance = canBreak ? Mathf.Clamp01((overload - breaks) / (0.5f * breaks)) : 0f;

            // Flaws of a poorly made shell, on any real impact.
            float q = Mathf.Clamp01(shellQualityPercent / 100f);
            if (v > 150f && thick > 0.3f) chance = Mathf.Max(chance, (1f - q) * (1f - q) * 0.3f);   // 80%: about 1 in 80; 50%: 1 in 13
            return chance;
        }

        // What a shattered shell still pushes into the plate: its pieces, with this share of its energy. It does not go on whole.
        public const float ShatteredEnergyShare = 0.5f;
    }
}
