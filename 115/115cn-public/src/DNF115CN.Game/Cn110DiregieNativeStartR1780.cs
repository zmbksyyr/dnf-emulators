#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Evidence-backed CN110 Diregie solo bootstrap.  The client requires a party
/// projection round-trip before the raid world exists; entering a generic
/// dungeon immediately after C2089 leaves it in the teammate wait overlay.
/// </summary>
public static class DiregieNativeBootstrapR1780
{
    private const string PartyRosterHex =
        "01000F270100024800000000000003000000313131000400000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001000100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000010000000000BC0000000000000000";

    private const string ObjectsHex =
        "030000000100000000000000010000004D00000000000000FFFFFFFF08000000FFFFFFFFFFFFFFFF00000000FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF0200000000000000020000003A000000000000006D00000008000000FFFFFFFFFFFFFFFF00000000FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF0300000000000000030000005D000000000000000C00000008000000FFFFFFFFFFFFFFFF00000000FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF00000000";
    private const string IslandsHex =
        "03000000010000001027000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000FF0000000000000000020000001027000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000FF0000000000000000030000001027000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000FF00000000000000000000000000";
    private const string LocationsHex =
        "4400000000000000000002000000FFFFFFFF02000000010002000000FFFFFFFF03000000010002000000FFFFFFFF04000000010002000000FFFFFFFF0E000000010002000000FFFFFFFF0F000000010002000000FFFFFFFF10000000010002000000FFFFFFFF11000000010002000000FFFFFFFF12000000010002000000FFFFFFFF13000000010002000000FFFFFFFF1A000000010002000000FFFFFFFF1B000000010002000000FFFFFFFF1C000000010002000000FFFFFFFF1D000000010002000000FFFFFFFF1E000000010002000000FFFFFFFF1F000000010002000000FFFFFFFF29000000010002000000FFFFFFFF2A000000010002000000FFFFFFFF2B000000010002000000FFFFFFFF2D000000000002000000FFFFFFFF2E000000000002000000FFFFFFFF2F000000000002000000FFFFFFFF30000000010002000000FFFFFFFF31000000010002000000FFFFFFFF32000000010002000000FFFFFFFF35000000000002000000FFFFFFFF39000000000002000000FFFFFFFF3A000000000002000000020000003B000000000002000000FFFFFFFF3C000000010002000000FFFFFFFF3D000000010002000000FFFFFFFF3E000000010002000000FFFFFFFF40000000000002000000FFFFFFFF41000000000002000000FFFFFFFF42000000000002000000FFFFFFFF45000000000002000000FFFFFFFF46000000000002000000FFFFFFFF47000000000002000000FFFFFFFF48000000010002000000FFFFFFFF49000000010002000000FFFFFFFF4A000000010002000000FFFFFFFF4B000000000002000000FFFFFFFF4C000000000002000000FFFFFFFF4D000000000002000000010000004E000000000002000000FFFFFFFF4F000000000002000000FFFFFFFF50000000000002000000FFFFFFFF51000000000002000000FFFFFFFF52000000000002000000FFFFFFFF54000000010002000000FFFFFFFF55000000010002000000FFFFFFFF56000000010002000000FFFFFFFF58000000000002000000FFFFFFFF59000000000002000000FFFFFFFF5A000000000002000000FFFFFFFF5C000000000002000000FFFFFFFF5D000000000002000000030000005E000000000002000000FFFFFFFF60000000010002000000FFFFFFFF61000000010002000000FFFFFFFF62000000010002000000FFFFFFFF65000000000002000000FFFFFFFF68000000000002000000FFFFFFFF69000000000002000000FFFFFFFF6A000000000002000000FFFFFFFF6C000000010002000000FFFFFFFF6D000000010002000000FFFFFFFF6E000000010002000000FFFFFFFF00000000";

    public static byte[] Buffs()
    {
        int[] ids = [16,17,18,19,31];
        var rows = new byte[ids.Length][];
        for (int i=0;i<ids.Length;i++)
        {
            rows[i] = new byte[36];
            BinaryPrimitives.WriteInt32LittleEndian(rows[i],ids[i]);
        }
        return DiregieRaidCn115.EncodeBuffs(rows);
    }

