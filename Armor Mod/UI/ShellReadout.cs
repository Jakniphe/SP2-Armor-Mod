using System.Globalization;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using UnityEngine;

namespace ArmorFragments.UI
{
    // The numbers behind the Shell panel's performance graph and table (ShellReadoutView): the shell flown out with the mod's air drag
    // (ShellAero, along a flat path at sea level), and at each range what the hit model does to it (ImpactRules.Decide without its random
    // parts: the ricochet angle without its shift, the shatter chance as a chance).
    internal static class ShellReadout
    {
        public static readonly float[] TableRanges = { 0f, 500f, 1000f, 1500f, 2000f };
        public static readonly float[] TableAngles = { 0f, 30f, 45f, 60f, 70f };
        public static readonly float[] GraphAngles = { 0f, 30f, 60f };
        public const float GraphRange = 3000f;
        public const float GraphStep = 100f;

        // The plate the table shoots at (kept while the game runs): rolled armor of the reference hardness and quality, or face-hardened.
        public static float TargetMm = 100f;
        public static bool TargetFaceHardened;
        public static int TargetVersion;

        public static ArmorTag Target(float thicknessMm)
        {
            return new ArmorTag { Thickness = Mathf.Max(thicknessMm, 0.1f), FaceHardened = TargetFaceHardened };
        }

        public enum Outcome { Through, Stopped, Ricochet, Glances, Bursts }

        public sealed class Cell
        {
            public Outcome Kind;
            public float Kept;       // share of the shell's energy left behind the plate
            public float Shatter;    // 0..1
            public string Detail;    // the hover text
        }

        public sealed class Result
        {
            public string Name;
            public float Muzzle;
            public float[] Ranges;   // graph samples (m)
            public float[] Speeds;   // m/s at each
            public float[][] Most;   // [graph angle][sample]: the thickest target steel beaten (mm, square to the plate)
            public Cell[,] Cells;    // [table range][table angle]
            public bool Heat, Hesh, Bursts;
        }

        public static Result Compute(PartScript cannonPart)
        {
            if (cannonPart == null || cannonPart.Part == null) return null;
            CannonData data = null;
            foreach (var modifier in cannonPart.Part.Modifiers)
                if (modifier is CannonData) data = (CannonData)modifier;
            CannonTag tag = TagCodec.Parse(cannonPart.Part.Name).Cannon;
            if (data == null || tag == null) return null;

            ShellDesign design = ShellDesign.Of(data, tag);
            ShellAero aero = ShellAero.FromCannon(data, tag);
            Result r = new Result { Name = design.Name, Muzzle = data.ProjectileVelocity };

            int samples = Mathf.RoundToInt(GraphRange / GraphStep) + 1;
            r.Ranges = new float[samples];
            for (int i = 0; i < samples; i++) r.Ranges[i] = i * GraphStep;
            r.Speeds = SpeedsAt(aero, data.ProjectileVelocity, r.Ranges);

            ShellInfo muzzle = ShellAt(design, r.Speeds[0]);
            r.Heat = muzzle.Heat;
            r.Hesh = muzzle.Hesh;
            r.Bursts = design.Behaviour == AmmoKind.HE && !muzzle.Heat && !muzzle.Hesh;

            ArmorTag steel = Target(1f);
            r.Most = new float[GraphAngles.Length][];
            for (int a = 0; a < GraphAngles.Length; a++)
            {
                r.Most[a] = new float[samples];
                for (int i = 0; i < samples; i++)
                    r.Most[a][i] = Most(ShellAt(design, r.Speeds[i]), steel, GraphAngles[a], r);
            }

            ArmorTag plate = Target(TargetMm);
            r.Cells = new Cell[TableRanges.Length, TableAngles.Length];
            for (int i = 0; i < TableRanges.Length; i++)
            {
                int sample = Mathf.Clamp(Mathf.RoundToInt(TableRanges[i] / GraphStep), 0, samples - 1);
                for (int a = 0; a < TableAngles.Length; a++)
                    r.Cells[i, a] = CellAt(ShellAt(design, r.Speeds[sample]), plate, steel, TableRanges[i], TableAngles[a], r);
            }
            return r;
        }

