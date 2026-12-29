using DNF115CN.Persistence;
using DNF115CN.Game.Protocol.Handlers;
using System;
using System.Buffers.Binary;
using System.Text;
using System.IO;
using Microsoft.Data.Sqlite;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 聊天 op=27：客户端写 u16 频道 + u16 目标，随后是长度前缀文本。
/// 服务端此前完全没有聊天 handler，导致游戏内无法发送消息。
/// 这里先做「解析 + 回执」闭环（S27），使客户端认为发送成功；
/// 广播到其他在线者需要宿主提供连接注册表，接入点见 Install 的 broadcast 参数。
/// </summary>
public sealed class Cn115ChatHandler : IGameMessageHandler
{
    private readonly IProtocolLog _log;
    private readonly Action<GameConnectionState, ushort, byte[], string>? _broadcast;

    public Cn115ChatHandler(IProtocolLog log, Action<GameConnectionState, ushort, byte[], string>? broadcast)
    {
        _log = log;
        _broadcast = broadcast;
    }

    private Cn115MainMissionService? Missions { get; init; }
    internal Cn115ChatHandler WithMissions(Cn115MainMissionService service)=>new(_log,_broadcast){ Missions=service };

    public byte Category => 1;
    public ushort OpCode => 27;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        long revision=connection.Session.SelectionRevision;
        var selection=Missions==null ? default : Cn115TitleSync.CaptureSelection(connection);
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys is not { Length: 334 } || frame.Length <= 13) return;
        byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
        if (body.Length < 4) return;

        ushort channel = BinaryPrimitives.ReadUInt16LittleEndian(body);
        ushort target = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));

        string text = string.Empty;
        int end = 4;
        if (body.Length >= 8)
        {
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
            if (len <= (uint)(body.Length - 8))
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                text = Encoding.GetEncoding(936).GetString(body, 8, (int)len);
                end = 8 + (int)len;
            }
        }

        // Direct, local only. Never register/broadcast a private query, its contents, or its result.
        // Keep private commands and confirmation codes out of public chat even
        // when the local service is not installed. Never auto-confirm trimmed input.
        string reserved=text.TrimStart();
        if (Cn115MainMissionCommands.IsReserved(reserved) || Cn115WindowActivities.Reserved(reserved) || Cn115IndependentWeekly.Reserved(reserved) || Cn115ExileGuide.Reserved(reserved) || Cn115ExileGuide.EvildomReserved(reserved))
        {
            if (Missions is not { } missions || reserved.Length!=text.Length) return;
            if (channel != 0 || target != 0 || body.AsSpan(end).IndexOfAnyExcept((byte)0) >= 0 ||
                connection.Session.State != SessionState.CharacterSelected ||
                connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character) return;
            bool townOnly=Cn115SnowMagePanel.Reserved(text) || Cn115Explorer807.Reserved(text) || text.Split(' ',2)[0] is "!festival" or "!winter" or "!eventshop" or "!study" or "!war";
            var period=Cn115MainMissionCommands.IsReserved(text) ? missions.CurrentPeriod(account,character) : null;
            bool InTown()=>connection.QuestTownId.HasValue && !connection.QuestDungeonMenu && connection.QuestAdventure==null
                && (!connection.SceneEntrySent || connection.TutorialReturnSent);
            // Selection can end while the writer is waiting, even when a subsequent
            // selection uses the same role. Never send the old panel into that epoch.
            bool Selected()=>!ct.IsCancellationRequested && connection.Session.State==SessionState.CharacterSelected
                && connection.Session.SelectionRevision==revision && ReferenceEquals(connection.Cn115KeyMaterial,keys)
                && Cn115TitleSync.IsCurrentSelection(connection,account,character,selection)
                && (!townOnly || InTown()) && (period==null || missions.CurrentPeriod(account,character)==period);
            if(!Selected())return;
            void Check()
            {
                ct.ThrowIfCancellationRequested();
                if (!Selected()) throw new OperationCanceledException("Selection or mission period changed");
            }
            System.Collections.Generic.IReadOnlyList<string> lines;
            try
            {
                if (Cn115ExileGuide.EvildomReserved(text))
                    lines=new[]{missions.EvildomGuide?.Execute(connection,account,character,text,Check).Text??"[魔界大战] 当前配置未启用"};
                else if (Cn115ExileGuide.Reserved(text))
                    lines=new[]{missions.ExileGuide?.Execute(connection,account,character,text,Check).Text??"[流放山脉] 当前配置未启用"};
                else if (Cn115IndependentWeekly.Reserved(text))
                    lines=new[]{missions.IndependentWeekly?.Command(account,character,text,Check)??"[独立周任务] 当前配置未启用"};
                else if (Cn115WindowActivities.Reserved(text))
                {
                    var window=missions.LocalWindows;
                    var result=window?.Execute(account,character,text,Check);
                    lines=new[]{result?.Message??"[本地活动] 当前配置未启用"};
                    if(result?.Refresh==true)
                    {
                        Check();await window!.Refresh(connection,account,character,ct,Selected,refreshStats:result.Ok && text.StartsWith("!box ",System.StringComparison.Ordinal)).ConfigureAwait(false);
                    }
                }
                else if(Cn115SnowMagePanel.Reserved(text))
                {
                    lines=new[]{InTown() && missions.SnowMagePanel is {} panel?panel.Describe(account,character,Check):"[畅玩雪人] 仅限普通城镇"};
                }
                else if(Cn115Explorer807.Reserved(text))
                {
                    if(!InTown() || missions.Explorer807 is not {} explorer || missions.LocalWindows is not {} windows)
                        lines=new[]{"[畅玩回忆] 仅限普通城镇"};
                    else
                    {
                        var result=explorer.Command(account,character,text,Check);
                        lines=new[]{result.Text};
                        if(result.Refresh){Check();await windows.Refresh(connection,account,character,ct,Selected,refreshStats:false).ConfigureAwait(false);}
                    }
                }
                else if(Cn115AncientEvolution.Reserved(text))
                {
                    var result=missions.AncientEvolution?.Execute(connection,account,character,text,Check);
                    lines=new[]{result?.Text??"[畅玩进化] 当前配置未启用"};
                    if(result?.Refresh==true && missions.LocalWindows is {} projection)
                    {
                        Check();await projection.Refresh(connection,account,character,ct,Selected).ConfigureAwait(false);
                    }
                }
                else if(text.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["!畅玩" or "!mm","预设",..] presetArgs)
                    lines=new[]{Cn115NativeAuctionRegistration.ReadLocalPreset(account,presetArgs,Check)};
                else if(Cn115StampTour.Reserved(text))
                    lines=new[]{missions.StampTour?.Command(account,character,text,Check)??"[畅玩集章] 当前配置未启用"};
                else if(Cn115MainMissionWarp.IsPartyWarp(text))
                {
                    var warp=missions.LocalWarp;
                    lines=new[]{warp==null?"[畅玩组传] 当前配置未启用":await warp.PartyAsync(connection,account,character,text,Check,Selected,ct).ConfigureAwait(false)};
                }
                else if(Cn115MainMissionWarp.IsWarp(text))
                {
                    var warp=missions.LocalWarp;
                    string request=connection.ConnectionId+":"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frame.Span));
                    lines=new[]{warp==null?"[畅玩传送] 当前配置未启用":await warp.ExecuteAsync(missions,connection,account,character,text,request,Check,Selected,ct).ConfigureAwait(false)};
                }
                else lines=Cn115MainMissionCommands.Execute(missions,account,character,text,Check,"chat:"+connection.ConnectionId+":"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frame.Span)));
                _log.Write(ProtocolLogLevel.Info,"MAINMISSION",$"local-private character={character} lines={lines.Count}",connection.ConnectionId);
            }
            catch(OperationCanceledException) when (!ct.IsCancellationRequested && !Selected())
            {
                return;
            }
            catch(Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
            {
                _log.Write(ProtocolLogLevel.Warn,"MAINMISSION",$"local-private rejected: {ex.GetType().Name}",connection.ConnectionId);
                lines=new[]{"[本地] 暂时无法读取，请稍后查看"};
            }
            foreach(string line in lines)
            {
                ct.ThrowIfCancellationRequested();
                if(!Selected()) return;
                byte[] data=Encoding.GetEncoding(936).GetBytes(line);
                byte[] reply=new byte[(8+data.Length+15)&~15];
                BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(4),data.Length);
                data.CopyTo(reply,8);
                byte[] payload=Cn115PacketCipher.Transform(keys,OpCode,reply,encrypt:true);
                byte[] frameOut=GamePacketCn115.Seal(1,OpCode,payload);
                if(connection.Sink is IGuardedPacketSink writer)
                {
                    if(!await writer.SendGuardedAsync(frameOut,"CN115 private mission",Selected,ct).ConfigureAwait(false))return;
                }
                else
                {
                    if(!Selected())return;
                    await connection.Sink.SendAsync(frameOut,"CN115 private mission",ct).ConfigureAwait(false);
                }
            }
            if(Selected())connection.Session.Touch();
            return;
        }

        string kind = channel switch
        {
            0 => "普通",
            1 => "频道喇叭",
            2 => "全服喇叭",
            3 => "公会",
            4 => "私密",
            5 => "好友",
            _ => $"类型{channel}"
        };
        _log.Write(ProtocolLogLevel.Info, "CHAT",
            $"c27 channel={channel}({kind}) target={target} len={text.Length} text={text} tail={body.Length - end}",
            connection.ConnectionId);

        // Only accepted public speech contributes. Private mission commands return above this hook.
        if(Missions is {} missionService && channel is 0 or 3 && !string.IsNullOrWhiteSpace(text) &&
            connection.Session.State==SessionState.CharacterSelected &&
            connection.Session.AccountId is long missionAccount && connection.Session.SelectedCharacterId is long missionCharacter)
        {
            bool guild=channel==3 && missionService.Eligibility?.Invoke(missionAccount,missionCharacter).JoinedGuild==true;
            if(channel==0 || guild)
            {
                void Current()
                {
                    ct.ThrowIfCancellationRequested();
                    if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.SelectionRevision!=revision ||
                        connection.Session.AccountId!=missionAccount || connection.Session.SelectedCharacterId!=missionCharacter)
                        throw new OperationCanceledException("Chat mission selection changed");
                }
                string key="chat:"+connection.ConnectionId+":"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frame.Span));
                var receipt=missionService.Record(missionAccount,missionCharacter,new MainMissionSignal(key,channel==0?"normal chat":"guild chat"),Current);
                _log.Write(ProtocolLogLevel.Info,"MAINMISSION",$"business chat character={missionCharacter} changed={receipt.Changed} completed={receipt.Completed}",connection.ConnectionId);
            }
        }
        // 登记发送者，供其他连接推送使用
        Cn115OnlineRegistry.Register(connection);
        _broadcast?.Invoke(connection, channel, body, text);

        // 广播：把同一条 S27 推给其他在线角色（频道 4/5 仅推给目标角色）
        long self = connection.Session.SelectedCharacterId ?? 0;
        foreach (GameConnectionState peer in Cn115OnlineRegistry.Snapshot())
        {
            if (ReferenceEquals(peer, connection)) continue;
            if (peer.Cn115KeyMaterial is not { Length: 334 } peerKeys) continue;
            long peerChar = peer.Session.SelectedCharacterId ?? 0;
            if (peerChar == 0) continue;
            if (channel is 4 or 5 && target != 0 && peerChar != target) continue;
            if (channel is 4 or 5 && target == 0) continue;
            try
            {
                byte[] peerEnc = Cn115PacketCipher.Transform(peerKeys, OpCode, body, encrypt: true);
                byte[] peerPacket = GamePacketCn115.Seal(1, OpCode, peerEnc);
                await peer.Sink.SendAsync(peerPacket, "CN115 chat push", ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Cn115OnlineRegistry.Unregister(peer.ConnectionId);
                _log.Write(ProtocolLogLevel.Warn, "CHAT", $"push failed to {peer.ConnectionId}: {ex.GetType().Name} (unregistered)", connection.ConnectionId);
            }
        }
        _log.Write(ProtocolLogLevel.Info, "CHAT", $"broadcast channel={channel} from={self} peers={Cn115OnlineRegistry.Snapshot().Count - 1}", connection.ConnectionId);

        // 回执：原样回传，客户端据此把消息落到本地聊天窗
        byte[] enc = Cn115PacketCipher.Transform(keys, OpCode, body, encrypt: true);
        byte[] packet = GamePacketCn115.Seal(1, OpCode, enc);
        await connection.Sink.SendAsync(packet, "CN115 chat ack", ct).ConfigureAwait(false);
    }
}

