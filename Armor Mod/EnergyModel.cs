using UnityEngine;

namespace ArmorFragments
{
    // What a shell is, as far as the energy model cares. Units: mass in the game's own units
    // (a Rigidbody mass), speed in m/s, caliber in mm.
    internal struct ShellInfo
    {
        public float Mass;
        public float Speed;
        public float CaliberMm;
        public float Hardness;   // percent, 100 = a hardened AP nose (ArmorMaterial.ShellPercent)

        // Its steel and nose, for the shatter roll and how it bites into slopes (ShellDesign.Configure; a shell nothing says about is a
        // hardened AP shell of good quality, with no caps).
        public float HardnessBhn;
        public float Quality;
        public bool ApCap;
        public bool BluntNose;

        public float Bhn
        {
            get { return HardnessBhn > 0f ? HardnessBhn : Hardness / 100f * ArmorMaterial.ReferenceShellBhn; }
        }

        public float QualityPercent
        {
            get { return Quality > 0f ? Quality : ArmorMaterial.DefaultShellQuality; }
        }

        // Explosive ammunition (the game's 'Explosive' projectile type) breaks up on the plate, as it
        // always has. Anything else is armor-piercing: it goes through the plate and flies on.
        public bool Explosive;

        // Explosive ammunition: a delay fuze (APHE) is started by armor at least FuseSensitivityMm thick along the shell's path; from
        // then on the shell flies FuseDelay seconds (FuseLeft meters, at the speed it had when the fuze started) before it bursts.
        // Without one (an instant nose fuze, HE) the shell bursts at the first touch. The filler is its share of the shell's mass.
        public bool HasFuse;
        public float FuseDelay;          // seconds
        public float FuseSensitivityMm;
        public bool FuseArmed;           // the delay has started
        public float FuseLeft;           // meters of flight left before it bursts (only once armed)

        // Starts the delay fuze (when armor of 'thicknessMm' along the path is hit at the shell's current speed). True if it started now.
        public bool TryArmFuse(float thicknessMm)
        {
            if (!HasFuse || FuseArmed || thicknessMm < FuseSensitivityMm) return false;
            FuseArmed = true;
            FuseLeft = Speed * FuseDelay;
            return true;
        }

        // The delay fuze is running (armed): it may burst on the way.
        public bool FuseRunning
        {
            get { return HasFuse && FuseArmed; }
        }
        public float FillerFraction;  // 0..1
        public float FillerStrength;  // the filler against TNT (0 = TNT)
        public float Brittleness;     // 0..1: how easily the casing breaks into small fragments

        // HEAT: a shaped charge. Its nose fuze sets it off on the first thing it touches, and its jet goes JetMm into steel (HeatJet).
        public bool Heat;
        public float JetMm;
        public bool JetFormed;           // this is the jet (the charge has gone off), not the shell
        public Vector3 JetOrigin;        // where it formed
        public float ChargeCaliberMm;    // the charge's diameter (for the standoff)
        public float NoseStandoffCD;     // how far ahead of the charge its nose touches, in charge diameters
        public float BreakupCD;          // how far its jet flies before it breaks up, in charge diameters (the era's)

        public AmmoKind Kind
        {
            get { return !Explosive ? AmmoKind.AP : (HasFuse ? AmmoKind.APHE : AmmoKind.HE); }
        }

        // The shape of its nose. A projectile that brings a shape of its own (a custom or procedural projectile) sets Custom; the others
        // have the shape of their kind of ammunition.
        public ShellProfile Custom;
        public ShellProfile Profile
        {
            get { return Custom.IsSet ? Custom : Ammunition.ProfileOf(Kind); }
        }

        // Kinetic energy: 1/2 m v^2.
        public float Energy
        {
            get { return 0.5f * Mass * Speed * Speed; }
        }

        // Cross-section of the shell in cm^2 (a circle of the caliber's diameter).
        public float AreaCm2
        {
            get
            {
                float radiusCm = CaliberMm * 0.1f * 0.5f;
                return Mathf.PI * radiusCm * radiusCm;
            }
        }
    }

