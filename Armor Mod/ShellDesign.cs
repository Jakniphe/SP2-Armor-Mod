using System.Reflection;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using UnityEngine;

namespace ArmorFragments
{
    // The fuze of an explosive shell.
    internal enum FuzeKind
    {
        None,       // a solid shell: nothing to set off
        Instant,    // a nose fuze: it bursts on the first thing it touches
        Delay,      // a base fuze: started by armor (as thick as its sensitivity, or more), it bursts a few milliseconds later
    }

    // What a mod cannon's shell is, worked out from the cannon (caliber, Projectile Style) and its [CAN] tag: the one description the
    // fired shell (mass, drag), the hit (kind, fuze, filler), the ammo racks (the round's size and weight) and the designer's readouts use.
    //
    // A "Basic" shell is one continuum from solid shot to high explosive. It is steel; its length (in calibers) and caliber give its volume;
    // its filler is a share of its mass at the explosive's density, so more filler means a lighter shell with thinner walls. An AP cap
    // and a windshield add their own steel. The name read out (AP, APC, APBC, APCBC, APHE..., SAPHE, HE) follows from the caps and the filler.
    //
    // A cannon without a [CAN] tag keeps the game's own shell: a lead slug of the game's size, Basic or Explosive.
    internal struct ShellDesign
    {
        public const float DefaultLength = 3.5f;        // calibers: about what a WWII armor-piercing shell measures without its windshield
        public const float MinLength = 1.5f;
        public const float MaxLength = 6f;
        public const float SteelDensity = 7850f;        // kg/m3
        public const float FillerDensity = 1650f;       // kg/m3, TNT
        public const float GameShellDensity = 11342f;   // kg/m3: the game makes every shell of lead (CannonScript.Fire)
        public const float SlugSolidShare = 0.80f;      // a slug's volume, as a share of the full cylinder (the pointed nose takes the rest)
        public const float ApCapShare = 0.10f;          // an AP cap's steel, as a share of the shell's own mass
        public const float WindshieldShare = 0.02f;     // a windshield's (thin and hollow)
        public const float DefaultDelayMs = 1.5f;       // a base fuze's delay
        public const float DefaultSensitivityMm = 10f;  // armor it takes to start a base fuze
        public const float ApheMaxFiller = 5f;          // percent: up to here an explosive shell is named APHE...
        public const float SapheMaxFiller = 15f;        // ... up to here SAPHE, above it HE

        // HEAT: a shaped charge behind a hollow nose. The cone's hollow leaves it lighter than a steel shell of its size (a 7.5 cm Gr.38 Hl/C
        // weighs about 0.7 of the PzGr.39 it fits beside); its charge is a share of what is left. Its length is its nose's standoff (HeatJet).
        public const float HeatHollowShare = 0.30f;
        public const float HeatCharge = 15f;            // percent
        public const float HeatBodyBhn = 250f;          // a thin mild-steel body

        // HESH (high-explosive squash head): a thin mild-steel body full of plastic explosive behind a soft nose. On a plate the nose crumples
        // and the explosive spreads into a flat pat before the base fuze fires, so the whole of its shock goes into the plate (ContactBlast). A
        // quarter of its weight is explosive (the 105 mm L35 had about 2 kg in 11 kg); its length sets how much.
        public const int HeshType = 3;
        public const float HeshCharge = 25f;            // percent
        public const float HeshBodyBhn = 200f;          // thin mild steel

        // Sub-caliber shells (APCR / HVAP): a hard core inside a light full-caliber body. The whole round flies (its body is the streamlined
        // shape, so it drags as a windshielded shell); at a plate the body crumples and the core alone goes in (ShellInfo.MeetPlate).
        // The core is CorePercent of the caliber wide and CoreLengthShare of the round long (at the default 3.5 calibers, 1.47 calibers: the
        // 7.5 cm PzGr 40 had a core 28 mm wide and 111 mm long); the body is light alloy with a steel base and nose. A longer round has a
        // longer, heavier core.
        // Windshield: off, APCR (the German style, a ballistic cap on the core); on, HVAP (the US style, a light alloy windshield over a full
        // body). Both are streamlined, but the windshield's long ogive slips through the air better: fitted to the recorded fall of
        // penetration with range (5 German rounds, the M93 and T30E16), the German style drags ApcrForm and the US style HvapForm times a
        // windshielded shell (ShellAero.ExtraForm), about 12% less. The windshield also adds its weight.
        public const float ApcrForm = 0.98f;
        public const float HvapForm = 0.86f;
        public const int ApcrType = 2;
        public const float DefaultCorePercent = 40f;
        public const float MinCorePercent = 20f;
        public const float MaxCorePercent = 60f;
        public const float CoreLengthShare = 0.42f;
        public const float BodyDensity = 3200f;         // kg/m3

