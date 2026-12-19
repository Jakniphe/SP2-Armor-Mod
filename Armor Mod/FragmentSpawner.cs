using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using UnityEngine;

namespace ArmorFragments
{
    // What a simulated shot did to one part.
    internal struct DamageRecord
    {
        public float Total;       // damage all fragments together would do
        public float FirstTime;   // seconds after the shot starts until the first fragment touches it
    }

    // How an impact on armor was resolved.
    internal enum ImpactOutcome
    {
        Ricochet,    // the shell bounced off (its own physics can carry it on)
        Blocked,     // the armor stopped it
        Penetrated,  // it went through and made fragments
    }

    internal static class FragmentSpawner
    {
        // Length of the drawn shell track before the impact, in meters.
        // Meters of the shell's flight drawn before an impact (also where the impact camera starts).
        public static float ShellLeadIn
        {
            get { return ArmorFragmentsPlugin.ShellLeadIn.Value; }
        }

        private const float MaxRange = 30f;        // total path length of one ray, in meters
        private const float SurfaceOffset = 0.02f; // pushes a ricochet start point off the surface
        private const int MaxBubblesPerCloud = 80;  // most rays of one cloud that get their end bubbles

        private static readonly List<RayEvent> Events = new List<RayEvent>();   // what one stretch of a fragment ray meets

        // While not null, the damage every fragment WOULD do is added up per part here,
        // together with the moment the first fragment touches the part.
        // The shot simulator sets it for one shot, then clears it.
        public static Dictionary<PartScript, DamageRecord> DamageSink;

        // Does this shot mark the plates it hits? A real one that applies damage does. A simulated one does only when the
        // setting asks for it, and then the marks are only a look (PlateDamageMaps keeps them out of the armor model).
        private static bool LeavesMarks(bool simulated, bool applyDamage)
        {
            return simulated ? ArmorFragmentsPlugin.DamageMapsSimulatedShots.Value : applyDamage;
        }

        // Same idea for a REAL shot, for the impact camera's X-ray: what each part took, and when the
        // drawn ray reaches it. (A separate one: DamageSink also changes how the rays are drawn.)
        public static Dictionary<PartScript, DamageRecord> ImpactSink;

        // Who fired the shell being resolved (the game's player id; null for the simulated shot or when
        // unknown). Set by the cannon hit patch around each resolution, as the game does for its own shells.
        public static int? Attacker;

        private struct TraceResult
        {
            public bool HitPart;
            public int Ricochets;
            public float Damage;
        }

        // angle: 0 = head-on, 90 = grazing (same convention as the hit log).
        // leadTime: seconds the initial ray (the shell) takes to reach the armor, when the caller
        //           has already drawn it. Negative = draw the usual short shell track here.
        // plate: which plate of a chain this is (an armor-piercing shell that goes through a plate flies on
        //        and may meet another one; 1 = the first).
        // bounces: ricochets this shell has had already (it may bounce off armor up to MaxRicochets times).
        public static ImpactOutcome Spawn(PartScript armor, ArmorTag armorTag, CannonTag cannonTag, ShellInfo shell,
                                 Vector3 point, Vector3 direction,
                                 Vector3 normal, float angle, bool applyDamage,
                                 bool simulated = false, float leadTime = -1f, int plate = 1, int bounces = 0)
        {
            BeginBatch();
            bool wasIncendiary = incendiary;
            incendiary |= shell.CoreIncendiary;   // a uranium core: everything it and its plate throw from here burns
            try
            {
                return SpawnCore(armor, armorTag, cannonTag, shell, point, direction, normal, angle, applyDamage,
                                 simulated, leadTime, plate, bounces);
            }
            finally
            {
                incendiary = wasIncendiary;
                EndBatch();
            }
        }

