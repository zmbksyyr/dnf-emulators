#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>C1488 and S1488, pinned sender 0x14088AD50 and receiver 0x140886630.</summary>
public sealed class Cn115AvatarFittingRoom
{
    private static readonly string[] Names = ["hat", "hair", "face", "coat", "pants", "shoes", "neck", "belt"];
    private readonly SqliteInventoryStore store;
    private readonly SqliteConnectionFactory database;
    private readonly Cn115Inventory inventory;
    private readonly Cn115ShopInventory delivery;
    private readonly PvfAvatarAbilityCatalog abilities;
    private readonly Dictionary<(string Job, int Part, bool Rare), HashSet<uint>> catalog = new();
    private readonly int commonRate, rareRate, guarantee;
    private readonly uint ticket;
    private sealed record Award(int Part, uint Item, byte Option, bool Rare);

    public Cn115AvatarFittingRoom(SqliteConnectionFactory factory, Cn115Inventory bags, Cn115ShopInventory shop, PvfGameContent live)
    {
        database = factory;
        store = new SqliteInventoryStore(database);
        inventory = bags;
        delivery = shop;
        abilities = new PvfAvatarAbilityCatalog(live.Documents.Tokens("skill/abilitydatas.dat"));
        JsonElement pvf = PvfDocuments.Sections(live.Documents.Tokens("etc/chn_avatar_fitting_room.etc"));
        var rates = pvf.GetProperty("[rate]")[0];
        commonRate = rates[0].GetInt32(); rareRate = rates[1].GetInt32();
        guarantee = pvf.GetProperty("[vip gauge]")[0][0].GetInt32();
        uint configured = pvf.GetProperty("[ticket index]")[0][0].GetUInt32();
        // [SERVER_POLICY] The pinned item index omits the event ticket and gauge item.
        // Use the available avatar material for each part and a per-character pity counter.
        ticket = live.Documents.Index("stackable").ContainsKey(checked((int)configured)) ? configured : Cn115AvatarPolicy.Material;
        if (commonRate < 1 || rareRate < 1 || guarantee < 1 || inventory.Stackable(ticket) is null)
            throw new InvalidDataException("Invalid fitting room payment or draw configuration");
        foreach (var row in pvf.GetProperty("[fitting room avatar]").EnumerateArray())
        {
            bool rare = row[0].GetInt32() == 1;
            string? job = null;
            for (int i = 1; i < row.GetArrayLength(); i++)
            {
                if (row[i].ValueKind != JsonValueKind.String) continue;
                string token = row[i].GetString()!;
                if (token.StartsWith('[')) { job = token; continue; }
                int part = Array.IndexOf(Names, token);
                if (job is null || part < 0 || i + 1 >= row.GetArrayLength() || !row[i + 1].TryGetUInt32(out uint item)) continue;
                var key = (job,part,rare);
                if (!catalog.TryGetValue(key, out var set)) catalog[key] = set = new HashSet<uint>();
                set.Add(item); i++;
            }
        }
        if (catalog.Count == 0) throw new InvalidDataException("Empty fitting room catalog");
    }

