using UnityEngine;

namespace ArmorFragments
{
    // What a shell's charge going off on or near a plate does to the plate itself (its casing fragments are separate: DetonationCloud).
    // Each plate the blast reaches is judged on its own (FragmentSpawner.BlastPlates), so a burst in a corner can scab two plates. The charge
    // is the filler's mass in TNT (its strength against TNT); r0 is the radius of a ball of that much TNT.
    //
    // A plate the charge goes off against (contact): the detonation's shock runs into the steel.
    //  - Breach: the US Army's steel-cutting rule (FM 5-250, FM 3-34.214): a contact charge cuts steel with P = 3/8 x A (lb of TNT, A the
    //    cut's cross-section in square inches). A hole the shell's width D through a plate T thick is a cut pi D T around, so the charge
    //    breaches up to T = P / (3/8 x pi x D); a stronger plate than the structural steel the rule is for needs more in proportion to its
    //    tensile strength (3.45 MPa x its Brinell hardness). The hole's metal is blown in by the gas behind it, at the speed Gurney's
    //    open-faced sandwich gives for it driven by the part of the charge within one shell width of the plate:
    //        v = sqrt(2E) x [((1 + 2M/C)^3 + 1) / (6 (1 + M/C)) + M/C]^(-1/2),   sqrt(2E) = 2.44 km/s for TNT.
    //  - Scab and bulge (Rinehart): the shock enters at P0 = the detonation's pressure in steel (30 GPa for TNT) x the coupling, and fades
    //    through the plate as exp(-depth / lambda), lambda = ShockLength x r0. The back tears off where it still arrives above the steel's
    //    spall strength (BackFace.SpallStrength, less any damage earlier shocks left there) and bulges where it arrives above its yield (0.8 of its tensile
    //    strength). The scab (a disc half again the shell's width; as thick as the layers that come off, below) flies off with the momentum trapped in it
    //    when the reflected wave tears it loose (Rinehart, for a pulse that falls off behind its front): (2 P_back - spall strength) /
    //    (density x sound speed).
    //    A shock that falls short of tearing it adds to the damage at the back (BackFace.Shock: BackShare is how close it came).
    //    ShockLength is fitted to HESH (about 2 kg of explosive squashed onto the plate, coupling 1, scabs about 125 mm); a shell bursting
    //    nose-on couples less (HeCoupling: a 75 mm HE shell, about 0.7 kg of filler, scabs about 35 mm; 6 kg about 72).
    //  - HESH (squash head): its explosive lies flat on the plate when it goes off, so it couples fully (1), and its pat (PatCalibers of
    //    the shell's width across) tears out a scab as wide as itself. On a slope the nose slides along the face while it crumples: by
    //    the time it has crushed its own nose length (CrushCalibers) it has slid that x tan(angle). The pat holds while that slide is
    //    under the pat's radius (below atan(2), 63 deg) and is gone once it is past its whole width (atan(4), 76 deg); between, it may
    //    or may not (SquashChance). A HESH that skids off still goes off at the plate, as plain HE.
    //
    // A plate at a distance: the blast's impulse pushes it. The specific impulse is the charge's momentum (its mass at its Gurney speed)
    // spread over the sphere out to the plate, i = W sqrt(2E) / (4 pi R^2), and the plate's deflection follows Nurick & Martin's fit for
    // blast-loaded plates, deflection / T = 0.425 phi, phi = i a / (T^2 sqrt(density x yield)) (a: the loaded radius, R + r0). Past
    // TearRatio thicknesses of deflection the plate tears open (Nurick's tearing threshold) and the torn metal goes in at i / (density T).
    internal static class ContactBlast
    {
        public enum Outcome { None, Surface, Bulge, Scab, Breach }