public static class Cn115ChatRegistration
{
    public static System.Collections.Generic.IReadOnlyList<IGameMessageHandler> Install(
        IProtocolLog log,
        System.Collections.Generic.IReadOnlyList<IGameMessageHandler> existing,
        Action<GameConnectionState, ushort, byte[], string>? broadcast = null)
    {
        var all = new System.Collections.Generic.List<IGameMessageHandler>(existing);
        int at = all.FindIndex(h => h.Category == 1 && h.OpCode == 4);
        if (at >= 0 && all[at] is not SelectionRegistrar)
            all[at] = new SelectionRegistrar(all[at]);
        var randomBox = all.Find(h => h is Cn115RandomBoxHandler);
        all.RemoveAll(h => h.Category == 1 && h.OpCode == 27);
        var chat = new Cn115ChatHandler(log, broadcast);
        all.Add(randomBox is null ? chat : new Cn115ChatRandomBoxHandler(chat, randomBox));
        log.Write(ProtocolLogLevel.Info, "CHAT", "聊天 op=27 与随机盒请求按请求体分流（普通/喇叭/公会/私密/好友）");
        return all;
    }
}

internal sealed class Cn115ChatRandomBoxHandler(IGameMessageHandler chat, IGameMessageHandler randomBox) : IGameMessageHandler
{
    internal Cn115ChatRandomBoxHandler WithMissions(Cn115MainMissionService service)
        => new(((Cn115ChatHandler)chat).WithMissions(service), randomBox);

