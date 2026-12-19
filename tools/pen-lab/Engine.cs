using System;
using System.Collections.Generic;
using ArmorFragments;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using UnityEngine;

namespace PenLab
{
    // What the page asks for: a shell, a plate, a shot.
    public sealed class TestRequest
    {
        // Shell (as the Shell panel sets it)
        public float CaliberMm = 75f;
        public float Velocity = 750f;
        public bool Sphere;
        public float LengthCal = ShellDesign.DefaultLength;
        public bool ApCap;
        public bool Windshield;
        public float FillerPct;
        public bool DelayFuze = true;
        public float DelayMs = ShellDesign.DefaultDelayMs;
        public float SensitivityMm = ShellDesign.DefaultSensitivityMm;
        public float ShellBhn = ArmorMaterial.ReferenceShellBhn;
        public int Era = (int)ShellEras.Default;                   // 0 WWI .. 3 Modern: its quality and filler
        public int ShellType;                                   // 0 AP / HE, 2 APCR / HVAP
        public float CorePct = ShellDesign.DefaultCorePercent;
        public int CoreMaterial;

        // Plate
        public float ThicknessMm = 80f;
        public float PlateBhn = ArmorMaterial.ReferenceBhn;
        public float PlateQuality = ArmorMaterial.DefaultPlateQuality;
        public bool FaceHardened;

        // Shot
        public float AngleDeg = 30f;
        public float RangeM = 500f;
        public int Shots = 200;
        public int Seed;
    }

    public sealed class TestResult
    {
        public string Name, Kind, Fuze;
        public float MassKg, LengthMm, MuzzleVelocity, Speed, EnergyKJ, CasingBrittleness;

        // The shot, without the random parts
        public string Verdict;
        public float Critical, ShatterChance, AbsorbedKJ, EnergyInKJ, EffectiveMm, LosMm, EnergyLeftKJ, MostMm, BurstBeyondM;
        public bool Ricochet, BurstOnFace, Blocked, FuzeStarts;

        // The same shot fired many times (with the random parts)
        public Dictionary<string, int> Tally = new Dictionary<string, int>();

        // Charts
        public List<float[]> ByRange = new List<float[]>();     // range, speed, most mm at 0 deg, most mm at this angle
        public List<float[]> BySpeed = new List<float[]>();     // speed, shatter chance at this plate and angle
        public float[] MapAngles, MapThickness;
        public int[][] MapOutcome;                              // 0 through, 1 blocked, 2 ricochet, 3 bursts on the face, 4 glances off
        public float[][] MapShatter;

        public Dictionary<string, string> Settings;
    }

    internal static class Engine
    {
        private static readonly object Gate = new object();   // Unity's Random stand-in is shared

        public static TestResult Run(TestRequest q)
        {
            lock (Gate) return RunCore(q);
        }