    public static byte[] PartyRoster(Cn115RaidDirectory.Snapshot group,ushort actor)
    {
        byte[] body = Convert.FromHexString(PartyRosterHex);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),(ushort)group.Key);
        body[6]=group.Server;
        body[7]=group.Channel;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(79),actor);
        return body;
    }

    public static byte[] SoloPeer(System.Net.IPAddress? peerAddress = null)
    {
        byte[] body = Convert.FromHexString(
            "0101007F0000017F000001529500000000000000000005C0050000640000000000");
        if (peerAddress != null)
        {
            var ipv4 = peerAddress.IsIPv4MappedToIPv6 ? peerAddress.MapToIPv4() : peerAddress;
            if (ipv4.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                byte[] ipBytes = ipv4.GetAddressBytes();
                ipBytes.CopyTo(body, 3);
                ipBytes.CopyTo(body, 7);
            }
        }
        return body;
    }

    // Keep the native bodies byte-for-byte complete.  R1780 accidentally
    // trimmed the terminal semantic fields because it compared pre-padding
    // lengths with decoded body lengths.  CN110 consumes all three tails
    // while constructing the raid-status map.
    public static byte[] Objects() => Semantic(ObjectsHex,200);
    public static byte[] Islands() => Semantic(IslandsHex,288);
    public static byte[] Locations() => Semantic(LocationsHex,960);

    private static byte[] Semantic(string hex,int length)
    {
        byte[] captured = Convert.FromHexString(hex);
        if (captured.Length < length) throw new InvalidDataException("Truncated Diregie reference projection");
        return captured.AsSpan(0,length).ToArray();
    }
}

public sealed partial class Cn115RaidPreparation
{
    private async Task<bool> PublishDiregieNativePartyR1780(
        GameConnectionState c,Cn115RaidDirectory.Snapshot group,ushort actor,CancellationToken ct)
    {
        byte[] rosterBody = BuildMichaelaPartyRosterWire(group, actor);
        bool leaderSent = await TrySend(c,0,11,DiregieNativeBootstrapR1780.SoloPeer(c.PeerAddress),ct) &&
            await TrySend(c,0,PartyCn115.Roster,rosterBody,ct);
        foreach (var member in group.Members.Where(m => Current(m) && m.Connection != c))
        {
            await TrySend(member.Connection!,0,11,DiregieNativeBootstrapR1780.SoloPeer(member.Connection!.PeerAddress),ct);
            await TrySend(member.Connection!,0,PartyCn115.Roster,rosterBody,ct);
        }
        return leaderSent;
    }

    public async Task<bool> HandleDiregiePartyR1780(
        GameConnectionState c,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        Cn115RaidDirectory.Snapshot? group=raids.Find(c);
        if (group?.Options.Raid!=DiregieRaidCn115.RaidId ||
            c.Session.SelectedCharacterId is not long actor || actor<=0 || actor>ushort.MaxValue ||
            !diregieSingleRunsR1740.TryGetValue(group.Key,out var run) || group.RunId!=run.Id)
            return false;

        // Once a Diregie solo run owns C12, never let the ordinary party
        // handler reinterpret a replay as a second same-channel party.
        if (frame.Length<=13 || c.Cn115KeyMaterial is not {Length:334} keys) return true;
        try
        {
            byte[] request=Cn115PacketCipher.Transform(keys,PartyCn115.Create,frame.Span[13..],false);
            _=PartyCn115.ParseCreate(request);
            if (!await TrySend(c,1,PartyCn115.Create,[1],ct)) return true;
            if (run.NativeWorldProjectedR1780 || !run.NativePartyPendingR1780) return true;

            // Never block OperationGate with Task.Delay(4s); let the 1s scheduler
            // (AdvanceDiregieCountdownsR1789) or C166 trigger once the 4s window elapses.
            if (DiregieCountdownReadyR1789(run, Clock.GetUtcNow()))
                await AdvanceDiregieNativeWorldR1786(c,group,run,ct);
            else
                Schedule();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            run.NativePartyPendingR1780=true;
            log.Write(ProtocolLogLevel.Warn,"RAID","Diregie solo C12 rejected: "+ex.Message,c.ConnectionId);
            await TrySend(c,1,PartyCn115.Create,[0],ct);
        }
        return true;
    }

