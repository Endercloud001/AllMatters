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
        var act = native.Act.GetType();
        if (native.AscensionLevel >= 10 || act.FullName != "TheShame.Core.ShameAct")
            return [];
        var map = act.Assembly.GetType("TheShame.Core.ShameActMap", throwOnError: true)!;
        MethodInfo Method(string name) => map.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic, [typeof(IRunState)])
            ?? throw new MissingMethodException(map.FullName, name);
        if (Method("HasTvBoss").Invoke(null, [native]) is not true)
            return [native.Act.BossEncounter];
        if (Method("Order").Invoke(null, [native]) is not EncounterModel[] { Length: 2 } pair ||
            pair.Count(e => e.GetType().FullName == "TheShame.Monsters.ShameRingmasterBoss") != 1)
            throw new InvalidDataException("耻辱电视首战必须包含天线怪人与另一位首领。");
        return pair;
    }

    internal static void Bind(JigsawRun map, EncounterModel[] order)
    {
        // Old single-boss saves use the native act's serialized encounter.
        if (map.Bosses.Encounters.Count == 0 && order.Length <= 1)
            return;
        var slots = map.Bosses.First.Order().ToArray();
        if (order.Length != slots.Length || order.Length == 0 ||
            !slots.Select(id => map.Bosses.Encounters.GetValueOrDefault(id)).SequenceEqual(order.Select(e => e.Id.Entry)))
            throw new InvalidDataException("拼图首战身份与本幕首领顺序不符。");
        map.BoundBosses = slots.Zip(order).ToDictionary(item => item.First, item => item.Second);
    }
}

public sealed partial class JigsawRun
{
    internal IReadOnlyDictionary<int, EncounterModel> BoundBosses { get; set; } = new Dictionary<int, EncounterModel>();

    internal void PrepareBoss(ActModel act, int node)
    {
        if (BoundBosses.TryGetValue(node, out var encounter))
            act.SetBossEncounter(encounter);
    }
}