        private static ImpactOutcome SpawnCore(PartScript armor, ArmorTag armorTag, CannonTag cannonTag, ShellInfo shell,
                                 Vector3 point, Vector3 direction,
                                 Vector3 normal, float angle, bool applyDamage,
                                 bool simulated, float leadTime, int plate, int bounces)
        {
            string tag = simulated ? "[SIM] " : "";

            // A per-face block's plate is one face of a hollow block: what comes off it (a bounced shell, the shell
            // going on, the fragments) meets the block's other faces. Whole-block armor is left behind altogether.
            bool perFace = ArmorFaces.IsPerFace(armor);
            PartScript leaveOut = perFace ? null : armor;
            PartScript resolved = perFace ? armor : null;

            // Energy bookkeeping shown in the panel.
            LastImpact.ShellEnergy = shell.Energy;
            LastImpact.Absorbed = 0f;
            LastImpact.Residual = 0f;
            LastImpact.ShellAfter = 0f;
            LastImpact.Deflection = 0f;
            LastImpact.Plate = plate;
            LastImpact.ClearCloud();

            int mask = -1 & ~LayerMask.GetMask("WorldSpaceUI");

            // The shell's last few meters before the impact, drawn as the (thicker) initial ray.
            // Everything that happens after the impact waits for it to arrive.
            if (leadTime < 0f)
            {
                leadTime = BallisticRay.DrawSimpleTrack(point - direction * ShellLeadIn, point, shell.Energy, shell.Mass,
                                                        shell.CaliberMm * 0.001f);
            }

            // The marks of earlier shots: a hole the shell fits through lets it through as if the plate were not there (no burst, no fuze
            // started); one it does not fit meets the plate and widens. A dent makes the plate thinner where it was hit (see DamageMaps/).
            Vector3 facingNormal = Vector3.Dot(normal, direction) > 0f ? -normal : normal;
            if (PlateDamageMaps.InHole(armor, point, facingNormal, shell.PenCaliberMm * 0.0005f))
            {
                ArmorFragmentsPlugin.Log.LogInfo(tag + "The shell hit a hole in the plate and flies on");
                LastImpact.Record(tag + "Through a hole", angle, 0f, 0, 0, 0f);
                ShellFlight.Continue(point + direction * SurfaceOffset, direction, shell, cannonTag, null, leaveOut, leadTime, 0f,
                                     RayKind.None, applyDamage, simulated, plate, true, bounces, resolved);
                return ImpactOutcome.Penetrated;
            }
            armorTag = PlateDamageMaps.Weakened(armor, armorTag, point, facingNormal);

            if (shell.Heat)
                return HeatImpact(armor, armorTag, cannonTag, shell, point, direction, normal, facingNormal, angle, applyDamage, simulated,
                                  leadTime, plate, bounces, leaveOut, resolved, mask, tag);

            // A delay fuze is started by a plate at least as thick, along the shell's path, as its sensitivity (the plate as it is
            // there, dents included). A thinner plate leaves it as it was: the shell goes on as a solid one (and may pass through
            // without bursting).
            // (ImpactRules.Decide makes every decision of this hit: fuze, burst on the face, ricochet, shatter, through or not.)
            // A HESH's nose crumples on the plate: its explosive squashes flat there unless the slope slides it off first (ContactBlast.SquashChance).
            // Either way its base fuze sets it off at the plate (as it skids off, as plain HE).
            if (shell.Hesh)
            {
                float squash = ContactBlast.SquashChance(angle);
                shell.HeshPat = squash >= 1f || Random.value < squash;
                ArmorFragmentsPlugin.Log.LogInfo(tag + "HESH at " + angle.ToString("F0") + " deg: " +
                    (shell.HeshPat ? "the charge squashed flat on the plate" : "the nose slid off before the charge could squash; it goes off as plain HE") +
                    (squash < 1f ? " (chance it squashes " + (squash * 100f).ToString("F0") + "%)" : ""));
            }

            ImpactDecision decision = ImpactRules.Decide(armorTag, ref shell, angle, bounces, true);

            // 0) An explosive shell without a fuse (HE), or whose fuse has run out, bursts on the plate's
            //    surface: it never gets in, the plate sheds nothing, and the fragments start outside the vehicle.
            if (decision.BurstOnFace)
            {
                if (LeavesMarks(simulated, applyDamage))
                    PlateDamageMaps.OnImpact(armor, armorTag, DamageKind.Burst, point, facingNormal, direction,
                                             shell.CaliberMm * 0.001f, Mathf.Clamp01(shell.FillerFraction * 6f), angle, leadTime,
                                             0f, 0f, 1f, simulated, 0f, shell.Profile);
                BurstOnSurface(shell, point, direction, normal, angle, applyDamage, simulated, leadTime,
                               shell.Hesh ? (shell.HeshPat ? "its base fuze set off the squashed charge" : "its base fuze went off as it skidded")
                               : shell.HasFuse ? "its fuse ran out at the plate" : "it burst on touching the plate (no fuse)");
                return ImpactOutcome.Blocked;
            }

            // 1) Ricochet: does this shell bounce off this armor at this angle? The critical angle
            //    depends on the hardnesses, the speed and the caliber against the thickness.
            float armorTolerated = decision.Critical;
            ArmorFragmentsPlugin.Log.LogInfo(
                tag + "Ricochet check: angle " + angle.ToString("F0") + " deg, critical " +
                Mathf.Min(armorTolerated, 90f).ToString("F1") + " deg (" + decision.CriticalBreakdown + ")");

            if (decision.Ricochet)
            {
                // Make the normal face the shell, then mirror the direction around it.
                Vector3 n = Vector3.Dot(normal, direction) > 0f ? -normal : normal;
                Vector3 reflected = Vector3.Reflect(direction, n).normalized;
                if (decision.Glanced)
                {
                    // A glance skids along the face and leaves it low (ImpactRules.GlanceExitShare of the angle it came in at).
                    Vector3 along = Vector3.ProjectOnPlane(direction, n);
                    if (along.sqrMagnitude > 1e-6f)
                    {
                        float rise = (90f - angle) * ImpactRules.GlanceExitShare * Mathf.Deg2Rad;
                        reflected = (along.normalized * Mathf.Cos(rise) + n * Mathf.Sin(rise)).normalized;
                    }
                }

                // What the shell keeps after the bounce; the rest stays in the armor (a glance leaves a deeper gouge: it kept less).
                float energyOut = decision.RicochetEnergyOut;
                LastImpact.Absorbed = shell.Energy - energyOut;
                LastImpact.Residual = energyOut;

                if (LeavesMarks(simulated, applyDamage))
                    PlateDamageMaps.OnImpact(armor, armorTag, DamageKind.Ricochet, point, n, reflected, shell.CaliberMm * 0.001f,
                                             1f - energyOut / Mathf.Max(shell.Energy, 1f), angle, leadTime,
                                             shell.Mass, shell.Speed, energyOut / Mathf.Max(shell.Energy, 1f), simulated, 0f, shell.Profile, shell.ApCap);
                LastImpact.Record(tag + (decision.Glanced ? "Glanced off" : "Armor ricochet"), angle, Mathf.Min(armorTolerated, 90f), 0, 1, 0f);
                ArmorFragmentsPlugin.Log.LogInfo(decision.Glanced
                    ? tag + "Glanced off: the plate stopped it at " + angle.ToString("F0") + " deg (below the " + armorTolerated.ToString("F0") +
                      " deg ricochet angle) and the slope turned it away (glance chance " + (decision.GlanceChance * 100f).ToString("F0") +
                      "%); it gouges the face, keeps " + EnergyModel.Kilojoules(energyOut) + " of " + EnergyModel.Kilojoules(shell.Energy) +
                      " and skids on"
                    : tag + "Armor ricochet: angle " + angle.ToString("F0") + " >= critical " +
                      armorTolerated.ToString("F0") + " deg, shell keeps " + EnergyModel.Kilojoules(energyOut) +
                      " of " + EnergyModel.Kilojoules(shell.Energy) + " and flies on");

                // The bounced shell is the same shell: it flies on as a ballistic ray (through the parts it meets,
                // paying energy in each; onto other armor, which is resolved in turn; a shell with a fuse still
                // counts it down). The physical shell is retired by the hit patch.
                ShellInfo bounced = shell;
                bounced.Speed = Mathf.Sqrt(2f * energyOut / Mathf.Max(shell.Mass, 0.000001f));
                bounced.TumbleFromRicochet();
                if (bounced.TumbleDegPerM > shell.TumbleDegPerM)
                    ArmorFragmentsPlugin.Log.LogInfo(tag + "It leaves the bounce tumbling: side-on " + (90f / bounced.TumbleDegPerM).ToString("F1") + " m on");
                ShellFlight.Continue(point + n * SurfaceOffset, reflected, bounced, cannonTag, null, leaveOut,
                                     leadTime, 0f, RayKind.Ricochet, applyDamage, simulated, plate, true, bounces + 1,
                                     resolved);
                return ImpactOutcome.Ricochet;
            }

            // 1b) Shatter: the plate's face against the shell's nose, at this speed and angle (ArmorMaterial.ShatterChance). A
            //     shattered shell pushes only its pieces into the plate (part of its energy), does not go on whole, and its fuze is gone.
            float shatterChance = decision.ShatterChance;
            bool shattered = decision.Shattered;
            ArmorFragmentsPlugin.Log.LogInfo(
                tag + "Shatter check: plate face " + armorTag.FaceBhn.ToString("F0") + " BHN vs shell " + shell.Bhn.ToString("F0") +
                " BHN (quality " + shell.QualityPercent.ToString("F0") + "%" + (shell.ApCap ? ", AP cap" : "") + ") at " +
                shell.Speed.ToString("F0") + " m/s: chance " + (shatterChance * 100f).ToString("F0") + "%" +
                (shattered ? ", the shell SHATTERED" : ""));

            // 2) Does the shell have the energy to get through? The armor takes energy in proportion
            //    to its thickness (which grows as the hit gets more slanted) and to the shell's
            //    cross-section. What the armor does not take is left for the fragments.
            float shellEnergy = decision.EnergyIn;
            float effectiveThickness = decision.EffectiveMm;
            float absorbed = decision.Absorbed;
            // The marks are simulated with what reached the plate after the shatter roll: a shattered shell's pieces carry only part
            // of its energy, as if it struck slower.
            float markSpeed = shell.Speed * Mathf.Sqrt(Mathf.Clamp01(shellEnergy / Mathf.Max(shell.Energy, 1f)));
            string comparison = (shattered ? "shattered, " : "") + "shell " + EnergyModel.Kilojoules(shellEnergy) + " vs armor " +
                                EnergyModel.Kilojoules(absorbed) + " (" + effectiveThickness.ToString("F0") + " mm effective)";
            LastImpact.Absorbed = Mathf.Min(absorbed, shellEnergy);

            if (decision.Blocked)
            {
                LastImpact.Record(tag + "Blocked (" + comparison + ")", angle, Mathf.Min(armorTolerated, 90f), 0, 0, 0f);
                ArmorFragmentsPlugin.Log.LogInfo(tag + "Shell blocked by armor: " + comparison);
                if (LeavesMarks(simulated, applyDamage))
                    PlateDamageMaps.OnImpact(armor, armorTag, DamageKind.Blocked, point, facingNormal, direction,
                                             shell.CaliberMm * 0.001f, Mathf.Clamp01(shellEnergy / Mathf.Max(absorbed, 1f)), angle, leadTime,
                                             shell.Mass, markSpeed, 1f, simulated, 0f, shell.Profile, shell.ApCap, shattered,
                                             yawDeg: shell.YawDeg, penLength: shell.PenLengthMm * 0.001f);

                // What its push does to the plate's back: tears a disc off it, or cracks it (BackFace).
                if (LeavesMarks(simulated, applyDamage))
                    StoppedPush(armor, armorTag, shell, point, facingNormal, direction, Mathf.Clamp01(shellEnergy / Mathf.Max(absorbed, 1f)),
                                perFace, applyDamage, mask, leadTime, tag);

                // A shell with a fuse that the plate stops bursts where it stopped: on the plate's surface. An explosive shell that
                // shattered bursts there too: its filler goes off as the casing breaks up on the face.
                if ((shell.FuseRunning && !shattered) || (shattered && shell.Explosive))
                {
                    ShellInfo stopped = shell;
                    stopped.Speed = 0f;
                    BurstOnSurface(stopped, point, direction, normal, angle, applyDamage, simulated, leadTime,
                                   shattered ? "it shattered on the plate and its filler went off" : "the plate stopped it");
                }
                return ImpactOutcome.Blocked;
            }
            LastImpact.Residual = shellEnergy - absorbed;
            if (decision.Plugged)
                ArmorFragmentsPlugin.Log.LogInfo(tag + (shell.Core ? "The whole round" : "The shell") + " punched a full-caliber plug (" +
                    decision.PlugCaliberMm.ToString("F0") + " mm, " + (decision.Plug.PlugMassKg * 1000f).ToString("F0") + " g of plate): " +
                    (shell.Core ? "its body" : "it") + " pushed " + (decision.Plug.Pressure / 1e9f).ToString("F1") + " GPa, enough to shear up to " +
                    decision.Plug.MostMm.ToString("F0") + " mm of plate at this angle (" + armorTag.Thickness.ToString("F0") + " here); limit speed " +
                    decision.Plug.LimitSpeed.ToString("F0") + " m/s, it leaves at " + decision.Plug.ResidualSpeed.ToString("F0") + " m/s");

            // 3) It penetrates. The plate's brittleness decides how much of the leftover energy becomes
            //    fragments; the cloud decides where they go, how heavy each is, and how much each carries.
            CloudSummary cloud;
            FragmentSpec[] fragments = FragmentCloud.Generate(
                armorTag, shell, direction, normal, angle, shellEnergy - absorbed,
                absorbed, effectiveThickness, ArmorFragmentsPlugin.SimpleFragments.Value, out cloud);
            LastImpact.SetCloud(cloud);

            int partsHit;
            int ricochets;
            float totalDamage;
            Launch(fragments, point, leaveOut, null, applyDamage, mask, leadTime, RayKind.None,
                   out partsHit, out ricochets, out totalDamage, resolved);

            if (fragments.Length == 0)
                ArmorFragmentsPlugin.Log.LogInfo(tag + "No fragments: the plate sheds none " +
                    "(brittleness, thickness or leftover energy too low) (" +
                    EnergyModel.Kilojoules(shellEnergy - absorbed) + ")");
            else
                ArmorFragmentsPlugin.Log.LogInfo(
                    tag + "Fragment cloud: " + cloud.Count + " fragments in " + fragments.Length + " rays" +
                    (cloud.Multiplicity > 1.001f ? " (" + cloud.Multiplicity.ToString("F1") + " per ray)" : "") + ", " +
                    EnergyModel.Kilojoules(cloud.TotalEnergy) +
                    " and " + (cloud.TotalMass * 1000f).ToString("F0") + " g in total, speed ~" + cloud.Speed.ToString("F0") +
                    " m/s, spread " + cloud.SigmaX.ToString("F1") + " x " + cloud.SigmaY.ToString("F1") +
                    " deg, axis leaning " + cloud.AxisTiltDegrees.ToString("F1") + " deg");

            LastImpact.Record(tag + "Penetrated (" + comparison + "), " + fragments.Length + " rays", angle, Mathf.Min(armorTolerated, 90f),
                              partsHit, ricochets, totalDamage);

            ArmorFragmentsPlugin.Log.LogInfo(
                tag + "Fragments: " + partsHit + " of " + fragments.Length + " rays hit a part, " +
                ricochets + " ricochets, total damage " + totalDamage.ToString("F1") +
                (applyDamage ? "" : " (not applied)") + BounceText());

            // 3b) A sub-caliber core loses some of itself on the way through: the more of its energy the plate took, the more of it wears away
            //     (up to CoreErodedShare of it for one that only just gets through), and that metal flies on ahead of it in a narrow, fast
            //     cone. A carbide core that shattered goes on only as pieces: all of it, in a wider cone.
            float coreSpent = 0f;
            if (shell.Core)
            {
                float left = Mathf.Max(shellEnergy - absorbed - (fragments.Length > 0 ? cloud.TotalEnergy : 0f), 0f);
                float speedOut = Mathf.Sqrt(2f * left / Mathf.Max(shell.Mass, 0.000001f));
                // (A round that punched a plug: its body did the work, the core went through the hole whole.)
                float share = shattered ? 1f : decision.Plugged ? 0f : CoreErodedShare * Mathf.Clamp01(absorbed / Mathf.Max(shellEnergy, 1f));
                float lost = shell.PenMass * share;
                if (lost > 0.001f && speedOut > 50f)
                {
                    FragmentSpec[] pieces = CoreFragments(shell, direction, lost, speedOut, shattered);
                    int coreHit, coreBounces;
                    float coreDamage;
                    Launch(pieces, point, leaveOut, null, applyDamage, mask, leadTime, RayKind.None,
                           out coreHit, out coreBounces, out coreDamage, resolved);
                    coreSpent = 0.5f * lost * speedOut * speedOut;
                    ArmorFragmentsPlugin.Log.LogInfo(tag + (shattered ? "The shattered core flies on as " : "The core wore away ") +
                        (lost * 1000f).ToString("F0") + " g" + (shattered ? "" : " going through") + ": " + pieces.Length + " pieces at " +
                        speedOut.ToString("F0") + " m/s, " + coreHit + " hit a part, damage " + coreDamage.ToString("F1") +
                        (shell.CoreIncendiary ? " (burning uranium)" : ""));
                    if (!shattered)
                    {
                        // The core wears from its nose: it gets shorter by the share of it that went (and an eroding core's reach with it).
                        if (shell.CoreMass > 0.000001f) shell.PenLengthMm *= Mathf.Clamp01((shell.CoreMass - lost) / shell.CoreMass);
                        shell.CoreMass -= lost;
                        shell.Mass -= lost;
                    }
                }
            }

            // 3c) A punched-out plug flies on ahead of the shell, at its speed: one heavy piece of the plate (its energy is part of what the
            //     plate took).
            if (decision.Plugged && decision.Plug.PlugMassKg > 0.001f && decision.Plug.ResidualSpeed > 50f)
            {
                float v = decision.Plug.ResidualSpeed, m = decision.Plug.PlugMassKg;
                FragmentSpec[] plugPiece =
                {
                    new FragmentSpec
                    {
                        Direction = direction.normalized, Mass = m, Speed = v, Energy = 0.5f * m * v * v,
                        AreaCm2 = decision.Plug.PlugAreaCm2, Weight = 1f, Multiplicity = 1f,
                    },
                };
                int plugHit, plugBounces;
                float plugDamage;
                Launch(plugPiece, point, leaveOut, null, applyDamage, mask, leadTime, RayKind.None,
                       out plugHit, out plugBounces, out plugDamage, resolved);
                ArmorFragmentsPlugin.Log.LogInfo(tag + "The plug flies on: " + (m * 1000f).ToString("F0") + " g at " + v.ToString("F0") +
                    " m/s, " + (plugHit > 0 ? "it hit a part, damage " + plugDamage.ToString("F1") : "it hit nothing"));
            }

            if (LeavesMarks(simulated, applyDamage))
                PlateDamageMaps.OnImpact(armor, armorTag, DamageKind.Penetrated, point, facingNormal, direction,
                                         (decision.Plugged ? decision.PlugCaliberMm : shell.CaliberMm) * 0.001f, Mathf.Clamp01(absorbed / Mathf.Max(shellEnergy, 1f)), angle, leadTime,
                                         shell.Mass, markSpeed, 1f, simulated, EnergyModel.DeflectionDegrees(armorTag, shell, angle), shell.Profile, shell.ApCap, shattered,
                                         yawDeg: shell.YawDeg, penLength: shell.PenLengthMm * 0.001f);

            // 4) The shell is not spent by the plate: what the plate did not take and did not turn into
            //    fragments goes on, bent a little toward the plate's normal. (An explosive shell with a fuse
            //    carries its fuse in with it, and may burst inside; one without a fuse never gets here.)
            float spalled = (fragments.Length > 0 ? cloud.TotalEnergy : 0f) + coreSpent;
            if (shell.PenLengthMm > 0f) shell.AddPlateYaw(armorTag.Thickness, angle);   // the plate turns its axis a little (ShellInfo.YawDeg)
            if (shattered)
            {
                ArmorFragmentsPlugin.Log.LogInfo(tag + "The shattered shell does not go on whole: only the plate's fragments get through");
                if (shell.Explosive)   // its filler goes off on the face as it breaks up
                {
                    ShellInfo broken = shell;
                    broken.Speed = 0f;
                    BurstOnSurface(broken, point, direction, normal, angle, applyDamage, simulated, leadTime,
                                   "it shattered on the plate and its filler went off");
                }
                return ImpactOutcome.Penetrated;
            }
            ContinueAfterPlate(armor, armorTag, cannonTag, shell, point, direction, normal, angle,
                               shellEnergy, shellEnergy - absorbed - spalled, effectiveThickness,
                               applyDamage, simulated, leadTime, plate, tag, bounces, perFace);
            return ImpactOutcome.Penetrated;
        }

