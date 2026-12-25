using AllMatters.Jigsaw;

internal static class JigsawJourneyRailwayTests
{
    internal static IEnumerable<(string Name, Func<Task> Test)> Cases =>
    [
        ("Journey railway native proxy degrades when no session exists", SafeProxy),
        ("Journey railway save field remains optional for legacy saves", OptionalSaveField)
    ];

    private static Task SafeProxy()
    {
        if (JigsawJourneyRailwayNative.IsRailStation(null))
            throw new InvalidOperationException("Missing Journey session must not report a station.");
        return Task.CompletedTask;
    }

    private static Task OptionalSaveField()
    {
        var save = JigsawRun.Create(137).CreateSave();
        if (save.JourneyRailways != null)
            throw new InvalidOperationException("Non-Journey saves must not carry railway state.");
        return Task.CompletedTask;
    }
}
