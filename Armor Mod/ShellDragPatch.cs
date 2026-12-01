using System.Collections.Generic;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using HarmonyLib;
using UnityEngine;

namespace ArmorFragments
{
    // Air drag on the shells of the mod's cannons (a [CAN] tag), every physics step (see ShellAero). The game itself gives a shell gravity
    // and nothing else, so without this a shell arrives as fast as it left the muzzle at any range.
    //
    // When a shell is fired (CannonProjectileScript.Initialize, called by CannonScript.Fire) its ShellAero is worked out from the cannon's
    // shell design, the shell's Rigidbody is given the design's mass (the game made it a lead slug; the recoil the game works out next
    // follows it), and the prefab's linear damping is switched off on it so only this drag acts. Then each FixedUpdate
    // slows it. The hit patch reads the shell's speed of the step before the impact, so a shell that has flown far hits slower and
    // penetrates less.
    internal static class ShellDrag
    {
        private static readonly Dictionary<CannonProjectileScript, ShellAero> Flying = new Dictionary<CannonProjectileScript, ShellAero>();
        private const int PruneAbove = 256;
        private static bool loggedDamping;

        // The game keeps every mass at 1/100 of its real value.
        private const float GameMassScale = 0.01f;

        public static void OnFired(CannonProjectileScript shell, CannonScript cannon)
        {
            FrameWatch.Shot();
            Flying.Remove(shell);
            if (shell == null || cannon == null || cannon.PartScript == null || cannon.PartScript.Part == null) return;

            CannonTag tag = TagCodec.Parse(cannon.PartScript.Part.Name).Cannon;
            if (!Aero.Applies(tag)) return;

            CannonData data = null;
            foreach (PartModifierData modifier in cannon.PartScript.Part.Modifiers)
            {
                data = modifier as CannonData;
                if (data != null) break;
            }
            if (data == null) return;

            ShellAero aero = ShellAero.FromCannon(data, tag);
            Rigidbody body = shell.Rigidbody;
            if (body != null)
            {
                body.mass = aero.MassKg * GameMassScale;   // the designed shell's mass (the game made it a lead slug)
                if (!loggedDamping)
                {
                    loggedDamping = true;
                    ArmorFragmentsPlugin.Log.LogInfo("[DRAG] The game's own shell damping was " + body.linearDamping.ToString("F4") +
                                                     "; the mod's air drag replaces it on tagged cannons. First shell: " + aero.Describe());
                }
                body.linearDamping = 0f;
            }

            if (Flying.Count > PruneAbove) Prune();
            Flying[shell] = aero;
        }

        public static void Step(CannonProjectileScript shell)
        {
            ShellAero aero;
            if (!Flying.TryGetValue(shell, out aero)) return;
            if (shell == null || shell.IsDead || shell.HasExploded)
            {
                Flying.Remove(shell);
                return;
            }
            if (PauseManager.Paused) return;

            Rigidbody body = shell.Rigidbody;
            if (body == null || body.isKinematic) return;
            body.linearVelocity = aero.Slow(body.linearVelocity, Time.fixedDeltaTime, Aero.AltitudeOf(body.position));
        }

        private static void Prune()
        {
            List<CannonProjectileScript> gone = new List<CannonProjectileScript>();
            foreach (CannonProjectileScript shell in Flying.Keys)
                if (shell == null || shell.IsDead || shell.HasExploded) gone.Add(shell);
            foreach (CannonProjectileScript shell in gone) Flying.Remove(shell);
        }

        public static void Forget()
        {
            Flying.Clear();
        }
    }

    [HarmonyPatch(typeof(CannonProjectileScript), "Initialize")]
    internal static class ShellDragFirePatch
    {
        private static void Postfix(CannonProjectileScript __instance, CannonScript cannonScript)
        {
            try
            {
                ShellDrag.OnFired(__instance, cannonScript);
            }
            catch (System.Exception e)
            {
                ArmorFragmentsPlugin.Log.LogWarning("Shell drag could not be set up: " + e.Message);
            }
        }
    }

    [HarmonyPatch(typeof(CannonProjectileScript), "FixedUpdate")]
    internal static class ShellDragStepPatch
    {
        private static void Postfix(CannonProjectileScript __instance)
        {
            ShellDrag.Step(__instance);
        }
    }
}