        // The shell has gone through 'armor' with 'energyAfter' joules left. It leaves the far side of the
        // plate (the collider's own thickness along its line), turned by the plate's deflection, and flies
        // on as a ballistic ray; if that meets another plate, the next one of the chain is resolved.
        //   timeAtPlate: seconds after the impact at which the shell reached this plate (the drawn ray's time)
        private static void ContinueAfterPlate(PartScript armor, ArmorTag armorTag, CannonTag cannonTag, ShellInfo shell,
                                               Vector3 point, Vector3 direction, Vector3 normal, float angle,
                                               float energyIn, float energyAfter, float effectiveThicknessMm,
                                               bool applyDamage, bool simulated, float timeAtPlate, int plate, string tag,
                                               int bounces, bool perFace)
        {
            // Does it stop here? (Too many plates already, or nothing left of its energy.)
            int maxPlates = Mathf.Max(1, ArmorFragmentsPlugin.MaxPlates.Value);
            string stoppedText = null;
            if (plate >= maxPlates)
                stoppedText = "Shell stopped after " + plate + " plate" + (plate == 1 ? "" : "s") +
                              " (the limit): " + EnergyModel.Kilojoules(energyAfter) + " left";
            else if (energyAfter <= energyIn * EnergyModel.StopFraction)
                stoppedText = "Shell spent in the plate (" + EnergyModel.Kilojoules(energyAfter) + " left)";

            // A solid shell that stops is done. One with a fuse still bursts where it stopped (below).
            if (stoppedText != null && !shell.FuseRunning)
            {
                ArmorFragmentsPlugin.Log.LogInfo(tag + stoppedText);
                return;
            }

            // Where it leaves the plate: how far the line goes inside the plate's colliders. A face of a per-face
            // block is a plate on the block's surface, as thick as its tag says (the block itself is hollow).
            const float stepBack = 0.05f;
            float inside;
            if (perFace)
            {
                inside = Mathf.Max(effectiveThicknessMm * 0.001f, 0.005f);
            }
            else
            {
                float entry;
                float exit;
                float chord = PartPhysics.Chord(armor, point - direction * stepBack, direction, 5f, out entry, out exit);
                inside = chord > 0.001f
                    ? Mathf.Max(exit - stepBack, 0.005f)
                    : Mathf.Max(effectiveThicknessMm * 0.001f, 0.005f);   // the colliders gave nothing: use the tag's thickness
            }

            // The shell's own time to cross the plate: slowing down, from what it had to what it keeps.
            float insideTime = inside / BallisticRay.VisualSpeed(0.5f * (energyIn + Mathf.Max(energyAfter, 0f)), shell.Mass);

            // The fuse counts the way the shell flies inside the plate too. If it runs out in there, or the shell
            // stops in there, the shell bursts inside the plate.
            if (shell.FuseRunning)
            {
                bool stopped = stoppedText != null;
                if (stopped || shell.FuseLeft <= inside)
                {
                    float into = stopped ? Mathf.Max(inside - 0.01f, 0f) : Mathf.Max(shell.FuseLeft, 0f);
                    float share = inside > 0.0001f ? Mathf.Clamp01(into / inside) : 1f;
                    float energyThere = Mathf.Lerp(energyIn, Mathf.Max(energyAfter, 0f), share);

                    ShellInfo burstShell = shell;
                    burstShell.Speed = Mathf.Sqrt(2f * Mathf.Max(energyThere, 0f) / Mathf.Max(shell.Mass, 0.000001f));
                    burstShell.FuseLeft = 0f;

                    ArmorFragmentsPlugin.Log.LogInfo(tag + (stopped ? stoppedText + "; " : "") + "it bursts inside plate " + plate);
                    // (A per-face plate has no collider of its own: the burst is just past its surface, and the
                    // fragments flying back meet the face like any other.)
                    Detonate(burstShell, point + direction * into, direction, perFace ? null : armor, applyDamage, simulated,
                             timeAtPlate + insideTime * share,
                             stopped ? "it stopped in the plate" : "its fuse ran out inside the plate");
                    return;
                }
            }

            // The plate turns it toward the plate's normal (into the plate, away from the shooter).
            float deflection = EnergyModel.DeflectionDegrees(armorTag, shell, angle);
            Vector3 facing = Vector3.Dot(normal, direction) > 0f ? -normal : normal;   // normal facing the shell
            Vector3 newDirection = Vector3.RotateTowards(direction, -facing, deflection * Mathf.Deg2Rad, 0f).normalized;

            ShellInfo next = shell;
            next.Speed = Mathf.Sqrt(2f * energyAfter / Mathf.Max(shell.Mass, 0.000001f));
            // (The ray below starts on the plate's front surface, so its fuse counts from there: the plate's own
            // thickness is part of the ray's length, not taken off first.)
            if (shell.FuseRunning) next.FuseLeft = Mathf.Max(shell.FuseLeft, 0f);

            LastImpact.ShellAfter = energyAfter;
            LastImpact.Deflection = Vector3.Angle(direction, newDirection);

            ArmorFragmentsPlugin.Log.LogInfo(
                tag + "Shell goes through plate " + plate + " with " + EnergyModel.Kilojoules(energyAfter) + " of " +
                EnergyModel.Kilojoules(energyIn) + ", turned " + LastImpact.Deflection.ToString("F1") + " deg" +
                (shell.YawDeg > 0.05f ? ", axis yawed " + shell.YawDeg.ToString("F1") + " deg (strikes " + shell.PenCaliberMm.ToString("F0") + " mm wide)" : "") +
                (shell.TumbleDegPerM > 0.5f ? ", turning " + shell.TumbleDegPerM.ToString("F0") + " deg a meter" : "") +
                (shell.Core ? ", core " + (shell.CoreMass * 1000f).ToString("F0") + " g, body " + ((shell.Mass - shell.CoreMass) * 1000f).ToString("F0") + " g left" : ""));

            // The ray restarts on the plate's FRONT surface, where the shell went in, with the plate ignored, not
            // past its back face. A part touching the back face (an ammo rack behind the armor) has its surface
            // right there, and a ray that starts inside a collider never sees it. Starting on the front surface
            // works whatever the plate's thickness, in the 3D model or in its tag. A per-face block is not ignored:
            // only the face just gone through is, and the shell goes on to meet its other faces.
            ShellFlight.Continue(point, newDirection, next, cannonTag,
                                 null, perFace ? null : armor, timeAtPlate, 0f, RayKind.None,
                                 applyDamage, simulated, plate + 1, true, bounces, perFace ? armor : null);
        }