        // The speed at each range (sorted, from 0), flown once.
        private static float[] SpeedsAt(ShellAero aero, float muzzle, float[] ranges)
        {
            float[] speeds = new float[ranges.Length];
            const float step = 0.01f;
            Vector3 velocity = Vector3.forward * Mathf.Max(muzzle, 0f);
            float flown = 0f;
            int next = 0;
            while (next < ranges.Length && ranges[next] <= 0f) speeds[next++] = velocity.z;
            for (int i = 0; i < 60000 && next < ranges.Length; i++)
            {
                if (velocity.z < 1f) break;
                Vector3 after = aero.Slow(velocity, step, 0f);
                float along = 0.5f * (velocity.z + after.z) * step;
                while (next < ranges.Length && flown + along >= ranges[next])
                {
                    speeds[next] = Mathf.Lerp(velocity.z, after.z, (ranges[next] - flown) / Mathf.Max(along, 1e-6f));
                    next++;
                }
                flown += along;
                velocity = after;
            }
            while (next < ranges.Length) speeds[next++] = 0f;   // it never gets there
            return speeds;
        }

        private static ShellInfo ShellAt(ShellDesign design, float speed)
        {
            ShellInfo shell = new ShellInfo { Mass = design.FlightMassKg, Speed = speed, CaliberMm = design.CaliberMm };
            design.Configure(ref shell);
            return shell;
        }

        // The thickest plate of 'steel' beaten at this angle (square to the plate). A HEAT jet: its depth through the plate's cost at the angle.
        private static float Most(ShellInfo shell, ArmorTag steel, float angle, Result r)
        {
            if (r.Bursts) return 0f;
            if (r.Hesh) return ContactBlast.SquashChance(angle) >= 0.5f ? Hesh(shell, steel).ScabMm : 0f;
            if (r.Heat) return JetMm(shell) / Mathf.Max(HeatJet.PlateCostMm(steel, angle), 0.001f);
            if (shell.Speed <= 0f) return 0f;
            return EnergyModel.MostThicknessMm(shell, steel, angle);
        }

        // HESH: what its pat does to this plate (the plate's own thickness: a slope only matters to whether the pat forms).
        private static ContactBlast.Result Hesh(ShellInfo shell, ArmorTag plate)
        {
            float charge = shell.Mass * shell.FillerFraction * (shell.FillerStrength > 0f ? shell.FillerStrength : 1f);
            return ContactBlast.Judge(charge, shell.CaliberMm, shell.PenLengthMm, 0f, plate.Thickness, plate.HardnessBhn, true);
        }

        private static float JetMm(ShellInfo shell)
        {
            return shell.JetMm * HeatJet.StandoffFactor(shell.NoseStandoffCD, shell.BreakupCD);
        }

