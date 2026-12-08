using Assets.Scripts.Craft.Parts;
using System.Collections.Generic;
using UnityEngine;

namespace ArmorFragments
{
    // A plate's back face under the shocks of hits that do not get through: how strong it is against tearing off (spall strength), the
    // damage earlier shocks left in it, and what a stopped shell's push does to it.
    //
    //  - Spall strength (the tension that tears the back loose): fitted to flyer-plate tests of two armor steels at the same peak stress
    //    (Spall fracture of two high strength armor steels, AIP Conf. Proc. 2272, 2020): rolled homogeneous armor 3.59 GPa, high-hardness
    //    armor 4.30 GPa, about 10% stronger at almost twice the hardness. The line through them is taken at 280 BHN (rolled armor) and
    //    505 BHN (the middle of high-hardness armor's 477-534 BHN). The harder steel tears in a brittle way, cracking through its thickness,
    //    where rolled armor tears by voids growing together. A face-hardened plate's back is its own steel, so its own hardness is used.
    //  - Damage that adds up: a shock under the spall strength still opens voids and cracks at the back, so the next shock there needs
    //    less. Repeated plate impacts on medium carbon steel spalled it on the fifth hit at 42-65% of its spall threshold (Arai et al.,
    //    DYMAT 2012). Each shock at a fraction s of the spall strength left there adds (s - DamageOnset) x DamageRate to the damage D at
    //    that spot (fitted to that test: no damage below 0.4, five hits at about 0.55 to tear); the spall strength left is (1 - D) of the
    //    plate's.
    //  - A stopped shell's push (Tate): the plate stops the nose with its target resistance, the pressure of expanding a cavity in it,
    //    R = 2/3 Y (1 + ln(2 E / 3 Y)) (Y its yield strength, E its stiffness). That push spreads through the steel left ahead of the nose
    //    (the ligament) in a 45-degree cone, so the back takes R x (a / (a + l))^2 (a the shell's radius, l the ligament). Where it beats
    //    the back's spall strength, the ligament ahead of the nose tears off as a disc (a + l in radius) at the speed the reflected wave
    //    gives it, (2 p - spall strength) / (density x sound speed); otherwise the shock adds to the back's damage.
    internal static class BackFace
    {
        private const float RhaSpall = 3.59e9f, RhaBhn = 280f;
        private const float HhaSpall = 4.30e9f, HhaBhn = 505f;
        private const float LeastSpall = 1e9f;
        private const float DamageOnset = 0.4f, DamageRate = 0.6f, MostDamage = 0.95f;
        private const float TensilePerBhn = 3.45e6f, YieldShare = 0.8f, SteelStiffness = 210e9f;
        private const float SteelDensity = 7850f, SteelSoundSpeed = 5900f;
        private const int MaxPerPart = 32;

        public static float SpallStrength(float plateBhn)
        {
            float slope = (HhaSpall - RhaSpall) / (HhaBhn - RhaBhn);
            return Mathf.Max(RhaSpall + slope * (Mathf.Max(plateBhn, 50f) - RhaBhn), LeastSpall);
        }

        // ---- Damage at the back -----------------------------------------------------------------------------------------------------

        private struct Spot { public Vector3 Local; public float Radius, Damage; }

        private static readonly Dictionary<PartScript, List<Spot>> Spots = new Dictionary<PartScript, List<Spot>>();

        // The damage (0..1) at this point of the plate's back.
        public static float DamageAt(PartScript part, Vector3 worldPoint)
        {
            List<Spot> spots;
            if (part == null || !Spots.TryGetValue(part, out spots)) return 0f;
            Vector3 local = part.transform.InverseTransformPoint(worldPoint);
            float most = 0f;
            foreach (Spot s in spots)
                if ((s.Local - local).sqrMagnitude < s.Radius * s.Radius) most = Mathf.Max(most, s.Damage);
            return most;
        }

        // A shock reached the back at 'share' of the spall strength left there: what it adds to the damage over 'radius' around the point.
        // Returns the damage there now.
        public static float Shock(PartScript part, Vector3 worldPoint, float radiusM, float share)
        {
            if (part == null) return 0f;
            float before = DamageAt(part, worldPoint);
            float added = Mathf.Max(share - DamageOnset, 0f) * DamageRate;
            if (added <= 0f) return before;
            List<Spot> spots;
            if (!Spots.TryGetValue(part, out spots)) Spots[part] = spots = new List<Spot>();
            if (spots.Count >= MaxPerPart) spots.RemoveAt(0);
            float now = Mathf.Min(before + added, MostDamage);
            spots.Add(new Spot { Local = part.transform.InverseTransformPoint(worldPoint), Radius = Mathf.Max(radiusM, 0.005f), Damage = now });
            return now;
        }

        public static void Clear()
        {
            Spots.Clear();
        }

        // ---- A stopped shell -------------------------------------------------------------------------------------------------------

        public struct Stopped
        {
            public float LigamentMm;     // the steel left ahead of the nose
            public float BackPressure;   // Pa: the push that reaches the back
            public float Spall;          // Pa: the back's spall strength there (damage included)
            public bool Disc;            // the ligament tore off
            public float DiscMassKg, DiscSpeed, DiscRadiusM, DiscThicknessM;
        }

        // reach: how far into the plate the shell got, as a share of the way through (what it brought / what getting through takes).
        public static Stopped Push(float reach, float thicknessMm, float caliberMm, float plateBhn, float damage)
        {
            Stopped s = new Stopped();
            float a = 0.5f * Mathf.Max(caliberMm, 1f) / 1000f;
            float l = Mathf.Max(thicknessMm, 0f) / 1000f * (1f - Mathf.Clamp01(reach));
            float y = YieldShare * TensilePerBhn * Mathf.Max(plateBhn, 50f);
            float resistance = 2f / 3f * y * (1f + Mathf.Log(2f * SteelStiffness / (3f * y)));
            float spread = a / (a + l);
            s.LigamentMm = l * 1000f;
            s.BackPressure = resistance * spread * spread;
            s.Spall = SpallStrength(plateBhn) * (1f - Mathf.Clamp(damage, 0f, MostDamage));
            s.Disc = s.BackPressure >= s.Spall;
            if (s.Disc)
            {
                s.DiscRadiusM = a + l;
                s.DiscThicknessM = Mathf.Max(l, 0.1f * a);
                s.DiscMassKg = SteelDensity * Mathf.PI * s.DiscRadiusM * s.DiscRadiusM * s.DiscThicknessM;
                s.DiscSpeed = Mathf.Max(2f * s.BackPressure - s.Spall, 0f) / (SteelDensity * SteelSoundSpeed);
            }
            return s;
        }
    }
}
