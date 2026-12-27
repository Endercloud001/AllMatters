using AllMatters.Monsters;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace AllMatters.Jigsaw;

internal static class JigsawHuntingCombat
{
    internal const string AdditionSlot = "all_matters_hunting_addition";
    private static readonly ConditionalWeakTable<EncounterModel, object> layouts = new();
    private static readonly ConditionalWeakTable<EncounterModel, MonsterModel> graveyardAdditions = new();
    internal static void RegisterLayout(EncounterModel encounter) => layouts.GetValue(encounter, _ => new object());
    internal static bool HasLayout(EncounterModel encounter) => layouts.TryGetValue(encounter, out _);
    internal static void RecordGraveyardAddition(EncounterModel encounter, MonsterModel addition)
    {
        graveyardAdditions.Remove(encounter);
        graveyardAdditions.Add(encounter, addition);
    }
    internal static bool IsRecordedGraveyardAddition(EncounterModel encounter, MonsterModel monster) =>
        graveyardAdditions.TryGetValue(encounter, out var addition) && ReferenceEquals(addition, monster);
    internal static bool IsVantomBossRoot(IRunState native, EncounterModel encounter)
    {
        if (encounter is not VantomBoss || native is not RunState run ||
            JigsawNativeSession.TryGet(run)?.Map is not { } map || run.Players.Count == 0 ||
            !JigsawHuntingNative.RootIsHunted(run.Players[0]) || run.Act is not Overgrowth ||
            run.CurrentRoomCount != 1 || run.CurrentRoom is not CombatRoom { ParentEventId: null } room ||
            !ReferenceEquals(room.Encounter, encounter))
            return false;
        int? nodeId = map.CurrentNode ?? map.PendingEntry?.NodeId;
        return nodeId != null && map.Nodes.Single(node => node.Id == nodeId).Room is JigsawRoom.Boss or JigsawRoom.SecondBoss;
    }
    internal static bool IsOrdinaryRoot(IRunState native)
    {
        if (native is not RunState run || JigsawNativeSession.TryGet(run)?.Map is not { } map ||
            run.Players.Count == 0 || !JigsawHuntingNative.RootIsHunted(run.Players[0]))
            return false;
        int? nodeId = map.CurrentNode ?? map.PendingEntry?.NodeId;
        return nodeId != null && map.Nodes.Single(node => node.Id == nodeId).Room is JigsawRoom.Combat or JigsawRoom.Unknown;
    }

    internal static bool IsNativeActThreeReinforcement(IRunState native) =>
        native is RunState run && run.Act is Overgrowth or Underdocks or Glory;

    internal static bool IsGraveMist(MonsterModel monster) =>
        monster.GetType().FullName == "Graveyard.Core.Monsters.GyGraveMist";
    internal static float GraveMistGap(Vector2 mist, Vector2 addition) => MathF.Abs(addition.X - mist.X);
}

// Generate on the mutable encounter before native asset preloading and creature
// creation, so HP, monster RNG and multiplayer scaling use the native path once.
[HarmonyPatch(typeof(EncounterModel), nameof(EncounterModel.GenerateMonstersWithSlots))]
internal static class JigsawHuntingOpeningEnemies
{
    private static void Postfix(EncounterModel __instance, IRunState runState, ref IReadOnlyList<(MonsterModel, string?)> ____monstersWithSlots)
    {
        if (JigsawHuntingCombat.IsVantomBossRoot(runState, __instance))
            ____monstersWithSlots = [(ModelDb.Monster<Inklet>().ToMutable(), null),
                .. ____monstersWithSlots, (ModelDb.Monster<Inklet>().ToMutable(), null)];
        if (JigsawHuntingCombat.IsOrdinaryRoot(runState) && JigsawHuntingCombat.IsNativeActThreeReinforcement(runState))
        {
            JigsawHuntingCombat.RegisterLayout(__instance);
            MonsterModel addition = runState.Act switch
            {
                Underdocks => ModelDb.Monster<Seapunk>().ToMutable(),
                Glory => ModelDb.Monster<Mystic>().ToMutable(),
                _ => ModelDb.Monster<FungusBeast>().ToMutable()
            };
            ____monstersWithSlots = [.. ____monstersWithSlots, (addition,
                __instance.HasScene ? JigsawHuntingCombat.AdditionSlot : null)];
        }
        // Graveyard battles roll one pool monster from the encounter's native
        // deterministic RNG before asset preloading and creature creation.
        if (JigsawHuntingGraveyard.Reinforces(runState, __instance) &&
            JigsawHuntingGraveyard.CreateAddition(__instance, runState) is { } graveyardAddition)
        {
            JigsawHuntingCombat.RegisterLayout(__instance);
            JigsawHuntingCombat.RecordGraveyardAddition(__instance, graveyardAddition);
            ____monstersWithSlots = [.. ____monstersWithSlots, (graveyardAddition,
                __instance.HasScene ? JigsawHuntingCombat.AdditionSlot : null)];
        }
    }
}

