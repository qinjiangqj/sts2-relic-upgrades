using HarmonyLib;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Nodes.Combat;
using LegionPet = MegaCrit.Sts2.Core.Models.Monsters.PaelsLegion;
using LegionRelic = MegaCrit.Sts2.Core.Models.Relics.PaelsLegion;

namespace AaaCode.RelicForge;

public sealed partial class ForgedPaelsLegion
{
    internal string PetSkin => ((LegionRelic)Native).Skin;
}

internal static class PaelsLegionVisuals
{
    private static ForgedPaelsLegion? GetForgedRelic(Creature creature) =>
        creature.Monster is LegionPet && creature.PetOwner is { } owner && owner.GetRelic<LegionRelic>() == null
            ? owner.GetRelic<ForgedPaelsLegion>()
            : null;

    [HarmonyPatch(typeof(LegionPet), nameof(LegionPet.SetupSkins))]
    private static class SkinPatch
    {
        private static bool Prefix(LegionPet __instance, MegaSkeleton skeleton)
        {
            // The native pet looks for the original relic, which the upgrade has replaced.
            if (!__instance.IsMutable || GetForgedRelic(__instance.Creature) is not { } relic)
                return true;

            using var data = skeleton.GetData();
            skeleton.SetSkin(data.FindSkin(relic.PetSkin));
            skeleton.SetSlotsToSetupPose();
            return false;
        }
    }

    [HarmonyPatch(typeof(NCreatureStateDisplay), nameof(NCreatureStateDisplay.SetCreature))]
    private static class HealthBarPatch
    {
        private static void Postfix(NCreatureStateDisplay __instance, Creature creature)
        {
            if (GetForgedRelic(creature) == null)
                return;

            __instance.Hide();
            __instance.VisibilityChanged += () =>
            {
                if (__instance.Visible)
                    __instance.Hide();
            };
        }
    }
}
