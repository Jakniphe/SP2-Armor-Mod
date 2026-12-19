using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using HarmonyLib;
using UnityEngine;


namespace ArmorFragments
{
    [HarmonyPatch(typeof(CannonProjectileScript), "OnCollisionEnter")]
    internal static class CannonHitPatch
    {
        private static readonly HashSet<int> Handled = new HashSet<int>();

        // Harmony fills this argument with the shell's private field
        // _previousFrameVelocity: three underscores + the field's name.
        // ____cannonScript is the cannon that fired this shell (also a private field).
        //
        // __state tells the Postfix whether this impact was resolved by our model, in which case the
        // physical shell has done its job and must go (otherwise the game's physics keeps bouncing it
        // around, which looks like a ricochet no matter what the model decided).
        private static void Prefix(CannonProjectileScript __instance, Collision collision,
                                   Vector3 ____previousFrameVelocity, CannonScript ____cannonScript,
                                   out bool __state)
        {
            __state = false;
            FrameWatch.Hit();
            if (collision.contactCount == 0)
            {
                ArmorFragmentsPlugin.Log.LogInfo("[SHOT] shell " + __instance.GetInstanceID() + " touched '" +
                    (collision.collider != null ? collision.collider.name : "?") + "' with no contact point: not resolved");
                return;
            }

            ContactPoint contact = collision.GetContact(0);
            if (contact.otherCollider == null)
            {
                ArmorFragmentsPlugin.Log.LogInfo("[SHOT] shell " + __instance.GetInstanceID() + " touched something with no collider: not resolved");
                return;
            }

            // A crew member on the way to this surface, in the same physics step (crew have no colliders): he is
            // what the shell meets first.
            PartScript seat;
            Vector3 bodyPoint;
            Vector3 bodyNormal;
            if (CrewShellFlightPatch.BodyBefore(__instance, contact.point, out seat, out bodyPoint, out bodyNormal))
            {
                __state = ResolvePart(__instance, seat, bodyPoint, bodyNormal, ____previousFrameVelocity, ____cannonScript);
                return;
            }

            PartScript part = contact.otherCollider.GetComponentInParent<PartScript>();
            if (part == null)
            {
                // Not a part: the ground, a building... An explosive shell bursts there.
                __state = ResolveScenery(__instance, contact, ____previousFrameVelocity, ____cannonScript);
                return;
            }

            __state = ResolvePart(__instance, part, contact.point, contact.normal, ____previousFrameVelocity, ____cannonScript);
        }

