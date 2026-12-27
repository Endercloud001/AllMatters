using System.Reflection;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawJourneyBosses
{
    internal const string ActType = "STS2_Things.Acts.ThingsJourney";

    internal static bool IsJourney(RunState native) =>
        IsJourneyAct(native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType());

    internal static bool IsJourneyAct(Type? act) => JigsawCompatibility.MapModsEnabled && act?.FullName == ActType;

    internal static EncounterModel[] Order(RunState native)
    {
        var act = native.Acts.ElementAtOrDefault(native.CurrentActIndex);
        if (act == null || !IsJourneyAct(act.GetType()))
            return [];
        var rng = native.Rng?.UpFront;
        if (rng == null)
            throw new InvalidDataException("征程随机源缺失，不能分配双 Boss。");
        var type = act.GetType();
        try
        {
            var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(candidate => candidate.Name == "EnsureDualBossesAssigned" && candidate.GetParameters() is [{ ParameterType: var parameter }] && parameter.IsInstanceOfType(rng))
                .ToArray();
            if (methods.Length != 1)
                throw new InvalidDataException("征程双 Boss 分配方法重载不唯一。");
            methods[0].Invoke(methods[0].IsStatic ? null : act, [rng]);
            var firstProperty = type.GetProperty("BossEncounter", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var secondProperty = type.GetProperty("SecondBossEncounter", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var first = firstProperty?.GetValue(firstProperty.GetMethod?.IsStatic == true ? null : act) as EncounterModel;
            var second = secondProperty?.GetValue(secondProperty.GetMethod?.IsStatic == true ? null : act) as EncounterModel;
            if (first == null || second == null)
                throw new InvalidDataException("征程双 Boss 遭遇属性缺失。");
            return [first, second];
        }
        catch (TargetInvocationException error)
        { throw new InvalidDataException("征程双 Boss 原生分配失败。", error.InnerException ?? error); }
    }

    internal static void Bind(JigsawRun map, EncounterModel[] order)
    {
        if (!map.IsJourneyAct)
            return;
        if (order.Length != 2)
            throw new InvalidDataException("征程双 Boss 遭遇数量不正确。");
        var slots = map.Bosses.First.Concat(map.Bosses.Second).Order().ToArray();
        if (slots.Length != 2 || !slots.Select(id => map.Bosses.Encounters.GetValueOrDefault(id)).SequenceEqual(order.Select(e => e.Id.Entry)))
            throw new InvalidDataException("征程两位 Boss 身份与原生遭遇不符。");
        map.BoundBosses = slots.Zip(order).ToDictionary(pair => pair.First, pair => pair.Second);
    }
}
