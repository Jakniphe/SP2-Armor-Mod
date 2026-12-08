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
        // HESH: its soft nose squashes its plastic explosive flat on the plate before its base fuze fires (ContactBlast, the full shock).
        public bool Hesh;
        public bool HeshPat;             // the charge has squashed flat on the plate it hit (not skidded off it)
        public float JetMm;
        public bool JetFormed;           // this is the jet (the charge has gone off), not the shell
        public Vector3 JetOrigin;        // where it formed
        public float ChargeCaliberMm;    // the charge's diameter (for the standoff)
        public float NoseStandoffCD;     // how far ahead of the charge its nose touches, in charge diameters
        public float BreakupCD;          // how far its jet flies before it breaks up, in charge diameters (the era's)

        // A sub-caliber shell (APCR / HVAP): a core in a light full-caliber body. The whole round (Mass, CaliberMm) flies; at a plate the core
        // alone goes in (MeetPlate). The plate's share of the energy depends on the core's limit, not on the mass, so a body still on goes
        // along without adding to what gets through.
        public bool Core;
        public float CoreCaliberMm;
        public float CoreMass;           // kg
        public CoreMaterial CoreMat;     // its material: rigid (de Marre, CoreMaterials.KFactor) or eroding (its length, Lanz-Odermatt)
        public float CoreDensity;        // kg/m3, for the shatter law
        public float CoreToughness;      // 0..1, or below 0 for shell steel of its hardness
        public bool CoreShatters;        // carbide and steel break up; tungsten alloy and uranium only deform
        public bool CoreIncendiary;      // uranium: its debris burns
        public float BodyCaliberMm;      // the body's caliber, once a plate has been met (0 before)
        public float BodyMassKg;         // the body's mass when it met its first plate

        // The body's caliber and mass before it meets a plate (MeetPlate fills them in at the first one).
        public float FullCaliberMm
        {
            get { return BodyCaliberMm > 0f ? BodyCaliberMm : CaliberMm; }
        }

        // How much of the body is still on (1 before the first plate, 0 once it is all stripped).
        public float BodyLeftShare
        {
            get
            {
                if (!Core) return 0f;
                float left = Mathf.Max(Mass - CoreMass, 0f);
                return BodyMassKg > 0f ? Mathf.Clamp01(left / BodyMassKg) : (left > 0f ? 1f : 0f);
            }
        }

        // A plate as thick (along the path) as this share of the body's caliber strips the whole body; a thinner one part of it.
        public const float BodyStripCalibers = 0.25f;

        // Yaw: how far (degrees) the penetrator's axis is turned from its path, by the plates it has gone through (AddPlateYaw). A penetrator
        // PenLengthMm long goes into a crater about twice its width; while its tail stays inside the crater the yaw costs nothing. Past the
        // critical yaw, sin(critical) = width / (2 x length), its side sweeps the crater wall and it strikes as something wider: its width
        // + length x (sin(yaw) - sin(critical)). A short shell (3.5 calibers) can take about 8 degrees, a long rod (L/D 20) under 1.5.
        public float YawDeg;
        public float PenLengthMm;

        // What goes into a plate: the core, if it has one, as wide as its yaw makes it.
        public float PenCaliberMm
        {
            get
            {
                float width = Core && CoreCaliberMm > 0f ? CoreCaliberMm : CaliberMm;
                if (YawDeg <= 0f || PenLengthMm <= width) return width;
                float critical = width / (2f * PenLengthMm);
                float sin = Mathf.Sin(Mathf.Min(YawDeg, 90f) * Mathf.Deg2Rad);
                return sin > critical ? width + PenLengthMm * (sin - critical) : width;
            }
        }

        // A plate 'thicknessMm' thick hit at 'angleDegrees' that the penetrator has gone through turns its axis: the plate pushes the nose
        // sideways as it goes in, more the more slanted (none square to it or grazing), and a heavier, longer penetrator turns less:
        //     yaw (radians) = plate density x thickness / (penetrator density x its length) x sin(2 x angle).
        // Turns from different plates add up as random pushes (the square root of the sum of squares). A 20 mm plate at 60 degrees turns
        // a 75 mm AP shell about 4 degrees and a 30 mm carbide core about 6.
        public void AddPlateYaw(float thicknessMm, float angleDegrees)
        {
            if (PenLengthMm <= 0f) return;
            float density = Core && CoreDensity > 0f ? CoreDensity : 7850f;
            float turn = 7850f * Mathf.Max(thicknessMm, 0f) / (density * PenLengthMm) *
                         Mathf.Abs(Mathf.Sin(2f * Mathf.Clamp(angleDegrees, 0f, 90f) * Mathf.Deg2Rad)) * Mathf.Rad2Deg;
            YawDeg = Mathf.Sqrt(YawDeg * YawDeg + turn * turn);
        }

        public float PenMass
        {
            get { return Core && CoreMass > 0f ? Mathf.Min(CoreMass, Mass) : Mass; }
        }

        // The shell meets a plate 'losMm' thick along its path: a sub-caliber body crumples against it, the plate strips as much of it as it is
        // thick (all of it at BodyStripCalibers of the body's caliber), and from here on the shell strikes with its core's diameter.
        public void MeetPlate(float losMm)
        {
            if (!Core) return;
            if (BodyCaliberMm <= 0f)
            {
                BodyCaliberMm = CaliberMm;
                BodyMassKg = Mathf.Max(Mass - CoreMass, 0f);
            }
            float body = Mass - CoreMass;
            if (body > 0f)
                Mass -= body * Mathf.Clamp01(losMm / Mathf.Max(BodyStripCalibers * BodyCaliberMm, 0.1f));
            CaliberMm = CoreCaliberMm;
            ApCap = false;
            BluntNose = false;
        }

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

        // kFactor: on DeMarreK for a penetrator that is not a steel shell (a rigid sub-caliber core: CoreMaterials.KFactor).
        public static float DeMarrePenetrationMm(float massKg, float speed, float caliberMm, float kFactor = 1f)
        {
            float caliberDm = Mathf.Max(caliberMm, 1f) / 100f;
            float x = Mathf.Max(speed, 0f) * Mathf.Sqrt(Mathf.Max(massKg, 0f)) / (DeMarreK * Mathf.Max(kFactor, 0.01f)) / Mathf.Pow(caliberDm, DeMarreCaliber);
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

        // The most rolled armor this shell gets through, square to the plate (mm). A sub-caliber shell: its core's. A rigid core (carbide,
        // steel) by de Marre on its mass; an eroding one (tungsten alloy, uranium) by its length (CoreMaterials.ErodingPenetrationMm), less
        // when yaw makes it strike wider than it is (the same work spread over a wider crater: its width over the width it strikes).
        public static float PenetrationLimitMm(ShellInfo shell)
        {
            if (shell.Core && CoreMaterials.Eroding(shell.CoreMat))
            {
                float width = Mathf.Max(shell.CoreCaliberMm, 0.1f);
                return CoreMaterials.ErodingPenetrationMm(shell.CoreMat, shell.PenLengthMm, width, shell.Speed)
                       * width / Mathf.Max(shell.PenCaliberMm, width);
            }
            float k = shell.Core ? CoreMaterials.KFactor(shell.CoreMat) : 1f;
            return DeMarrePenetrationMm(shell.PenMass, shell.Speed, shell.PenCaliberMm, k) * FillerPenetrationFactor(shell.FillerFraction)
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

        // What a shell keeps behind a plate it gets through (a share of the energy it brought). de Marre sets the ballistic limit (whether it
        // gets through: the energy AbsorbedEnergy gives is the energy at that limit), and Lambert's residual-speed law (Lambert 1978, fitted
        // to US Army firings of rods and shot into rolled armor) says what speed it leaves with:
        //     v_r = a x (v^p - v_limit^p)^(1/p),   a = m / (m + m_plug / 3),   p = 2 + z / 3,   z = (T / D) x sec(angle)^0.75
        // m_plug is the steel the shell's width cuts out along its path (pi D^2 / 4 x T sec(angle)); on average the shell drives a third of
        // it along. On a thin plate it keeps nearly everything, on one near its limit little, and a thicker plate always costs more.
        public static float ResidualShare(float energyIn, float limitEnergy, float massKg, float caliberMm, float thicknessMm, float angleDegrees)
        {
            if (energyIn <= 0f || limitEnergy >= energyIn) return 0f;
            float limit = Mathf.Sqrt(Mathf.Max(limitEnergy, 0f) / energyIn);   // v_limit / v
            float sec = 1f / Mathf.Max(Mathf.Cos(Mathf.Clamp(angleDegrees, 0f, 89f) * Mathf.Deg2Rad), 0.1f);
            float d = Mathf.Max(caliberMm, 1f) / 1000f, t = Mathf.Max(thicknessMm, 0f) / 1000f, m = Mathf.Max(massKg, 0.001f);
            float plug = 7850f * Mathf.PI * 0.25f * d * d * t * sec;
            float a = m / (m + plug / 3f);
            float p = 2f + (t / d) * Mathf.Pow(sec, LambertObliquity) / 3f;
            float residual = a * Mathf.Pow(Mathf.Max(1f - Mathf.Pow(limit, p), 0f), 1f / p);   // v_r / v
            return residual * residual;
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

        // Overmatch: a shell more than twice as wide as the plate is thick cuts through it rather than biting into its slant, so the slant
        // costs it less the more it overmatches the plate. The slope rule above (fitted to plates 0.6 calibers thick and up) goes over to
        // Lambert's for thin plates, thickness x sec(angle)^LambertObliquity (fitted to plates of any thickness), from OvermatchStart to
        // OvermatchLimit calibers per thickness. Up to twice as wide, the slope multiplier's T/D term covers it.
        private const float OvermatchStart = 2f;
        private const float LambertObliquity = 0.75f;

        // How far a shell overmatches a plate: 0 up to OvermatchStart calibers per thickness, 1 from OvermatchLimit.
        public static float OvermatchShare(float caliberMm, float thicknessMm)
        {
            float ratio = caliberMm / Mathf.Max(thicknessMm, 0.1f);
            return Mathf.Clamp01((ratio - OvermatchStart) / (OvermatchLimit - OvermatchStart));
        }

        public static float ArmorAbsorption(ArmorTag armor, ShellInfo shell, float angleDegrees,
                                            out float effectiveThicknessMm)
        {
            float caliber = shell.PenCaliberMm;
            float overmatch = OvermatchShare(caliber, armor.Thickness);
            float sloped = SlopedThicknessMm(armor.Thickness, angleDegrees, caliber, shell.ApCap);
            float thin = armor.Thickness * Mathf.Pow(1f / Mathf.Max(Mathf.Cos(Mathf.Clamp(angleDegrees, 0f, 89f) * Mathf.Deg2Rad), 0.1f),
                                                     LambertObliquity);
            effectiveThicknessMm = Mathf.Lerp(sloped, Mathf.Min(thin, sloped), overmatch);
            float steel = ArmorMaterial.ResistanceFactor(armor.HardnessBhn, armor.Quality,
                                                         armor.Thickness / Mathf.Max(caliber, 1f));
            return AbsorbedEnergy(shell.Energy, effectiveThicknessMm * steel, PenetrationLimitMm(shell));
        }

        // An AP cap grips a slope (the shell ricochets later and turns more toward the plate); a bare blunt nose bites a little; a bare
        // pointed nose (and a sub-caliber core) skids off soonest. Uncapped shot glanced off thick plates from about 60 to 65 degrees in
        // WWII trials, capped shot nearer 70.
        private const float CapRicochetDegrees = 6f;
        private const float BluntRicochetDegrees = -1f;
        private const float PointedRicochetDegrees = -5f;
        // A plate thicker than the shell is wide gives its nose nothing to break through, so the slope turns it for longer: the ricochet
        // angle falls by this much per caliber of thickness beyond one, down to ThickPlateMaxDegrees.
        private const float ThickPlateDegrees = 4f;
        private const float ThickPlateMaxDegrees = 6f;

        private static float NoseGrip(ShellInfo shell)
        {
            return shell.ApCap ? 1.5f : (shell.BluntNose ? 1.25f : 1f);
        }

        // The angle (0 = head-on, 90 = grazing) from which this shell ricochets off this armor.
        // 90 means it cannot ricochet at all (a plate of no thickness).
        //  - hardness: the harder the armor is compared with the shell, the sooner it deflects it;
        //  - speed: a faster shell digs in and ricochets later;
        //  - the nose: an AP cap grips the slope (+6 degrees), a bare blunt nose about holds (-1), a bare pointed nose or a core skids (-5);
        //  - a thin plate (ThinPlateRicochet): it pushes the nose aside only until the nose is through it, so it turns the shell less;
        //  - a thick plate (over one caliber): the nose can't break through it, so the slope turns it sooner (up to -6);
        //  - then the global multiplier, and a small random shift (0..100% randomness).
        // jitter: false leaves out the random shift (the designer's pen tester shows the angle itself).
        public static float RicochetCriticalAngle(ArmorTag armor, ShellInfo shell, out string breakdown, bool jitter = true)
        {
            float reference = ArmorFragmentsPlugin.ArmorRicochetAngle.Value;
            float thicknessToCaliber = armor.Thickness / Mathf.Max(shell.CaliberMm, 1f);
            string terms;
            float angle;

            if (shell.Core)
            {
                angle = CoreRicochetAngle(armor, shell, reference, out terms);
            }
            else
            {
                float relativeHardness = Mathf.Max(armor.Hardness, 1f) / Mathf.Max(shell.Hardness, 1f);
                float hardnessTerm = -HardnessStepDegrees * Mathf.Log(relativeHardness, 2f);

                float speedTerm = SpeedStepDegrees * Mathf.Log(Mathf.Max(shell.Speed, 1f) / ReferenceSpeed, 2f);
                float noseTerm = shell.ApCap ? CapRicochetDegrees : (shell.BluntNose ? BluntRicochetDegrees : PointedRicochetDegrees);
                float thickTerm = -Mathf.Min(ThickPlateDegrees * Mathf.Max(thicknessToCaliber - 1f, 0f), ThickPlateMaxDegrees);

                angle = Mathf.Clamp(reference + hardnessTerm + speedTerm + noseTerm + thickTerm, 10f, 85f);
                terms = "reference " + reference.ToString("F0") + ", hardness " + hardnessTerm.ToString("+0.0;-0.0") +
                        ", speed " + speedTerm.ToString("+0.0;-0.0") + ", nose " + noseTerm.ToString("+0.0;-0.0") +
                        ", thick plate " + thickTerm.ToString("+0.0;-0.0");
            }

            float thick = angle;
            angle = ThinPlateRicochet(angle, thicknessToCaliber);
            float thinTerm = angle - thick;

            angle = Mathf.Clamp(angle * ArmorFragmentsPlugin.ArmorRicochetMultiplier.Value, 0f, 90f);

            float shift = jitter ? Random.Range(-1f, 1f) * JitterMaxDegrees * (ArmorFragmentsPlugin.RicochetRandomness.Value / 100f) : 0f;
            angle = Mathf.Clamp(angle + shift, 0f, 90f);

            breakdown = terms + ", thin plate " + thinTerm.ToString("+0.0;-0.0") +
                        ", multiplier " + ArmorFragmentsPlugin.ArmorRicochetMultiplier.Value.ToString("F2") +
                        ", random " + shift.ToString("+0.0;-0.0");
            return angle;
        }

        // A sub-caliber core's ricochet angle on a thick plate, from Tate's ricochet criterion (Tate 1979, "A simple estimate of the minimum
        // target obliquity required for the ricochet of a high speed long rod projectile"): a penetrator ricochets when the plate's push turns
        // it out of the plate before its nose is in, which happens from the obliquity where
        //
        //     tan^3(angle) = 2/3 x (penetrator density x speed^2 / plate strength) x (1 + (L/D)^2) / (L/D)
        //
        // The criterion is used as a ratio against the one point the steel shells are fitted to, so its own constant drops out: a bare pointed
        // steel shot of the reference length (ShellDesign.DefaultLength) at ReferenceSpeed on rolled armor ricochets from the reference angle
        // plus PointedRicochetDegrees. The core's tan^3 is that one's times its density over steel's, its speed squared over the reference
        // speed's, its shape term over the reference shot's, and over the plate's strength against rolled armor's (strength as hardness).
        // A core's own hardness doesn't enter: what resists the turn is its momentum (a steel shell's soft nose deforming is in its own rule).
        private static float CoreRicochetAngle(ArmorTag armor, ShellInfo shell, float reference, out string terms)
        {
            float anchor = Mathf.Clamp(reference + PointedRicochetDegrees, 10f, 85f);
            float density = (shell.CoreDensity > 0f ? shell.CoreDensity : SteelDensity) / SteelDensity;
            float speed = Mathf.Pow(Mathf.Max(shell.Speed, 1f) / ReferenceSpeed, 2f);
            float width = Mathf.Max(shell.CoreCaliberMm > 0f ? shell.CoreCaliberMm : shell.CaliberMm, 0.1f);
            float shape = TateShape(Mathf.Max(shell.PenLengthMm, width) / width) / TateShape(ShellDesign.DefaultLength);
            float strength = Mathf.Max(armor.Hardness, 1f) / 100f;

            float tan3 = Mathf.Pow(Mathf.Tan(anchor * Mathf.Deg2Rad), 3f) * density * speed * shape / strength;
            float angle = Mathf.Clamp((float)System.Math.Atan(Mathf.Pow(tan3, 1f / 3f)) * Mathf.Rad2Deg, 10f, 85f);
            terms = "core (Tate): steel shot " + anchor.ToString("F0") + ", density x" + density.ToString("F2") + ", speed x" + speed.ToString("F2") +
                    ", shape x" + shape.ToString("F2") + ", plate strength /" + strength.ToString("F2") + " -> " + angle.ToString("F1");
            return angle;
        }

        private const float SteelDensity = 7850f;

        private static float TateShape(float lengthToDiameter)
        {
            float l = Mathf.Max(lengthToDiameter, 0.1f);
            return (1f + l * l) / l;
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