        // A shell meeting a part: its collider (Prefix above), or a crew body its path crossed (CrewShellFlightPatch).
        // Returns true if the model took the shell over (the physical shell must then go: Retire).
        internal static bool ResolvePart(CannonProjectileScript __instance, PartScript part, Vector3 point, Vector3 normal,
                                         Vector3 ____previousFrameVelocity, CannonScript ____cannonScript)
        {
            bool __state = false;
            // Only parts whose name carries an [ARM ...] tag act as armor.
            ArmorTag armor = TagCodec.Parse(part.Part.Name).Armor;

            // The firing cannon's [CAN ...] tag, if it has one (it may be destroyed already).
            CannonTag cannon = null;
            if (____cannonScript != null && ____cannonScript.PartScript != null)
                cannon = TagCodec.Parse(____cannonScript.PartScript.Part.Name).Cannon;

            Vector3 direction = ____previousFrameVelocity.normalized;
            float speed = ____previousFrameVelocity.magnitude;

            // 0 degrees = head-on, 90 degrees = grazing.
            float angle = Vector3.Angle(direction, normal);
            angle = Mathf.Min(angle, 180f - angle);

            // The shell as the energy model sees it: its real mass and speed, and its caliber.
            ShellInfo shell = BuildShell(__instance, ____cannonScript, cannon, speed);

            ArmorFragmentsPlugin.Log.LogInfo(
                "Shell hit part '" + part.Part.Name + "' at " +
                speed.ToString("F0") + " m/s, angle " + angle.ToString("F0") + " deg, energy " +
                EnergyModel.Kilojoules(shell.Energy) + " (mass " + shell.Mass.ToString("F2") +
                ", caliber " + shell.CaliberMm.ToString("F0") + " mm, " + (shell.Hesh ? "HESH" : Ammunition.NameOf(shell.Kind)) +
                (shell.HasFuse ? ", fuse " + shell.FuseLeft.ToString("F2") + " m" : "") +
                (shell.Explosive ? ", filler " + (shell.FillerFraction * 100f).ToString("F1") + " %" : "") +
                (shell.YawDeg > 0.05f ? ", axis yawed " + shell.YawDeg.ToString("F1") + " deg: " + YawText(shell) : "") + ")");

            if (!Handled.Add(__instance.GetInstanceID()))
            {
                ArmorFragmentsPlugin.Log.LogInfo("Shell already handled, skipping fragments");
                return __state; // once per shell
            }

            // A shot of yours that hit another vehicle: the impact camera may show it.
            try
            {
                ImpactCamera.OnShellImpact(part, point, direction, __instance.Owner);
            }
            catch (System.Exception e)
            {
                ArmorFragmentsPlugin.Log.LogWarning("Impact camera trigger failed: " + e.Message);
            }

            // The rays drawn for this impact travel with the part that was hit.
            RayDrawer.Anchor = part.transform;
            RayDrawer.FallbackAnchor = ImpactCamera.CockpitOf(part.Aircraft);

            // What the fragments do to each part, for the impact camera's X-ray (only if it is open).
            Dictionary<PartScript, DamageRecord> impactSink = ImpactCamera.IsActive ? new Dictionary<PartScript, DamageRecord>() : null;
            FragmentSpawner.ImpactSink = impactSink;
            float impactTime = Time.time;

            // Damage is added up per part while the shot is resolved and applied once, at the end.
            FragmentSpawner.BeginBatch();
            try
            {
                PartPhysics.BeginShot();   // part densities and colliders are remembered per shot
                FragmentSpawner.Attacker = __instance.Owner != null && __instance.Owner.NetworkAircraft != null
                    ? __instance.Owner.NetworkAircraft.PlayerId : (int?)null;

                // A per-face block: the face the shell touched decides. An armored face is a plate like any other;
                // an open one is nothing, and the shell flies on into the block (no burst, no stop, its fuse not
                // started) to meet whatever is inside and the block's other faces.
                if (armor != null && armor.PerFace)
                {
                    Vector3 outward = Vector3.Dot(normal, direction) > 0f ? -normal : normal;
                    int face = ArmorFaces.Classify(part, point, outward);
                    float mm = face >= 0 ? armor.Faces[face] : 0f;
                    bool hole = mm > 0f && !ArmorSurface.SurfaceAt(part, point, direction);
                    if (hole) mm = 0f;
                    if (mm <= 0f)
                    {
                        ArmorFragmentsPlugin.Log.LogInfo("It touched " + (hole ? "a hole carved in the " : "an open face (") +
                            (face >= 0 ? ArmorFaces.Names[face] : "inner wall") + (hole ? " face" : ")") +
                            ": the shell flies on into the block");
                        ShellFlight.Continue(point, direction, shell, cannon, null, null, 0f,
                                             FragmentSpawner.ShellLeadIn, RayKind.None,
                                             ArmorFragmentsPlugin.ApplyDamage.Value, false, 1, false, 0, part);
                        __state = true;
                        return __state;
                    }
                    ArmorFragmentsPlugin.Log.LogInfo("It hit the " + ArmorFaces.Names[face] + " face (" +
                                                     mm.ToString("0.#") + " mm)");
                    armor = armor.Plate(mm);
                }

                if (armor == null)
                {
                    if (shell.Heat && !shell.JetFormed)
                    {
                        // A HEAT shell's nose fuze sets the charge off on whatever it touches: the body bursts there and the jet goes on
                        // along the shell's line, through the part and whatever is behind it.
                        if (ArmorFragmentsPlugin.ApplyDamage.Value)
                            PartDecals.Burst(part, point, direction, normal, shell.CaliberMm, Mathf.Clamp01(shell.FillerFraction * 6f));
                        BurstOnPart(shell, speed, point, direction, normal, angle, "its nose fuze set off the shaped charge on a part");
                        ContinueAsBallisticRay(part, cannon, HeatJet.Form(shell, point), point, direction);
                    }
                    else if (shell.Kind == AmmoKind.HE)
                    {
                        // An explosive shell without a fuse bursts on the first thing it touches.
                        if (ArmorFragmentsPlugin.ApplyDamage.Value)
                            PartDecals.Burst(part, point, direction, normal, shell.CaliberMm, Mathf.Clamp01(shell.FillerFraction * 6f));
                        BurstOnPart(shell, speed, point, direction, normal, angle,
                                    "it burst on touching a part (no fuse)");
                    }
                    else
                    {
                        // Not armor: the game stops the shell here (damage, explosion...).
                        // A ballistic ray carries on in its place, until it meets armor (or, with a fuse, bursts).
                        ContinueAsBallisticRay(part, cannon, shell, point, direction);
                    }
                    __state = true;   // the ray (or the burst) replaces the shell
                    return __state;
                }

                FragmentSpawner.Spawn(part, armor, cannon, shell, point, direction,
                    normal, angle, ArmorFragmentsPlugin.ApplyDamage.Value);

                // Whatever happened (blocked, penetrated, burst, or bounced off: the bounced shell flies on as a
                // ray), the energy has been accounted for and the physical shell has done its job.
                __state = true;
            }
            catch (System.Exception e)
            {
                ArmorFragmentsPlugin.Log.LogError("Fragment spawn failed: " + e);
            }
            finally
            {
                FragmentSpawner.EndBatch();   // the damage is applied now, while the attacker is still known
                FragmentSpawner.Attacker = null;
                RayDrawer.Anchor = null;
                RayDrawer.FallbackAnchor = null;
                FragmentSpawner.ImpactSink = null;
                if (impactSink != null) ImpactCamera.OnImpactResolved(impactSink, impactTime);
            }
            return __state;
        }

