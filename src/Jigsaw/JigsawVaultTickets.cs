using MegaCrit.Sts2.Core.Entities.Players;

namespace AllMatters.Jigsaw;

[Flags]
public enum JigsawVaultTicketFlags
{
    None = 0,
    Vip = 1,
    Night = 2,
    Staff = 4
}

public static class JigsawVaultTickets
{
    internal const string AdmissionTicket = "TreasureVault.Core.VaultAdmissionTicket";

    public static JigsawVaultTicketFlags ReadFlags(Player player)
    {
        if (!JigsawCompatibility.MapModsEnabled)
            return JigsawVaultTicketFlags.None;
        var flags = JigsawVaultTicketFlags.None;
        foreach (var relic in player.Relics)
        {
            if (relic.GetType().FullName != AdmissionTicket)
                continue;
            var value = relic.GetType().GetProperty("VaultTicketFlags")?.GetValue(relic);
            if (value is int or Enum)
                flags |= (JigsawVaultTicketFlags)Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        return flags;
    }

    public static JigsawVaultTicketFlags TeamFlags(IEnumerable<Player> players) =>
        players.Aggregate(JigsawVaultTicketFlags.None, (flags, player) => flags | ReadFlags(player));

    public static bool HasTicket(Player player, JigsawVaultTicketFlags ticket) =>
        ticket != JigsawVaultTicketFlags.None && ReadFlags(player).HasFlag(ticket);
}