        public struct Result
        {
            public Outcome Kind;
            public bool Contact;
            public float ChargeKg;
            public float BreachMm, ScabMm, BulgeMm;   // contact: the thickest plate it does each to
            public float ImpulseKPaS;                 // at a distance: the blast's push
            public float DeflectionMm;                // at a distance: how far it bends the plate
            public float DishRadiusM;                 // at a distance: the radius it is bent over (the loaded radius)
            public float MarkMm;                      // the mark's width
            public float PieceMassKg;                 // the metal thrown in, all together
            public int Pieces;
            public float PieceSpeed;                  // m/s
            public float Severity;                    // 0..1 within its kind (for the marks)
            public float BackShare;                   // contact: the shock at the back / the spall strength there
            public int ScabLayers;                    // scabbed: how many layers came off
            public float ScabDepthMm;                 // scabbed: how deep they reach into the plate from its back (all of it: blown through)
        }

        private const float LbPerKg = 2.20462f;
        private const float MmPerInch = 25.4f;
        private const float CuttingFactor = 0.375f;        // FM 5-250: lb of TNT per square inch of steel cut
        private const float CuttingSteelTensile = 450e6f;  // Pa: the structural steel the rule is written for
        private const float TensilePerBhn = 3.45e6f;
        private const float YieldShare = 0.8f;
        private const float DetonationPressure = 30e9f;    // Pa: TNT's detonation shock entering steel
        private const float ShockLength = 0.881f;          // the shock's fading length, in charge radii (fitted to HESH)
        private const float HeCoupling = 0.28f;            // a shell bursting nose-on, against HESH's 1
        private const float TearRatio = 7f;                // deflection / thickness at which a blast-loaded plate tears
        private const float ScabWidth = 1.5f;
        private const float TntDensity = 1600f, SteelDensity = 7850f, SteelSoundSpeed = 5900f;
        private const float GurneyTnt = 2440f;             // m/s
        public const float ReachRadii = 6f;                // the search reaches this many charge radii from the burst
        private const float ContactRadii = 0.25f;          // closer than this many charge radii: in contact
        private const int BreachPieces = 12, ScabPieces = 8, TearPieces = 8;
        public const float PatCalibers = 2f;               // HESH: the squashed pat's width
        private const float CrushCalibers = 0.5f;          // HESH: the nose it crushes while the pat forms

        // HESH: the chance its pat forms on a plate struck at this angle (from the normal), from how far the nose slides while it crushes.
        public static float SquashChance(float angleDegrees)
        {
            float slide = CrushCalibers * Mathf.Tan(Mathf.Clamp(angleDegrees, 0f, 89.9f) * Mathf.Deg2Rad);   // calibers
            float t = Mathf.Clamp01((slide - 0.5f * PatCalibers) / (0.5f * PatCalibers));
            return 1f - t * t * (3f - 2f * t);
        }

        public static float ChargeRadius(float chargeKg)
        {
            return Mathf.Pow(3f * Mathf.Max(chargeKg, 0f) / (4f * Mathf.PI * TntDensity), 1f / 3f);
        }

        // chargeKg: TNT. caliberMm / lengthMm: the shell's. distanceM: from the burst to the plate's surface. squashed: a HESH pat on it.
        public static Result Judge(float chargeKg, float caliberMm, float lengthMm, float distanceM, float thicknessMm, float plateBhn,
                                   bool squashed = false, float backDamage = 0f)
        {
            Result r = new Result();
            if (chargeKg <= 0f || thicknessMm <= 0f) return r;
            float r0 = Mathf.Max(ChargeRadius(chargeKg), 0.001f);
            float tensile = TensilePerBhn * Mathf.Max(plateBhn, 50f);
            float yield = YieldShare * tensile;
            float t = thicknessMm / 1000f;
            r.ChargeKg = chargeKg;
            r.Contact = distanceM <= ContactRadii * r0;
            return r.Contact ? Contact(r, chargeKg, r0, caliberMm, lengthMm, thicknessMm, t, tensile, yield, plateBhn, squashed, backDamage)
                             : Standoff(r, chargeKg, r0, distanceM, thicknessMm, t, yield);
        }

