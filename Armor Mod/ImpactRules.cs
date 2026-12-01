using UnityEngine;

namespace ArmorFragments
{
    // What happens when a shell meets a plate, decided in one place: the hit model (FragmentSpawner) acts on it in the game, and the
    // pen lab (tools/pen-lab) runs the same decisions outside it. Steps, in order:
    //  1. a delay fuze is started by a plate at least as thick along the shell's path as its sensitivity;
    //  2. an instant fuze, or a delay fuze that has run out, bursts on the plate's face;
    //  3. ricochet: the angle from which it bounces (hardnesses, speed, nose, a thin plate, and a random shift);
    //  4. shatter: the roll for the shell breaking up on the plate (a shattered shell pushes only part of its energy in);
    //  5. what the plate takes, and whether the shell (or its pieces) has the energy for it.
    internal struct ImpactDecision
    {
        public float LosThicknessMm;     // the plate's thickness along the shell's path
        public bool FuzeStartedHere;
        public bool BurstOnFace;

        public float Critical;           // ricochet angle (above 90: never)
        public string CriticalBreakdown;
        public bool Ricochet;
        public float RicochetEnergyOut;  // what a bounced shell keeps

        public float ShatterChance;
        public bool Shattered;

        public float EnergyIn;           // what the shell (or its pieces, if shattered) pushes into the plate
        public float Absorbed;           // what the plate takes
        public float EffectiveMm;
        public bool Blocked;

        public bool Penetrated
        {
            get { return !BurstOnFace && !Ricochet && !Blocked; }
        }
    }

    internal static class ImpactRules
    {
        // 'shell' is changed: its delay fuze may start here. random: false leaves out the random parts (the ricochet angle's shift; the
        // shell never shatters, its chance is still given), for a steady readout.
        public static ImpactDecision Decide(ArmorTag plate, ref ShellInfo shell, float angle, int bounces, bool random)
        {
            ImpactDecision d = new ImpactDecision();
            d.LosThicknessMm = plate.Thickness / Mathf.Max(Mathf.Cos(angle * Mathf.Deg2Rad), 0.1f);

            // 1) The delay fuze.
            d.FuzeStartedHere = shell.TryArmFuse(d.LosThicknessMm);

            // 2) An instant fuze, or a delay fuze that has run out, bursts on the face.
            if (shell.Explosive && (!shell.HasFuse || (shell.FuseArmed && shell.FuseLeft <= 0f)))
            {
                d.BurstOnFace = true;
                return d;
            }

            // 3) Ricochet.
            d.Critical = EnergyModel.RicochetCriticalAngle(plate, shell, out d.CriticalBreakdown, random);
            int maxRicochets = ArmorFragmentsPlugin.MaxRicochets.Value;
            if (maxRicochets > 0 && bounces < maxRicochets && angle >= d.Critical)
            {
                d.Ricochet = true;
                d.RicochetEnergyOut = EnergyModel.RicochetEnergyOut(shell.Energy, angle);
                return d;
            }

            // 4) Shatter.
            d.ShatterChance = ArmorMaterial.ShatterChance(plate.FaceBhn, shell.Bhn, shell.QualityPercent, shell.ApCap, shell.BluntNose, shell.FillerFraction,
                                                          shell.Speed, angle, d.LosThicknessMm / Mathf.Max(shell.CaliberMm, 1f));
            d.Shattered = random && d.ShatterChance > 0f && Random.value < d.ShatterChance;

            // 5) Through or not.
            d.EnergyIn = d.Shattered ? shell.Energy * ArmorMaterial.ShatteredEnergyShare : shell.Energy;
            d.Absorbed = EnergyModel.ArmorAbsorption(plate, shell, angle, out d.EffectiveMm);
            d.Blocked = d.EnergyIn < d.Absorbed;
            return d;
        }
    }
}