    public async Task HandleDiregieCountdownR1786(
        GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length != 13 || c.Session.SelectedCharacterId is not long actor) return;
        Cn115RaidDirectory.Snapshot? group=raids.Find(c);
        if (group == null) return;
        if (diregieSingleRunsR1740.TryGetValue(group.Key, out var run))
        {
            if (group.Options.Raid != DiregieRaidCn115.RaidId ||
                !Cn110DiregieSinglePlayableR1740.CanStart(group, actor) ||
                group.RunId != run.Id || run.NativeWorldProjectedR1780 ||
                !run.NativePartyPendingR1780) return;

            DateTimeOffset now=Clock.GetUtcNow();
            if (!DiregieCountdownGateR1786.Ready(run.NativeCountdownStartedAtR1786,now))
            {
                run.ObservedEarlyC166R1786 = true;
                log.Write(ProtocolLogLevel.Debug,"RAID",
                    $"Diregie C166 countdown observed group={group.Key} elapsed={(now-run.NativeCountdownStartedAtR1786).TotalSeconds:F1}s",
                    c.ConnectionId);
                return;
            }

            log.Write(ProtocolLogLevel.Info,"RAID",
                $"Diregie solo C166 countdown complete group={group.Key}; projecting native world",
                c.ConnectionId);
            await AdvanceDiregieNativeWorldR1786(c,group,run,ct);
            return;
        }
        await HandleRaidCountdownAsync(c, ct);
    }

    private async Task AdvanceDiregieNativeWorldR1786(
        GameConnectionState c,Cn115RaidDirectory.Snapshot group,
        DiregieSingleRunR1740 run,CancellationToken ct)
    {
        if (run.NativeWorldProjectedR1780 || !run.NativePartyPendingR1780 ||
            run.NativeWorldTransitioningR1786) return;
        run.NativeWorldTransitioningR1786=true;
        run.NativePartyPendingR1780=false;
        try
        {
            if (!await PublishDiregieNativeWorldR1780(c,group,ct))
            {
                run.NativePartyPendingR1780=true;
                return;
            }
            run.NativeWorldProjectedR1780=true;
            if (!await EnterDiregieStageR1740(c,run,ct))
                await AbortDiregieSingleR1742(c,group,run,"native-world-stage-entry-failed",ct);
        }
        finally
        {
            run.NativeWorldTransitioningR1786=false;
        }
    }

    private async Task<bool> PublishDiregieNativeWorldR1780(
        GameConnectionState c,Cn115RaidDirectory.Snapshot group,CancellationToken ct)
    {
        if (diregieSingleRunsR1740.TryGetValue(group.Key, out var dRun))
            dRun.WorldStartedAtR2 ??= Clock.GetUtcNow();
        byte[]? roster = projection != null ? RaidRosterCn115.EncodeFull(projection.Record(group,2,0)) : null;
        RaidWorldCn115.Symbol[] symbols =
        [
            new(101,1),new(102,1),new(105,1),new(107,0),new(111,0),
            new(112,100000),new(301,1),new(302,1),new(303,1),new(311,0)
        ];
        int timerSeconds = SquadFriendly.EffectiveRaidDurationSeconds(600);
        int deadline = checked((int)Clock.GetUtcNow().AddSeconds(timerSeconds).ToUnixTimeSeconds());
        byte[] stateBody = RaidCommandCn115.EncodeState8(2,0);
        byte[] p2793 = Convert.FromHexString("0100000000093D00");
        byte[] p2291 = Convert.FromHexString("07000000000000000000000000000000");
        byte[] symReset = RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(),reset:true);
        byte[] symBody = RaidWorldCn115.EncodeSymbols(symbols);
        byte[] objectsBody = DiregieNativeBootstrapR1780.Objects();
        byte[] islandsBody = DiregieNativeBootstrapR1780.Islands();
        byte[] locationsBody = DiregieNativeBootstrapR1780.Locations();
        byte[] timerBody = RaidWorldCn115.EncodeTimer(new RaidWorldCn115.TimerValue(3,0,deadline,timerSeconds));

        async Task<bool> SendWorld(GameConnectionState peer) =>
            (roster == null || await TrySend(peer,0,RaidCommandCn115.Roster,roster,ct)) &&
            await TrySend(peer,0,RaidCommandCn115.State,stateBody,ct) &&
            await TrySend(peer,0,2793,p2793,ct) &&
            await TrySend(peer,0,2291,p2291,ct) &&
            await TrySend(peer,0,RaidWorldCn115.Symbols,symReset,ct) &&
            await TrySend(peer,0,RaidWorldCn115.Symbols,symBody,ct) &&
            await TrySend(peer,0,DiregieRaidCn115.Objects,objectsBody,ct) &&
            await TrySend(peer,0,DiregieRaidCn115.Islands,islandsBody,ct) &&
            await TrySend(peer,0,DiregieRaidCn115.Locations,locationsBody,ct) &&
            await TrySend(peer,0,RaidWorldCn115.Timer,timerBody,ct);

        bool sent = await SendWorld(c);
        if (sent)
        {
            foreach (var member in group.Members)
            {
                if (member.Connection != null && member.Connection != c && member.Current &&
                    !member.Connection.StreamBroken && !member.Connection.Disconnected.IsCancellationRequested)
                {
                    await SendWorld(member.Connection);
                }
            }
            log.Write(ProtocolLogLevel.Info,"RAID",
                $"Diregie native world projected group={group.Key} members={group.Members.Length} actor={c.Session.SelectedCharacterId}",
                c.ConnectionId);
        }
        return sent;
    }
}