        private static TestResult RunCore(TestRequest q)
        {
            CannonData data = new CannonData
            {
                CaliberInMilimeters = Mathf.Clamp(q.CaliberMm, 1f, 500f),
                ProjectileVelocity = Mathf.Max(q.Velocity, 1f),
                AmmoStyle = q.Sphere ? CannonData.ProjectileStyle.Sphere : CannonData.ProjectileStyle.Slug,
            };
            CannonTag tag = new CannonTag
            {
                ShellBhn = q.ShellBhn,
                Era = q.Era,
                LengthCalibers = q.LengthCal,
                ApCap = q.ApCap,
                Windshield = q.Windshield,
                FillerPercent = q.FillerPct,
                FuseDelayMs = q.DelayFuze ? q.DelayMs : (float?)null,
                FuseSensitivityMm = q.SensitivityMm,
                ShellType = q.ShellType == ShellDesign.ApcrType ? q.ShellType : (int?)null,
                CorePercent = q.CorePct,
                CoreMaterial = q.CoreMaterial,
            };
            data.AmmoType = q.FillerPct > 0f ? CannonData.ProjectileType.Explosive : CannonData.ProjectileType.Basic;

            ShellDesign design = ShellDesign.Of(data, tag);
            ShellAero aero = ShellAero.FromCannon(data, tag);
            ArmorTag plate = Plate(q, q.ThicknessMm);
            float angle = Mathf.Clamp(q.AngleDeg, 0f, 89f);

            TestResult r = new TestResult
            {
                Name = design.Name,
                Kind = design.Behaviour.ToString(),
                Fuze = design.Fuze.ToString(),
                MassKg = design.MassKg,
                LengthMm = design.LengthM * 1000f,
                CasingBrittleness = design.CasingBrittleness,
                MuzzleVelocity = data.ProjectileVelocity,
                Settings = ArmorFragmentsPlugin.Settings(),
            };

            ShellInfo shell = ShellAt(design, aero, data.ProjectileVelocity, q.RangeM);
            r.Speed = shell.Speed;
            r.EnergyKJ = shell.Energy / 1000f;

            // The shot itself, steady: the hit model's decisions without the random parts.
            ShellInfo steady = shell;
            ImpactDecision d = ImpactRules.Decide(plate, ref steady, angle, 0, false);
            r.Critical = d.Critical;
            r.Ricochet = d.Ricochet;
            r.BurstOnFace = d.BurstOnFace;
            r.Blocked = d.Blocked;
            r.ShatterChance = d.ShatterChance;
            r.AbsorbedKJ = d.Absorbed / 1000f;
            r.EnergyInKJ = d.EnergyIn / 1000f;
            r.EffectiveMm = d.EffectiveMm;
            r.LosMm = d.LosThicknessMm;
            r.EnergyLeftKJ = Mathf.Max(d.EnergyIn - d.Absorbed, 0f) / 1000f;
            r.FuzeStarts = steady.FuseArmed;
            r.BurstBeyondM = steady.FuseArmed ? steady.FuseLeft : 0f;
            r.MostMm = design.Behaviour == AmmoKind.HE ? 0f : MostThickness(q, shell, angle);
            r.Verdict = d.BurstOnFace ? "Bursts on the face"
                      : d.Glanced ? "Glances off"
                      : d.Ricochet ? "Ricochets"
                      : d.Blocked ? "Blocked"
                      : d.Plugged ? "Gets through (full-caliber plug)"
                      : "Gets through";

            // The same shot fired many times, with the random parts (the ricochet angle's shift, the shatter roll).
            UnityEngine.Random.Seed(q.Seed);
            int shots = Mathf.Clamp(q.Shots, 1, 5000);
            string[] keys = { "Through", "Through, bursts inside", "Through, fuze not started", "Blocked", "Blocked, bursts on the face of the stop",
                              "Shattered, pieces through", "Shattered, blocked", "Ricochet", "Glances off", "Bursts on the face" };
            foreach (string key in keys) r.Tally[key] = 0;
            for (int i = 0; i < shots; i++)
            {
                ShellInfo s = shell;
                ImpactDecision one = ImpactRules.Decide(plate, ref s, angle, 0, true);
                string key;
                if (one.BurstOnFace) key = "Bursts on the face";
                else if (one.Glanced) key = "Glances off";
                else if (one.Ricochet) key = "Ricochet";
                else if (one.Shattered) key = one.Blocked ? "Shattered, blocked" : "Shattered, pieces through";
                else if (one.Blocked) key = s.FuseRunning ? "Blocked, bursts on the face of the stop" : "Blocked";
                else if (s.HasFuse) key = s.FuseArmed ? "Through, bursts inside" : "Through, fuze not started";
                else key = "Through";
                r.Tally[key]++;
            }

            // Charts: how far it gets through by range, the shatter chance by speed, and the map of angle against thickness.
            float maxRange = Mathf.Max(q.RangeM * 1.5f, 3000f);
            for (float range = 0f; range <= maxRange + 1f; range += maxRange / 30f)
            {
                ShellInfo at = ShellAt(design, aero, data.ProjectileVelocity, range);
                r.ByRange.Add(new[] { range, at.Speed, design.Behaviour == AmmoKind.HE ? 0f : MostThickness(q, at, 0f),
                                      design.Behaviour == AmmoKind.HE ? 0f : MostThickness(q, at, angle) });
            }
            for (float speed = 200f; speed <= 1700f; speed += 50f)
            {
                ShellInfo fast = shell;
                fast.Speed = speed;
                float los = plate.Thickness / Mathf.Max(Mathf.Cos(angle * Mathf.Deg2Rad), 0.1f);
                r.BySpeed.Add(new[] { speed, ArmorMaterial.ShatterChance(plate.FaceBhn, fast.Bhn, fast.QualityPercent, fast.ApCap, fast.BluntNose,
                                                                        fast.FillerFraction, speed, angle, los / Mathf.Max(fast.CaliberMm, 1f)) });
            }

            float most0 = design.Behaviour == AmmoKind.HE ? q.ThicknessMm : MostThickness(q, shell, 0f);
            float maxThickness = Mathf.Max(Mathf.Max(most0 * 1.4f, q.ThicknessMm * 1.25f), 20f);
            int columns = 18, rows = 28;
            r.MapAngles = new float[columns];
            r.MapThickness = new float[rows];
            r.MapOutcome = new int[rows][];
            r.MapShatter = new float[rows][];
            for (int c = 0; c < columns; c++) r.MapAngles[c] = c * 5f;
            for (int t = 0; t < rows; t++)
            {
                float thickness = maxThickness * (t + 0.5f) / rows;
                r.MapThickness[t] = thickness;
                r.MapOutcome[t] = new int[columns];
                r.MapShatter[t] = new float[columns];
                ArmorTag cellPlate = Plate(q, thickness);
                for (int c = 0; c < columns; c++)
                {
                    ShellInfo s = shell;
                    ImpactDecision cell = ImpactRules.Decide(cellPlate, ref s, r.MapAngles[c], 0, false);
                    r.MapOutcome[t][c] = cell.BurstOnFace ? 3 : cell.Glanced ? 4 : cell.Ricochet ? 2 : cell.Blocked ? 1 : 0;
                    r.MapShatter[t][c] = cell.ShatterChance;
                }
            }
            return r;
        }