[HarmonyPatch(typeof(EncounterModel), nameof(EncounterModel.CreateScene))]
internal static class JigsawHuntingEncounterLayout
{
    private static void Postfix(EncounterModel __instance, Control __result)
    {
        if (!JigsawHuntingCombat.HasLayout(__instance))
            return;
        var additionMonster = __instance.MonstersWithSlots.Single(pair => pair.Item2 == JigsawHuntingCombat.AdditionSlot).Item1;
        // GremlinMerc's authored merc marker is real, but absent from Slots.
        // Anchor Seapunk to actual generated slots without moving native markers.
        IEnumerable<string> originalSlots = additionMonster is Seapunk
            ? __instance.MonstersWithSlots.Where(pair => pair.Item2 != null && pair.Item2 != JigsawHuntingCombat.AdditionSlot)
                .Select(pair => pair.Item2!)
            : __instance.Slots;
        var originalMarkers = originalSlots.Select(slot => __result.GetNodeOrNull<Marker2D>(slot))
            .Where(marker => marker != null).ToArray();
        float left = originalMarkers.Length == 0 ? 1200 : originalMarkers.Min(marker => marker!.Position.X);
        float ground = originalMarkers.Length == 0 ? 740 : originalMarkers.Max(marker => marker!.Position.Y);
        var position = new Vector2(left - 260, ground);
        var mistSlot = __instance.MonstersWithSlots
            .Where(pair => pair.Item2 != null && IsGraveMist(pair.Item1))
            .Select(pair => pair.Item2!).FirstOrDefault();
        if (mistSlot != null && __result.GetNodeOrNull<Marker2D>(mistSlot) is { } mistMarker)
            position.X = Mathf.Min(position.X, mistMarker.Position.X - 320f);
        if (additionMonster is Mystic mystic)
        {
            // Keep the Forest addition unchanged. Glory's scene markers are
            // centres: a fixed centre distance ignores Axebot's wider bounds.
            var template = PreloadManager.Cache.GetScene(NCreature.AssetPaths.Single()).Instantiate<NCreature>();
            try
            {
                var hpHitbox = template.GetNode<Control>("%HealthBar").GetNode<Control>("%HpBarHitbox").GetGlobalRect();
                (float Left, float Right) Extents(MonsterModel monster)
                {
                    var visuals = monster.CreateVisuals();
                    try
                    {
                        // NCreature._Ready uses the same zero visual origin.
                        visuals.Position = Vector2.Zero;
                        var bounds = visuals.GetNode<Control>("%Bounds").GetGlobalRect();
                        // NHealthBar.UpdateLayoutForCreatureBounds expands the
                        // actual bar by this amount; its fixed target may be wider.
                        float padding = (24f - monster.HpBarSizeReduction) * 0.5f;
                        return (Mathf.Min(bounds.Position.X, Mathf.Min(bounds.Position.X - padding, hpHitbox.Position.X)),
                            Mathf.Max(bounds.End.X, Mathf.Max(bounds.End.X + padding, hpHitbox.End.X)));
                    }
                    finally { visuals.Free(); }
                }
                var addition = Extents(mystic);
                var sceneTransform = __result.GetGlobalTransform();
                var origin = sceneTransform * position;
                // Leave a 24-unit gap between display envelopes, not centres.
                const float clearance = 24f;
                foreach (var (monster, slot) in __instance.MonstersWithSlots.Where(pair => pair.Item2 != JigsawHuntingCombat.AdditionSlot))
                {
                    var marker = slot == null ? null : __result.GetNodeOrNull<Marker2D>(slot);
                    if (marker == null)
                        continue;
                    var original = Extents(monster);
                    origin.X = Mathf.Min(origin.X, marker.GlobalPosition.X + original.Left - addition.Right - clearance);
                }
                position = sceneTransform.AffineInverse() * origin;
            }
            finally { template.Free(); }
        }
        __result.AddChild(new Marker2D { Name = JigsawHuntingCombat.AdditionSlot, Position = position });
    }

    private static bool IsGraveMist(MonsterModel monster) => JigsawHuntingCombat.IsGraveMist(monster);
}

[HarmonyPatch(typeof(NCombatRoom), "CreateEnemyNodes")]
internal static class JigsawHuntingGraveyardLayout
{
    private static readonly System.Reflection.MethodInfo updateNavigation =
        AccessTools.Method(typeof(NCombatRoom), "UpdateCreatureNavigation");

    private static void Postfix(NCombatRoom __instance)
    {
        var enemies = __instance.CreatureNodes.Where(node => node.Entity.IsEnemy).ToArray();
        var combat = enemies.FirstOrDefault()?.Entity.CombatState;
        if (combat?.RunState is not RunState run || !JigsawHuntingGraveyard.IsAct(run) ||
            !JigsawHuntingCombat.IsOrdinaryRoot(run) || combat.Encounter is not { HasScene: false } encounter ||
            !JigsawHuntingCombat.HasLayout(encounter))
            return;
        var mist = enemies.FirstOrDefault(node => node.Entity.Monster is { } monster && JigsawHuntingCombat.IsGraveMist(monster));
        var addition = enemies.FirstOrDefault(node => node.Entity.SlotName == null &&
            !ReferenceEquals(node, mist) && node.Entity.Monster is { } monster &&
            JigsawHuntingCombat.IsRecordedGraveyardAddition(encounter, monster));
        if (mist == null || addition == null)
            return;
        float distance = JigsawHuntingCombat.GraveMistGap(mist.GlobalPosition, addition.GlobalPosition);
        if (distance >= 320f)
            return;
        float direction = addition.GlobalPosition.X >= mist.GlobalPosition.X ? 1f : -1f;
        addition.GlobalPosition += new Vector2(direction * (320f - distance), 0f);
        updateNavigation.Invoke(__instance, null);
    }

}
