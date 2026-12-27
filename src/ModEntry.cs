using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using STS2RitsuLib;
using STS2RitsuLib.Interop;

namespace AllMatters;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    public const string ModId = "AllMatters";

    public static void Initialize()
    {
        Feedback.FeedbackUi.Initialize();
        Jigsaw.JigsawCheckpoint.Initialize();
        Jigsaw.JigsawEditorAction.Initialize();
        Jigsaw.JigsawNativeShopSync.Initialize();
        Jigsaw.JigsawPreferences.Register();
        Jigsaw.Presentation.JigsawTutorialProfile.Register();
        Encounters.PersonalCombatRewards.Initialize();
        Events.WhisperingSharedPage.Initialize();
        Events.HolesSharedPage.Initialize();
        ModTypeDiscoveryHub.RegisterModAssembly(ModId, typeof(ModEntry).Assembly);
        RitsuLibFramework.EnsureGodotScriptsRegistered(typeof(ModEntry).Assembly,
            RitsuLibFramework.CreateLogger(ModId));
        var harmony = new Harmony(ModId);
        harmony.PatchAll(typeof(ModEntry).Assembly);
        Jigsaw.JigsawJourneyRailwayNative.EnsureInstalled();
        Jigsaw.JigsawJourneyTimetableStamps.EnsureInstalled();
        GD.Print($"[{ModId}] Hello World adjustment and returning events loaded.");
    }
}
