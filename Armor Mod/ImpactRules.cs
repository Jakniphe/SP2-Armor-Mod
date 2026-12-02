using UnityEngine;

namespace ArmorFragments
{
    // What happens when a shell meets a plate, decided in one place: the hit model (FragmentSpawner) acts on it in the game, and the
    // pen lab (tools/pen-lab) runs the same decisions outside it. Steps, in order:
    //  0. a sub-caliber shell still in its body may punch a full-caliber plug from a thin plate (BodyPlug); its body crumples on the
    //     plate and its core strikes from here on;
    //  1. a delay fuze is started by a plate at least as thick along the shell's path as its sensitivity;
    //  2. an instant fuze, or a delay fuze that has run out, bursts on the plate's face;
    //  3. ricochet: the angle from which it bounces (hardnesses, speed, nose, a thin plate, and a random shift);
    //  4. shatter: the roll for the shell breaking up on the plate (a shattered shell pushes only part of its energy in);
    //  5. what the plate takes, and whether the shell (or its pieces) has the energy for it;
    //  6. a glance: a whole shell the plate stops on a slope can't dig in, so the slope turns it and it skids off, gouging the face (from
    //     GlanceFromDegrees, every time from GlanceFullDegrees). It keeps less than a ricochet (GlanceKeeps of it): it spent itself trying.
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

        public BodyPlug.Result Plug;     // a sub-caliber round in its body: could the whole round punch a full-caliber plug (BodyPlug)
        public float PlugCaliberMm;
        public bool Plugged;             // it did, and that took less from it than the core alone would have paid

        public float GlanceChance;       // for a shell the plate stops on a slope: the chance it skids off instead of stopping in the face
        public bool Glanced;             // it did: Ricochet is set too (it bounces off as a ricochet does)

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

            // 0) A sub-caliber shell still in its body meets the plate as one full-caliber slug: on a thin enough plate the whole round
            //    punches out a plug its own width (BodyPlug). Then the body crumples; from here on its core strikes (ShellInfo.MeetPlate).
            float arrivingBody = shell.BodyLeftShare;   // how much of the body reaches the face (all of it at the first plate)
            if (shell.Core && shell.Mass - shell.CoreMass > 0.001f)
            {
                d.PlugCaliberMm = shell.FullCaliberMm;
                d.Plug = BodyPlug.Check(shell.Mass, shell.Speed, d.PlugCaliberMm, plate.Thickness, angle, plate.HardnessBhn, ShellDesign.BodyDensity);
            }
            shell.MeetPlate(d.LosThicknessMm);

            // 1) The delay fuze.
            d.FuzeStartedHere = shell.TryArmFuse(d.LosThicknessMm);

            // 2) An instant fuze, or a delay fuze that has run out, bursts on the face.
            if (shell.Explosive && (!shell.HasFuse || (shell.FuseArmed && shell.FuseLeft <= 0f)))
            {
                d.BurstOnFace = true;
                return d;
            }

            // 3) Ricochet, decided as the round touches the face: a sub-caliber round still in its body meets the plate that wide, so its
            //    width counts from the core's up to the full caliber by the share of the body that arrives (for the thin-plate rule).
            float coreWidth = shell.CaliberMm;
            if (shell.Core) shell.CaliberMm = Mathf.Lerp(coreWidth, shell.FullCaliberMm, arrivingBody);
            d.Critical = EnergyModel.RicochetCriticalAngle(plate, shell, out d.CriticalBreakdown, random);
            shell.CaliberMm = coreWidth;
            int maxRicochets = ArmorFragmentsPlugin.MaxRicochets.Value;
            if (maxRicochets > 0 && bounces < maxRicochets && angle >= d.Critical)
            {
                d.Ricochet = true;
                d.RicochetEnergyOut = EnergyModel.RicochetEnergyOut(shell.Energy, angle);
                return d;
            }

            // 4) Shatter.
            d.ShatterChance = ArmorMaterial.ShatterChance(plate.FaceBhn, shell.Bhn, shell.QualityPercent, shell.ApCap, shell.BluntNose, shell.FillerFraction,
                                                          shell.Speed, angle, d.LosThicknessMm / Mathf.Max(shell.CaliberMm, 1f),
                                                          shell.Core ? shell.CoreDensity : 7850f, shell.Core ? shell.CoreToughness : -1f,
                                                          !shell.Core || shell.CoreShatters);
            d.Shattered = random && d.ShatterChance > 0f && Random.value < d.ShatterChance;

            // 5) Through or not: de Marre says whether it gets through (the energy at its ballistic limit), Lambert's residual law what it
            //    keeps behind the plate (EnergyModel.ResidualShare). A round that punched a plug goes on with what the plug's limit leaves it
            //    (and what of its body the plate didn't strip), if that is more.
            d.EnergyIn = d.Shattered ? shell.Energy * ArmorMaterial.ShatteredEnergyShare : shell.Energy;
            d.Absorbed = EnergyModel.ArmorAbsorption(plate, shell, angle, out d.EffectiveMm);
            if (d.Absorbed < d.EnergyIn)
                d.Absorbed = d.EnergyIn * (1f - EnergyModel.ResidualShare(d.EnergyIn, d.Absorbed, shell.Mass, shell.PenCaliberMm, plate.Thickness, angle));
            // (The plate gives way the easier way: by the plug when that leaves the round more than the core would keep.)
            float plugLeft = 0.5f * shell.Mass * d.Plug.ResidualSpeed * d.Plug.ResidualSpeed;
            if (d.Plug.Plugged && !d.Shattered && plugLeft > d.EnergyIn - d.Absorbed)
            {
                d.Plugged = true;
                d.Absorbed = Mathf.Max(d.EnergyIn - plugLeft, 0f);
                d.EffectiveMm = d.LosThicknessMm;
            }
            d.Blocked = d.EnergyIn < d.Absorbed;

            // 6) A glance (a shell in pieces doesn't skid off as one).
            if (d.Blocked && !d.Shattered && angle > GlanceFromDegrees)
            {
                float x = Mathf.Clamp01((angle - GlanceFromDegrees) / (GlanceFullDegrees - GlanceFromDegrees));
                d.GlanceChance = x * x * (3f - 2f * x);   // a smooth rise from 0 to 1
                d.Glanced = random ? Random.value < d.GlanceChance : d.GlanceChance >= 0.5f;
                if (d.Glanced)
                {
                    d.Blocked = false;
                    d.Ricochet = true;
                    d.RicochetEnergyOut = EnergyModel.RicochetEnergyOut(shell.Energy, angle) * GlanceKeeps;
                }
            }
            return d;
        }

        public const float GlanceFromDegrees = 40f;
        public const float GlanceFullDegrees = 60f;
        public const float GlanceKeeps = 0.5f;
        // How steeply a glancing shell leaves the face: this share of the angle it came in at above the surface (it skids, barely lifting).
        public const float GlanceExitShare = 0.3f;
    }
}
