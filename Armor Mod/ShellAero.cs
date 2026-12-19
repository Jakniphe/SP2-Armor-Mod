using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using UnityEngine;

namespace ArmorFragments
{
    // How the air slows a shell in flight. The one place that says so: the shell in the game (ShellDragPatch), the automatic aim and the
    // ranging gunsight (AutoAim) all fly a shell with Slow().
    //
    //     drag force   = 1/2 x air density x speed^2 x Cd x frontal area
    //     deceleration = drag force / mass
    //
    //  - Frontal area: a circle of the shell's diameter. A wider shell meets more air.
    //  - Mass: a heavier shell of the same width carries more momentum through the same air, so it keeps its speed better.
    //  - Cd (drag coefficient): from the shell's shape and its speed against the speed of sound (Mach number). Every shape has the same kind
    //    of curve: low and flat below the speed of sound, a sharp rise through it (the shock wave forms), then a slow fall at higher speeds.
    //    A windshielded shell follows the long pointed curve (G7), a bare nose the flat-base curve (G1), a blunter nose more (its form
    //    factor); a sphere has a curve of its own.
    //  - Air density falls with height above sea level.
    //
    // A shell is described by ShellAero, so anything that later changes what a shell is (its length, caps, a windshield, a sabot core, fins)
    // only has to fill in these numbers: diameter, mass, nose shape, sphere or not, and an extra form factor.
    internal struct ShellAero
    {
        public float DiameterM;     // frontal width, meters
        public float MassKg;        // real kilograms
        public ShellProfile Nose;   // the nose shape (the same profile the impact simulation uses)
        public bool Sphere;         // a round ball (the game's Sphere projectile style)
        public bool Windshield;     // a thin streamlined windshield over the nose: its shape replaces the nose's
        public float ExtraForm;     // multiplies the drag on top of the nose's own (1 = none); for sabots, fins and the like later

        // Which standard curve a shell follows, from its shape: a bare nose (a short ogive on a flat base) the G1 curve, a windshield (a long
        // pointed ogive) the G7 curve. Gun shells drag 1.27 x either (driving bands, a little yaw, a rougher finish): the recorded fall of
        // penetration with range of full-caliber shot from 20 to 122 mm asks for the same factor on both curves.
        private const float GunShellDrag = 1.27f;
        // The bluntness of the reference bare nose (ShellProfile.Ogive): a blunter bare nose (a bare AP cap, a flat HE nose) adds drag.
        private const float ReferenceBluntness = 0.235f;

        public bool IsValid
        {
            get { return DiameterM > 0f && MassKg > 0f; }
        }

        public float AreaM2
        {
            get { return Mathf.PI * 0.25f * DiameterM * DiameterM; }
        }

        // How much more drag than its standard curve this shell has: the gun-shell factor, times (a bare nose) its nose's bluntness against
        // the reference ogive, up to about 2.4x for a nearly flat face.
        public float FormFactor
        {
            get
            {
                if (Sphere) return 1f;   // a sphere has its own curve
                float form = GunShellDrag;
                if (!Windshield)
                {
                    float blunt = Nose.IsSet ? Nose.Bluntness : ReferenceBluntness;
                    form *= 1f + 2.1f * Mathf.Max(blunt - ReferenceBluntness, 0f);
                }
                return form * Mathf.Max(ExtraForm, 0.01f);
            }
        }

        // Drag coefficient at this Mach number.
        public float Cd(float mach)
        {
            if (Sphere) return Aero.SphereCd(mach);
            return (Windshield ? Aero.PointedCd(mach) : Aero.FlatBaseCd(mach)) * FormFactor;
        }

        // The shell's velocity after 'seconds' of air at 'altitude' meters above sea level (gravity is the caller's). Drag that grows with the
        // square of the speed, solved exactly over the step (v / (1 + k v t)), so long steps stay stable.
        public Vector3 Slow(Vector3 velocity, float seconds, float altitude)
        {
            if (!IsValid || seconds <= 0f) return velocity;
            float speed = velocity.magnitude;
            if (speed < 0.01f) return velocity;

            float density = Aero.AirDensity(altitude);
            float k = 0.5f * density * Cd(speed / Aero.SpeedOfSound) * AreaM2 / MassKg;
            float after = speed / (1f + k * speed * seconds);
            return velocity * (after / speed);
        }