    internal static class EnergyModel
    {
        // Fixed parts of the ricochet model (the player-facing knobs are in the settings).
        private const float ReferenceSpeed = 800f;     // m/s at which the speed term is zero
        private const float HardnessStepDegrees = 12f; // critical angle drops by this per doubling of armor/shell hardness
        private const float SpeedStepDegrees = 5f;     // critical angle rises by this per doubling of speed
        private const float OvermatchLimit = 3f;       // caliber / thickness at which the slant no longer adds to the plate's resistance
        // A flying piece is considered stopped when its energy falls below this fraction of what it started with.
        public const float StopFraction = 0.005f;

        // Mass (kg) of a shell of this caliber, worked out the way the game does it for a real cannon:
        // the standard projectile is a cylinder of radius r (half the caliber) and length r, made of lead
        // (11342 kg/m3). The game then stores it at 1/100, which the rest of the mod undoes.
        public static float ShellMassForCaliber(float caliberMm)
        {
            float radius = Mathf.Max(caliberMm, 0f) * 0.0005f;   // mm -> m, halved
            return Mathf.PI * radius * radius * radius * 11342f;
        }

        private const float JitterMaxDegrees = 10f;    // size of the random shift at 100% randomness

        // ---- Penetration: de Marre ----------------------------------------------------------------------------------------
        //
        // How thick a plate of rolled armor a shell gets through, square to the plate (the de Marre formula, as used for full-caliber
        // armor-piercing shells since the 1890s):
        //     T^0.7 x D^b = v x sqrt(m) / K          (T and D in decimeters, m in kg, v in m/s)
        // K (the armor's resistance) and b (how much a wider shell is held back) are fitted, together with the drag (ShellAero), the filler
        // and cap factors and the slope effect below, to the recorded penetration of rolled armor by full-caliber AP, APBC and APCBC shot from
        // 20 to 90 mm (KwK 30, 38, 39, 40 and 43, M51, M61, M77, M82, T33; Higgins, Bird & Livingston, Hunnicutt) from 100 to 2000 m, and to
        // Bird & Livingston's slope multipliers: b = 0.61, K = 1793, about 6% rms off the records and 3% off the slope multipliers.
        // (Records from Soviet acceptance tests read lower: their plates resist as hard steel of about 350 to 530 BHN would.)
        public const float DeMarreK = 1793f;
        private const float DeMarreThickness = 0.7f;
        private const float DeMarreCaliber = 0.61f;

        // ---- Slope effect ----
        //
        // How many times its own thickness a slanted plate resists, against the same plate square to the shell. From de Marre itself: a hit
        // at angle a crosses T / cos a of steel and punches a hole stretched to D / cos a along the slope, so the energy it takes,
        // ~ T^1.4 x D^(2b), is that of a square plate of T x cos(a) ^ -(1 + b / 1.4).
        // The shell also turns as it bites: a bare nose turns toward a plate thinner than it is wide (it digs in) and away from a thicker
        // one (it skids), by TurnDegrees x (1 - T/D) at 60 degrees, less on gentler slopes; an AP cap holds it to its path. Fitted with
        // the constants above: Bird & Livingston's multipliers 2.21 (uncapped, 55 degrees, T/D 1.08; here 2.25), 4.0 (uncapped, 68, 1.0;
        // 4.09), 2.51 (uncapped, 60, 0.6; 2.50), 2.71 (capped, 60, 0.6; 2.70), 1.29 (30, 1.33; 1.23 to 1.25).
        public static readonly float SlopeExponent = 1f + DeMarreCaliber / (2f * DeMarreThickness);
        private const float TurnDegrees = 4.7f;

        public static float SlopeMultiplier(float angleDegrees, float thicknessToCaliber, bool apCap)
        {
            float angle = Mathf.Clamp(angleDegrees, 0f, 89f);
            if (!apCap)
            {
                float turn = TurnDegrees * (1f - Mathf.Clamp(thicknessToCaliber, 0.3f, 1.6f)) * Mathf.Sin(angle * Mathf.Deg2Rad) / Mathf.Sin(60f * Mathf.Deg2Rad);
                angle = Mathf.Clamp(angle - turn, 0f, 89f);
            }
            float cosine = Mathf.Max(Mathf.Cos(angle * Mathf.Deg2Rad), 0.1f);
            return Mathf.Pow(cosine, -SlopeExponent);
        }