        // After the game has handled the collision: a shell that is still alive and was resolved by our model is
        // stopped dead and retired the way the game ends a solid shell's life (dead, switched off, its Died event
        // raised), so it can't bounce on. Never by the self-destruct timer: an explosive shell's end of life is the
        // game's own explosion, whose blast would hit the vehicle again after the model has resolved the shot.
        private static void Postfix(CannonProjectileScript __instance, bool __state)
        {
            if (__state) Retire(__instance);
        }

        private static readonly PropertyInfo IsDeadProperty =
            AccessTools.Property(typeof(CannonProjectileScript), "IsDead");
        private static readonly FieldInfo DiedField =
            AccessTools.Field(typeof(CannonProjectileScript), "Died");

        internal static void Retire(CannonProjectileScript __instance)
        {
            if (__instance == null || __instance.IsDead || __instance.HasExploded) return;

            Rigidbody body = __instance.Rigidbody;
            if (body != null)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }

            if (IsDeadProperty == null || IsDeadProperty.GetSetMethod(true) == null)
            {
                // Can't end it as a solid shell: never let an explosive one reach its self-destruct explosion.
                __instance.SelfDestructTimer = float.MaxValue;
                __instance.gameObject.SetActive(false);
                return;
            }
            IsDeadProperty.SetValue(__instance, true, null);
            __instance.gameObject.SetActive(false);
            CannonProjectileScript.ProjectileDestroyedHandler died =
                DiedField != null ? DiedField.GetValue(__instance) as CannonProjectileScript.ProjectileDestroyedHandler : null;
            if (died != null) died(__instance);
        }

        // The game keeps every mass at 1/100 of its real value (the designer divides by 0.01 to show
        // kilograms, and the cannon sets a shell's mass as volume x density x 0.01).
        private const float GameMassScale = 0.01f;

