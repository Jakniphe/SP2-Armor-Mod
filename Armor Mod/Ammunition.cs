using UnityEngine;

namespace ArmorFragments
{
    // How the hit model treats a shell: solid, bursting on the first touch, or bursting after a delay (ShellDesign.Behaviour). The name a
    // player sees (AP, APCBC, APHE, SAPHE, HE...) is ShellDesign.Name.
    internal enum AmmoKind
    {
        AP,     // solid: goes through armor on its own momentum
        APHE,   // explosive with a delay fuze: goes through armor and bursts inside
        HE,     // explosive with an instant fuze: bursts on the first thing it touches
    }

    internal static class Ammunition
    {
        // The nose of each kind of shell when nothing else says: AP is pointed and round, APHE fuller, HE nearly flat.
        public static ShellProfile ProfileOf(AmmoKind kind)
        {
            switch (kind)
            {
                case AmmoKind.APHE: return ShellProfile.Capped;
                case AmmoKind.HE: return ShellProfile.Blunt;
                default: return ShellProfile.Ogive;
            }
        }

        public static string NameOf(AmmoKind kind)
        {
            switch (kind)
            {
                case AmmoKind.APHE: return "APHE";
                case AmmoKind.HE: return "HE";
                default: return "AP";
            }
        }

        // Fills in what a shell is made of (its kind, fuze, filler, casing) from the firing cannon's [CAN] tag ('tag'; null for a cannon
        // without one, whose shell is the game's own: 'explosive' is then the game's Projectile Type). Mass and speed are the caller's.
        public static void Configure(ref ShellInfo shell, bool explosive, CannonTag tag)
        {
            ShellDesign.Build(shell.CaliberMm, false, explosive, shell.Mass, tag).Configure(ref shell);
        }
    }
}