        // The plate's resisting thickness (mm) for a hit at this angle.
        public static float SlopedThicknessMm(float thicknessMm, float angleDegrees, float caliberMm, bool apCap)
        {
            return thicknessMm * SlopeMultiplier(angleDegrees, thicknessMm / Mathf.Max(caliberMm, 1f), apCap);
        }

        public static float DeMarrePenetrationMm(float massKg, float speed, float caliberMm)
        {
            float caliberDm = Mathf.Max(caliberMm, 1f) / 100f;
            float x = Mathf.Max(speed, 0f) * Mathf.Sqrt(Mathf.Max(massKg, 0f)) / DeMarreK / Mathf.Pow(caliberDm, DeMarreCaliber);
            return 100f * Mathf.Pow(Mathf.Max(x, 0f), 1f / DeMarreThickness);
        }

        // An explosive cavity weakens the shell's body: it gets through less than solid shot of the same mass and speed, about 9% less per
        // 1% of its mass in filler (fitted with the constants above).
        private const float FillerLoss = 9.1f;

        public static float FillerPenetrationFactor(float fillerFraction)
        {
            return Mathf.Exp(-FillerLoss * Mathf.Clamp01(fillerFraction));
        }

        // An AP cap is mass that does not go through the plate with the shell: square to the plate a capped shell gets through 4% less than
        // solid shot of its whole mass (fitted with the constants above). Its gain is on slopes and hard faces (ricochet, shatter, slope).
        private const float CapPenetrationFactor = 0.96f;

        // The most rolled armor this shell gets through, square to the plate (mm).
        public static float PenetrationLimitMm(ShellInfo shell)
        {
            return DeMarrePenetrationMm(shell.Mass, shell.Speed, shell.CaliberMm) * FillerPenetrationFactor(shell.FillerFraction)
                   * (shell.ApCap ? CapPenetrationFactor : 1f);
        }

        // De Marre says the speed a plate needs grows as its thickness ^ 0.7, so the energy it takes grows as thickness ^ 1.4: the share
        // of the shell's energy a plate takes is (its resisting thickness / the shell's limit) ^ 1.4. Below 1 the shell gets through with
        // the rest; at 1 or more it is stopped.
        public static float AbsorbedEnergy(float shellEnergy, float resistingMm, float limitMm)
        {
            if (limitMm <= 0.001f) return shellEnergy * 1000f + 1f;   // a shell with no speed gets through nothing
            return shellEnergy * Mathf.Pow(Mathf.Max(resistingMm, 0f) / limitMm, 2f * DeMarreThickness);
        }

        // Energy (joules) the armor takes from the shell (de Marre, above). The plate resists with its thickness along the shell's path
        // (SlopedThicknessMm: a slanted hit crosses more of it) times its steel: 1 for rolled armor of good quality; harder resists more,
        // poorer less, and a hard plate much thinner than the shell is wide breaks (ArmorMaterial).
        // angle: 0 = head-on, 90 = grazing. The cosine is kept above 0.1 so it never divides by zero.
        // The thickest plate of 'material' this shell gets through whole at this angle, measured square to the plate (mm). The plate takes
        // more the thicker it is (overmatch fades as it thickens), so the answer is found by halving the range of thicknesses.
        public static float MostThicknessMm(ShellInfo shell, ArmorTag material, float angleDegrees)
        {
            float energy = shell.Energy;
            if (energy <= 0f) return 0f;
            float low = 0f, high = 5000f;
            ArmorTag plate = material.Plate(1f);
            for (int i = 0; i < 40; i++)
            {
                float mid = 0.5f * (low + high);
                plate.Thickness = Mathf.Max(mid, 0.01f);
                float along;
                if (ArmorAbsorption(plate, shell, angleDegrees, out along) < energy) low = mid;
                else high = mid;
            }
            return low;
        }

