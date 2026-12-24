using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.ValueProps;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Runs;

namespace AllMatters.Jigsaw;

internal sealed class JigsawGraveyardGates(RunState run, Func<IRunState, bool> affordable,
    Func<Player, int> count, Func<Player, int, bool> spend, Action<ulong, int> add,
    Action<IRunState> refresh, Func<Player, Task>? damage = null) : IJigsawSoulParty
{
    private const string Act = "Graveyard.Core.Acts.Graveyard";
    private static Type? installed;

    internal static JigsawGraveyardGates? Bind(RunState native)
    {
        if (native.Acts.ElementAtOrDefault(native.CurrentActIndex)?.GetType() is not { FullName: Act } act)
            return null;
        Type Resolve(string name) => act.Assembly.GetType("Graveyard.Core.Souls." + name, true)!;
        MethodInfo Method(string type, string name, params Type[] args) =>
            Resolve(type).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.ExactBinding, args)
            ?? throw new MissingMethodException(type, name);

        var canPay = Method("GraveyardSouls", "AllCanPay", typeof(IRunState)).CreateDelegate<Func<IRunState, bool>>();
        var balance = Method("GraveyardSouls", "Count", typeof(Player)).CreateDelegate<Func<Player, int>>();
        var debit = Method("GraveyardSouls", "Spend", typeof(Player), typeof(int)).CreateDelegate<Func<Player, int, bool>>();
        var update = Method("GraveyardSouls", "RefreshCounters", typeof(IRunState)).CreateDelegate<Action<IRunState>>();
        var credit = Method("GraveyardSoulState", "Add", typeof(ulong), typeof(int));
        if (installed != act)
        {
            var charge = Method("GraveyardGateChargePatch", "Prefix", typeof(RunManager), typeof(MapCoord), typeof(Task).MakeByRefType());
            var boots = Method("GraveyardSoulHooks", "BootsOverUnpaidGate");
            var harmony = new Harmony(ModEntry.ModId + ".GraveyardGates");
            try
            {
                harmony.Patch(charge, prefix: new HarmonyMethod(typeof(JigsawGraveyardGates), nameof(BypassCharge)));
                harmony.Patch(boots, prefix: new HarmonyMethod(typeof(JigsawGraveyardGates), nameof(AllowBoots)));
                installed = act;
            }
            catch
            {
                harmony.UnpatchAll(harmony.Id);
                throw;
            }
        }
        return new(native, canPay, balance, debit, (id, amount) =>
            credit.Invoke(native.Modifiers.Single(m => m.GetType() == credit.DeclaringType), [id, amount]), update);
    }

    private static bool Owns(RunState? native) => native != null && native.Act.GetType() == installed &&
        JigsawNativeSession.TryGet(native)?.Map?.SoulParty is JigsawGraveyardGates;

    // Skip Graveyard's prefix while allowing RunManager.EnterMapCoord itself to proceed.
    private static bool BypassCharge(RunManager __0, ref bool __result)
    {
        if (!Owns(__0.DebugOnlyGetState()))
            return true;
        __result = true;
        return false;
    }

    private static bool AllowBoots(RunState? ____run) => !Owns(____run);

    public bool CanPay() => affordable(run);

    internal static async Task Damage(Player player)
    {
        await CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), player.Creature, 10m,
            ValueProp.Unblockable | ValueProp.Unpowered, null, null);
    }

    public async Task<Action?> TryPay()
    {
        if (!CanPay())
            return null;
        var history = run.CurrentMapPointHistoryEntry;
        var before = run.Players.Select(p => (Player: p, Souls: count(p), Hp: p.Creature.CurrentHp,
            Taken: history?.GetEntry(p.NetId).DamageTaken)).ToArray();
        try
        {
            foreach (var player in run.Players)
                if (!spend(player, 3))
                    throw new InvalidOperationException("Soul balance changed during entry.");
            foreach (var record in before)
                await (damage ?? Damage)(record.Player);
            return Undo;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Jigsaw soul payment reverted: {error}");
            Undo();
            return null;
        }

        // Restore visible balances immediately. Retry/abandon reload the entire
        // pre-entry checkpoint, including RNG, relics and any damage hook effects.
        void Undo()
        {
            foreach (var (player, souls, hp, taken) in before)
            {
                int difference = souls - count(player);
                if (difference != 0)
                    add(player.NetId, difference);
                if (player.Creature.CurrentHp != hp)
                    player.Creature.SetCurrentHpInternal(hp);
                if (taken is { } previous)
                    history!.GetEntry(player.NetId).DamageTaken = previous;
            }
            refresh(run);
        }
    }
}
