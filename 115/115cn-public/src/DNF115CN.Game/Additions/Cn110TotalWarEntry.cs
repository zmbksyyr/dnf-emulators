using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    // Native 96f360: gate -> N27[0,0] -> N28 -> N2282 -> N2283 ->
    // room -> N3. The current run snapshot comes from RetryRooms (d10420).
    internal async Task EnterTotalWarAsync(TotalWarBattle.Participant p, byte[] state,
        byte[] gauges, CancellationToken ct)
    {
        var character = _characters.Find(p.Account, p.Character)
            ?? throw new InvalidDataException("Missing Total War character");
        var selection = Convert.FromHexString(p.State.Profile.SelectionHex);
        if (selection.Length < 2 || state.Length == 0 || gauges.Length == 0)
            throw new InvalidDataException("Missing Total War entry projection");
        var ownerR600 = p.Connection.Session.ReadIdentity();
        bool CurrentR600() => ownerR600.Account == p.Account && ownerR600.Character == p.Character &&
            p.Connection.Session.Owns(ownerR600) && ReferenceEquals(p.Connection.QuestAdventure,p.State) &&
            !p.Connection.Disconnected.IsCancellationRequested;
        if (!CurrentR600()) return;
        selection[0] = 0;
        selection[1] = 0;
        await EnterDungeonGateAsync(p.Connection, character, ct);
        if (!CurrentR600()) return;
        await Send(p.Connection, 0, 27, selection, ct);
        if (!CurrentR600()) return;
        await Send(p.Connection, 0, 28, Convert.FromHexString(p.State.Profile.InfoHex), ct);
        if (!CurrentR600()) return;
        await Send(p.Connection, 0, 2282, state, ct);
        if (!CurrentR600()) return;
        await Send(p.Connection, 0, 2283, gauges, ct);
        if (!CurrentR600()) return;
        await SendTotalWarRoomAsync(p, full: true, ct);
        if (!CurrentR600()) return;
        var userState = Convert.FromHexString(_options.SceneUserStateHex);
        BinaryPrimitives.WriteUInt16LittleEndian(userState.AsSpan(1), checked((ushort)p.Character));
        await Send(p.Connection, 0, 3, userState, ct);
        if (!CurrentR600()) return;
        p.EntrySent = true;
    }
}
