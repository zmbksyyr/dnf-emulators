using System;
using System.IO;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Keeps the two CN110 solo-raid recruitment ids registered even when the
/// outer composition layer cannot load the optional PVF-derived callbacks.
/// Combat admission remains owned by the corresponding raid runtimes.
/// </summary>
public static class Cn110SoloRaidRecruitmentR1726
{
    public static bool IsKnownRaid(byte raid) =>
        raid is PvfDiregieCatalog.RaidId or PvfMichaelaCatalog.RaidId;

    public static bool IsDedicatedSoloOptions(ReadOnlySpan<byte> options) =>
        options.SequenceEqual(new byte[] { 1, 0, 0, 7, 2, 0 });

    public static bool IsDefaultCreateOptions(ReadOnlySpan<byte> options) =>
        options.SequenceEqual(new byte[] { 0, 0, 0, 0, 0, 0 });

    public static Cn115RaidDirectory.Limits Resolve(
        RaidCommandCn115.CreateRequest request,
        Func<byte[], Cn115RaidDirectory.Limits>? michaela,
        Func<byte[], Cn115RaidDirectory.Limits>? diregie)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.NativeOptions.Length != 6)
            throw new InvalidDataException("Six native solo-raid options required");

        // CN115 sends 01 00 00 07 02 00 for the dedicated single-player
        // buttons.  Those buttons are one-member compatibility raids even when
        // the PVF callback only describes normal/hard multi-player recruitment.
        if (IsKnownRaid(request.Raid) && IsDedicatedSoloOptions(request.NativeOptions))
            return new Cn115RaidDirectory.Limits(1, 1, 1);

        // Michaela/Diregie Match mode (options[4] == 3) supports 3 RYG parties (up to 12 members) or 4-member match.
        if (IsKnownRaid(request.Raid) && request.NativeOptions[4] == 3)
            return new Cn115RaidDirectory.Limits(12, 3, 4);

        // Diregie/Michaela Heroes/Challenge mode (options[4] == 4).
        if (IsKnownRaid(request.Raid) && request.NativeOptions[4] == 4)
            return new Cn115RaidDirectory.Limits(12, 3, 4);

        Func<byte[], Cn115RaidDirectory.Limits>? configured = request.Raid switch
        {
            PvfMichaelaCatalog.RaidId => michaela,
            PvfDiregieCatalog.RaidId => diregie,
            _ => null
        };
        if (configured != null)
            return Validate(configured(request.NativeOptions));
        if (!IsKnownRaid(request.Raid))
            throw new InvalidDataException("Unregistered solo raid");
        if (IsDefaultCreateOptions(request.NativeOptions))
            return new Cn115RaidDirectory.Limits(1, 1, 1);
        throw new InvalidDataException("Unsupported native solo-raid options");
    }

    private static Cn115RaidDirectory.Limits Validate(Cn115RaidDirectory.Limits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (limits.Members <= 0 || limits.Parties <= 0 || limits.PartyMembers <= 0 ||
            limits.Parties > limits.Members || limits.PartyMembers > limits.Members)
            throw new InvalidDataException("Invalid solo-raid recruitment limits");
        return limits;
    }
}