        // Sabot rounds: a penetrator held in the bore by a light alloy sabot that falls away at the muzzle, so only the penetrator flies
        // and strikes. The penetrator is the core width (p=) of the bore wide and PenetratorLd of its own widths long (a=), of a core
        // material of its era. One type; what it is follows from its length:
        //  - Up to FinLd: APDS (discarding sabot, spun). A short core in a pot sabot of light alloy as long as itself, filling the bore
        //    around it (an estimate: the WWII and early Cold War pot sabots were thick light alloy cups). Spin keeps a core straight only
        //    while it is short, which is where the line is drawn.
        //  - Longer: APFSDS (fin-stabilized), from the Cold War on. A long rod with steel fins (FinShare of its mass) in a saddle sabot. The sabot's light alloy is
        //    SabotRodShare of the rod's length times the bore's area outside the rod, fitted to the 120 mm DM53 (5 kg flying, 8.35 kg
        //    with its sabot).
        //  - In the air, only the penetrator: its width and weight, a pointed shape with drag ApdsForm or ApfsdsForm times a windshielded
        //    shell's. Fitted to the speed lost with range: the 17-pounder's APDS (209 mm at 500 yards, 161 at 2000: about 140 m/s lost per
        //    km near 1150 m/s, with a 40 mm, 3.1 kg core) and, for APFSDS, the DM53 (about 55 m/s per km at 1670 m/s) and the early Soviet
        //    125 mm steel rods (about 140 m/s per km near 1800 m/s), which the one factor fits both.
        public const int SabotType = 4;
        public const float ApdsForm = 2.0f, ApfsdsForm = 2.1f;
        public const float SabotDensity = 2800f;        // kg/m3, aluminium alloy
        public const float FinShare = 0.06f;
        public const float SabotRodShare = 0.16f;
        public const float FinLd = 6f;                  // longer than this, the penetrator has fins (APFSDS)
        public const float MinSabotPercent = 12f, MaxSabotPercent = 60f;
        public const float MinSabotLd = 2.5f, MaxSpunLd = 6f, MaxSabotLd = 35f;
        public const float DefaultApdsPercent = 45f, DefaultApdsLd = 4f;         // a WWII or early Cold War APDS
        public const float DefaultApfsdsPercent = 22f, DefaultApfsdsLd = 20f;    // a Cold War or modern APFSDS

        // The longest penetrator of an era: fins (and so long rods) come in the Cold War.
        public static float MaxLdOf(ShellEra era)
        {
            return era >= ShellEra.ColdWar ? MaxSabotLd : MaxSpunLd;
        }

        public bool Modded;             // a mod cannon's shell (false: the game's own)
        public bool Heat;               // a shaped charge (HEAT) instead of a steel shell
        public bool Hesh;               // a squash head (HESH)
        public bool SubCaliber;         // a core in a light body (APCR / HVAP), or in a sabot (APDS, APFSDS)
        public bool Sabot;              // the sabot falls away at the muzzle: only the penetrator flies (APDS, APFSDS)
        public bool Fins;               // fin-stabilized (APFSDS)
        public float PenetratorLd;      // a sabot round's penetrator: its length in its own widths
        public float SabotMassKg;       // the sabot that falls away
        public CoreMaterial Core;       // the core's material
        public float CorePercent;       // the core's diameter, percent of the caliber
        public float CoreMassKg;
        public float CoreLengthMm;
        public ShellEra Era;            // the technology it was made with (ShellEras)
        public float FillerStrength;    // its filler against TNT (the era's)
        public float CaliberMm;
        public bool Sphere;             // the game's Sphere projectile style: a ball
        public float LengthCalibers;    // a slug's length
        public bool ApCap;
        public bool Windshield;
        public float FillerPercent;
        public FuzeKind Fuze;
        public float DelayMs;           // a Delay fuze's
        public float SensitivityMm;     // a Delay fuze's
        public float CasingBrittleness; // 0..1: how finely the casing breaks up in a burst (from the shell's steel)
        public float HardnessBhn;       // the nose's steel (ArmorMaterial)
        public float Quality;           // percent