    private int ReadGauge(long role)
    {
        using var db = database.Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='avatar_fitting_progress'";
        if (Convert.ToInt64(cmd.ExecuteScalar()) == 0) return 0;
        cmd.CommandText = "SELECT gauge FROM avatar_fitting_progress WHERE character_id=$role";
        cmd.Parameters.AddWithValue("$role", role);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static bool CommitGauge(SqliteConnection db, SqliteTransaction tx, long role, int before, int after)
    {
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS avatar_fitting_progress(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,gauge INTEGER NOT NULL CHECK(gauge>=0))";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "INSERT OR IGNORE INTO avatar_fitting_progress(character_id,gauge) VALUES($role,0)";
        cmd.Parameters.AddWithValue("$role", role); cmd.ExecuteNonQuery();
        cmd.CommandText = "UPDATE avatar_fitting_progress SET gauge=$after WHERE character_id=$role AND gauge=$before";
        cmd.Parameters.AddWithValue("$after", after); cmd.Parameters.AddWithValue("$before", before);
        return cmd.ExecuteNonQuery() == 1;
    }

    public InventoryUseResult Execute(CharacterRecord role, string key, byte[] body)
    {
        if (!role.TutorialCompleted || !RawTransfer1488Cn115.TryRead(body, out _)) throw new InvalidDataException("Invalid fitting room request");
        // The native sender does not explicitly initialize the prefix or result flags.
        // Deduplicate by the eight meaningful slot/item/option triples only.
        var identity = body.AsSpan(0,105).ToArray(); identity[0] = 0;
        for (int i = 0; i < 8; i++) identity.AsSpan(10 + 13*i, 4).Clear();
        var previous = store.FindUse(role.AccountId, role.Id, key, identity);
        if (previous != null) return previous;
        string job = inventory.JobToken(role) ?? throw new InvalidDataException("Unknown profession");
        var rows = store.List(role.AccountId, role.Id);
        var consumed = new List<InventoryItemRecord>();
        var awards = new List<Award>();
        int initial = ReadGauge(role.Id), gauge = initial;
        if (initial < 0 || initial >= guarantee) throw new InvalidDataException("Invalid fitting progress");
        for (int part = 0; part < 8; part++)
        {
            var row = identity.AsSpan(1 + part * 13, 13);
            int slot = BinaryPrimitives.ReadInt32LittleEndian(row);
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
            byte option = row[8];
            if (slot == -1 && id == uint.MaxValue && option == 0) continue;
            if (slot < 0 || slot > short.MaxValue) throw new InvalidDataException("Invalid fitting slot");
            var candidate = rows.SingleOrDefault(x => x.Address == new ItemAddress(1,(short)slot) && x.Item == id)
                ?? throw new InvalidDataException("Missing owned fitting source");
            var source = Cn115AvatarPolicyValidation.RequireSource(inventory, delivery, role, candidate.Instance);
            var rule = inventory.Rule(id) ?? throw new InvalidDataException("Missing avatar rule");
            string type = Cn115EquipmentSlots.Type((short)part) ?? throw new InvalidDataException("Missing part");
            if (consumed.Any(x => x.Instance == source.Instance) || !PvfEquipmentRules.MeetsBaseRequirements(rule,role.Level,job,type))
                throw new InvalidDataException("Invalid profession, repeated avatar or mismatched part");
            consumed.Add(source);
            bool rare = gauge + 1 >= guarantee || RandomNumberGenerator.GetInt32(checked(commonRate + rareRate)) >= commonRate;
            if (!catalog.TryGetValue((job,part,rare), out var choices)) throw new InvalidDataException("Missing fitting pool");
            var allowed = choices.Where(x => x != id && inventory.Equipment(x) is { } target && inventory.Rule(x) is { } targetRule
                && PvfEquipmentRules.MeetsBaseRequirements(targetRule, role.Level, job, type)
                && inventory.Shape(x) == TownEquipmentCn115.Shape.Avatar && PvfAvatarOptions.Allows(target,option,abilities,job)).ToArray();
            if (allowed.Length == 0) throw new InvalidDataException("No compatible fitting result for this option");
            awards.Add(new Award(part,allowed[RandomNumberGenerator.GetInt32(allowed.Length)],option,rare));
            gauge = rare ? 0 : gauge + 1;
        }
        if (awards.Count == 0) throw new InvalidDataException("Choose at least one avatar");
        uint cost = checked((uint)awards.Count);
        ulong supplied = 0;
        var paymentRule = PvfStackableInventoryRules.Read(inventory.Stackable(ticket)!);
        foreach (var item in rows.Where(x => x.Address.Space == 0 && x.Item == ticket).OrderBy(x => x.Address.Slot))
        {
            if (item.State.Length != 212 || item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || item.Fusion is {Length:>0}
                || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != ticket
                || Cn115ItemExpiration.IsExpired(item.State,paymentRule.ExpirationLocal,DateTimeOffset.UtcNow,inventory.ItemsNeverExpire))
                throw new InvalidDataException("Invalid or expired fitting material");
            supplied += BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)); consumed.Add(item);
            if (supplied >= cost) break;
        }
        if (supplied < cost) throw new InvalidDataException("Insufficient fitting material");
        var rewards = awards.Select(x => (x.Item, Count:1u)).ToList();
        if (supplied > cost) rewards.Add((ticket,checked((uint)(supplied-cost))));
        var ids = consumed.Select(x => x.Instance).ToHashSet();
        var plan = delivery.Plan(rows.Where(x=>!ids.Contains(x.Instance)).ToArray(), rewards,awards.ToDictionary(x=>x.Item,x=>x.Option))
            ?? throw new InvalidDataException("No space for fitting results");
        return store.DisjointOnce(role.AccountId,role.Id,key,identity,consumed,plan.NewItems,plan.Updates,
            checked((uint)store.Gold(role.AccountId,role.Id)),[1],requireUnreferencedSources:true,
            responseForRewards: grants => Reply(awards,grants),commitDomain:(db,tx)=>CommitGauge(db,tx,role.Id,initial,gauge))
            ?? throw new InvalidDataException("Fitting inventory changed before commit");
    }

    private static byte[] Reply(List<Award> awards,IReadOnlyList<InventoryItemRecord> grants)
    {
        byte[] reply = new byte[105]; reply[0] = 1;
        for (int part=0; part<8; part++) reply.AsSpan(1+part*13,8).Fill(255);
        foreach (var award in awards)
        {
            var granted = grants.Single(x=>x.Item==award.Item && x.Address.Space==1);
            var row = reply.AsSpan(1+13*award.Part,13);
            BinaryPrimitives.WriteInt32LittleEndian(row,granted.Address.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..],granted.Item);
            row[8]=award.Option;
            BinaryPrimitives.WriteInt32LittleEndian(row[9..],award.Rare ? 1 : 0);
        }
        return reply;
    }
}

public sealed class Cn115AvatarFittingRoomHandler(ICharacterStore characters,Cn115Inventory inventory,
    Cn115AvatarFittingRoom service,IProtocolLog log) : IGameMessageHandler
{
    public byte Category=>1;
    public ushort OpCode=>1488;
    private readonly string instance=Guid.NewGuid().ToString("N");
    public async Task HandleAsync(GameConnectionState c,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        if (c.Session.State!=SessionState.CharacterSelected || c.Cn115KeyMaterial is not {Length:334} keys
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || characters.Find(account,id) is not {} role) return;
        byte[] reply;
        try
        {
            if (!RawTransfer1488Cn115.IsValidRequestFrame(frame.Span) || !c.QuestTownId.HasValue || c.QuestAdventure!=null
                || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent)) throw new InvalidDataException("Town required");
            var body=Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],encrypt:false);
            var result=service.Execute(role,$"fit1488:{instance}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..])}",body);
            reply=result.Response;
            log.Write(ProtocolLogLevel.Info,"FIT1488",$"[SERVER_POLICY] role={id} replay={result.Replayed}",c.ConnectionId);
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            reply=[0,0,0];log.Write(ProtocolLogLevel.Warn,"FIT1488","Not applied: "+ex.Message,c.ConnectionId);
        }
        if(reply[0]==1) await inventory.SendBagsAsync(c,role,ct);
        await c.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,reply,encrypt:true)),"CN115 fitting result",ct);
    }
}
