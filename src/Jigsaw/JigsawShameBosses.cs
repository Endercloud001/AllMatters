using System.Reflection;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawShameBosses
{
    // The workshop modifier persists the host's TV decision. Reading local
    // settings here would let two clients generate different pieces.
    internal static EncounterModel[] Order(RunState native)
    {
        if (JigsawCompatibility.MapModAct(native) is not { } act || !JigsawShameMachines.IsShameAct(act))
            return [];
        var map = act.Assembly.GetType("TheShame.Core.ShameActMap", throwOnError: true)!;
        MethodInfo Method(string name) => map.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic, [typeof(IRunState)])
            ?? throw new MissingMethodException(map.FullName, name);
        bool tv = Method("HasTvBoss").Invoke(null, [native]) is true;
        if (native.AscensionLevel >= 10)
        {
            if (Method("Order").Invoke(null, [native]) is not EncounterModel[] { Length: 4 } cross ||
                FirstCount(cross) != (tv ? 3 : 2))
                throw new InvalidDataException("耻辱高进阶首领顺序与电视设置不符。");
            return cross;
        }
        if (!tv)
        {
            try
            {
                return [native.Act.BossEncounter];
            }
            catch (InvalidOperationException)
            {
                return [];
            }
        }
        if (Method("Order").Invoke(null, [native]) is not EncounterModel[] { Length: 2 } pair ||
            pair.Count(e => e.GetType().FullName == "TheShame.Monsters.ShameRingmasterBoss") != 1)
            throw new InvalidDataException("耻辱电视首战必须包含天线怪人与另一位首领。");
        return pair;
    }

    // ShameActMap.Slot indexes rows in order, then columns left to right.
    internal static int FirstCount(EncounterModel[] order) => order.Length != 4 ? order.Length :
        order[^1].GetType().FullName == "TheShame.Monsters.ShameRingmasterBoss" ? 3 : 2;

    internal static void Bind(JigsawRun map, EncounterModel[] order)
    {
        // Old single-boss saves use the native act's serialized encounter.
        if (map.Bosses.Encounters.Count == 0 && order.Length <= 1)
            return;
        var slots = map.Bosses.First.Order().Concat(map.Bosses.Second.Order()).ToArray();
        if (order.Length != slots.Length || FirstCount(order) != map.Bosses.First.Count ||
            !slots.Select(id => map.Bosses.Encounters.GetValueOrDefault(id)).SequenceEqual(order.Select(e => e.Id.Entry)))
            throw new InvalidDataException("拼图首领身份与本幕首领顺序不符。");
        map.BoundBosses = slots.Zip(order).ToDictionary(item => item.First, item => item.Second);
    }
}

public sealed partial class JigsawRun
{
    internal IReadOnlyDictionary<int, EncounterModel> BoundBosses { get; set; } = new Dictionary<int, EncounterModel>();

    internal void PrepareBoss(ActModel act, int node)
    {
        if (!BoundBosses.TryGetValue(node, out var encounter))
            return;
        if (Bosses.Second.Contains(node))
            act.SetSecondBossEncounter(encounter);
        else
            act.SetBossEncounter(encounter);
    }
}