        private static ArmorTag Plate(TestRequest q, float thickness)
        {
            return new ArmorTag
            {
                Thickness = Mathf.Max(thickness, 0.1f),
                HardnessBhn = Mathf.Clamp(q.PlateBhn, ArmorMaterial.MinPlateBhn, ArmorMaterial.MaxPlateBhn),
                Quality = Mathf.Clamp(q.PlateQuality, 0f, 100f),
                FaceHardened = q.FaceHardened,
            };
        }

        // The shell 'range' meters out: flown along a flat path at sea level with the mod's air drag (ShellAero).
        private static ShellInfo ShellAt(ShellDesign design, ShellAero aero, float muzzle, float range)
        {
            const float step = 0.01f;
            Vector3 velocity = Vector3.forward * muzzle;
            float flown = 0f, speed = muzzle;
            for (int i = 0; i < 20000 && flown < range; i++)
            {
                Vector3 next = aero.Slow(velocity, step, 0f);
                float along = 0.5f * (velocity.z + next.z) * step;
                if (flown + along >= range)
                {
                    speed = Mathf.Lerp(velocity.z, next.z, (range - flown) / Mathf.Max(along, 1e-6f));
                    flown = range;
                    break;
                }
                flown += along;
                velocity = next;
                speed = velocity.z;
                if (speed < 1f) { speed = 0f; break; }
            }

            ShellInfo shell = new ShellInfo { Mass = design.MassKg, Speed = speed, CaliberMm = design.CaliberMm };
            design.Configure(ref shell);
            return shell;
        }

        // The thickest plate of the test steel this shell gets through whole at this angle (measured square to the plate, mm).
        private static float MostThickness(TestRequest q, ShellInfo shell, float angle)
        {
            return EnergyModel.MostThicknessMm(shell, Plate(q, 1f), angle);
        }
    }
}