        private static Result Contact(Result r, float chargeKg, float r0, float caliberMm, float lengthMm, float thicknessMm, float t,
                                      float tensile, float yield, float plateBhn, bool squashed,
                                      float backDamage)
        {
            float d = caliberMm / 1000f;
            r.BreachMm = chargeKg * LbPerKg / (CuttingFactor * Mathf.PI * caliberMm / MmPerInch) * MmPerInch * CuttingSteelTensile / tensile;

            float lambda = ShockLength * r0;
            float p0 = DetonationPressure * (squashed ? 1f : HeCoupling);
            float spall = BackFace.SpallStrength(plateBhn) * (1f - Mathf.Clamp01(backDamage));
            r.ScabMm = p0 > spall ? lambda * Mathf.Log(p0 / spall) * 1000f : 0f;
            r.BulgeMm = p0 > yield ? lambda * Mathf.Log(p0 / yield) * 1000f : 0f;
            r.MarkMm = squashed ? caliberMm * PatCalibers : caliberMm;
            r.BackShare = p0 * Mathf.Exp(-t / lambda) / spall;

            if (thicknessMm <= r.BreachMm)
            {
                r.Kind = Outcome.Breach;
                r.Severity = 1f - thicknessMm / Mathf.Max(r.BreachMm, 0.001f);
                r.MarkMm = caliberMm * (1f + 0.5f * r.Severity);
                r.PieceMassKg = SteelDensity * Mathf.PI * 0.25f * d * d * t;
                r.Pieces = BreachPieces;
                float driving = squashed ? chargeKg : chargeKg * Mathf.Min(1f, caliberMm / Mathf.Max(lengthMm, caliberMm));   // a pat lies all on it
                r.PieceSpeed = Gurney(driving, r.PieceMassKg);
            }
            else if (thicknessMm <= r.ScabMm)
            {
                // Multiple scabbing (Rinehart, a triangular pulse as long as the shock's fading length): each layer comes off where the
                // reflected tension first beats the spall strength, (spall strength / P_back) x lambda / 2 thick, and the next one forms
                // while what is left still beats it: n = floor(P_back / spall strength) layers, n x that deep. Torn off to its front
                // face, the plate is blown through.
                float w = squashed ? PatCalibers * d : ScabWidth * d;
                r.ScabLayers = Mathf.Max(Mathf.FloorToInt(r.BackShare), 1);
                float depth = r.ScabLayers / Mathf.Max(r.BackShare, 1f) * 0.5f * lambda;
                r.Pieces = ScabPieces;
                r.PieceSpeed = Mathf.Max(2f * r.BackShare * spall - spall, 0f) / (SteelDensity * SteelSoundSpeed);
                if (depth >= t)
                {
                    r.Kind = Outcome.Breach;
                    r.Severity = 1f;
                    r.MarkMm = w * 1000f;
                    r.ScabDepthMm = thicknessMm;
                    r.PieceMassKg = SteelDensity * Mathf.PI * 0.25f * w * w * t;
                }
                else
                {
                    r.Kind = Outcome.Scab;
                    r.Severity = 1f - (thicknessMm - r.BreachMm) / Mathf.Max(r.ScabMm - r.BreachMm, 0.001f);
                    r.ScabDepthMm = depth * 1000f;
                    r.PieceMassKg = SteelDensity * Mathf.PI * 0.25f * w * w * depth;
                }
            }
            else if (thicknessMm <= r.BulgeMm)
            {
                r.Kind = Outcome.Bulge;
                r.Severity = 1f - (thicknessMm - r.ScabMm) / Mathf.Max(r.BulgeMm - r.ScabMm, 0.001f);
            }
            else
            {
                r.Kind = Outcome.Surface;
                r.Severity = Mathf.Clamp01(r.BulgeMm / thicknessMm);
            }
            return r;
        }

