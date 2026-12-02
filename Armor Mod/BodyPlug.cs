using UnityEngine;

namespace ArmorFragments
{
    // A sub-caliber round still in its body meets a plate as one full-caliber slug: the light body crushes against the face and, on a plate
    // thin enough, the whole round punches out a plug of the plate its own width, carrying the core through with it.
    //
    //  - The body's push. A deforming slug presses on the face with its stagnation pressure (Tate / Alekseevskii, the rod's side of the
    //    interface): p = 1/2 x body density x v^2 + the body's flow stress.
    //  - Can it shear the plate? The round's footprint on a plate hit at angle a is an ellipse D wide and D / cos(a) long; a plug of that
    //    shape and the plate's thickness T breaks out when the push over the round's area beats the plate's shear strength around the
    //    ellipse's rim (its perimeter C, Ramanujan's formula): p x pi D^2 / 4 >= tau x C x T. Shear strength: tau = 0.55 x the steel's
    //    tensile strength, which is 3.45 MPa x its Brinell hardness (the usual Brinell relation).
    //  - Has it the energy? Recht & Ipson's plugging model (1963): the round (m) and the plug (mp, the ellipse's area x T of steel) move off
    //    together, and the energy that inelastic meeting takes, 1/2 m v^2 x mp / (m + mp), must pay the work of shearing the plug out,
    //    W = 1/2 x tau x C x T^2. So its limit speed is v_bl^2 = 2 W (m + mp) / (m mp). What it leaves with follows the same residual
    //    law as every shell (EnergyModel.ResidualShare, Lambert): v_r = a (v^p - v_bl^p)^(1/p), a = m / (m + mp / 3).
    //  Both hold only while the plate is thinner than the round is wide (plugging is how thin plates fail); a thicker plate meets the core.
    //  The plug flies on ahead of the round (FragmentSpawner). Full-caliber steel shells don't use this: a pointed or capped nose mostly
    //  pushes a thin plate aside and petals it, which the slope rule and its overmatch cover.
    internal static class BodyPlug
    {
        public const float BodyFlowStress = 0.4e9f;     // Pa: the light alloy body (aluminium alloys flow from about 0.3 to 0.5 GPa)
        private const float ShearShare = 0.55f;          // tau / tensile strength
        private const float TensilePerBhn = 3.45e6f;     // Pa per Brinell number
        private const float PlateDensity = 7850f;

        public struct Result
        {
            public bool Plugged;
            public float Pressure;       // Pa: the body's push
            public float MostMm;         // the thickest plate (its own thickness) its push can shear at this angle
            public float LimitSpeed;     // m/s: Recht-Ipson's limit for this plate
            public float ResidualSpeed;  // m/s: what the round leaves with (and the plug ahead of it)
            public float PlugMassKg;     // the plug of plate it pushes out
            public float PlugAreaCm2;
        }

        public static Result Check(float massKg, float speed, float caliberMm, float thicknessMm, float angleDegrees, float plateBhn,
                                  float bodyDensity)
        {
            Result r = new Result();
            float d = Mathf.Max(caliberMm, 1f) / 1000f, t = Mathf.Max(thicknessMm, 0.1f) / 1000f, v = Mathf.Max(speed, 0f);
            float cos = Mathf.Max(Mathf.Cos(Mathf.Clamp(angleDegrees, 0f, 85f) * Mathf.Deg2Rad), 0.087f);
            float a = 0.5f * d, b = 0.5f * d / cos;   // the footprint's half-axes
            float rim = Mathf.PI * (3f * (a + b) - Mathf.Sqrt((3f * a + b) * (a + 3f * b)));
            float tau = ShearShare * TensilePerBhn * Mathf.Max(plateBhn, 50f);
            r.Pressure = 0.5f * bodyDensity * v * v + BodyFlowStress;
            r.MostMm = Mathf.Min(r.Pressure * Mathf.PI * 0.25f * d * d / (tau * rim), d) * 1000f;

            float plug = PlateDensity * Mathf.PI * a * b * t;
            r.PlugMassKg = plug;
            r.PlugAreaCm2 = Mathf.PI * a * b * 10000f;
            float work = 0.5f * tau * rim * t * t;
            float m = Mathf.Max(massKg, 0.001f);
            float limit2 = 2f * work * (m + plug) / (m * plug);
            r.LimitSpeed = Mathf.Sqrt(limit2);
            r.Plugged = thicknessMm <= r.MostMm && v * v > limit2;
            float energy = 0.5f * m * v * v;
            r.ResidualSpeed = r.Plugged
                ? v * Mathf.Sqrt(EnergyModel.ResidualShare(energy, energy * limit2 / Mathf.Max(v * v, 1e-6f), m, caliberMm, thicknessMm, angleDegrees))
                : 0f;
            return r;
        }
    }
}