    public byte Category => 1;
    public ushort OpCode => 27;

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        return IsRandomBoxRequest(connection, frame)
            ? randomBox.HandleAsync(connection, frame, ct)
            : chat.HandleAsync(connection, frame, ct);
    }

    private static bool IsRandomBoxRequest(GameConnectionState connection, ReadOnlyMemory<byte> frame)
    {
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys is not { Length: 334 } || frame.Length != 21 || frame.Span[0] != 1
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != 27
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != 21)
        {
            return false;
        }

        byte[] body = Cn115PacketCipher.Transform(keys, 27, frame.Span[13..], encrypt: false);
        if (body.Length != 8)
        {
            return false;
        }

        ushort channel = BinaryPrimitives.ReadUInt16LittleEndian(body);
        ushort targetOrSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));
        uint textLength = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
        return channel == 0 && targetOrSlot != 0 && textLength == 0;
    }
}
/// <summary>选角时把连接登记进在线表，聊天/组队推送才能找到它。</summary>
public sealed class SelectionRegistrar : IGameMessageHandler
{
    private readonly IGameMessageHandler _inner;
    public SelectionRegistrar(IGameMessageHandler inner) => _inner = inner;
    public byte Category => _inner.Category;
    public ushort OpCode => _inner.OpCode;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        await _inner.HandleAsync(connection, frame, ct).ConfigureAwait(false);
        if (connection.Session.State == DNF115CN.Game.Sessions.SessionState.CharacterSelected)
            Cn115OnlineRegistry.Register(connection);
    }
}
