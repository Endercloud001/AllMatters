using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal sealed record JigsawSettlement(string Warning, string HookType, string Method)
{
    internal static readonly JigsawSettlement Graveyard = new(
        "没有休息处直连首战 Boss，本幕将失去安魂簿结算机会。仍要继续吗？",
        "Graveyard.Core.Events.GyLastFire", "IsLastFire");
    internal static readonly JigsawSettlement Vault = new(
        "没有休息处直连首战 Boss，本幕将失去账本结算机会。仍要继续吗？",
        "TreasureVault.Events.VaultEventHooks", "IsPreBossRestSite");

    internal static JigsawSettlement? For(IRunState run) => ForAct(run.Acts.ElementAtOrDefault(run.CurrentActIndex)?.GetType());

    internal static JigsawSettlement? ForAct(Type? act) => (JigsawCompatibility.MapModsEnabled ? act?.FullName : null) switch
    {
        "Graveyard.Core.Acts.Graveyard" => Graveyard,
        "TreasureVault.Core.Acts.TreasureVault" => Vault,
        _ => null
    };

    private static readonly Dictionary<MethodBase, Type> installed = [];

    internal void Install(Type act)
    {
        if (installed.ContainsValue(act))
            return;
        var harmony = new Harmony(ModEntry.ModId + ".Settlement." + act.Name);
        try
        {
            var hook = act.Assembly.GetType(HookType, throwOnError: true)!;
            var target = hook.GetMethod(Method, BindingFlags.Public | BindingFlags.Static | BindingFlags.ExactBinding, [typeof(IRunState)]);
            if (target?.ReturnType != typeof(bool) || target.ContainsGenericParameters)
                throw new MissingMethodException(HookType, Method);
            if (this == Graveyard)
            {
                var settle = hook.GetMethod("Settle", BindingFlags.Public | BindingFlags.Static | BindingFlags.ExactBinding, [typeof(Player), typeof(bool)]);
                if (settle?.ReturnType != typeof(Task) || settle.ContainsGenericParameters)
                    throw new MissingMethodException(HookType, "Settle");
                harmony.Patch(settle, prefix: new HarmonyMethod(typeof(JigsawSettlement), nameof(AutoSettle)));
            }
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(JigsawSettlement), nameof(IsLastFire)));
            installed.Add(target, act);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw retaining native {HookType}.{Method}: {error}");
            try
            { harmony.UnpatchAll(harmony.Id); }
            catch (Exception cleanup) { Console.Error.WriteLine($"Jigsaw settlement cleanup failed: {cleanup}"); }
        }
    }

    // GyLastFireHooks also settles unfinished ledgers on Boss entry without calling IsLastFire.
    private static bool AutoSettle(Player __0, bool __1, ref Task __result)
    {
        if (!__1 || __0.RunState is not RunState native || For(native) != Graveyard ||
            JigsawNativeSession.TryGet(native)?.Map is not { Phase: JigsawPhase.Exploring } map ||
            map.Settlement != Graveyard || map.DirectRest() != null)
            return true;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool IsLastFire(IRunState __0, MethodBase __originalMethod, ref bool __result)
    {
        if (__0 is not RunState native || !installed.TryGetValue(__originalMethod, out var act) ||
            native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType() != act ||
            JigsawNativeSession.TryGet(native)?.Map is not { Phase: JigsawPhase.Exploring } map || map.Settlement != For(native))
            return true;
        __result = map.AtSettlementRest;
        return false;
    }
}

public sealed partial class JigsawRun
{
    // The act is already persisted by the native run. Rebind on SetActMap, including restores.
    internal JigsawSettlement? Settlement { get; set; }

    internal int? DirectRest()
    {
        var nodes = Nodes;
        if (nodes.FirstOrDefault(n => n.Room == JigsawRoom.Boss) is not { } boss)
            return null;
        var edges = Edges;
        return nodes.FirstOrDefault(n => n.Room == JigsawRoom.Rest && edges.Any(e => e.Connects(n.Id, boss.Id)))?.Id;
    }

    internal bool AtSettlementRest => (PendingEntry?.NodeId ?? CurrentNode) is int id && id == DirectRest();

    internal string? SettlementWarning(ulong player, EndChoice choice)
    {
        if (Settlement == null || Phase != JigsawPhase.Editing || !players.Contains(player) ||
            holdings.ContainsKey(player) || endpoints.ContainsKey(player) ||
            choices.TryGetValue(player, out var vote) && vote == choice)
            return null;

        // Boss edges are fixed inside the piece. Every valid automatic extension retains them.
        if (choice == EndChoice.Automatic)
            return (AutomaticWitness ?? JigsawAutomatic.Witness(this)) is { } witness &&
                JigsawAutomatic.Validate(this, witness, out var rest).Success && rest == null
                ? Settlement.Warning : null;

        // Inspection prunes isolated pieces. Returning from the warning must keep even those pieces.
        var preview = new JigsawRun(Pool, Budget) { Phase = JigsawPhase.Inspecting };
        foreach (var placement in placements)
            preview.placements.Add(placement.Key, placement.Value);
        preview.external.AddRange(external);
        return preview.Inspect(out var node).Success && node == null ? Settlement.Warning : null;
    }
}