        // An explosive shell bursts on the surface it touches (HE, or an APHE whose fuse has run out or that the
        // armor has stopped): just outside it, so the fragments that fly inward have to get through it.
        //   speed of 'shell' is its speed at the touch (0 if the armor stopped it)
        // A HEAT shell, or its jet, at a plate (HeatJet). The shell's nose fuze sets the charge off on the face: its body bursts there, outside,
        // and the jet forms. The jet goes through if it has the depth for the plate (no ricochet, no shatter: a jet neither skids nor breaks),
        // throws a narrow cone of spall behind it and goes on with what it has left; otherwise the plate stops it in a deep, narrow crater.
        private static ImpactOutcome HeatImpact(PartScript armor, ArmorTag armorTag, CannonTag cannonTag, ShellInfo shell, Vector3 point,
                                                Vector3 direction, Vector3 normal, Vector3 facingNormal, float angle, bool applyDamage,
                                                bool simulated, float leadTime, int plate, int bounces, PartScript leaveOut,
                                                PartScript resolved, int mask, string tag)
        {
            ShellInfo jet = shell;
            bool splash = !shell.JetFormed;   // the plate the charge goes off on gets the jet's splash around the hole
            if (!shell.JetFormed)
            {
                // A glancing nose may skid off before its fuze fires (HeatJet.FuzeChance): the shell bounces off as a dud.
                float fuze = HeatJet.FuzeChance(angle);
                if (fuze < 1f && Random.value >= fuze)
                {
                    Vector3 n = facingNormal;
                    Vector3 reflected = Vector3.Reflect(direction, n).normalized;
                    float energyOut = EnergyModel.RicochetEnergyOut(shell.Energy, angle);
                    if (LeavesMarks(simulated, applyDamage))
                        PlateDamageMaps.OnImpact(armor, armorTag, DamageKind.Ricochet, point, n, reflected, shell.CaliberMm * 0.001f,
                                                 1f - energyOut / Mathf.Max(shell.Energy, 1f), angle, leadTime, 0f, 0f, 1f, simulated);
                    LastImpact.Record(tag + "HEAT fuze did not fire: skidded off", angle, HeatJet.FuzeSureDegrees, 0, 1, 0f);
                    ArmorFragmentsPlugin.Log.LogInfo(tag + "HEAT fuze did not fire at " + angle.ToString("F0") + " deg (chance it fires " +
                                                     (fuze * 100f).ToString("F0") + "%): the shell skids off as a dud");
                    ShellInfo dud = shell;
                    dud.Heat = false;
                    dud.Explosive = false;
                    dud.FillerFraction = 0f;
                    dud.Speed = Mathf.Sqrt(2f * energyOut / Mathf.Max(shell.Mass, 0.000001f));
                    ShellFlight.Continue(point + n * SurfaceOffset, reflected, dud, cannonTag, null, leaveOut, leadTime, 0f,
                                         RayKind.Ricochet, applyDamage, simulated, plate, true, bounces + 1, resolved);
                    return ImpactOutcome.Ricochet;
                }

                BurstOnSurface(shell, point, direction, normal, angle, applyDamage, simulated, leadTime, "its nose fuze set off the shaped charge");
                jet = HeatJet.Form(shell, point);
            }

            float standoffCD = HeatJet.StandoffAt(jet, point);
            float standoff = HeatJet.StandoffFactor(standoffCD, jet.BreakupCD);
            float depth = jet.JetMm * standoff;
            float cost = HeatJet.PlateCostMm(armorTag, angle);
            ArmorFragmentsPlugin.Log.LogInfo(tag + "HEAT jet at plate " + plate + ": " + depth.ToString("F0") + " mm of jet" +
                " (" + (standoff * 100f).ToString("F0") + "% at " + standoffCD.ToString("F1") + " charge widths from the charge)" +
                " against " + cost.ToString("F0") + " mm of plate (" + armorTag.Thickness.ToString("F0") + " mm at " + angle.ToString("F0") + " deg)");
            float jetWidth = jet.CaliberMm * 0.001f;
            LastImpact.ShellEnergy = jet.Energy;

            if (depth <= cost)
            {
                LastImpact.Absorbed = jet.Energy;
                LastImpact.Record(tag + "HEAT jet stopped (" + depth.ToString("F0") + " of " + cost.ToString("F0") + " mm)", angle, 90f, 0, 0, 0f);
                if (LeavesMarks(simulated, applyDamage))
                    PlateDamageMaps.OnImpact(armor, armorTag, DamageKind.Blocked, point, facingNormal, direction, jetWidth,
                                             Mathf.Clamp01(depth / Mathf.Max(cost, 1f)), angle, leadTime, 0f, 0f, 1f, simulated, heatJet: splash,
                                             craterDepth: depth * Mathf.Cos(angle * Mathf.Deg2Rad) * 0.001f);
                return ImpactOutcome.Blocked;
            }

            // Through: what it used of its depth here, and what it carries on.
            float left = (depth - cost) / depth;
            float leftover = jet.Energy * left;
            LastImpact.Absorbed = jet.Energy - leftover;
            LastImpact.Residual = leftover;

            CloudSummary cloud;
            FragmentSpec[] fragments = FragmentCloud.Generate(armorTag, jet, direction, normal, angle, leftover, jet.Energy - leftover, cost,
                                                              ArmorFragmentsPlugin.SimpleFragments.Value, out cloud);
            LastImpact.SetCloud(cloud);
            int partsHit, ricochets;
            float totalDamage;
            Launch(fragments, point, leaveOut, null, applyDamage, mask, leadTime, RayKind.None, out partsHit, out ricochets, out totalDamage, resolved);
            LastImpact.Record(tag + "HEAT jet through (" + depth.ToString("F0") + " of " + cost.ToString("F0") + " mm), " + fragments.Length + " rays",
                              angle, 90f, partsHit, ricochets, totalDamage);
            ArmorFragmentsPlugin.Log.LogInfo(tag + "HEAT jet through: " + (left * 100f).ToString("F0") + "% of its depth left; behind the plate " +
                                             fragments.Length + " rays, " + partsHit + " parts hit, damage " + totalDamage.ToString("F1"));
            if (LeavesMarks(simulated, applyDamage))
                PlateDamageMaps.OnImpact(armor, armorTag, DamageKind.Penetrated, point, facingNormal, direction, jetWidth,
                                         Mathf.Clamp01(cost / depth), angle, leadTime, 0f, 0f, 1f, simulated, heatJet: splash);

            jet.JetMm = Mathf.Max(jet.JetMm - cost / Mathf.Max(standoff, 0.01f), 0f);
            jet.Speed = HeatJet.JetSpeed * Mathf.Sqrt(left);
            ShellFlight.Continue(point + direction * SurfaceOffset, direction, jet, cannonTag, null, leaveOut, leadTime, 0f,
                                 RayKind.None, applyDamage, simulated, plate + 1, true, bounces, resolved);
            return ImpactOutcome.Penetrated;
        }

        public static void BurstOnSurface(ShellInfo shell, Vector3 point, Vector3 direction, Vector3 normal,
                                          float angle, bool applyDamage, bool simulated, float leadTime, string why)
        {
            Vector3 facing = Vector3.Dot(normal, direction) > 0f ? -normal : normal;   // the side the shell came from
            Detonate(shell, point + facing * SurfaceOffset, direction, null, applyDamage, simulated, leadTime, why, angle);
        }

        // The shell bursts at 'point', flying along 'direction' at shell.Speed (0 if it had stopped): its casing
        // goes out as fragments in all directions, each carrying the shell's own motion plus the explosion's
        // (see DetonationCloud).
        //   inside: the part the burst is inside of, if any: the fragments cross it on their way out
        //   delay:  seconds after the impact at which it happens (when the shell's ray gets there)
        //   angle:  the hit angle to show in the panel (negative: keep what is there)
        public static void Detonate(ShellInfo shell, Vector3 point, Vector3 direction, PartScript inside,
                                    bool applyDamage, bool simulated, float delay, string why, float angle = -1f)
        {
            BeginBatch();
            try
            {
                DetonateCore(shell, point, direction, inside, applyDamage, simulated, delay, why, angle);
            }
            finally
            {
                EndBatch();
            }
        }

        private static void DetonateCore(ShellInfo shell, Vector3 point, Vector3 direction, PartScript inside,
                                         bool applyDamage, bool simulated, float delay, string why, float angle)
        {
            string tag = simulated ? "[SIM] " : "";
            CloudSummary cloud;
            FragmentSpec[] fragments = DetonationCloud.Generate(shell, direction, out cloud);
            LastImpact.SetCloud(cloud);

            int mask = -1 & ~LayerMask.GetMask("WorldSpaceUI");
            int partsHit;
            int ricochets;
            float totalDamage;
            Launch(fragments, point, null, inside, applyDamage, mask, delay, RayKind.Detonation,
                   out partsHit, out ricochets, out totalDamage);

            string kind = shell.Hesh ? "HESH" : Ammunition.NameOf(shell.Kind);
            LastImpact.Record(tag + "Burst (" + kind + ": " + why + "), " + fragments.Length + " rays",
                              angle >= 0f ? angle : LastImpact.Angle, angle >= 0f ? 0f : LastImpact.Tolerated,
                              partsHit, ricochets, totalDamage);

            ArmorFragmentsPlugin.Log.LogInfo(
                tag + kind + " burst (" + why + "): " + cloud.Count + " fragments in " + fragments.Length + " rays" +
                (cloud.Multiplicity > 1.001f ? " (" + cloud.Multiplicity.ToString("F1") + " per ray)" : "") + ", " +
                EnergyModel.Kilojoules(cloud.TotalEnergy) + " and " + (cloud.TotalMass * 1000f).ToString("F0") +
                " g of casing, speed ~" + cloud.Speed.ToString("F0") + " m/s, filler " +
                (shell.FillerFraction * 100f).ToString("F1") + " %, casing brittleness " +
                (shell.Brittleness * 100f).ToString("F0") + " %, shell speed " + shell.Speed.ToString("F0") + " m/s");
            ArmorFragmentsPlugin.Log.LogInfo(
                tag + "Burst fragments: " + partsHit + " of " + fragments.Length + " rays hit a part, " +
                ricochets + " ricochets, total damage " + totalDamage.ToString("F1") +
                (applyDamage ? "" : " (not applied)") + BounceText());

            BlastPlates(shell, point, mask, applyDamage, simulated, delay, tag);

            // The blast's pressure on the parts around it (AmmoRacks.PressureDamage: armor in the way shields them, unless this burst opened it).
            float charge = BlastCharge(shell);
            if (applyDamage && !simulated && charge > 0f)
            {
                AmmoRacks.BlastResult r = AmmoRacks.PressureDamage(point, charge, null, null, Attacker, BlastBreached);
                ArmorFragmentsPlugin.Log.LogInfo(tag + "Burst blast: " + charge.ToString("F2") + " kg of TNT; wrecks within " + r.WreckWithin.ToString("F1") +
                                                 " m, damages out to " + r.Reach.ToString("F1") + " m; damaged " + r.Others + " part(s) of " +
                                                 r.OtherVehicles + " vehicle(s)" +
                                                 (r.Shielded > 0 ? "; " + r.Shielded + " part(s) in range saved by armor in the way" : ""));
            }
        }