        // The blast's specific impulse (Pa s) at a distance: its momentum spread over the sphere out to there (no closer than the charge's radius).
        public static float Impulse(float chargeKg, float distanceM)
        {
            float rr = Mathf.Max(distanceM, ChargeRadius(chargeKg), 0.001f);
            return Mathf.Max(chargeKg, 0f) * GurneyTnt / (4f * Mathf.PI * rr * rr);
        }

        // The shock (kPa over the air's pressure) a surface moving at 'speed' drives into still air: the piston-driven shock of gas dynamics,
        // p = rho0 v (k v + sqrt((k v)^2 + c0^2)), k = (gamma + 1) / 4 (the acoustic rho0 c0 v when slow).
        public static float PistonKPa(float speed)
        {
            const float AirDensity = 1.225f, AirSound = 343f, K = (1.4f + 1f) / 4f;
            float v = Mathf.Max(speed, 0f);
            return AirDensity * v * (K * v + Mathf.Sqrt(K * v * K * v + AirSound * AirSound)) / 1000f;
        }

        private static Result Standoff(Result r, float chargeKg, float r0, float distanceM, float thicknessMm, float t, float yield)
        {
            float impulse = Impulse(chargeKg, distanceM);   // Pa s
            float loaded = distanceM + r0;
            float phi = impulse * loaded / (t * t * Mathf.Sqrt(SteelDensity * yield));
            float bend = 0.425f * phi;                                            // deflection / thickness
            r.ImpulseKPaS = impulse / 1000f;
            r.DeflectionMm = bend * thicknessMm;
            r.DishRadiusM = loaded;
            r.MarkMm = 2f * loaded * 1000f;

            if (bend >= TearRatio)
            {
                r.Kind = Outcome.Breach;
                r.Severity = Mathf.Clamp01(bend / (2f * TearRatio));
                r.MarkMm = 2f * r0 * 1000f;   // it tears where the push is greatest
                r.PieceMassKg = SteelDensity * Mathf.PI * r0 * r0 * t * 0.5f;   // the torn-out half of the middle (the petals stay on)
                r.Pieces = TearPieces;
                r.PieceSpeed = impulse / (SteelDensity * t);
            }
            else if (bend >= 1f)
            {
                r.Kind = Outcome.Bulge;
                r.Severity = Mathf.Clamp01(bend / TearRatio);
            }
            else if (bend >= 0.1f)
            {
                r.Kind = Outcome.Surface;
                r.Severity = Mathf.Clamp01(bend);
            }
            return r;
        }

        // Gurney's open-faced sandwich: a plate of mass M driven by a charge C lying on it.
        public static float Gurney(float chargeKg, float metalKg)
        {
            if (chargeKg <= 0f || metalKg <= 0f) return 0f;
            float mc = metalKg / chargeKg;
            float a = 1f + 2f * mc;
            return GurneyTnt / Mathf.Sqrt((a * a * a + 1f) / (6f * (1f + mc)) + mc);
        }

        public static string Name(Outcome kind, bool contact)
        {
            switch (kind)
            {
                case Outcome.Breach: return contact ? "blown through" : "torn open";
                case Outcome.Scab: return "scabbed (metal torn off the back)";
                case Outcome.Bulge: return contact ? "bulged at the back" : "dished in";
                case Outcome.Surface: return "scorched and dished";
                default: return "untouched";
            }
        }

        public static string Describe(Result r)
        {
            if (r.Contact)
                return r.ChargeKg.ToString("F2") + " kg of TNT against it (breaches up to " + r.BreachMm.ToString("F0") + " mm, scabs " +
                       r.ScabMm.ToString("F0") + ", bulges " + r.BulgeMm.ToString("F0") + ")";
            return "impulse " + r.ImpulseKPaS.ToString("F1") + " kPa s, bends it " + r.DeflectionMm.ToString("F0") + " mm";
        }
    }
}