        // In the hit model's percent scale (100 = a hardened AP nose), which is made for steel: a carbide core counts as the hardest steel there.
        public float Hardness
        {
            get { return ArmorMaterial.ShellPercent(Mathf.Min(HardnessBhn, ArmorMaterial.MaxShellBhn)); }
        }

        public float CoreCaliberMm
        {
            get { return SubCaliber ? CaliberMm * CorePercent / 100f : CaliberMm; }
        }

        // The shape the air sees: a windshield, or a sub-caliber round's streamlined body.
        public bool Streamlined
        {
            get { return Windshield || SubCaliber; }
        }

        // The bare blunt nose under a windshield (APBC): it bites into slopes a little better than a pointed one.
        public bool BluntNose
        {
            get { return Windshield && !ApCap; }
        }
        public float MassKg;            // the round as loaded (with its sabot)

        // What flies after the muzzle: a sabot round's penetrator, otherwise the whole shell.
        public float FlightMassKg
        {
            get { return Sabot ? CoreMassKg : MassKg; }
        }

        // The type number of the Type list (CannonTag t=).
        public int TypeIndex
        {
            get { return Heat ? 1 : Hesh ? HeshType : Sabot ? SabotType : SubCaliber ? ApcrType : 0; }
        }

        public bool Explosive
        {
            get { return FillerPercent > 0f; }
        }

        // HEAT: how deep its jet goes into steel at the standoff the era's rounds were built with, mm (the era's charge diameters x the
        // caliber; 0 for a steel shell). JetAtFaceMm: on a plate its nose touches, at the standoff its length gives.
        public float JetMm
        {
            get { return Heat ? ShellEras.HeatK(Era) * CaliberMm : 0f; }
        }

        public float NoseStandoffCD
        {
            get { return HeatJet.NoseStandoffCD(LengthCalibers); }
        }

        public float JetAtFaceMm
        {
            get { return JetMm * HeatJet.StandoffFactor(NoseStandoffCD, ShellEras.BreakupCD(Era)); }
        }

        // How the hit model treats it: solid, bursting on contact, or bursting after a delay.
        public AmmoKind Behaviour
        {
            get { return !Explosive ? AmmoKind.AP : (Fuze == FuzeKind.Delay ? AmmoKind.APHE : AmmoKind.HE); }
        }

        public float LengthM
        {
            get { return (Sphere ? 1f : LengthCalibers) * CaliberMm / 1000f; }
        }

        // The nose the impact simulation and the drag see: a bare AP cap is blunter; a windshield (or no cap at all) is a long ogive.
        public ShellProfile Nose
        {
            get
            {
                if (!Modded) return Ammunition.ProfileOf(Behaviour);
                if (Hesh) return ShellProfile.Blunt;
                return ApCap && !Windshield ? ShellProfile.Capped : ShellProfile.Ogive;
            }
        }

        // AP, APC, APBC, APCBC; APHE, APC-HE, APHEBC, APCBC-HE; SAPHE, SAPC-HE, SAPHEBC, SAPCBC-HE; HE, HE-C, HE-BC, HE-CBC.
        public string Name
        {
            get
            {
                if (!Modded) return Explosive ? "HE (game shell)" : "AP (game shell)";
                if (Sphere) return Explosive ? "Explosive ball" : "Solid ball";
                if (Heat) return "HEAT";
                if (Hesh) return "HESH";
                if (Sabot) return Fins ? "APFSDS" : "APDS";
                if (SubCaliber) return Windshield ? "HVAP" : "APCR";
                if (FillerPercent <= 0f)
                    return ApCap ? (Windshield ? "APCBC" : "APC") : (Windshield ? "APBC" : "AP");
                if (FillerPercent <= ApheMaxFiller)
                    return ApCap ? (Windshield ? "APCBC-HE" : "APC-HE") : (Windshield ? "APHEBC" : "APHE");
                // The same pattern as the AP family: C = AP cap, BC = ballistic cap (windshield), CBC = both.
                if (FillerPercent <= SapheMaxFiller)
                    return ApCap ? (Windshield ? "SAPCBC-HE" : "SAPC-HE") : (Windshield ? "SAPHEBC" : "SAPHE");
                return ApCap ? (Windshield ? "HE-CBC" : "HE-C") : (Windshield ? "HE-BC" : "HE");
            }
        }

