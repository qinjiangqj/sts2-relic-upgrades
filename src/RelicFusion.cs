using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BaseLib.Utils;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace AaaCode.RelicForge;

internal static class RelicFusion
{
    private const int Used = -1;
    private const string Guard = "guard";
    private const string GuardSix = "guard_6";
    private const string Draw = "draw";
    private const string Strength = "strength";
    private const string SecondTurnStrength = "strength_turn_2";
    private const int CardsDrawn = 1;
    private const int StrengthGained = 1;
    private const string TitleKey = "AAACODE_RELIC_FUSION.title";
    private static readonly SavedSpireField<RunState, int> Offer = new(() => 0, "AAcodeRelicFusionOffer");
    private static readonly SavedSpireField<RelicModel, string> Attached = new(() => null, "AAcodeRelicFusionEffect");
    private static readonly ConditionalWeakTable<ICombatState, FusionTrigger> Triggers = new();
    private sealed class FusionTrigger { internal bool Used; }

    internal readonly record struct Choice(RelicModel Main, RelicModel Material);

    internal static void Register() => _ = Offer;

    internal static bool CanOffer(RunState state) =>
        state.CurrentActIndex is >= ForgeRules.FirstChapter and <= ForgeRules.LastChapter &&
        Offer.Get(state) != Used && Offer.Get(state) < state.CurrentActIndex;

    internal static void SettleOffer(RunState state, bool fused) =>
        Offer.Set(state, fused ? Used : state.CurrentActIndex);

    internal static void Inherit(RelicModel source, RelicModel replacement)
    {
        if (Attached.Get(source) is { } effect)
            Attached.Set(replacement, effect);
    }

    private static bool CanHost(RelicModel relic) =>
        !relic.IsMelted && !relic.IsUsedUp && !relic.IsWax && !relic.IsStackable;

    private static string? MaterialEffect(RelicModel relic) => CanHost(relic) && relic.IsTradable
        ? relic.Rarity switch
        {
            RelicRarity.Common => GuardSix,
            RelicRarity.Uncommon => Draw,
            RelicRarity.Rare => Strength,
            RelicRarity.Shop => SecondTurnStrength,
            _ => null,
        }
        : null;

    // Released saves already use "guard" for four Block and "strength" for turn one.
    private static int BlockBonus(string? effect) => effect switch
    {
        Guard => 4,
        GuardSix => 6,
        _ => 0,
    };

    private static string? EffectText(string? effect) => effect switch
    {
        Guard or GuardSix => ForgeText.Pick(
            $"每场战斗第一次获得格挡时，额外获得 {BlockBonus(effect)} 点格挡。",
            $"The first time you gain Block each combat, gain {BlockBonus(effect)} additional Block."),
        Draw => ForgeText.Pick($"每场战斗第一回合开始时，额外抽 {CardsDrawn} 张牌。",
            $"At the start of your first turn each combat, draw {CardsDrawn} additional card."),
        Strength => ForgeText.Pick($"每场战斗第一回合开始时，获得 {StrengthGained} 点力量。",
            $"At the start of your first turn each combat, gain {StrengthGained} Strength."),
        SecondTurnStrength => ForgeText.Pick($"每场战斗你的第二回合开始时，获得 {StrengthGained} 点力量。",
            $"At the start of your second turn each combat, gain {StrengthGained} Strength."),
        _ => null,
    };

    private static string RelicName(RelicModel relic) => relic.Title.GetFormattedText();
    private static string RelicDescription(RelicModel relic) => Regex.Replace(relic.DynamicDescription.GetFormattedText(),
        @"\[img[^\]]*\].*?\[/img\]|\[/?[a-zA-Z][^\]\r\n]*\]", "");

    internal static async Task<Choice?> Pick(Player player)
    {
        var materials = player.Relics
            .Select(relic => (Relic: relic, Effect: MaterialEffect(relic)))
            .Where(entry => entry.Effect != null)
            .ToArray();
        var hosts = player.Relics.Where(main => CanHost(main) &&
            materials.Any(entry => !ReferenceEquals(entry.Relic, main))).ToArray();
        string title = ForgeText.Pick("遗物融合", "Relic Fusion");
        var hostOptions = hosts.Select(main => (RelicName(main), RelicDescription(main))).ToArray();

        while (await ForgeInterface.ChooseIndex(title,
            ForgeText.Pick("选择要保留的主遗物。每局最多融合一次。",
                "Choose the relic to keep. You can fuse once per run."),
            ForgeText.Pick("选择材料", "Choose Material"), ForgeText.Pick("跳过", "Skip"), hostOptions) is int mainIndex)
        {
            RelicModel main = hosts[mainIndex];
            var candidates = materials.Where(entry => !ReferenceEquals(entry.Relic, main)).ToArray();
            var materialOptions = candidates.Select(entry =>
            {
                string name = RelicName(entry.Relic);
                string? effect = EffectText(entry.Effect);
                string original = RelicDescription(entry.Relic);
                return (name, ForgeText.Pick($"附加效果 · {effect}\n\n将消耗 {name} · {original}",
                    $"Added effect · {effect}\n\nConsumes {name} · {original}"));
            }).ToArray();
            string mainName = RelicName(main);
            int? materialIndex = await ForgeInterface.ChooseIndex(title,
                ForgeText.Pick($"选择要消耗的材料遗物。附加效果将加到 {mainName} 上。",
                    $"Choose a relic to consume. The added effect goes on {mainName}."),
                ForgeText.Pick("确认融合", "Fuse Relics"), ForgeText.Pick("返回", "Back"), materialOptions);
            if (materialIndex is int index)
                return new Choice(main, candidates[index].Relic);
        }

        return null;
    }