        // Overmatch: a shell more than twice as wide as the plate is thick cuts straight through it rather than crossing its slant, so the
        // slant counts less the more it overmatches the plate (fully at a caliber of OvermatchLimit x the thickness, where only the plate's
        // own thickness is left). Up to twice as wide, the slope multiplier's T/D term covers it.
        private const float OvermatchStart = 2f;

        public static float ArmorAbsorption(ArmorTag armor, ShellInfo shell, float angleDegrees,
                                            out float effectiveThicknessMm)
        {
            float ratio = shell.CaliberMm / Mathf.Max(armor.Thickness, 0.1f);
            float overmatch = Mathf.Clamp01((ratio - OvermatchStart) / (OvermatchLimit - OvermatchStart));
            effectiveThicknessMm = SlopedThicknessMm(armor.Thickness, angleDegrees * (1f - overmatch), shell.CaliberMm, shell.ApCap);
            float steel = ArmorMaterial.ResistanceFactor(armor.HardnessBhn, armor.Quality,
                                                         armor.Thickness / Mathf.Max(shell.CaliberMm, 1f));
            return AbsorbedEnergy(shell.Energy, effectiveThicknessMm * steel, PenetrationLimitMm(shell));
        }

        // An AP cap grips a slope (the shell ricochets later and turns more toward the plate); so does a bare blunt nose, less.
        private const float CapRicochetDegrees = 6f;
        private const float BluntRicochetDegrees = 3f;

        private static float NoseGrip(ShellInfo shell)
        {
            return shell.ApCap ? 1.5f : (shell.BluntNose ? 1.25f : 1f);
        }

        // The angle (0 = head-on, 90 = grazing) from which this shell ricochets off this armor.
        // 90 means it cannot ricochet at all (a plate of no thickness).
        //  - hardness: the harder the armor is compared with the shell, the sooner it deflects it;
        //  - speed: a faster shell digs in and ricochets later;
        //  - the nose: an AP cap grips the slope (+6 degrees), a bare blunt nose a little (+3);
        //  - a thin plate (ThinPlateRicochet): it pushes the nose aside only until the nose is through it, so it turns the shell less;
        //  - then the global multiplier, and a small random shift (0..100% randomness).
        // jitter: false leaves out the random shift (the designer's pen tester shows the angle itself).
        public static float RicochetCriticalAngle(ArmorTag armor, ShellInfo shell, out string breakdown, bool jitter = true)
        {
            float reference = ArmorFragmentsPlugin.ArmorRicochetAngle.Value;

            float relativeHardness = Mathf.Max(armor.Hardness, 1f) / Mathf.Max(shell.Hardness, 1f);
            float hardnessTerm = -HardnessStepDegrees * Mathf.Log(relativeHardness, 2f);

            float speedTerm = SpeedStepDegrees * Mathf.Log(Mathf.Max(shell.Speed, 1f) / ReferenceSpeed, 2f);
            float noseTerm = shell.ApCap ? CapRicochetDegrees : (shell.BluntNose ? BluntRicochetDegrees : 0f);

            float angle = Mathf.Clamp(reference + hardnessTerm + speedTerm + noseTerm, 10f, 85f);

            float thick = angle;
            angle = ThinPlateRicochet(angle, armor.Thickness / Mathf.Max(shell.CaliberMm, 1f));
            float thinTerm = angle - thick;

            angle = Mathf.Clamp(angle * ArmorFragmentsPlugin.ArmorRicochetMultiplier.Value, 0f, 90f);

            float shift = jitter ? Random.Range(-1f, 1f) * JitterMaxDegrees * (ArmorFragmentsPlugin.RicochetRandomness.Value / 100f) : 0f;
            angle = Mathf.Clamp(angle + shift, 0f, 90f);

            breakdown = "reference " + reference.ToString("F0") + ", hardness " + hardnessTerm.ToString("+0.0;-0.0") +
                        ", speed " + speedTerm.ToString("+0.0;-0.0") + ", nose " + noseTerm.ToString("+0.0;-0.0") +
                        ", thin plate " + thinTerm.ToString("+0.0;-0.0") +
                        ", multiplier " + ArmorFragmentsPlugin.ArmorRicochetMultiplier.Value.ToString("F2") +
                        ", random " + shift.ToString("+0.0;-0.0");
            return angle;
        }