        // The shell a cannon fires: its shell design's caliber, mass, nose and style.
        public static ShellAero FromCannon(CannonData data, CannonTag tag)
        {
            if (data == null) return default(ShellAero);
            ShellDesign design = ShellDesign.Of(data, tag);
            return new ShellAero
            {
                DiameterM = (design.Sabot ? design.CoreCaliberMm : design.CaliberMm) / 1000f,   // a sabot round: the penetrator alone
                MassKg = design.FlightMassKg,
                Nose = design.Nose,
                Sphere = design.Sphere,
                Windshield = design.Modded && design.Streamlined,
                ExtraForm = design.Sabot ? (design.Fins ? ShellDesign.ApfsdsForm : ShellDesign.ApdsForm)
                          : design.SubCaliber ? (design.Windshield ? ShellDesign.HvapForm : ShellDesign.ApcrForm) : 1f,
            };
        }

        public string Describe()
        {
            return (DiameterM * 1000f).ToString("F0") + " mm, " + MassKg.ToString("F2") + " kg, " +
                   (Sphere ? "sphere" : "form " + FormFactor.ToString("F2")) +
                   ", Cd " + Cd(2f).ToString("F2") + " at Mach 2, " + (AreaM2 / MassKg * 10000f).ToString("F1") + " cm2/kg";
        }
    }

    internal static class Aero
    {
        public const float SpeedOfSound = 340.3f;     // m/s, sea level
        private const float SeaLevelDensity = 1.225f; // kg/m3
        private const float ScaleHeight = 8500f;      // m: the density falls by e over this height

        public static float AirDensity(float altitude)
        {
            return SeaLevelDensity * Mathf.Exp(-Mathf.Max(altitude, 0f) / ScaleHeight);
        }

        // The reference curve: a long, pointed projectile (the shape of the standard G7 curve, values rounded).
        private static readonly float[] PointedMach = { 0f, 0.7f, 0.85f, 0.9f, 0.95f, 1.0f, 1.05f, 1.1f, 1.2f, 1.5f, 2.0f, 2.5f, 3.0f, 4.0f, 5.0f };
        private static readonly float[] PointedCdValues = { 0.120f, 0.119f, 0.122f, 0.129f, 0.160f, 0.380f, 0.404f, 0.401f, 0.388f, 0.340f, 0.295f, 0.263f, 0.240f, 0.208f, 0.190f };

        // A sphere.
        private static readonly float[] SphereMach = { 0f, 0.6f, 0.8f, 0.9f, 1.0f, 1.2f, 1.5f, 2.0f, 3.0f, 5.0f };
        private static readonly float[] SphereCdValues = { 0.47f, 0.48f, 0.55f, 0.62f, 0.80f, 0.95f, 0.97f, 0.95f, 0.92f, 0.92f };

        // A short ogive on a flat base (the standard G1 curve).
        private static readonly float[] FlatBaseMach = { 0f, 0.5f, 0.6f, 0.7f, 0.8f, 0.85f, 0.9f, 0.95f, 1.0f, 1.05f, 1.1f, 1.2f, 1.3f, 1.4f, 1.5f, 1.6f, 1.8f, 2.0f, 2.2f, 2.5f, 3.0f, 3.5f, 4.0f, 5.0f };
        private static readonly float[] FlatBaseCdValues = { 0.2629f, 0.2032f, 0.2034f, 0.2165f, 0.2546f, 0.2901f, 0.3415f, 0.4084f, 0.4805f, 0.5427f, 0.5883f, 0.6268f, 0.6388f, 0.6343f, 0.6189f, 0.5997f, 0.5615f, 0.5277f, 0.4990f, 0.4646f, 0.4223f, 0.3918f, 0.3690f, 0.3330f };

        public static float PointedCd(float mach)
        {
            return Lookup(PointedMach, PointedCdValues, mach);
        }

        public static float FlatBaseCd(float mach)
        {
            return Lookup(FlatBaseMach, FlatBaseCdValues, mach);
        }

        public static float SphereCd(float mach)
        {
            return Lookup(SphereMach, SphereCdValues, mach);
        }

        private static float Lookup(float[] xs, float[] ys, float x)
        {
            if (x <= xs[0]) return ys[0];
            for (int i = 1; i < xs.Length; i++)
            {
                if (x <= xs[i]) return Mathf.Lerp(ys[i - 1], ys[i], (x - xs[i - 1]) / (xs[i] - xs[i - 1]));
            }
            return ys[ys.Length - 1];
        }

        // Height above sea level of a point (the game moves its origin, so sea level is not at y = 0).
        public static float AltitudeOf(Vector3 position)
        {
            float sea = 0f;
            try
            {
                if (GameWorld.Instance != null) sea = GameWorld.Instance.FloatingOriginSeaLevel.GetValueOrDefault();
            }
            catch (System.Exception) { }
            return position.y - sea;
        }

        // Does the mod fly this cannon's shells? Every cannon of the mod's (a [CAN] tag); air drag is part of the physics, not an option.
        public static bool Applies(CannonTag tag)
        {
            return tag != null;
        }
    }
}