    internal static async Task<bool> TryFuse(Player player, Choice choice)
    {
        if (player.RunState is not RunState state || !CanOffer(state) || !ForgeService.IsSupported(state) ||
            state.CurrentRoom is not EventRoom { CanonicalEvent: AncientEventModel } ||
            ReferenceEquals(choice.Main, choice.Material) ||
            !player.Relics.Contains(choice.Main) || !player.Relics.Contains(choice.Material) ||
            !CanHost(choice.Main) || MaterialEffect(choice.Material) is not { } effect)
            return false;

        try
        {
            await RelicCmd.Remove(choice.Material);
        }
        catch (Exception error)
        {
            Log.Error($"[RelicForge] Fusion material removal failed: {error}");
        }
        // The command can fail in AfterRemoved after the inventory mutation has already committed.
        if (player.Relics.Contains(choice.Material))
            return false;

        Attached.Set(choice.Main, effect);
        return true;
    }

    private static RelicModel? ActiveRelic(Player player) =>
        player.Relics.FirstOrDefault(relic => !relic.IsMelted && !relic.IsUsedUp && Attached.Get(relic) != null);

    private static bool TryTrigger(ICombatState combatState)
    {
        FusionTrigger trigger = Triggers.GetValue(combatState, _ => new FusionTrigger());
        if (trigger.Used)
            return false;

        trigger.Used = true;
        return true;
    }

    [HarmonyPatch(typeof(RelicModel), nameof(RelicModel.HoverTips), MethodType.Getter)]
    private static class FusionTooltipPatch
    {
        private static void Postfix(RelicModel __instance, ref IEnumerable<IHoverTip> __result)
        {
            if (EffectText(Attached.Get(__instance)) is not { } description)
                return;

            LocManager.Instance.GetTable("relics").MergeWith(new()
            {
                [TitleKey] = ForgeText.Pick("融合效果", "Fusion Effect"),
            });
            __result = __result.Append(new HoverTip(new LocString("relics", TitleKey), description));
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterBlockGained))]
    private static class FusionGuardPatch
    {
        private static void Prefix(ICombatState combatState, Creature creature, decimal amount,
            out (RelicModel Relic, int Bonus)? __state)
        {
            __state = null;
            if (amount <= 0 || creature.Player is not { } player || ActiveRelic(player) is not { } relic)
                return;

            int bonus = BlockBonus(Attached.Get(relic));
            if (bonus > 0 && TryTrigger(combatState))
                __state = (relic, bonus);
        }

        private static void Postfix(Creature creature, (RelicModel Relic, int Bonus)? __state, ref Task __result)
        {
            if (__state is { } trigger)
                __result = AddBlock(__result, creature, trigger.Relic, trigger.Bonus);
        }

        private static async Task AddBlock(Task original, Creature creature, RelicModel relic, int bonus)
        {
            await original;
            relic.Flash();
            await CreatureCmd.GainBlock(creature, bonus, ValueProp.Unpowered, null);
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterPlayerTurnStart))]
    private static class FusionTurnStartPatch
    {
        private static void Postfix(ICombatState combatState, PlayerChoiceContext choiceContext, Player player, ref Task __result)
        {
            if (ActiveRelic(player) is not { } relic)
                return;

            string? effect = Attached.Get(relic);
            bool due = (effect, player.PlayerCombatState?.TurnNumber) is (Draw or Strength, 1) or (SecondTurnStrength, 2);
            if (due && TryTrigger(combatState))
                __result = ApplyEffect(__result, choiceContext, player, relic, draw: effect == Draw);
        }

        private static async Task ApplyEffect(Task original, PlayerChoiceContext context, Player player, RelicModel relic, bool draw)
        {
            await original;
            relic.Flash();
            context.PushModel(relic);
            try
            {
                if (draw)
                    await CardPileCmd.Draw(context, CardsDrawn, player, fromHandDraw: true);
                else
                    await PowerCmd.Apply<StrengthPower>(context, player.Creature, StrengthGained, player.Creature, null);
            }
            finally
            {
                context.PopModel(relic);
            }
        }
    }
}