        // Mass: the shell's own Rigidbody (the game sets it from the cannon's projectile volume).
        // Caliber: from the cannon that fired it; if that cannon is gone, from the shell's own size
        // (the game scales the shell to half the cannon's diameter, and caliber = scale x 1000 mm).
        // What the yaw costs: an eroding rod by the measured curve (EnergyModel.YawPenetrationShare), anything else by how wide it strikes.
        private static string YawText(ShellInfo shell)
        {
            if (shell.LongRod || (shell.Core && CoreMaterials.Eroding(shell.CoreMat)))
            {
                float ld = shell.PenLengthMm / Mathf.Max(shell.CoreCaliberMm, 0.1f);
                return "L/D " + ld.ToString("F0") + ", critical yaw " + EnergyModel.CriticalYawDeg(ld, shell.Speed).ToString("F1") + " deg, keeps " +
                       (EnergyModel.YawPenetrationShare(shell.YawDeg, ld, shell.Speed) * 100f).ToString("F0") + "% of its penetration";
            }
            return "its ballistic limit x" + EnergyModel.RigidYawLimitRise(shell.YawDeg).ToString("F2") + ", keeps " +
                   (EnergyModel.RigidYawShare(shell.YawDeg) * 100f).ToString("F0") + "% of its penetration";
        }

        private static ShellInfo BuildShell(CannonProjectileScript projectile, CannonScript cannonScript,
                                            CannonTag cannonTag, float speed)
        {
            Rigidbody body = projectile.GetComponent<Rigidbody>();

            float caliber = projectile.transform.localScale.x * 1000f;
            bool explosive = ProjectileIsExplosive(projectile);   // if the cannon is gone, from the shell itself
            CannonData data = null;
            if (cannonScript != null && cannonScript.PartScript != null)
            {
                foreach (PartModifierData modifier in cannonScript.PartScript.Part.Modifiers)
                {
                    data = modifier as CannonData;
                    if (data != null) break;
                }
            }

            ShellInfo shell = new ShellInfo
            {
                // Kilograms. A mod cannon's shell had its designed mass set when it was fired (ShellDrag).
                Mass = body != null ? body.mass / GameMassScale : 1f,
                Speed = speed,
                CaliberMm = data != null ? data.CaliberInMilimeters : caliber,
            };
            // Its kind, fuze, filler and casing: the cannon's shell design (the game's own shell for a cannon without a tag).
            if (data != null)
            {
                ShellDesign.Of(data, cannonTag).Configure(ref shell);
                // RELEASE-STRIP-BEGIN
                shell.YawDeg = ArmorFragmentsPlugin.TestYaw.Value;   // the yaw test (0 in normal play)
                // RELEASE-STRIP-END
            }
            else Ammunition.Configure(ref shell, explosive, cannonTag);
            return shell;
        }

        private static readonly System.Reflection.FieldInfo ExplosiveField =
            HarmonyLib.AccessTools.Field(typeof(CannonProjectileScript), "_isExplosive");

        // The shell's own flag (set on the projectile prefab that matches the cannon's projectile type).
        private static bool ProjectileIsExplosive(CannonProjectileScript projectile)
        {
            try
            {
                return ExplosiveField != null && (bool)ExplosiveField.GetValue(projectile);
            }
            catch (System.Exception)
            {
                return true;   // unknown: as before this was a choice
            }
        }