        // The filler as kg of TNT.
        private static float BlastCharge(ShellInfo shell)
        {
            return shell.Mass * shell.FillerFraction * (shell.FillerStrength > 0f ? shell.FillerStrength : 1f);
        }

        // ---- The blast on the plates around a burst (ContactBlast) ----

        private struct BlastPlate
        {
            public RayEvent Event;
            public float Mm;
        }

        private static readonly List<RayEvent> BlastEvents = new List<RayEvent>();
        private static readonly Dictionary<long, BlastPlate> BlastFound = new Dictionary<long, BlastPlate>();
        private static readonly HashSet<PartScript> BlastBreached = new HashSet<PartScript>();   // the plates the last burst opened (its pressure goes in)
        private const int BlastDirections = 64;

        // Every armor plate (or armored face) within ContactBlast.ReachRadii charge radii of the burst, found along lines spread evenly
        // around it (the first armor each line meets), is judged on its own: blown through, scabbed, bulged or only dished, and the metal a
        // breach or a scab throws in flies on from its back.
        private static void BlastPlates(ShellInfo shell, Vector3 point, int mask, bool applyDamage, bool simulated, float delay, string tag)
        {
            BlastBreached.Clear();
            float charge = BlastCharge(shell);
            if (charge < 0.005f) return;
            float reach = ContactBlast.ReachRadii * ContactBlast.ChargeRadius(charge);
            float caliber = Mathf.Max(shell.CaliberMm, 1f);
            float length = shell.PenLengthMm > caliber ? shell.PenLengthMm : caliber * ShellDesign.DefaultLength;

            BlastFound.Clear();
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < BlastDirections; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / BlastDirections, ring = Mathf.Sqrt(1f - y * y), turn = golden * i;
                Vector3 dir = new Vector3(Mathf.Cos(turn) * ring, y, Mathf.Sin(turn) * ring);
                foreach (RayEvent e in RayEvents.Gather(point, dir, reach, null, null, BlastEvents))
                {
                    if (e.Part == null) break;            // the ground: nothing behind it
                    if (e.Armor == null || e.Open) continue;
                    Vector3 outward = Vector3.Dot(e.Normal, point - e.Point) >= 0f ? e.Normal : -e.Normal;
                    float mm = PlateDamageMaps.WeakenedMm(e.Part, e.Face ? e.Mm : e.Armor.Thickness, e.Point, outward);   // as it is there: dents and scabs thin it
                    long key = ((long)e.Part.GetInstanceID() << 8) ^ (e.Face ? e.FaceIndex + 1 : 0);
                    BlastPlate known;
                    if (!BlastFound.TryGetValue(key, out known) || e.Distance < known.Event.Distance)
                        BlastFound[key] = new BlastPlate { Event = e, Mm = mm };
                    break;                                // the first armor along this line takes the blast
                }
            }

            foreach (BlastPlate found in BlastFound.Values)
            {
                RayEvent e = found.Event;
                float distance = Mathf.Max(e.Distance - 1.5f * SurfaceOffset, 0f);   // (a burst is set a hair off the face it hit: that one is in contact)
                float backDamage = BackFace.DamageAt(e.Part, e.Point);
                ContactBlast.Result r = ContactBlast.Judge(charge, caliber, length, distance, found.Mm, e.Armor.HardnessBhn, shell.Hesh && shell.HeshPat,
                                                           backDamage);
                if (r.Kind == ContactBlast.Outcome.None) continue;
                // A contact shock that did not tear the back still cracks it: the next one there needs less.
                float backDamageNow = backDamage;
                if (r.Contact && (r.Kind == ContactBlast.Outcome.Bulge || r.Kind == ContactBlast.Outcome.Surface) && LeavesMarks(simulated, applyDamage))
                    backDamageNow = BackFace.Shock(e.Part, e.Point, 0.5f * r.MarkMm * 0.001f, r.BackShare);
                if (r.Kind == ContactBlast.Outcome.Breach) BlastBreached.Add(e.Part);

                Vector3 n = Vector3.Dot(e.Normal, point - e.Point) >= 0f ? e.Normal : -e.Normal;   // the side the blast is on
                ArmorTag plate = e.Face ? e.Armor.Plate(found.Mm) : e.Armor;
                string name = PlainName(e.Part) + (e.Face ? " (" + found.Mm.ToString("F0") + " mm face)" : "");

                if (LeavesMarks(simulated, applyDamage))
                {
                    DamageKind kind = r.Kind == ContactBlast.Outcome.Breach ? DamageKind.BlastHole
                                    : r.Kind == ContactBlast.Outcome.Scab ? DamageKind.Scab
                                    : r.Kind == ContactBlast.Outcome.Bulge ? DamageKind.BlastBulge
                                    : DamageKind.Burst;
                    // A plate in contact is marked where the charge sat (the one the shell burst on already has its dish, from the hit).
                    // A plate at a distance is pushed in as a whole over the loaded area: a smooth dish as deep as its deflection, no scorch;
                    // one torn open also has the torn hole in its middle.
                    if (r.Contact)
                    {
                        if (kind != DamageKind.Burst)
                            PlateDamageMaps.OnImpact(e.Part, plate, kind, e.Point, n, -n, r.MarkMm * 0.001f, Mathf.Clamp01(r.Severity),
                                                     0f, delay, 0f, 0f, 1f, simulated, craterDepth: r.ScabDepthMm * 0.001f);
                    }
                    else
                    {
                        if (kind == DamageKind.BlastHole)
                            PlateDamageMaps.OnImpact(e.Part, plate, kind, e.Point, n, -n, r.MarkMm * 0.001f, Mathf.Clamp01(r.Severity),
                                                     0f, delay, 0f, 0f, 1f, simulated);
                        PlateDamageMaps.OnImpact(e.Part, plate, DamageKind.Flex, e.Point, n, -n, r.DishRadiusM, Mathf.Clamp01(r.Severity),
                                                 0f, delay, 0f, 0f, 1f, simulated, craterDepth: r.DeflectionMm * 0.001f);
                    }
                }

                string text = tag + "Blast on '" + name + "' at " + (distance * 100f).ToString("F0") + " cm: " + ContactBlast.Describe(r) +
                              ": " + ContactBlast.Name(r.Kind, r.Contact) +
                              (r.ScabLayers > 0 ? (r.Kind == ContactBlast.Outcome.Breach ? " by its scabs" : "") + " (" + r.ScabLayers + " layer" +
                                                  (r.ScabLayers > 1 ? "s" : "") + ", " + r.ScabDepthMm.ToString("F0") + " mm deep)" : "") +
                              (r.Contact && r.Kind != ContactBlast.Outcome.Breach
                                  ? " (shock at the back " + (r.BackShare * 100f).ToString("F0") + "% of its spall strength" +
                                    (backDamage > 0.001f ? ", already " + (backDamage * 100f).ToString("F0") + "% cracked" : "") +
                                    (backDamageNow > backDamage + 0.001f ? ", now " + (backDamageNow * 100f).ToString("F0") + "% cracked" : "") + ")"
                                  : "");
                if (r.Pieces > 0 && r.PieceMassKg > 0.001f && r.PieceSpeed > 30f)
                    text += "; " + ThrowPlate(e.Part, e.Face, e.Point, n, found.Mm, r.Pieces, r.PieceMassKg, r.PieceSpeed,
                                              (r.Kind == ContactBlast.Outcome.Breach ? 35f : 25f), applyDamage, mask, delay);
                ArmorFragmentsPlugin.Log.LogInfo(text);
            }
        }

        // A shell the plate stopped 'reach' of the way through pushes on the steel left ahead of its nose (BackFace.Push): the back tears off
        // as a disc where that push beats its spall strength (earlier damage included); otherwise the push adds to the damage there.
        private static void StoppedPush(PartScript armor, ArmorTag plate, ShellInfo shell, Vector3 point, Vector3 facingNormal, Vector3 direction,
                                        float reach, bool face, bool applyDamage, int mask, float delay, string tag)
        {
            float damage = BackFace.DamageAt(armor, point);
            BackFace.Stopped s = BackFace.Push(reach, plate.Thickness, shell.PenCaliberMm, plate.HardnessBhn, damage);
            string text = tag + "Back of the plate: " + s.LigamentMm.ToString("F0") + " mm left ahead of the nose, its push reaches the back at " +
                          (s.BackPressure / 1e9f).ToString("F2") + " GPa against a spall strength of " + (s.Spall / 1e9f).ToString("F2") + " GPa" +
                          (damage > 0.001f ? " (already " + (damage * 100f).ToString("F0") + "% cracked)" : "");
            if (s.Disc)
            {
                PlateDamageMaps.OnImpact(armor, plate, DamageKind.BackDisc, point, facingNormal, direction, 2f * s.DiscRadiusM, 1f,
                                         0f, delay, 0f, 0f, 1f, false, craterDepth: s.DiscThicknessM);
                text += ": a disc " + (s.DiscRadiusM * 2000f).ToString("F0") + " mm across tore off the back";
                if (s.DiscMassKg > 0.001f && s.DiscSpeed > 30f)
                    text += "; " + ThrowPlate(armor, face, point, facingNormal, plate.Thickness, StoppedDiscPieces, s.DiscMassKg, s.DiscSpeed, 25f,
                                              applyDamage, mask, delay);
            }
            else
            {
                float now = BackFace.Shock(armor, point, 0.0005f * shell.PenCaliberMm + 0.001f * s.LigamentMm, s.BackPressure / Mathf.Max(s.Spall, 1f));
                if (now <= damage + 0.001f) return;   // too weak to crack it
                text += ": it cracks the back, now " + (now * 100f).ToString("F0") + "% cracked";
            }
            ArmorFragmentsPlugin.Log.LogInfo(text);
        }

