#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Local incremental trainer purchases use the pinned PVF prices.
// C1763/3 confirms one purchase. C1763/6 selects learned tiers without charging.
// New profiles use the N1814 map. N2 speed/attributes are legacy-only.
// No C1763 callback values or S473/S475 indices are invented by this service.
public sealed class Cn115GuildTraining(SqliteConnectionFactory main,Cn115Inventory inventory,TimeProvider clock)
{
    public const uint TrainerNpc=400001064u;
    private readonly SqliteWindowActivityStore store=new(main);
    private readonly Lazy<IReadOnlyDictionary<uint,GuildTrainingDefinition>> catalog=new(ReadCatalog);

    public WindowOutcome Construct(long account,long character,long expectedGuild,PvfGuildBaseCatalog rules,Action selected)
    {
        var role=new SqliteCharacterStore(main).Find(account,character);
        if(role is null || !role.TutorialCompleted)return new(false,"角色不可用",Code:"owner");
        return store.Run(account,character,selected,session=>Cn115PersonalWar.Build(session,role,inventory,
            expectedGuild,rules,clock.GetUtcNow().ToUnixTimeSeconds()));
    }

    public WindowOutcome Purchase(long account,long character,Cn115GuildStore.HallIdentity identity,
        Cn115GuildWire.HallRequest request,byte[] body,Action selected)
    {
        bool confirm=request.Action==Cn115GuildWire.HallRequest.ActionLearnTraining;
        if(identity.AccountId!=account || (!confirm && request.Action!=Cn115GuildWire.HallRequest.ActionTraining) || request.NpcId!=0
            || request.Extra is not {Length:48} || body.Length is not (57 or 64)
            || !body.AsSpan(0,57).SequenceEqual(request.Encode()))return new(false,"训练请求无效",Code:"invalid");
        var definitions=catalog.Value;var requested=new List<GuildTrainingDefinition>();uint previous=0;bool padding=false;
        for(int at=0;at<48;at+=4)
        {
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(request.Extra.AsSpan(at,4));
            if(id==0){padding=true;continue;}
            if(padding || id<=previous || !definitions.TryGetValue(id,out var definition))
                return new(false,"训练列表无效",Code:"invalid");
            previous=id;requested.Add(definition);
        }
        if(confirm ? requested.Count!=1 : requested.Count>4 || requested.Select(x=>x.Category).Distinct().Count()!=requested.Count)
            return new(false,"训练确认或选择无效",Code:"invalid");
        var source=inventory.Stackable(Cn115GuildClearCoins.Coin);
        if(source is null)return new(false,"当前会员硬币定义不可用",Code:"rules");
        var rule=PvfStackableInventoryRules.Read(source);
        bool CurrentCoin(InventoryItemRecord row)
        {
            if(row.Address.Space!=0 || row.State.Length!=212 || row.Sockets.Length!=0 || row.Auxiliary.Length!=0
                || row.Fusion is {Length:>0} || row.AvatarSuffix!=0 || !Cn115MaterialInventory.CanConsume(row,rule))return false;
            var now=clock.GetUtcNow();
            return inventory.ItemsNeverExpire || (inventory.LocalCalendar is {} calendar
                ? !Cn115ItemLifetimes.ShouldRemove(row,source,calendar,now)
                : !Cn115ItemExpiration.IsExpired(row.State,null,now,false));
        }
        byte[] canonical=body.AsSpan(0,57).ToArray();canonical[0]=0;
        return store.Run(account,character,selected,s=>s.PurchaseGuildTraining(requested,confirm,
            identity.SessionDigest,identity.Sequence,identity.SelectionEpoch,canonical,
            ()=>clock.GetUtcNow().ToUnixTimeSeconds(),CurrentCoin));
    }

    // N1814 updates both the training panel and the independent 16-entry effect map.
    // In the current client only state 3 contributes a PVF effect. More than four
    // active entries clears the map, so validate the saved selection before sending.
    public byte[] TrainingSlots(long account,long character)
    {
        var data=store.TrainingSelection(account,character,clock.GetUtcNow().ToUnixTimeSeconds());
        var states=new byte[16];if(data.TrainerLevel==0)return states;
        var learned=new int[4];int mask=data.Mask??0;
        foreach(var row in data.Learned)
        {
            if(!catalog.Value.TryGetValue(row.Id,out var d) || d.Category!=row.Category || d.Tier!=row.Tier || d.Value!=row.Value)
                throw new InvalidDataException("Saved guild training differs from current PVF");
            learned[d.Category]=d.Tier;
        }
        for(int c=0;c<4;c++)
        {
            int selected=(mask>>(4*c))&15;
            if((selected&(selected-1))!=0 || selected>=(1<<learned[c]))
                throw new InvalidDataException("Invalid training selection");
            for(int i=0;i<data.TrainerLevel;i++)
                states[4*c+i]=(byte)((selected&(1<<i))!=0?3:i<learned[c]?2:i==learned[c]?1:0);
        }
        return states;
    }

