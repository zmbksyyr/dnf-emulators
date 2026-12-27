#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110MonsterBookCatalog
{
    const string Directory = "contents/2022/110levelextensionsystem/monstercollection/";
    static readonly ConditionalWeakTable<PvfGameContent,Cn110MonsterBookCatalog> Cache = new();
    readonly Dictionary<int,int> pieces = new();
    readonly Dictionary<(int Collection,int Grade),Cn110MonsterGrade> costs = new();

    public static Cn110MonsterBookCatalog Current()
    {
        var content = PvfGameContent.Current ?? throw new InvalidDataException("Missing monster collection PVF");
        return Cache.GetValue(content, c => new(c.Source.ReadText(Directory+"pieces.cos"), c.Source.ReadText(Directory+"monster.cos")));
    }

    public Cn110MonsterBookCatalog(string pieceText, string monsterText)
    {
        foreach (Match block in Blocks(pieceText,"piece"))
        {
            string row = block.Groups[1].Value;
            pieces.Add(Field(row,"no"),Field(row,"collection no"));
        }
        foreach (Match block in Blocks(monsterText,"collection"))
        {
            string row = block.Groups[1].Value;
            int collection = Field(row,"no");
            string grades = Blocks(row,"grades").Single().Groups[1].Value;
            var numbers = Regex.Split(grades.Trim(), @"\s+").Select(v => int.Parse(v,CultureInfo.InvariantCulture)).ToArray();
            if (numbers.Length % 3 != 0) throw new InvalidDataException("Malformed monster grade table");
            for (int i=0; i<numbers.Length; i+=3)
            {
                int from = numbers[i], piece = numbers[i+1], cost = numbers[i+2];
                if (piece == 0 && cost == 0) continue;
                if (from is <0 or >=255 || cost<=0 || piece<=0)
                    throw new InvalidDataException("Invalid monster grade recipe");
                if (pieces.GetValueOrDefault(piece) != collection) continue;
                costs.Add((collection,from),new(collection,from,piece,cost));
            }
        }
        if (pieces.Count==0 || costs.Count==0) throw new InvalidDataException("Empty monster collection catalogue");
    }

    static MatchCollection Blocks(string text,string name) =>
        Regex.Matches(text,@"(?im)^\s*\["+name+@"\](.*?)^\s*\[/"+name+@"\]",RegexOptions.Singleline);
    static int Field(string row,string name)
    {
        var value = Regex.Match(row,@"(?m)^\s*\["+name+@"\]\s*([0-9]+)[ \t]*\r?$");
        if (!value.Success || !int.TryParse(value.Groups[1].Value,out var result) || result<=0)
            throw new InvalidDataException("Missing monster catalogue field: "+name);
        return result;
    }

    public int Collection(int piece) => pieces.GetValueOrDefault(piece);

    public Cn110MonsterGrade Next(int collection,int grade) => costs.TryGetValue((collection,grade),out var next)
        ? next : throw new InvalidDataException("Unknown or maximum monster grade");
    public Cn110MonsterPiece Grant(PvfContentRecord item)
    {
        if (!item.Sections.TryGetProperty("[action type]",out var action) || action.GetArrayLength()!=1 ||
            action[0].GetArrayLength()!=3 || action[0][0].ValueKind!=JsonValueKind.String || action[0][0].GetString()!="[add monster collection piece]" ||
            action[0][1].ValueKind!=JsonValueKind.Number || !action[0][1].TryGetInt32(out int piece) || !pieces.ContainsKey(piece) ||
            action[0][2].ValueKind!=JsonValueKind.Number || !action[0][2].TryGetInt32(out int count) || count<=0)
            throw new InvalidDataException("Unknown monster piece item");
        return new(piece,count);
    }
}

public sealed partial class Cn115Inventory
{
    static bool MonsterScene(GameConnectionState c) => !c.QuestDungeonMenu &&
        (c.QuestAdventure is {} run ? run.Loaded && !run.Settled && !run.DeferredLayerMove && run.Life?.Dead!=true :
        c.QuestTownId.HasValue && (!c.SceneEntrySent || c.TutorialReturnSent));

