using AllMatters.Relics;

internal static class RoseSaltCombatTests
{
    internal static readonly (string Name, Func<Task> Test)[] Cases =
    [
        ("Rose Salt turn state grants exactly six sequential starts and clears", SixStartsAndClear),
        ("Rose Salt turn state accepts an externally increased twelve-card budget", ExternalBudget),
    ];

    private static Task SixStartsAndClear()
    {
        var state = new RoseSaltCombatState();
        state.BeginTurn();
        int starts = 0;
        while (state.TryStart()) starts++;
        NativeEventTests.Check(starts == 6 && state.Remaining == 0, "A default turn permits six starts and rejects the seventh.");
        state.Clear();
        NativeEventTests.Check(state.Remaining == 0 && state.StartedCards.Count == 0, "Clearing a turn removes its budget and card identity.");
        return Task.CompletedTask;
    }

    private static Task ExternalBudget()
    {
        var state = new RoseSaltCombatState();
        state.BeginTurn(12);
        int starts = 0;
        while (state.TryStart()) starts++;
        NativeEventTests.Check(starts == 12 && state.Remaining == 0, "An external twelve-card budget is consumed one start at a time.");
        return Task.CompletedTask;
    }
}
