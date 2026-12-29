// 改编自高木《插件管理器》1.4.0 随附修复，来源与使用范围见 1229-来源.md。
#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeaponMorphHandler(ICharacterStore characters, SqliteInventoryStore store,
    Cn115Inventory inventory, Cn115WeaponMorph craft, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 1592;
    readonly ConditionalWeakTable<GameConnectionState, SequenceGuard> seen = new();

    public sealed class SequenceGuard
    {
        ushort? last;
        public bool Accept(ushort sequence)
        {
            lock (this)
            {
                if (last is ushort previous && unchecked((ushort)(sequence - previous)) is 0 or >= 32768) return false;
                last = sequence;
                return true;
            }
        }
    }

    public static (short Slot, Cn115WeaponMorph.MoldKind Kind)? Selection(ReadOnlySpan<byte> body)
    {
        if (body.Length != 8 || body[0] != 4 || body[5] != 0) return null;
        short slot = BinaryPrimitives.ReadInt16LittleEndian(body[6..]);
        if (slot is < 9 or > 64) return null;
        return BinaryPrimitives.ReadUInt32LittleEndian(body[1..]) switch
        {
            1 => (slot, Cn115WeaponMorph.MoldKind.Premium),
            2 => (slot, Cn115WeaponMorph.MoldKind.Basic),
            _ => null
        };
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var session = connection.Session;
        var stamp = session.ReadIdentity();
        if (session.State != SessionState.CharacterSelected || stamp.Account is not long account ||
            stamp.Character is not long cid || !session.Owns(stamp) || connection.Cn115KeyMaterial is not {Length:334} keys) return;
        var character = characters.Find(account,cid);
        if (character == null || connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent)) return;
        string refusal = "请求无效或已处理，请重新选择武器。";
        var result = MorphResult.Rejected;
        string detail = "invalid or repeated";
        try
        {
            if (frame.Length == 21 && seen.GetOrCreateValue(connection).Accept(GameHeaderC2S.Parse(frame.Span).Sequence) &&
                Selection(Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],encrypt:false)) is { } request)
            {
                var source = store.List(account,cid).SingleOrDefault(i=>i.Address==new ItemAddress(0,request.Slot));
                detail = $"{request.Kind} slot={request.Slot} item={source?.Item}";
                ct.ThrowIfCancellationRequested();
                refusal = "未找到武器，请重新选择。";
                if (source != null && session.Owns(stamp))
                {
                    refusal = request.Kind == Cn115WeaponMorph.MoldKind.Basic
                        ? "幻化失败，请检查本职业武器、锁定状态及神奇模具。"
                        : "幻化失败，请检查是否已收藏、武器类型、锁定状态及秘传模具。";
                    result = craft.CraftSelected(character,source,request.Kind,()=>session.Owns(stamp) && !ct.IsCancellationRequested);
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or SqliteException or ArgumentException or OverflowException)
        {
            detail = e.GetType().Name;
            refusal = "处理异常，请先核对背包和邮件，不要重复提交。";
        }
        log.Write(ProtocolLogLevel.Info,"WEAPON-MORPH",$"{detail} result={result}",connection.ConnectionId);
        if (!session.Owns(stamp)) return;
        byte[] reply = result == MorphResult.Rejected ? [0,1,0] : [1];
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,reply,encrypt:true)),"Weapon morph result",ct);
        if (result is MorphResult.Mail or MorphResult.Rejected && session.Owns(stamp))
            await connection.Sink.SendAsync(Cn110EquipmentWave2.EquipmentNotice(keys,
                result == MorphResult.Mail ? "背包已满，武器外观已发送至邮箱。" : refusal), "Morph result notice", ct);
        if (result != MorphResult.Rejected && session.Owns(stamp))
            await inventory.SendBagsAsync(connection,character,ct);
        if (result == MorphResult.Registered && session.Owns(stamp) && inventory.WeaponSkins is { } skins)
            await skins.SendSnapshotAsync(connection,character,ct);
    }
}