        private static Cell CellAt(ShellInfo shell, ArmorTag plate, ArmorTag steel, float range, float angle, Result r)
        {
            Cell cell = new Cell();
            string where = (range <= 0f ? "Muzzle" : N(range) + " m") + ", " + N(angle) + " deg: ";
            string plateText = "Plate " + N(plate.Thickness) + " mm " + (plate.FaceHardened ? "face-hardened" : "rolled") + ", " +
                               N(plate.Thickness / Mathf.Max(Mathf.Cos(angle * Mathf.Deg2Rad), 0.1f)) + " mm along the path";

            if (r.Heat)
            {
                float jet = JetMm(shell);
                float cost = HeatJet.PlateCostMm(plate, angle);
                cell.Kind = jet > cost ? Outcome.Through : Outcome.Stopped;
                cell.Kept = 0f;
                cell.Detail = where + "HEAT: the jet goes the same at any range\n" + plateText + "\n" +
                              "Jet " + N(jet) + " mm of steel, the plate costs " + N(cost) + " mm: " +
                              (cell.Kind == Outcome.Through ? "the jet gets through" : "the jet is stopped") +
                              "\nBeats " + N(Most(shell, steel, angle, r)) + " mm at this angle";
                return cell;
            }
            if (r.Hesh)
            {
                ContactBlast.Result h = Hesh(shell, plate);
                float squash = ContactBlast.SquashChance(angle);
                string what = h.Kind == ContactBlast.Outcome.Breach ? "blows a hole through it"
                            : h.Kind == ContactBlast.Outcome.Scab ? "tears a scab off its back (" + N(h.PieceMassKg * 1000f) + " g at " + N(h.PieceSpeed) + " m/s)"
                            : h.Kind == ContactBlast.Outcome.Bulge ? "bulges its back, nothing comes off"
                            : "only dishes its face";
                bool through = h.Kind == ContactBlast.Outcome.Breach || h.Kind == ContactBlast.Outcome.Scab;
                cell.Kind = squash < 0.5f ? Outcome.Bursts : through ? Outcome.Through : Outcome.Stopped;
                cell.Kept = 0f;
                cell.Detail = where + "HESH: the same at any range; the plate's own thickness counts, not its slope\n" + plateText + "\n" +
                              h.ChargeKg.ToString("F1", CultureInfo.InvariantCulture) + " kg of TNT squashed flat: breaches up to " + N(h.BreachMm) + " mm, scabs " + N(h.ScabMm) +
                              ", bulges " + N(h.BulgeMm) + "\n" +
                              (squash <= 0f ? "Too steep: the nose slides off before the charge squashes; it goes off as plain HE"
                               : (squash < 1f ? "Chance the charge squashes here: " + N(squash * 100f) + "% (else it goes off as plain HE). " : "") +
                                 "Squashed, it " + what);
                return cell;
            }
            if (r.Bursts)
            {
                cell.Kind = Outcome.Bursts;
                cell.Detail = where + N(shell.Speed) + " m/s\n" + plateText + "\nHE: bursts on the first thing it touches; only its fragments go on";
                return cell;
            }
            if (shell.Speed <= 0f)
            {
                cell.Kind = Outcome.Stopped;
                cell.Detail = where + "the shell has fallen short of this range";
                return cell;
            }

            float energy = shell.Energy;
            ShellInfo s = shell;
            ImpactDecision d = ImpactRules.Decide(plate, ref s, angle, 0, false);
            cell.Shatter = d.ShatterChance;
            float most = EnergyModel.MostThicknessMm(shell, steel, angle);
            string head = where + N(shell.Speed) + " m/s, " + N(energy / 1000f) + " kJ\n" + plateText + "\n";
            string chances = "\nRicochets from " + N(d.Critical) + " deg; shatter chance " + N(d.ShatterChance * 100f) + "%";

            if (d.BurstOnFace)
            {
                cell.Kind = Outcome.Bursts;
                cell.Detail = head + "Bursts on the face (its fuze goes off at once)" + chances;
            }
            else if (d.Glanced)
            {
                cell.Kind = Outcome.Glances;
                cell.Detail = head + "Glances off: it beats only " + N(most) + " mm at this angle, so it can't dig in and the slope turns it " +
                              "away (chance " + N(d.GlanceChance * 100f) + "%); it gouges the face" + chances;
            }
            else if (d.Ricochet)
            {
                cell.Kind = Outcome.Ricochet;
                cell.Detail = head + "Ricochets: " + N(angle) + " deg is past its " + N(d.Critical) + " deg" + chances;
            }
            else if (d.Blocked)
            {
                cell.Kind = Outcome.Stopped;
                cell.Detail = head + "Stopped: it beats " + N(most) + " mm at this angle" + chances;
            }
            else
            {
                cell.Kind = Outcome.Through;
                float left = Mathf.Max(d.EnergyIn - d.Absorbed, 0f);
                cell.Kept = energy > 0f ? left / energy : 0f;
                string fuze = s.FuseArmed ? "; its fuze starts: bursts " + s.FuseLeft.ToString("F1", CultureInfo.InvariantCulture) + " m behind" : "";
                if (d.Plugged)
                    fuze += "; it punches out a " + N(d.PlugCaliberMm) + " mm plug of " + N(d.Plug.PlugMassKg * 1000f) + " g (Recht-Ipson limit " + N(d.Plug.LimitSpeed) + " m/s" +
                            ")";
                cell.Detail = head + "Through with " + N(cell.Kept * 100f) + "% of its energy (" + N(left / 1000f) + " kJ); it beats " +
                              N(most) + " mm at this angle" + fuze + chances;
            }
            return cell;
        }

        private static string N(float value)
        {
            return value.ToString("F0", CultureInfo.InvariantCulture);
        }
    }
}
