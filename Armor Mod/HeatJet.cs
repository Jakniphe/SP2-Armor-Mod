using UnityEngine;

namespace ArmorFragments
{
    // A HEAT shell's jet. The nose fuze sets the charge off on the first thing the shell touches; the jet then goes on along the shell's
    // line, through plates and parts, until its depth is used up.
    //
    //  - Depth: the shell's JetMm (ShellDesign: the era's charge diameters x the caliber) at the standoff the era's rounds were built with,
    //    the same at any range or striking speed.
    //  - Standoff: how far ahead of the charge the jet first meets steel, in charge diameters (CD): the shell's nose (its length sets it,
    //    ReferenceStandoff at the standard length), plus any gap it then crosses. The jet's depth follows that distance:
    //      - too close, the jet has not finished forming: from ShortStandoffShare of its depth with no standoff up to all of it at
    //        FullFormCD (an estimate: rounds are built with about 1.5 CD, below the best);
    //      - beyond the era's breakup distance (ShellEras.BreakupCD) it breaks up and goes less deep, as (breakup / distance)^0.65: a TOW-2
    //        goes about 1000 mm at 6.5 CD and 500 mm at 19 CD (Wikipedia, High-explosive anti-tank warhead).
    //    So a skirt can help a short-nosed shell (it sets the charge off further out) and costs one that is already at its best.
    //  - A plate costs thickness / cos(angle)^SlopeExponent, a little more for harder steel ((BHN / 280)^0.15: a jet cares mostly for the
    //    density, which is the same for every steel). The exponent is fitted to the Panzerschreck's penetration of rolled armor at 0, 30
    //    and 60 deg (230, 160 and 95 mm, German figures): a slope costs a jet a little more than the longer path alone (1.33, not 1).
    //  - The nose fuze: it fires every time up to FuzeSureDegrees from the plate's normal; beyond, a glancing nose may skid off before it
    //    fires, more often the steeper the hit, never past FuzeNeverDegrees (an estimate). A shell whose fuze doesn't fire skids off as a
    //    dud, like a ricochet, and flies on as a harmless lump.
    //  - Behind a plate: a narrow cone of the plate's spall and the jet's remains, with the jet's leftover energy, along the jet's line.
    //    The jet is light and very fast (a few percent of the shell's mass at JetSpeed): ordinary parts it crosses slow it as they slow a
    //    shell.
    internal static class HeatJet
    {
        public const float JetMassShare = 0.02f;       // of the shell's mass
        public const float JetSpeed = 5000f;           // m/s, a jet's mean speed
        public const float JetWidthShare = 0.3f;       // the hole it leaves, as a share of the caliber
        public const float ReferenceStandoff = 1.5f;   // CD: what rounds were built with (Wikipedia, Shaped charge), at the standard length
        public const float ShortStandoffShare = 0.75f; // the depth with no standoff at all, against a fully formed jet
        public const float FullFormCD = 3f;            // CD at which the jet has fully formed
        public const float BreakupExponent = 0.65f;
        public const float SlopeExponent = 1.33f;
        public const float FuzeSureDegrees = 65f;
        public const float FuzeNeverDegrees = 80f;

        // The chance the nose fuze fires at this angle from the plate's normal.
        public static float FuzeChance(float angleDegrees)
        {
            return 1f - Mathf.Clamp01((angleDegrees - FuzeSureDegrees) / (FuzeNeverDegrees - FuzeSureDegrees));
        }

        // The nose's standoff of a shell 'lengthCalibers' long: a calibre more or less of length is a charge diameter more or less ahead
        // of the charge.
        public static float NoseStandoffCD(float lengthCalibers)
        {
            return Mathf.Max(ReferenceStandoff + (lengthCalibers - ShellDesign.DefaultLength), 0f);
        }

        // How deep a jet goes at 'standoffCD', against the depth at the reference standoff (what the era's k was fitted to).
        public static float StandoffFactor(float standoffCD, float breakupCD)
        {
            return Depth(standoffCD, breakupCD) / Depth(ReferenceStandoff, breakupCD);
        }

        private static float Depth(float standoffCD, float breakupCD)
        {
            float s = Mathf.Max(standoffCD, 0f);
            float formed = ShortStandoffShare + (1f - ShortStandoffShare) * Mathf.Clamp01(s / FullFormCD);
            float intact = s > breakupCD ? Mathf.Pow(breakupCD / s, BreakupExponent) : 1f;
            return formed * intact;
        }

        // The jet that forms where the shell touches: its charge is the nose's standoff behind that point.
        public static ShellInfo Form(ShellInfo shell, Vector3 touch)
        {
            ShellInfo jet = shell;
            jet.Mass = Mathf.Max(shell.Mass * JetMassShare, 0.000001f);
            jet.Speed = JetSpeed;
            jet.CaliberMm = shell.CaliberMm * JetWidthShare;
            jet.Explosive = false;
            jet.HasFuse = false;
            jet.FuseArmed = false;
            jet.FillerFraction = 0f;
            jet.Heat = true;
            jet.JetFormed = true;
            jet.JetOrigin = touch;
            jet.ChargeCaliberMm = shell.CaliberMm;
            return jet;
        }

        // How far the jet is from its charge, in charge diameters, when it reaches 'point'.
        public static float StandoffAt(ShellInfo jet, Vector3 point)
        {
            float dx = point.x - jet.JetOrigin.x, dy = point.y - jet.JetOrigin.y, dz = point.z - jet.JetOrigin.z;
            return jet.NoseStandoffCD + Mathf.Sqrt(dx * dx + dy * dy + dz * dz) * 1000f / Mathf.Max(jet.ChargeCaliberMm, 1f);
        }

        // The depth of jet a plate takes, mm.
        public static float PlateCostMm(ArmorTag plate, float angleDegrees)
        {
            float cos = Mathf.Max(Mathf.Cos(Mathf.Clamp(angleDegrees, 0f, 89f) * Mathf.Deg2Rad), 0.05f);
            float slant = plate.Thickness / Mathf.Pow(cos, SlopeExponent);
            return slant * Mathf.Pow(Mathf.Max(plate.HardnessBhn, 50f) / ArmorMaterial.ReferenceBhn, 0.15f);
        }
    }
}
