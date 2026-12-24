using System.Text.Json;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using STS2RitsuLib.Networking.Sidecar;

namespace AllMatters.Jigsaw;

// Managed actions can be refused while the transport is still connected.
// This channel can only cancel the current entry, never authorize payment.
internal static class JigsawEntryAbort
{
    private sealed record Message(int Act, long Attempt, long Round);
    private static readonly RitsuLibSidecarMessageDescriptor<Message> descriptor = new(
        "AllMatters", "jigsaw-entry-abort",
        message => JsonSerializer.SerializeToUtf8Bytes(message),
        bytes => JsonSerializer.Deserialize<Message>(bytes) ?? throw new InvalidDataException("Missing entry abort."),
        RitsuLibSidecarDeliverySemantics.StableSync, true);

    internal static IDisposable Listen(INetGameService service, JigsawNativeSession session, long attempt, long round) =>
        RitsuLibSidecarTypedMessageRegistry.Subscribe(descriptor, context =>
        {
            if (session != JigsawNativeSession.Current || session.EntryRound != round ||
                session.Map is not { PendingEntry: { } pending } map || pending.Id != attempt ||
                context.Message != new Message(session.Native.CurrentActIndex, attempt, round) ||
                service is NetClientGameService client && context.SenderNetId != client.HostNetId ||
                !map.ActivePlayers.Contains(context.SenderNetId))
                return;
            session.AcceptEntryFailure(context.SenderNetId);
            if (service is NetHostGameService)
                Send(service, map.ActivePlayers, session.Native.CurrentActIndex, attempt, round);
        });

    internal static void Send(INetGameService service, IReadOnlyCollection<ulong> players, int act, long attempt, long round)
    {
        var message = new Message(act, attempt, round);
        foreach (ulong peer in service is NetClientGameService client ? new[] { client.HostNetId } : players.Where(id => id != service.NetId))
        {
            try
            {
                bool sent = service is NetClientGameService
                    ? RitsuLibSidecarTypedMessageRegistry.SendToHost(service, descriptor, message)
                    : RitsuLibSidecarTypedMessageRegistry.SendToPeer(service, peer, descriptor, message);
                if (!sent)
                    Console.Error.WriteLine($"Jigsaw entry abort refused for {peer}, attempt {attempt}, round {round}.");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Jigsaw entry abort to {peer} failed: {error.Message}");
            }
        }
    }
}