        private const int StoppedDiscPieces = 6;

        // Metal torn off a plate (blown through, scabbed, a disc off its back) flies off its back, away from the side 'n' faces, in a cone
        // 'spreadDegrees' wide. Returns the log text.
        private static string ThrowPlate(PartScript part, bool face, Vector3 point, Vector3 n, float plateMm, int count, float massKg, float speed, float spreadDegrees,
                                         bool applyDamage, int mask, float delay)
        {
            float each = massKg / count;
            float diameter = Mathf.Pow(6f * each / (7850f * Mathf.PI), 1f / 3f);
            float spread = spreadDegrees * Mathf.Deg2Rad;
            Vector3 axis = -n;
            Vector3 side = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            FragmentSpec[] pieces = new FragmentSpec[count];
            for (int i = 0; i < pieces.Length; i++)
            {
                float off = spread * Mathf.Sqrt(Random.value);
                Vector3 dir = Quaternion.AngleAxis(off * Mathf.Rad2Deg, Quaternion.AngleAxis(Random.Range(0f, 360f), axis) * side) * axis;
                float v = speed * Random.Range(0.8f, 1f);
                float m = each * Random.Range(0.6f, 1.4f);
                pieces[i] = new FragmentSpec
                {
                    Direction = dir.normalized, Mass = m, Speed = v, Energy = 0.5f * m * v * v,
                    AreaCm2 = Mathf.PI * 0.25f * diameter * diameter * 10000f, Weight = 1f, Multiplicity = 1f,
                };
            }
            Vector3 back = point + axis * (plateMm * 0.001f + 0.005f);
            int hit, bounces;
            float damage;
            Launch(pieces, back, face ? null : part, null, applyDamage, mask, delay, RayKind.None,
                   out hit, out bounces, out damage, face ? part : null);
            return pieces.Length + " pieces of plate (" + (massKg * 1000f).ToString("F0") + " g) fly in at " +
                   speed.ToString("F0") + " m/s, " + hit + " hit a part, damage " + damage.ToString("F1");
        }

        // What the fragments of the cloud being launched bounced off: one entry per kind of surface, with how many
        // bounces and their steepest and shallowest angles (for the log).
        private sealed class BounceCount
        {
            public int Count;
            public float MinAngle = 90f, MaxAngle;
        }

        private static readonly Dictionary<string, BounceCount> Bounces = new Dictionary<string, BounceCount>();

        private static void CountBounce(RayEvent e, float angle)
        {
            string label;
            if (e.Part == null)
                label = "not a part (ground or scenery)";
            else if (e.Face)
                label = ArmorFaces.Names[e.FaceIndex] + " face (" + e.Mm.ToString("0", CultureInfo.InvariantCulture) +
                        " mm) of '" + PlainName(e.Part) + "' from " + (e.Leaving ? "inside" : "outside");
            else if (e.Armor != null)
                label = "whole-block armor '" + PlainName(e.Part) + "' (" +
                        e.Armor.Thickness.ToString("0", CultureInfo.InvariantCulture) + " mm)";
            else
                label = "part '" + PlainName(e.Part) + "'";

            BounceCount count;
            if (!Bounces.TryGetValue(label, out count))
            {
                count = new BounceCount();
                Bounces[label] = count;
            }
            count.Count++;
            count.MinAngle = Mathf.Min(count.MinAngle, angle);
            count.MaxAngle = Mathf.Max(count.MaxAngle, angle);
        }

        // The part's name without its tags.
        private static string PlainName(PartScript part)
        {
            string name = part.Part != null ? part.Part.Name : part.name;
            if (string.IsNullOrEmpty(name)) return "?";
            int tag = name.IndexOf('[');
            string plain = tag > 0 ? name.Substring(0, tag).Trim() : name;
            return plain.Length > 0 ? plain : name;
        }

        // "; bounced off: Right face (20 mm) of 'Fuselage' from inside x14 at 81-88 deg, part 'Fuel Tank' x3 at 64-70 deg"
        private static string BounceText()
        {
            if (Bounces.Count == 0) return "";
            StringBuilder text = new StringBuilder("; bounced off: ");
            bool first = true;
            foreach (KeyValuePair<string, BounceCount> entry in Bounces.OrderByDescending(x => x.Value.Count))
            {
                if (!first) text.Append(", ");
                first = false;
                BounceCount c = entry.Value;
                text.Append(entry.Key).Append(" x").Append(c.Count).Append(" at ")
                    .Append(c.MinAngle.ToString("F0", CultureInfo.InvariantCulture));
                if (c.MaxAngle - c.MinAngle >= 0.5f)
                    text.Append('-').Append(c.MaxAngle.ToString("F0", CultureInfo.InvariantCulture));
                text.Append(" deg");
            }
            return text.ToString();
        }

        // The most of a sub-caliber core that wears away going through a plate (when the plate takes nearly all its energy).
        private const float CoreErodedShare = 0.5f;
        private const int CoreErodedPieces = 8;
        private const int CoreShatteredPieces = 14;
        private const float CoreErodedSpreadDegrees = 6f;
        private const float CoreShatteredSpreadDegrees = 15f;

        // The pieces of a core ('mass' kg of it) flying on at 'speed' around 'direction': chunks of the core's metal, equal in mass.
        private static FragmentSpec[] CoreFragments(ShellInfo shell, Vector3 direction, float mass, float speed, bool shattered)
        {
            int count = shattered ? CoreShatteredPieces : CoreErodedPieces;
            float spread = (shattered ? CoreShatteredSpreadDegrees : CoreErodedSpreadDegrees) * Mathf.Deg2Rad;
            float density = shell.CoreDensity > 0f ? shell.CoreDensity : 7850f;
            float each = mass / count;
            float diameter = Mathf.Pow(6f * each / density / Mathf.PI, 1f / 3f);   // a ball of that metal
            Vector3 axis = direction.normalized;
            Vector3 side = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            FragmentSpec[] pieces = new FragmentSpec[count];
            for (int i = 0; i < count; i++)
            {
                float off = spread * Mathf.Sqrt(Random.value);
                Vector3 dir = Quaternion.AngleAxis(off * Mathf.Rad2Deg, Quaternion.AngleAxis(Random.Range(0f, 360f), axis) * side) * axis;
                float v = speed * Random.Range(0.85f, 1f);
                pieces[i] = new FragmentSpec
                {
                    Direction = dir.normalized,
                    Mass = each,
                    Speed = v,
                    Energy = 0.5f * each * v * v,
                    AreaCm2 = Mathf.PI * 0.25f * diameter * diameter * 10000f,
                    Weight = 1f,
                    Multiplicity = 1f,
                };
            }
            return pieces;
        }

        // Sends every fragment of a cloud flying from 'point' and follows each one.
        //   ignore:      a part the fragments do not meet on their first stretch (the whole-block plate they came out of)
        //   inside:      a part the point is inside of: every fragment crosses it first
        //   delay:       seconds after the impact at which they leave
        //   firstMarker: the bubble drawn at 'point' (once: on the first fragment's ray)
        //   resolved:    a per-face block whose face the fragments came out of (that face is not met again)
        private static void Launch(FragmentSpec[] fragments, Vector3 point, PartScript ignore, PartScript inside,
                                   bool applyDamage, int mask, float delay, RayKind firstMarker,
                                   out int partsHit, out int ricochets, out float totalDamage,
                                   PartScript resolved = null)
        {
            partsHit = 0;
            ricochets = 0;
            totalDamage = 0f;
            Bounces.Clear();
            bool draw = RayDrawer.Wanted;

            // Every ray ends in a bubble (a little sphere object). With hundreds of rays that would be hundreds of
            // objects at once, so a big cloud only gives some of its rays their bubbles.
            int bubbleStride = Mathf.Max(1, Mathf.CeilToInt(fragments.Length / (float)MaxBubblesPerCloud));

            for (int i = 0; i < fragments.Length; i++)
            {
                // As thick as the fragment is wide.
                RayPath path = new RayPath { Width = RayPath.DiameterOf(fragments[i].AreaCm2) };
                path.Add(point, i == 0 ? firstMarker : RayKind.None);

                // The fragment flies with its own energy, mass and size.
                Slug slug = new Slug
                {
                    Energy = fragments[i].Energy,
                    Mass = fragments[i].Mass,
                    AreaM2 = fragments[i].AreaCm2 * 0.0001f,
                    Multiplicity = Mathf.Max(fragments[i].Multiplicity, 1f),
                };
                TraceResult r = TraceRay(path, point, fragments[i].Direction, 0f, 0, ignore, inside, applyDamage,
                                         mask, delay, slug, resolved);
                if (draw)
                {
                    if (i % bubbleStride != 0)
                        for (int m = 1; m < path.Markers.Count; m++) path.Markers[m] = RayKind.None;
                    RayDrawer.Animate(path, delay);
                }

                if (r.HitPart) partsHit++;
                ricochets += r.Ricochets;
                totalDamage += r.Damage;
            }
        }

        // The shell itself leaves energy in every ordinary part it flew through: that is their damage.
        // 'skip' is a part that already took the game's own impact damage (a real shell's first contact).
        // Returns the damage (applied or not). startDelay: seconds after the impact at which the ray started.
        // shellCaliberMm: the shell's width, so an ammo rack sees it as a tube, not a thin line.
        public static float DepositCrossings(BallisticRay.Result ray, Vector3 from, Vector3 direction,
                                             PartScript skip, bool applyDamage, float startDelay, float shellCaliberMm = 0f)
        {
            TraceResult total = default;
            if (applyDamage) PartDecals.FromCrossings(ray, from, direction, shellCaliberMm);   // the holes it leaves in the parts it goes through
            BeginBatch();
            depositingShell = true;   // an ammo rack treats the shell itself as a direct hit
            shellRadius = Mathf.Max(shellCaliberMm, 0f) * 0.0005f;   // mm of caliber -> m of radius
            try
            {
                foreach (BallisticRay.Crossed crossing in ray.Crossings)
                {
                    if (crossing.Part == null || crossing.Part == skip) continue;
                    shellEnergyIn = crossing.EnergyIn;   // what the shell carries into this part (an ammo rack's direct hit)
                    Deposit(crossing.Part, crossing.Dissipated, from + direction * crossing.Distance, direction,
                            applyDamage, startDelay + crossing.ArrivalTime, ref total);
                }
            }
            finally
            {
                depositingShell = false;
                shellEnergyIn = 0f;
                shellRadius = 0f;
                EndBatch();
            }
            return total.Damage;
        }