        // An explosive shell of a cannon with a [CAN] tag has hit something that is not a part (the ground, a
        // building...): HE bursts there; one with a fuse is stopped and bursts where it stopped. A solid shell does
        // nothing, and neither does a cannon without a tag (the game's own explosion is still on for it).
        // Returns true if the shell was resolved (the physical shell is then retired).
        private static bool ResolveScenery(CannonProjectileScript projectile, ContactPoint contact,
                                           Vector3 previousVelocity, CannonScript cannonScript)
        {
            if (contact.otherCollider.GetComponentInParent<CannonProjectileScript>() != null) return false;   // another shell

            CannonTag cannon = null;
            if (cannonScript != null && cannonScript.PartScript != null)
                cannon = TagCodec.Parse(cannonScript.PartScript.Part.Name).Cannon;
            if (cannon == null) return false;

            float speed = previousVelocity.magnitude;
            if (speed < 1f) return false;

            ShellInfo shell = BuildShell(projectile, cannonScript, cannon, speed);
            if (!shell.Explosive) return false;
            if (!Handled.Add(projectile.GetInstanceID())) return false;   // once per shell

            Vector3 direction = previousVelocity.normalized;
            float angle = Vector3.Angle(direction, contact.normal);
            angle = Mathf.Min(angle, 180f - angle);

            ArmorFragmentsPlugin.Log.LogInfo(
                "Shell hit the scenery ('" + contact.otherCollider.name + "') at " + speed.ToString("F0") + " m/s, angle " +
                angle.ToString("F0") + " deg, " + Ammunition.NameOf(shell.Kind) + ", mass " + shell.Mass.ToString("F2") +
                ", caliber " + shell.CaliberMm.ToString("F0") + " mm");

            FragmentSpawner.BeginBatch();
            try
            {
                PartPhysics.BeginShot();
                FragmentSpawner.Attacker = projectile.Owner != null && projectile.Owner.NetworkAircraft != null
                    ? projectile.Owner.NetworkAircraft.PlayerId : (int?)null;

                string why = "it burst on touching the scenery (no fuse)";
                if (shell.HasFuse)
                {
                    shell.Speed = 0f;   // stopped dead by the ground
                    why = "it hit the scenery and stopped";
                }
                BurstOnPart(shell, speed, contact.point, direction, contact.normal, angle, why);
                return true;
            }
            catch (System.Exception e)
            {
                ArmorFragmentsPlugin.Log.LogError("Burst on the scenery failed: " + e);
                return false;
            }
            finally
            {
                FragmentSpawner.EndBatch();
                FragmentSpawner.Attacker = null;
                RayDrawer.Anchor = null;
                RayDrawer.FallbackAnchor = null;
            }
        }

        // An explosive shell has touched something that is not armor and bursts on the spot, on its surface
        // (HE on a part; HE or a stopped shell with a fuse on the scenery).
        //   arrivingSpeed: how fast the shell came in (shell.Speed is 0 if the touch stopped it)
        private static void BurstOnPart(ShellInfo shell, float arrivingSpeed, Vector3 point, Vector3 direction,
                                        Vector3 normal, float angle, string why)
        {
            float arrivingEnergy = 0.5f * shell.Mass * arrivingSpeed * arrivingSpeed;
            LastImpact.ShellEnergy = arrivingEnergy;
            LastImpact.Absorbed = 0f;
            LastImpact.Residual = 0f;
            LastImpact.ShellAfter = 0f;
            LastImpact.Deflection = 0f;
            LastImpact.Plate = 0;
            LastImpact.ClearCloud();

            // The shell's last meters, drawn as the impact ray; the burst happens when it arrives.
            float lead = BallisticRay.DrawSimpleTrack(point - direction * FragmentSpawner.ShellLeadIn, point,
                                                      arrivingEnergy, shell.Mass, shell.CaliberMm * 0.001f);
            FragmentSpawner.BurstOnSurface(shell, point, direction, normal, angle, ArmorFragmentsPlugin.ApplyDamage.Value,
                                           false, lead, why);
        }

        // The shell has stopped in 'stoppedIn', which is not armor. The ray goes on in the shell's
        // direction, flying through other non-armor parts (paying energy in each, the first one
        // included) and meets the first armor part with the energy it has left, under the same
        // rules (and the same damage) as a real shell that had hit it directly.
        // The first part already took the game's own impact damage; the others take what the shell
        // leaves in them (ShellFlight).
        private static void ContinueAsBallisticRay(PartScript stoppedIn, CannonTag cannon, ShellInfo shell,
                                                   Vector3 from, Vector3 direction)
        {
            ShellFlight.Continue(from, direction, shell, cannon, stoppedIn, null, 0f,
                                 FragmentSpawner.ShellLeadIn, RayKind.Hit,
                                 ArmorFragmentsPlugin.ApplyDamage.Value, false, 1, false);
        }
    }
}