        public static ShellDesign FromCannon(CannonData data)
        {
            CannonTag tag = data != null && data.Part != null ? TagCodec.Parse(data.Part.Name).Cannon : null;
            return Of(data, tag);
        }

        public static ShellDesign Of(CannonData data, CannonTag tag)
        {
            if (data == null) return Build(1f, false, false, 1f, tag);
            return Build(data.CaliberInMilimeters, data.AmmoStyle == CannonData.ProjectileStyle.Sphere,
                         data.AmmoType == CannonData.ProjectileType.Explosive, data.ProjectileVolume * GameShellDensity, tag);
        }

        // gameExplosive: the game's Projectile Type (what a cannon from before the shell settings, or one without a tag, fires).
        // gameMassKg: the game's own shell (used when there is no tag).
        public static ShellDesign Build(float caliberMm, bool sphere, bool gameExplosive, float gameMassKg, CannonTag tag)
        {
            ShellDesign design = new ShellDesign
            {
                CaliberMm = Mathf.Max(caliberMm, 1f),
                Sphere = sphere,
                HardnessBhn = tag != null
                    ? tag.ShellBhn
                    : ArmorFragmentsPlugin.DefaultShellHardness.Value / 100f * ArmorMaterial.ReferenceShellBhn,
                Quality = ArmorMaterial.DefaultShellQuality,
                Era = ShellEras.Default,
                FillerStrength = 1f,
            };

            if (tag == null)
            {
                // The game's own shell: a lead slug or ball of the game's size; explosive ones burst on contact.
                design.LengthCalibers = design.Sphere ? 1f : 1.5f;
                design.FillerPercent = gameExplosive ? ArmorFragmentsPlugin.FillerHE.Value : 0f;
                design.Fuze = gameExplosive ? FuzeKind.Instant : FuzeKind.None;
                design.CasingBrittleness = ArmorFragmentsPlugin.DefaultShellBrittleness.Value / 100f;
                design.MassKg = Mathf.Max(gameMassKg, 0.001f);
                return design;
            }

            design.Modded = true;
            // The era sets the quality.
            design.Era = ShellEras.Clamp(tag.Era);
            ShellEra first = ShellEras.First(design.Sphere ? 0 : tag.ShellType ?? 0);
            if (design.Era < first) design.Era = first;   // a type has no eras from before it was made
            design.Quality = ShellEras.Quality(design.Era);
            design.FillerStrength = ShellEras.FillerStrength(design.Era);
            design.LengthCalibers = Mathf.Clamp(tag.LengthCalibers ?? DefaultLength, MinLength, MaxLength);

            if (tag.ShellType == 1 && !design.Sphere)
            {
                // HEAT: a shaped charge behind a hollow nose, set off by a nose fuze on the first thing it touches.
                design.Heat = true;
                design.HardnessBhn = HeatBodyBhn;
                design.FillerPercent = HeatCharge;
                design.Fuze = FuzeKind.Instant;
                design.DelayMs = DefaultDelayMs;
                design.SensitivityMm = DefaultSensitivityMm;
                design.CasingBrittleness = CasingBrittlenessOf(design.HardnessBhn);
                design.MassKg = MassOf(design) * (1f - HeatHollowShare);
                return design;
            }

            if (tag.ShellType == HeshType && !design.Sphere)
            {
                // HESH: plastic explosive in a thin soft body; its base fuze fires once the nose has squashed (on a part that is not armor,
                // it bursts as it touches, as HE).
                design.Hesh = true;
                design.FillerStrength = ShellEras.HeshFillerStrength(design.Era);
                design.HardnessBhn = HeshBodyBhn;
                design.FillerPercent = HeshCharge;
                design.Fuze = FuzeKind.Instant;
                design.DelayMs = DefaultDelayMs;
                design.SensitivityMm = DefaultSensitivityMm;
                design.CasingBrittleness = CasingBrittlenessOf(design.HardnessBhn);
                design.MassKg = MassOf(design);
                return design;
            }

            if (tag.ShellType == SabotType && !design.Sphere)
            {
                bool rods = design.Era >= ShellEra.ColdWar;   // a new sabot round starts as its era's usual one
                design.SubCaliber = true;
                design.Sabot = true;
                design.PenetratorLd = Mathf.Clamp(tag.PenetratorLd ?? (rods ? DefaultApfsdsLd : DefaultApdsLd), MinSabotLd, MaxLdOf(design.Era));
                bool fins = design.PenetratorLd > FinLd;
                design.Fins = fins;
                CoreMaterial fallback = rods && CoreMaterials.InEra(CoreMaterial.TungstenAlloy, design.Era) ? CoreMaterial.TungstenAlloy : CoreMaterials.Default;
                design.Core = CoreMaterials.Clamp(tag.CoreMaterial ?? (int)fallback);
                if (!CoreMaterials.InEra(design.Core, design.Era)) design.Core = fallback;   // not made yet in its era
                design.CorePercent = Mathf.Clamp(tag.CorePercent ?? (rods ? DefaultApfsdsPercent : DefaultApdsPercent), MinSabotPercent, MaxSabotPercent);
                design.HardnessBhn = CoreMaterials.Bhn(design.Core);
                design.Fuze = FuzeKind.None;
                design.CasingBrittleness = 0f;
                float d = design.CaliberMm / 1000f, dc = design.CoreCaliberMm / 1000f;
                float length = design.PenetratorLd * dc;
                float area = Mathf.PI * 0.25f * dc * dc, ring = Mathf.Max(Mathf.PI * 0.25f * d * d - area, 0f);
                design.CoreLengthMm = length * 1000f;
                design.CoreMassKg = Mathf.Max(area * length * CoreMaterials.Density(design.Core), 0.001f) * (fins ? 1f + FinShare : 1f);
                design.SabotMassKg = ring * (fins ? SabotRodShare * length : length) * SabotDensity;
                design.LengthCalibers = fins ? length / d : length / d + 1f;   // a pot sabot's base and the core's cap add about a caliber
                design.MassKg = design.CoreMassKg + design.SabotMassKg;
                return design;
            }

            if (tag.ShellType == ApcrType && !design.Sphere)
            {
                // APCR / HVAP: the core of its material in a light body; solid.
                design.SubCaliber = true;
                design.Core = CoreMaterials.Clamp(tag.CoreMaterial ?? (int)CoreMaterials.Default);
                if (!CoreMaterials.InEra(design.Core, design.Era)) design.Core = CoreMaterials.Default;   // not made yet in its era
                design.CorePercent = Mathf.Clamp(tag.CorePercent ?? DefaultCorePercent, MinCorePercent, MaxCorePercent);
                design.HardnessBhn = CoreMaterials.Bhn(design.Core);
                design.Fuze = FuzeKind.None;
                design.CasingBrittleness = 0f;
                float d = design.CaliberMm / 1000f, dc = design.CoreCaliberMm / 1000f;
                float coreLength = CoreLengthShare * design.LengthCalibers * d;
                float coreVolume = Mathf.PI * 0.25f * dc * dc * coreLength;
                float bodyVolume = Mathf.Max(Mathf.PI * 0.25f * d * d * design.LengthCalibers * d * SlugSolidShare - coreVolume, 0f);
                design.CoreLengthMm = coreLength * 1000f;
                design.CoreMassKg = Mathf.Max(coreVolume * CoreMaterials.Density(design.Core), 0.001f);
                design.Windshield = tag.Windshield;
                design.MassKg = (design.CoreMassKg + bodyVolume * BodyDensity) * (1f + (design.Windshield ? WindshieldShare : 0f));
                return design;
            }

            design.ApCap = tag.ApCap && !design.Sphere;
            design.Windshield = tag.Windshield && !design.Sphere;

            // Filler: as set; a cannon from before (no filler set, the game's Explosive type) keeps its kind's default.
            float filler = tag.FillerPercent ?? (gameExplosive
                ? (tag.Fuse.HasValue || tag.FuseDelayMs.HasValue ? ArmorFragmentsPlugin.FillerAPHE.Value : ArmorFragmentsPlugin.FillerHE.Value)
                : 0f);
            design.FillerPercent = Mathf.Clamp(filler, 0f, 50f);

            if (!design.Explosive) design.Fuze = FuzeKind.None;
            else if (tag.FuseDelayMs.HasValue || tag.Fuse.HasValue) design.Fuze = FuzeKind.Delay;
            else design.Fuze = FuzeKind.Instant;
            design.DelayMs = Mathf.Max(tag.FuseDelayMs ?? DefaultDelayMs, 0f);
            design.SensitivityMm = Mathf.Max(tag.FuseSensitivityMm ?? DefaultSensitivityMm, 0f);
            // The casing breaks up as its steel does: harder steel into more, smaller fragments.
            design.CasingBrittleness = CasingBrittlenessOf(design.HardnessBhn);

            design.MassKg = MassOf(design);
            return design;
        }

