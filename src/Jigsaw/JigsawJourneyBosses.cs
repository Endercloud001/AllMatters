using System.Reflection;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal static class JigsawJourneyBosses
{
    internal const string ActType = "STS2_Things.Acts.ThingsJourney";

    internal static bool IsJourney(RunState native) =>
        native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType().FullName == ActType;

    internal static EncounterModel[] Order(RunState native)
    {
        var act = native.Acts.ElementAtOrDefault(native.CurrentActIndex);
        if (act?.GetType().FullName != ActType)
            return [];
        var type = act.GetType();
        var method = type.GetMethod("EnsureDualBossesAssigned", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [native.Rng.GetType()], null);
        if (method != null)
            method.Invoke(act, [native.Rng]);
        else
        {
            method = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .SingleOrDefault(candidate => candidate.Name == "EnsureDualBossesAssigned" && candidate.GetParameters() is [{ ParameterType: var parameter }] && parameter.IsInstanceOfType(native.Rng));
            method?.Invoke(null, [native.Rng]);
        }
        var firstProperty = type.GetProperty("BossEncounter", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var secondProperty = type.GetProperty("SecondBossEncounter", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var first = firstProperty?.GetValue(firstProperty.GetMethod?.IsStatic == true ? null : act) as EncounterModel;
        var second = secondProperty?.GetValue(secondProperty.GetMethod?.IsStatic == true ? null : act) as EncounterModel;
        return first != null && second != null ? [first, second] : [];
    }

    internal static void Bind(JigsawRun map, EncounterModel[] order)
    {
        if (!map.IsJourneyAct || order.Length != 2)
            return;
        var slots = map.Bosses.First.Concat(map.Bosses.Second).Order().ToArray();
        if (slots.Length != 2 || !slots.Select(id => map.Bosses.Encounters.GetValueOrDefault(id)).SequenceEqual(order.Select(e => e.Id.Entry)))
            throw new InvalidDataException("征程两位 Boss 身份与原生遭遇不符。");
        map.BoundBosses = slots.Zip(order).ToDictionary(pair => pair.First, pair => pair.Second);
    }
}