        // What a flying piece of metal carries: its energy, mass and cross-section.
        private struct Slug
        {
            public float Energy;   // joules
            public float Mass;     // kilograms
            public float AreaM2;   // square meters
            // How many real fragments the ray stands for (1 = just this one). Energy, mass and area are of ONE
            // of them (that is what decides how far it goes); what it leaves in the parts is times this.
            public float Multiplicity;
        }

        // Follows one piece (a fragment, or a ricocheted shell) and records its route in 'path'.
        // It flies straight; each surface it meets either throws it back (a ricochet, if the hit is
        // grazing enough) or lets it in:
        //   - not a part (the ground...): it stops;
        //   - a part: it crosses it (the distance inside comes from the colliders), leaving energy
        //     behind (that energy is the part's damage), and carries on with what is left, up to
        //     MaxPartsPerFragment parts, until its energy runs out;
        //   - an armored face of a per-face block, from outside or from inside: it pays that plate's thickness
        //     (longer the more slanted) and carries on. An open face is not a surface: the piece flies through
        //     it and through the inside of the block without touching anything.
        // Each bounce consumes one of MaxRicochets, and each part or plate crossed one of the parts allowed,
        // so the loop always ends.
        // The path also gets a drawn speed for every stretch (the real speed from the energy times the
        // visual multiplier), so the ray slows down as it loses energy; the same speeds give the moment
        // each part is touched, for the X-ray view.
        //   origin:   where the first segment starts
        //   ignore:   a part to skip on the first segment only (whole-block armor itself)
        //   startInside: a part the ray starts inside (a burst inside it): the ray crosses it first. (Inside a
        //               per-face block there is nothing to cross: its faces are met like any others.)
        //   bounces:  ricochets this ray already had
        //   traveled: distance already covered, counts toward MaxRange
        //   timeOffset: seconds from the start of the shot until this ray starts moving
        //   resolved: a per-face block whose face the ray starts on (that face is not met again)
        private static TraceResult TraceRay(RayPath path, Vector3 origin, Vector3 dir,
                                            float traveled, int bounces, PartScript ignore, PartScript startInside,
                                            bool applyDamage, int mask, float timeOffset, Slug slug,
                                            PartScript resolved = null)
        {
            if (ArmorFaces.IsPerFace(startInside)) startInside = null;

            TraceResult result = default;
            int maxBounces = ArmorFragmentsPlugin.MaxRicochets.Value;
            int maxParts = ArmorFragmentsPlugin.MaxPartsPerFragment.Value;
            float tolerated = ToleratedAngle(
                ArmorFragmentsPlugin.FragmentRicochetAngle.Value,
                ArmorFragmentsPlugin.FragmentRicochetMultiplier.Value);
            float floor = Mathf.Max(1f, slug.Energy * EnergyModel.StopFraction);   // of one fragment
            RayKind stopMarker = DamageSink != null ? RayKind.Landed : RayKind.Hit;
            float bundle = Mathf.Max(slug.Multiplicity, 1f);   // fragments this ray stands for

            int partsCrossed = 0;
            PartScript skip = ignore;
            float time = timeOffset;   // seconds since the shot started, at the head of this ray

            // Starting inside a part (a shell that burst in it): the way out through it comes first. A ray
            // starting there does not "hit" the part from outside, so it has to be charged here.
            if (startInside != null)
            {
                float insideEntry;
                float insideExit;
                float insideChord = PartPhysics.Chord(startInside, origin, dir, MaxRange, out insideEntry, out insideExit);
                if (insideChord > 0.001f)
                {
                    // Armor charges a fragment as it does a shell; anything else by its density.
                    bool insideIsArmor = TagCodec.Parse(startInside.Part.Name).Armor != null;
                    float insideDensity = PartPhysics.Density(startInside);
                    float energyIn = slug.Energy;
                    float energyOut = insideIsArmor
                        ? PartPhysics.EnergyAfterArmor(energyIn, slug.Mass, slug.AreaM2, insideExit * 1000f)
                        : PartPhysics.EnergyAfter(energyIn, slug.Mass, slug.AreaM2, insideDensity, insideExit);
                    float startSpeed = BallisticRay.VisualSpeed(energyIn, slug.Mass);
                    result.HitPart = true;

                    if (energyOut <= floor)
                    {
                        // It does not get out: everything stays in the part.
                        Deposit(startInside, energyIn * bundle, origin, dir, applyDamage, time, ref result);
                        float into = insideIsArmor
                            ? PartPhysics.ArmorStopDistance(energyIn, slug.Mass, slug.AreaM2, insideExit * 1000f, insideExit)
                            : PartPhysics.StopDistance(energyIn, floor, slug.Mass, slug.AreaM2, insideDensity, insideExit);
                        path.Add(origin + dir * into, stopMarker, startSpeed * 0.5f);
                        path.Final = RayKind.Hit;
                        return result;
                    }

                    Deposit(startInside, (energyIn - energyOut) * bundle, origin, dir, applyDamage, time, ref result);
                    slug.Energy = energyOut;
                    float average = 0.5f * (startSpeed + BallisticRay.VisualSpeed(energyOut, slug.Mass));
                    time += insideExit / average;
                    path.Add(origin + dir * insideExit, RayKind.None, average);

                    float pastExit = insideExit + 0.002f;
                    origin = origin + dir * pastExit;
                    traveled += pastExit;
                    skip = startInside;
                    partsCrossed = 1;
                }
            }

            PartScript resolvedNow = resolved;

            while (true)
            {
                float remaining = MaxRange - traveled;
                float speed = BallisticRay.VisualSpeed(slug.Energy, slug.Mass);
                if (remaining <= 0.01f) { path.Final = RayKind.Miss; break; }

                // Everything on this straight stretch, nearest first (the way into and out of per-face blocks too).
                RayEvents.Gather(origin, dir, remaining, skip, resolvedNow, Events);
                skip = null;
                resolvedNow = null;

                float at = 0f;                                  // how far along this stretch the head is
                float crossedUntil = float.NegativeInfinity;    // the part just crossed reaches this far
                bool ended = false;
                bool turned = false;

                for (int k = 0; k < Events.Count; k++)
                {
                    RayEvent e = Events[k];
                    if (e.Open) continue;                                     // an open face: empty space
                    if (!e.Face && e.Distance < crossedUntil) continue;       // inside the part just crossed

                    float d = Mathf.Max(e.Distance, at);
                    time += (d - at) / speed;   // the head reaches the surface now
                    at = d;
                    PartScript part = e.Part;

                    // A hole in an armor plate (see DamageMaps/): the fragment goes through as if the plate were not there.
                    if (part != null && e.Armor != null && PlateDamageMaps.InHole(part, e.Point, e.Normal)) continue;

                    // A grazing hit throws it back. What it keeps is sin^2 of the angle; the rest stays
                    // in whatever it hit.
                    float angle = ImpactAngle(dir, e.Normal);
                    if (bounces < maxBounces && angle >= tolerated && !CrewBodies.IsBody(part))   // bodies don't throw it back
                    {
                        float kept = EnergyModel.RicochetEnergyOut(slug.Energy, angle);
                        if (part != null)
                            Deposit(part, (slug.Energy - kept) * bundle, e.Point, dir, applyDamage, time, ref result);

                        slug.Energy = kept;
                        path.Add(e.Point, RayKind.Ricochet, speed);
                        CountBounce(e, angle);
                        Vector3 facing = Vector3.Dot(e.Normal, dir) > 0f ? -e.Normal : e.Normal;   // the side it came from
                        dir = Vector3.Reflect(dir, facing).normalized;
                        origin = e.Point + facing * SurfaceOffset;
                        traveled += d;
                        bounces++;
                        result.Ricochets++;
                        if (e.Face) resolvedNow = part;

                        if (slug.Energy <= floor)
                        {
                            path.Add(e.Point, stopMarker, speed);
                            path.Final = RayKind.Miss;
                            ended = true;
                        }
                        turned = true;
                        break;
                    }

                    // Not a part (the ground, for example): it stops there.
                    if (part == null)
                    {
                        path.Add(e.Point, DamageSink != null ? RayKind.Landed : RayKind.Miss, speed);
                        path.Final = RayKind.Miss;
                        ended = true;
                        break;
                    }

                    result.HitPart = true;
                    partsCrossed++;

                    if (e.Face)
                    {
                        // An armored face of a per-face block: a plate on the block's surface, charged as a shell
                        // of the fragment's cross-section would be (its thickness, longer the more slanted).
                        float plateMm = PlateDamageMaps.WeakenedMm(part, e.Mm, e.Point) / Mathf.Max(Mathf.Cos(angle * Mathf.Deg2Rad), 0.1f);   // dents make it thinner
                        bool faceMarks = LeavesMarks(DamageSink != null, applyDamage);   // a real shot leaves marks (the simulated one only if asked)
                        float plateIn = slug.Energy;
                        float plateOut = PartPhysics.EnergyAfterArmor(plateIn, slug.Mass, slug.AreaM2, plateMm);

                        if (plateOut <= floor)
                        {
                            Deposit(part, plateIn * bundle, e.Point, dir, applyDamage, time, ref result);
                            if (faceMarks)
                                PlateDamageMaps.OnFragment(part, false, e.Point, e.Normal, dir,
                                                           RayPath.DiameterOf(slug.AreaM2 * 10000f), 0.6f, time, slug.Mass);
                            path.Add(origin + dir * d, stopMarker, speed);
                            path.Final = RayKind.Hit;
                            ended = true;
                            break;
                        }

                        Deposit(part, (plateIn - plateOut) * bundle, e.Point, dir, applyDamage, time, ref result);
                        if (faceMarks)
                            PlateDamageMaps.OnFragment(part, true, e.Point, e.Normal, dir,
                                                       RayPath.DiameterOf(slug.AreaM2 * 10000f), 0.6f, time, slug.Mass);
                        slug.Energy = plateOut;

                        if (partsCrossed >= maxParts)
                        {
                            path.Add(origin + dir * d, stopMarker, speed);
                            path.Final = RayKind.Hit;
                            ended = true;
                            break;
                        }

                        path.Add(origin + dir * d, RayKind.None, speed);
                        speed = BallisticRay.VisualSpeed(slug.Energy, slug.Mass);
                        continue;
                    }

                    // A part: how far does it travel inside, and what does that cost?
                    float entry;
                    float exit;
                    float chord = PartPhysics.Chord(part, origin, dir, remaining, out entry, out exit);
                    if (chord <= 0.001f)
                    {
                        // The collider test found nothing (a graze): treat it as a thin wall.
                        entry = d;
                        exit = d + 0.01f;
                        chord = 0.01f;
                    }
                    entry = Mathf.Max(entry, d);
                    exit = Mathf.Max(exit, entry);

                    // Whole-block armor charges a fragment what it would charge a shell of the same cross-section: its
                    // resistance per mm of thickness (the tag's, longer the more slanted the hit) and per cm2, times the
                    // fragment factor. Any other part slows it by its density.
                    ArmorTag partArmor = e.Armor;
                    if (partArmor != null) partArmor = PlateDamageMaps.Weakened(part, partArmor, e.Point);   // dents make it thinner
                    bool marks = partArmor != null && LeavesMarks(DamageSink != null, applyDamage);   // a real shot leaves marks (the simulated one only if asked)
                    float armorMm = partArmor != null
                        ? partArmor.Thickness / Mathf.Max(Mathf.Cos(angle * Mathf.Deg2Rad), 0.1f)
                        : 0f;

                    float density = PartPhysics.Density(part);
                    float energyIn = slug.Energy;
                    float energyOut = partArmor != null
                        ? PartPhysics.EnergyAfterArmor(energyIn, slug.Mass, slug.AreaM2, armorMm)
                        : PartPhysics.EnergyAfter(energyIn, slug.Mass, slug.AreaM2, density, chord);

                    // The drawn ray reaches the part's surface at the speed it flies with.
                    path.Add(origin + dir * entry, RayKind.None, speed);

                    if (energyOut <= floor)
                    {
                        // It stops inside the part and leaves everything there; it slows to a halt on the way.
                        Deposit(part, energyIn * bundle, e.Point, dir, applyDamage, time, ref result);
                        if (marks)
                            PlateDamageMaps.OnFragment(part, false, e.Point, e.Normal, dir,
                                                       RayPath.DiameterOf(slug.AreaM2 * 10000f), 0.6f, time, slug.Mass);
                        float into = partArmor != null
                            ? PartPhysics.ArmorStopDistance(energyIn, slug.Mass, slug.AreaM2, armorMm, chord)
                            : PartPhysics.StopDistance(energyIn, floor, slug.Mass, slug.AreaM2, density, chord);
                        path.Add(origin + dir * (entry + into), stopMarker, speed * 0.5f);
                        path.Final = RayKind.Hit;
                        ended = true;
                        break;
                    }

                    Deposit(part, (energyIn - energyOut) * bundle, e.Point, dir, applyDamage, time, ref result);
                    if (marks)
                        PlateDamageMaps.OnFragment(part, true, e.Point, e.Normal, dir,
                                                   RayPath.DiameterOf(slug.AreaM2 * 10000f), 0.6f, time, slug.Mass);
                    slug.Energy = energyOut;

                    // Inside the part the speed goes from what it was to what it becomes.
                    float speedOut = BallisticRay.VisualSpeed(slug.Energy, slug.Mass);
                    float averageSpeed = 0.5f * (speed + speedOut);
                    time += (exit - at) / averageSpeed;

                    if (partsCrossed >= maxParts)
                    {
                        // It has gone through as many parts as allowed: it ends where it leaves the last one.
                        path.Add(origin + dir * exit, stopMarker, averageSpeed);
                        path.Final = RayKind.Hit;
                        ended = true;
                        break;
                    }

                    // Out the other side: carry on from there.
                    path.Add(origin + dir * exit, RayKind.None, averageSpeed);
                    at = exit;
                    crossedUntil = exit;
                    speed = speedOut;
                }

                if (ended) break;
                if (turned) continue;

                // Nothing more ahead: it flies off into the air.
                path.Add(origin + dir * remaining, RayKind.None, speed);
                path.Final = RayKind.Miss;
                break;
            }

            return result;
        }

