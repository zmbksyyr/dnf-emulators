#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110CreatureRenameHandler(ICharacterStore characters, SqliteInventoryStore items, SqliteCreatureStore pets,
    Cn115Inventory inventory, Cn115ShopInventory shop, Func<uint,PvfCreatureGrowthCatalog.Rule?> find,
    Func<uint,PvfCreatureGrowthCatalog.Rule,byte> level, Func<string,string> expand, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 100;

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long id || !c.Session.Owns(stamp) ||
            c.Cn115KeyMaterial is not { Length: 334 } keys || characters.Find(account,id) is not { } character) return;
        byte[] response;
        ushort error = 0;
        try
        {
            if (frame.Length is not (29 or 45) || c.QuestAdventure != null || c.QuestDungeonMenu || c.SceneEntrySent && !c.TutorialReturnSent)
                throw new InvalidDataException("Creature rename requires town and a complete request");
            var body = Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],false);
            ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3));
            if (body[2] != 7 || slot is < 376 or > 431 || length is 0 or > 19 ||
                body.Length != ((7+(int)length+15)&~15) || body.AsSpan(7+(int)length).IndexOfAnyExcept((byte)0)>=0)
                throw new InvalidDataException("Invalid creature card slot or name length");
            var sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string key = Cn110CreatureWireReplayR137.RenameKey(account, id, sequence, body);
            var receipt = items.FindUse(account,id,key,body);
            if (receipt != null) response = receipt.Response;
            else
            {
                var owned = inventory.Items(character);
                var card = owned.SingleOrDefault(i=>i.Address==new ItemAddress(7,(short)slot));
                if (card == null || shop.Stackable(card.Item) is not { } script ||
                    !script.Path.Replace('\\','/').EndsWith("/creature/rename_card.stk",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Missing current-PVF creature rename card");
                var rule=PvfConsumableRules.Read(script,inventory.ItemsNeverExpire);
                var now=items.Clock.GetUtcNow();
                var minimum=Cn110ConsumableCompatibility.Values(script,"[creature minimum level]");
                if (rule.Type!="[creature]" || rule.MinimumLevel>character.Level ||
                    rule.UnhandledSections.Any(s=>s!="[creature minimum level]") ||
                    rule.Jobs.Length>0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character)) ||
                    Cn115ItemExpiration.IsExpired(card.State,rule.ExpirationLocal,now,inventory.ItemsNeverExpire) ||
                    card.State.Length!=212 || BinaryPrimitives.ReadUInt32LittleEndian(card.State.AsSpan(2))!=card.Item ||
                    card.Sockets.Length!=0 || card.Auxiliary.Length!=0 || card.Fusion is {Length:>0})
                    throw new InvalidDataException("Unavailable creature rename card");
                int min=0;
                if (minimum!=null && (minimum.Length!=1 || !minimum[0].TryGetInt32(out min) || min<0))
                    throw new InvalidDataException("Invalid creature minimum level");
                var worn=Cn115EquipmentSlots.SelectCreature(owned).Attributes;
                if (worn==null || find(worn.Item) is not {Egg:false} petRule ||
                    Cn115ItemExpiration.IsExpired(worn.State,null,now,inventory.ItemsNeverExpire))
                    throw new InvalidDataException("No eligible equipped creature");
                var before=pets.Ensure(account,id,[new(worn.Instance,worn.Item,petRule.InitialExperience)])[worn.Instance];
                if (level(before.Experience,petRule)<min) throw new InvalidDataException("Creature level is too low");
                var raw=body.AsSpan(7,(int)length).ToArray();
                error=159;
                string name=Cn115NameCheckHandler.DecodeName(raw);
                if (name.Any(ch=>char.IsWhiteSpace(ch) || "\"%'<>\\|".Contains(ch)))
                    throw new InvalidDataException("Invalid creature name");
                error=0;
                var explanation=Cn110ConsumableCompatibility.Values(script,"[explain]");
                if (explanation is not [var token] || token.ValueKind!=System.Text.Json.JsonValueKind.String)
                    throw new InvalidDataException("Missing creature name reset text");
                var reset=Regex.Match(expand(token.GetString()!),"输入[‘“](.*?)[’”]");
                if (!reset.Success) throw new InvalidDataException("Missing current-PVF creature reset name");
                byte[] stored=name==reset.Groups[1].Value ? [] : raw;
                uint count=BinaryPrimitives.ReadUInt32LittleEndian(card.State.AsSpan(6));
                if(count==0) throw new InvalidDataException("Empty creature rename card");
                byte[]? remaining=count==1?null:(byte[])card.State.Clone();
                if(remaining!=null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),count-1);
                string group=rule.CooldownGroup is int g ? $"group:{g}" : $"item:{card.Item}";
                long ms=now.ToUnixTimeMilliseconds();
                byte[] ok=[1,body[0],body[1],7];
                if (!c.Session.Owns(stamp)) return;
                response=(items.UseOnce(account,id,key,body,card,remaining,[],ok,
                    cooldown:new(group,ms,checked(ms+rule.CooldownMilliseconds)),creatureName:new(worn,before,stored))
                    ??throw new InvalidDataException("Creature, card, name or cooldown changed")).Response;
            }
        }
        catch(Exception e) when(e is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            response=[0,(byte)error,(byte)(error>>8)];
            log.Write(ProtocolLogLevel.Warn,"CREATURE-RENAME",e.Message,c.ConnectionId);
        }
        if (!c.Session.Owns(stamp)) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,response,true)),"CN115 creature rename",ct);
        if(response[0]!=1 || !c.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(c,character,ct);
        if (!c.Session.Owns(stamp) || id>ushort.MaxValue) return;
        var target=Cn115EquipmentSlots.SelectCreature(inventory.Items(character)).Attributes;
        if(target==null || find(target.Item) is not {Egg:false} currentRule) return;
        var current=pets.Ensure(account,id,[new(target.Instance,target.Item,currentRule.InitialExperience)])[target.Instance];
        byte[] label=current.Name.Length==0 ? currentRule.DefaultName : current.Name;
        if(label.Length>19 || !c.Session.Owns(stamp)) return;
        byte[] notice=new byte[6+label.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(notice,(ushort)id);
        BinaryPrimitives.WriteInt32LittleEndian(notice.AsSpan(2),label.Length);
        label.CopyTo(notice,6);
        await c.Sink.SendAsync(GamePacketCn115.Seal(0,101,Cn115PacketCipher.Transform(keys,101,notice,true)),"CN115 creature name",ct);
    }
}