    public IReadOnlyDictionary<string,long> ReadBonus(CharacterRecord character)
    {
        var total=new Dictionary<string,long>(StringComparer.Ordinal);
        foreach(var row in store.GuildTraining(character.AccountId,character.Id,clock.GetUtcNow().ToUnixTimeSeconds()))
        {
            if(!catalog.Value.TryGetValue(row.Id,out var d) || d.Category!=row.Category || d.Tier!=row.Tier || d.Value!=row.Value)
                throw new InvalidDataException("Saved guild training differs from current PVF");
            if(row.Category==2)
                foreach(string key in new[]{"attack speed","cast speed","move speed"})total[key]=10L*row.Value;
            else if(row.Category==3)
                foreach(string key in new[]{"physical attack","physical defense","magical attack","magical defense"})total[key]=row.Value;
        }
        return total;
    }

    public async Task SendAsync(GameConnectionState connection,CancellationToken ct)
    {
        if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character || connection.Session.Token is not string token
            || connection.Cn115KeyMaterial is not {Length:334} key)return;
        var selection=Cn115TitleSync.CaptureSelection(connection);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct,selection.Cancellation,connection.Disconnected);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));ct=deadline.Token;
        var role=new SqliteCharacterStore(main).Find(account,character);if(role is null)return;
        bool Current()=>!ct.IsCancellationRequested && connection.Session.State==SessionState.CharacterSelected
            && connection.Session.AccountId==account && connection.Session.SelectedCharacterId==character
            && ReferenceEquals(connection.Session.Token,token) && ReferenceEquals(connection.Cn115KeyMaterial,key)
            && Cn115TitleSync.IsCurrentSelection(connection,account,character,selection);
        await inventory.SendBagsAsync(connection,role,ct,Current,includeAncillary:false).ConfigureAwait(false);
        if(Current())await inventory.RefreshAsync(connection,role,ct,Current,includeAncillary:false).ConfigureAwait(false);
    }

    private static IReadOnlyDictionary<uint,GuildTrainingDefinition> ReadCatalog()
    {
        var current=PvfGameContent.Current??throw new InvalidDataException("Current PVF unavailable");
        if(!string.Equals(current.Source.Fingerprint,"a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Guild training requires pinned PVF");
        var sections=PvfTokens.Sections(current.Source.Read("etc/guildreform.etc"));
        var found=sections.Where(s=>s.Name.Equals("npc benefit info",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(found.Length!=1)throw new InvalidDataException("Guild benefit section unavailable");
        var tokens=found[0].Values;int at=0;var result=new Dictionary<uint,GuildTrainingDefinition>();
        int Number(){if(at>=tokens.Count || !tokens[at].IsInteger)throw new InvalidDataException("Guild training expected integer");return tokens[at++].Bits;}
        string Text(){if(at>=tokens.Count || tokens[at].IsInteger)throw new InvalidDataException("Guild training expected text");return tokens[at++].Text.Trim();}
        while(at<tokens.Count)
        {
            int id=Number(),npc=Number(),level=Number();string scope=Text(),kind=Text(),currency1=Text();
            int coins=Number();string currency2=Text();int gold=Number(),duration=Number(),count=Number();
            if(count<0 || count>tokens.Count-at)throw new InvalidDataException("Guild benefit parameter length");
            var args=new int[count];for(int i=0;i<count;i++)args[i]=Number();
            if(id is <5001 or >5016)continue;
            int category=(id-5001)/4,tier=(id-5001)%4+1;
            string[] kinds={"guild trainer attack raid buff","guild trainer critical raid buff","guild trainer speed raid buff","guild trainer attribute raid buff"};
            if(npc!=TrainerNpc || level!=tier || scope!="individual" || kind!=kinds[category]
                || currency1!="member coins" || currency2!="gold" || coins<=0 || gold<=0 || duration!=0
                || count!=3 || args[0]!=1281 || args[1]!=tier || args[2]<=0
                || !result.TryAdd((uint)id,new((uint)id,category,tier,coins,gold,args[2])))
                throw new InvalidDataException("Malformed pinned guild training row");
        }
        if(result.Count!=16)throw new InvalidDataException("Incomplete guild training catalog");
        // Payment is only possible while both indexed tables agree. 1281 is a
        // catalog argument, not a substitute for the full per-index effect vector.
        string[][] effectNames={
            new[]{"physical_attack_bonus","magical_attack_bonus","genuine_attack_bonus"},
            new[]{"physical_critical","magical_critical"},
            new[]{"attack_speed","cast_speed","move_speed"},
            new[]{"physical_attack","physical_defence","magical_attack","magical_defence"}};
        int cursor=Enumerable.Range(0,sections.Count).Single(i=>sections[i].Name=="training buff info")+1;
        IReadOnlyList<PvfToken> Take(string label)
        {
            if(cursor>=sections.Count || sections[cursor].Name!=label)
                throw new InvalidDataException("Unexpected training effect boundary: "+label);
            return sections[cursor++].Values;
        }
        for(uint id=5001;id<=5016;id++)
        {
            var def=result[id];Take("index");
            foreach(string expected in effectNames[def.Category])
            {
                Take("effect");var name=Take("name");var value=Take("param");
                if(name.Count!=1 || name[0].Text!=expected || value.Count!=1 || !value[0].IsInteger || value[0].Bits!=def.Value)
                    throw new InvalidDataException("Training effect diverged from the current benefit: "+id);
                Take("/param");Take("/effect");
            }
            Take("/index");
        }
        Take("/training buff info");
        return result;
    }
}