        // The energy a piece leaves in a part is that part's damage. Armor takes none for now (the
        // game's own damage to armor is ignored too), and a part marked [MOD d=...] ignores pieces
        // that would hurt it less than that.
        private static void Deposit(PartScript part, float joules, Vector3 point, Vector3 dir,
                                    bool applyDamage, float arrival, ref TraceResult result)
        {
            if (joules <= 0f) return;

            PartTags tags = TagCodec.Parse(part.Part.Name);
            // Armor takes none; on an armored vehicle, neither does the structure (only modules and racks).
            if (!VehicleRules.TakesModDamage(part, tags)) return;

            float damage = joules / 1000f * ArmorFragmentsPlugin.DamagePerKiloJoule.Value;
            // Burning uranium debris burns the crew it reaches as well as cutting them.
            if (incendiary && Crew.IsCrew(part)) damage *= IncendiaryCrewFactor;

            if (applyDamage) Accumulate(part, damage, point, dir);
            result.Damage += damage;   // counted even when not applied: "would-be" damage

            // 'arrival' is when the drawn ray's head reaches this point.
            if (DamageSink != null) Record(DamageSink, part, damage, arrival);
            if (ImpactSink != null) Record(ImpactSink, part, damage, arrival);
        }

        // ---- Damage, added up per part -------------------------------------------------------
        // A burst can have a thousand fragments hitting the same few parts. Calling the game (or sending a network
        // message) for each would be a waste: while a shot is being resolved (between BeginBatch and the
        // EndBatch that closes the outermost one) the damage is added up per part and applied once at the end.
        // Everything happens in the same frame, so the result is the same.
        private struct Pending
        {
            public float Damage;
            public float Biggest;    // the biggest single piece so far: its point and direction are the hit's
            public Vector3 Point;
            public Vector3 Dir;
        }

        private static readonly Dictionary<PartScript, Pending> PendingDamage = new Dictionary<PartScript, Pending>();
        private static int batchDepth;

        public static void BeginBatch()
        {
            batchDepth++;
        }

        public static void EndBatch()
        {
            batchDepth--;
            if (batchDepth > 0) return;
            batchDepth = 0;
            Flush();
        }

        // A uranium core's hit: its own pieces and the plate's spall carry burning uranium (it ignites in air when it breaks up). It harms
        // crew IncendiaryCrewFactor times what the energy alone would, and an ammo rack counts its energy IncendiaryCookOffFactor times
        // toward setting the propellant off (AmmoRacks.OnDamaged).
        private static bool incendiary;
        public const float IncendiaryCrewFactor = 1.5f;
        public const float IncendiaryCookOffFactor = 3f;

        private static bool depositingShell;   // true while DepositCrossings lays down the shell's own path
        private static float shellEnergyIn;    // J the shell carries into the part being deposited
        private static float shellRadius;      // m: half the shell's caliber

        private static void Accumulate(PartScript part, float damage, Vector3 point, Vector3 dir)
        {
            // An ammo rack judges each piece's path against its rounds before the pieces are summed up.
            AmmoRacks.NotePiece(part, damage, point, dir, depositingShell,
                                depositingShell ? shellEnergyIn : 0f, depositingShell ? shellRadius : 0f, incendiary);

            if (batchDepth <= 0)
            {
                ApplyDamage(part, damage, point, dir);   // nobody will flush: apply it now
                return;
            }

            Pending pending;
            PendingDamage.TryGetValue(part, out pending);
            pending.Damage += damage;
            if (damage >= pending.Biggest)
            {
                pending.Biggest = damage;
                pending.Point = point;
                pending.Dir = dir;
            }
            PendingDamage[part] = pending;
        }

        private static void Flush()
        {
            if (PendingDamage.Count == 0) return;

            List<KeyValuePair<PartScript, Pending>> all = new List<KeyValuePair<PartScript, Pending>>(PendingDamage);
            PendingDamage.Clear();
            foreach (KeyValuePair<PartScript, Pending> pair in all)
            {
                if (pair.Key == null) continue;   // destroyed meanwhile
                try
                {
                    ApplyDamage(pair.Key, pair.Value.Damage, pair.Value.Point, pair.Value.Dir);
                }
                catch (System.Exception e)
                {
                    ArmorFragmentsPlugin.Log.LogWarning("Applying damage to a part failed: " + e.Message);
                }
            }
        }

        private static void Record(Dictionary<PartScript, DamageRecord> sink, PartScript part, float damage, float arrival)
        {
            DamageRecord record;
            if (!sink.TryGetValue(part, out record))
                record.FirstTime = arrival;
            record.Total += damage;
            record.FirstTime = Mathf.Min(record.FirstTime, arrival);
            sink[part] = record;
        }

        // Damages a part the way the game's own shells do. A part of a REMOTE aircraft (another player's)
        // ignores OnDamaged; its owner has to be told over the network, which is what DamagePart does.
        private static void ApplyDamage(PartScript part, float damage, Vector3 point, Vector3 dir)
        {
            AircraftScript aircraft = part.Aircraft;
            if (aircraft != null && aircraft.RemoteAircraft)
            {
                if (aircraft.NetworkAircraft == null)
                {
                    ArmorFragmentsPlugin.Log.LogWarning("Remote damage not sent: '" + part.Part.Name + "' has no network aircraft");
                    return;
                }

                // In peaceful mode the server throws away all damage between players.
                if (Assets.Scripts.Flight.FlightSceneScript.IsPeacefulMode)
                    ArmorFragmentsPlugin.Log.LogWarning(
                        "PEACEFUL MODE is on: the server ignores damage to other players' aircraft (turn it off in the multiplayer settings)");

                if (ArmorFragmentsPlugin.LogNetworkDamage.Value)
                    ArmorFragmentsPlugin.Log.LogInfo(
                    "Remote damage sent: " + damage.ToString("F1") + " to '" + part.Part.Name + "' (part id " +
                    part.Part.Id + ") of player " + aircraft.NetworkAircraft.PlayerId +
                    ", attacker " + (Attacker.HasValue ? Attacker.Value.ToString() : "none"));
                aircraft.NetworkAircraft.DamagePart(Attacker, part, damage, point, dir);
                return;
            }
            part.OnDamaged(null, damage, point, dir);
        }

        // 0 = head-on, 90 = grazing.
        private static float ImpactAngle(Vector3 direction, Vector3 normal)
        {
            float a = Vector3.Angle(direction, normal);
            return Mathf.Min(a, 180f - a);
        }

        // Base angle times the material multiplier, kept inside 0..90 degrees.
        private static float ToleratedAngle(float baseAngle, float multiplier)
        {
            return Mathf.Clamp(baseAngle * multiplier, 0f, 90f);
        }
    }
}