        // The ricochet angle on a plate 'thicknessToCaliber' calibers thick, from the angle on a thick plate (Tate 1979: the plate pushes the
        // nose sideways and the push turns the shell; it ricochets when the turn brings it out of the plate before the nose is fully in,
        // which takes D tan(angle) / V, and the turn grows with the square of that time, so tan^3(angle) is what sets the angle).
        // A plate T thick pushes only until the nose is through it, a time shorter by (T / D) / sin(angle); the ricochet angle is then the one
        // where the turn reaches what the thick plate gives:
        //
        //     tan^3(a) x min(1, (T/D)^2 / sin^2(a)) = tan^3(thick plate's angle)
        //
        // A plate thicker than about one caliber (T/D > sin(angle), Tate's own remark) acts as thick; a thinner one raises the angle: from a
        // thick plate's 70 deg to about 78.5 at T/D 0.41, 80 at 0.33 and 85.5 at 0.1. Only a plate of no thickness can't deflect at all.
        public static float ThinPlateRicochet(float thickAngleDegrees, float thicknessToCaliber)
        {
            float a0 = Mathf.Clamp(thickAngleDegrees, 1f, 89f) * Mathf.Deg2Rad;
            float td = Mathf.Max(thicknessToCaliber, 0f);
            if (td >= Mathf.Sin(a0)) return thickAngleDegrees;
            if (td <= 0f) return 90f;
            float target = Mathf.Pow(Mathf.Tan(a0), 3f);
            float lo = a0, hi = 89.99f * Mathf.Deg2Rad;
            for (int i = 0; i < 40; i++)
            {
                float mid = 0.5f * (lo + hi);
                float sin = Mathf.Sin(mid), turn = Mathf.Pow(Mathf.Tan(mid), 3f) * Mathf.Min(1f, td * td / (sin * sin));
                if (turn >= target) hi = mid; else lo = mid;
            }
            return hi * Mathf.Rad2Deg;
        }

        // How far (degrees) a plate turns an armor-piercing shell that goes through it, toward the plate's
        // normal (the shell "straightens up"):
        //     max x sin(obliquity) x sqrt(armor hardness / shell hardness) x min(1, thickness / caliber)
        //  - obliquity: none when head-on, more the more slanted the hit (0 = head-on, 90 = grazing);
        //  - hardness: a harder plate bends the shell more, a harder shell resists (the ratio is kept
        //    between 1/4 and 4, so the factor goes from 0.5 to 2);
        //  - thickness over caliber: a thin plate hardly turns a big shell;
        //  - the nose: an AP cap grips the slope (x1.5), a bare blunt nose a little (x1.25).
        public static float DeflectionDegrees(ArmorTag armor, ShellInfo shell, float angleDegrees)
        {
            float max = ArmorFragmentsPlugin.MaxDeflection.Value;
            if (max <= 0f) return 0f;

            float obliquity = Mathf.Sin(Mathf.Clamp(angleDegrees, 0f, 90f) * Mathf.Deg2Rad);
            float hardness = Mathf.Sqrt(Mathf.Clamp(armor.Hardness / Mathf.Max(shell.Hardness, 1f), 0.25f, 4f));
            float thickness = Mathf.Clamp01(armor.Thickness / Mathf.Max(shell.CaliberMm, 1f));
            return max * obliquity * hardness * thickness * NoseGrip(shell);
        }

        // Energy the shell keeps after bouncing: the part of its motion along the surface survives
        // (sin^2 of the angle from the normal), minus friction. The rest stays in the armor.
        public static float RicochetEnergyOut(float shellEnergy, float angleDegrees)
        {
            float sin = Mathf.Sin(angleDegrees * Mathf.Deg2Rad);
            return shellEnergy * sin * sin * (1f - ArmorFragmentsPlugin.RicochetFriction.Value);
        }

        public static string Kilojoules(float joules)
        {
            return (joules / 1000f).ToString("F1") + " kJ";
        }
    }
}