    public InventoryUseResult RegisterMonsterPiece(GameConnectionState c,CharacterRecord ch,string key,byte[] body,Cn110MonsterBookCatalog catalog)
    {
        var request = EtcItemCn115.Parse(body);
        var replay = store.FindUse(ch.AccountId,ch.Id,key,body);
        if (replay!=null) return replay;
        var stamp = c.Session.ReadIdentity();
        if (stamp.Account!=ch.AccountId || stamp.Character!=ch.Id || !c.Session.Owns(stamp) || !MonsterScene(c) ||
            request.Action!=317 || request.SourceSpace!=0 || request.TargetSlot!=0 || request.TargetSpace!=0)
            throw new InvalidDataException("Invalid monster piece owner, target or scene");
        var source = Items(ch).SingleOrDefault(i=>i.Address==new ItemAddress(0,request.SourceSlot))
            ?? throw new InvalidDataException("Missing monster piece");
        var item = Stackable(source.Item) ?? throw new InvalidDataException("Missing monster piece script");
        var grant = catalog.Grant(item);
        var rule = PvfConsumableRules.Read(item,ItemsNeverExpire);
        var now = store.Clock.GetUtcNow();
        if (source.State.Length!=212 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2))!=source.Item ||
            (request.SourceSlot is <3 or >8 && !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(item),request.SourceSlot,options)) || rule.Type!="[waste]" || rule.MinimumLevel>ch.Level ||
            rule.Jobs.Length!=0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(JobToken(ch)) ||
            rule.Hp!=null || rule.Mp!=null || rule.Cure!=null || rule.Sanity!=null || rule.Package.Length!=0 ||
            rule.Dungeons.Length!=0 || rule.ExcludedDungeons.Length!=0 || rule.ExclusiveDungeons.Length!=0 ||
            rule.UnhandledSections.Any(t=>t is not ("[action type]" or "[use action packet]" or "[monster collection piece]" or "[icon marks]" or "[regist monster collection]" or "[purchase limit]" or "[need material]")) ||
            Cn115ItemExpiration.IsExpired(source.State,rule.ExpirationLocal,now,ItemsNeverExpire))
            throw new InvalidDataException("Invalid monster piece eligibility");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (count==0) throw new InvalidDataException("Empty monster piece stack");
        byte[]? remaining = count==1 ? null : source.State.ToArray();
        if (remaining!=null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),count-1);
        long ms=now.ToUnixTimeMilliseconds();
        InventoryUseCooldown? cooldown=rule.CooldownMilliseconds==0 ? null : new(
            rule.CooldownGroup is int group ? $"group:{group}" : $"item:{source.Item}",ms,checked(ms+rule.CooldownMilliseconds));
        if (!c.Session.Owns(stamp)) throw new InvalidDataException("Monster piece owner changed");
        return store.UseOnce(ch.AccountId,ch.Id,key,body,source,remaining,[],EtcItemCn115.Result(request),
            cooldown:cooldown,monsterPiece:grant) ?? throw new InvalidDataException("Monster piece inventory changed");
    }

    public InventoryUseResult UpgradeMonsterGrade(GameConnectionState c,CharacterRecord ch,string key,byte[] body,Cn110MonsterBookCatalog catalog)
    {
        if (body.Length<4) throw new InvalidDataException("Missing monster collection number");
        int collection=BinaryPrimitives.ReadInt32LittleEndian(body);
        var stamp=c.Session.ReadIdentity();
        if (collection<=0 || !MonsterScene(c) || stamp.Account!=ch.AccountId || stamp.Character!=ch.Id || !c.Session.Owns(stamp))
            throw new InvalidDataException("Invalid monster grade request");
        var replay=store.FindUse(ch.AccountId,ch.Id,key,body);
        if (replay!=null) return replay;
        var recipe=catalog.Next(collection,store.MonsterGrade(ch.AccountId,ch.Id,collection));
        return store.EnhanceOnce(ch.AccountId,ch.Id,key,body,null,null,[],checked((uint)store.Gold(ch.AccountId,ch.Id)),0,[],[1],
            monsterGrade:recipe) ?? throw new InvalidDataException("Insufficient monster pieces or changed grade");
    }
}

public sealed class Cn110MonsterGradeHandler(ICharacterStore characters,Cn115Inventory inventory) : IGameMessageHandler
{
    readonly string epoch=Guid.NewGuid().ToString("N");
    public byte Category=>1;
    public ushort OpCode=>2023;

    public async System.Threading.Tasks.Task HandleAsync(GameConnectionState c,ReadOnlyMemory<byte> frame,System.Threading.CancellationToken ct)
    {
        var stamp=c.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long id || !c.Session.Owns(stamp) ||
            c.Cn115KeyMaterial is not {Length:334} keys || characters.Find(account,id) is not {} ch ||
            frame.Length is <21 or >77 || (frame.Length-13)%8!=0) return;
        var body=Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],false);
        byte[] result;
        var catalog=Cn110MonsterBookCatalog.Current();
        try
        {
            ushort sequenceR400=BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string operationKey=Cn110GeneralDurableWireReplayR400.MonsterGrade(account,id,sequenceR400,body);
            result=inventory.UpgradeMonsterGrade(c,ch,operationKey,body,catalog).Response;
        }
        catch(Exception e) when(e is InvalidDataException or OverflowException or ArgumentException)
        { result=[0]; }
        if (!c.Session.Owns(stamp)) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,SkillLearningCn115.Pad(result,8),true)),"CN115 monster grade",ct);
        if(result[0]==1 && c.Session.Owns(stamp)) await inventory.SendMonsterBookAsync(c,ch,catalog,ct);
    }
}

public sealed partial class Cn115Inventory
{
    public async System.Threading.Tasks.Task SendMonsterBookAsync(GameConnectionState c, CharacterRecord ch,Cn110MonsterBookCatalog? catalog,System.Threading.CancellationToken ct)
    {
        var stamp=c.Session.ReadIdentity();
        if (stamp.Account!=ch.AccountId || stamp.Character!=ch.Id || !c.Session.Owns(stamp) || c.Cn115KeyMaterial is not {Length:334} keys) return;
        var rows=store.MonsterBook(ch.AccountId,ch.Id);
        if(rows.Length>0) catalog ??= Cn110MonsterBookCatalog.Current();
        var groups=rows.GroupBy(r=>r.Kind==1?r.Number:catalog!.Collection(r.Number)).Where(g=>g.Key>0).OrderBy(g=>g.Key).ToArray();
        using var data=new MemoryStream();
        using var writer=new BinaryWriter(data);
        writer.Write(groups.Length);
        foreach(var group in groups)
        {
            writer.Write(group.Key);
            writer.Write(group.Where(r=>r.Kind==1).Select(r=>r.Value).SingleOrDefault());
            var parts=group.Where(r=>r.Kind==0).OrderBy(r=>r.Number).ToArray();
            writer.Write(parts.Length);
            foreach(var part in parts){writer.Write(part.Number);writer.Write(part.Value);}
        }
        if(c.Session.Owns(stamp))
            await c.Sink.SendAsync(GamePacketCn115.Seal(0,2200,Cn115PacketCipher.Transform(keys,2200,SkillLearningCn115.Pad(data.ToArray(),8),true)),"CN115 monster collection snapshot",ct);
    }
}