        // How finely an explosive shell's casing breaks up: from its steel's hardness (harder steel, smaller pieces). Not from its quality:
        // better-made steel is tougher, which keeps a shot whole, but a casing made to fragment is made to break up, not to hold.
        private static float CasingBrittlenessOf(float bhn)
        {
            return 1f - ArmorMaterial.ShellToughness(bhn, 100f);
        }

        // Steel with the filler's share of the mass at the explosive's density, plus the caps' steel.
        private static float MassOf(ShellDesign design)
        {
            float d = design.CaliberMm / 1000f;
            float volume = design.Sphere
                ? Mathf.PI / 6f * d * d * d
                : Mathf.PI * 0.25f * d * d * (design.LengthCalibers * d) * SlugSolidShare;
            float f = Mathf.Clamp01(design.FillerPercent / 100f);
            float density = 1f / (f / FillerDensity + (1f - f) / SteelDensity);
            float caps = (design.ApCap ? ApCapShare : 0f) + (design.Windshield ? WindshieldShare : 0f);
            return Mathf.Max(volume * density * (1f + caps), 0.001f);
        }

        // Fills in what the hit model needs to know about the shell (its mass and speed are the caller's).
        public void Configure(ref ShellInfo shell)
        {
            shell.Hardness = Hardness;
            shell.HardnessBhn = HardnessBhn;
            shell.Quality = Quality;
            shell.ApCap = ApCap;
            shell.BluntNose = BluntNose;
            shell.Explosive = Explosive;
            shell.HasFuse = Fuze == FuzeKind.Delay;
            shell.FuseDelay = DelayMs / 1000f;
            shell.FuseSensitivityMm = SensitivityMm;
            shell.FuseArmed = false;
            shell.FuseLeft = 0f;
            shell.FillerFraction = Explosive ? Mathf.Clamp01(FillerPercent / 100f) : 0f;
            shell.FillerStrength = FillerStrength;
            shell.Brittleness = Explosive ? CasingBrittleness : 0f;
            shell.Heat = Heat;
            shell.Hesh = Hesh;
            shell.HeshPat = false;
            shell.JetMm = JetMm;
            shell.NoseStandoffCD = Heat ? NoseStandoffCD : 0f;
            shell.BreakupCD = ShellEras.BreakupCD(Era);
            shell.PenLengthMm = LengthM * 1000f;
            shell.Core = SubCaliber;
            if (Sabot) shell.CaliberMm = CoreCaliberMm;   // the sabot is gone: the penetrator is all that flies
            if (SubCaliber)
            {
                shell.CoreCaliberMm = CoreCaliberMm;
                shell.CoreMass = CoreMassKg;
                shell.CoreMat = Core;
                shell.PenLengthMm = CoreLengthMm;
                shell.CoreDensity = CoreMaterials.Density(Core);
                shell.CoreToughness = CoreMaterials.Toughness(Core);
                shell.CoreShatters = CoreMaterials.CanShatter(Core);
                shell.CoreIncendiary = Core == CoreMaterial.DepletedUranium;
            }
            if (Modded) shell.Custom = Nose;
        }

        // ---- The game's Projectile Type follows the filler ----------------------------------------------------------------

        private static readonly FieldInfo ProjectileTypeField =
            HarmonyLib.AccessTools.Field(typeof(CannonData), "_projectileType");

        // A mod cannon's Projectile Type is not the player's to set: Explosive with any filler, Basic without. (It picks the game's own
        // projectile; the mod's hit model reads the design.) True if it changed.
        public static bool SyncGameType(CannonData data)
        {
            if (data == null || ProjectileTypeField == null || data.Part == null) return false;
            CannonTag tag = TagCodec.Parse(data.Part.Name).Cannon;
            if (tag == null) return false;
            CannonData.ProjectileType wanted = Of(data, tag).Explosive ? CannonData.ProjectileType.Explosive : CannonData.ProjectileType.Basic;
            if (data.AmmoType == wanted) return false;
            ProjectileTypeField.SetValue(data, wanted);
            return true;
        }
    }
}
