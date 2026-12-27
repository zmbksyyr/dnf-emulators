using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    // Material-slot semantics come from the frozen stackable definition.
    private void PrepareTickets(uint[] ids)
    {
        bool includeBooks=!_amplifyPrepared;
        PrepareAmplifyBooks();
        var next=_tickets.ToBuilder();
        // Every registered amplification book is preparsed so a purchase, mail or
        // GM grant can be used without another catalog write.
        foreach(uint id in includeBooks?ids.Concat(_amplifyBooks.Keys):ids)
        {
            if(next.ContainsKey(id) || _resources.TryResolve("stackable",id) is not {} path)continue;
            try
            {
                string text=_resources.Text(path);
                var ticket=MayBeTicket(text)?ParseTicket(id,text,_resources.Hash(path)):null;
                ticket=ticket is null?RegisteredBook(id,path,text):ticket.Kind==LocalEquipmentTicketKind.Book?AttachRegistration(ticket):ticket;
                // Cache negative results for ordinary NPC materials as well.
                next[id]=ticket;
            }
            catch(InvalidDataException){next[id]=null;}
        }
        _tickets=next.ToImmutable();
    }
    private static bool MayBeTicket(string text)=>text.Contains("reinforcement ticket]",StringComparison.Ordinal)
        ||text.Contains("portable ",StringComparison.Ordinal)||text.Contains("[amplification random value]",StringComparison.Ordinal)
        ||text.Contains("[enchant random]",StringComparison.Ordinal)||text.Contains("protect equipment]",StringComparison.Ordinal);

    public static LocalEquipmentTicketDefinition? ParseTicket(uint id,string text,string hash)
    {
        if(!MayBeTicket(text))return null;
        var script=CraftScript(text);
        var actions=script.Fields.Where(f=>f.Name is "equipment reinforcement ticket" or "equipment amplify reinforcement ticket"
            or "equipment separate reinforcement ticket" or "amplification random value" or "action type").ToArray();
        if(script.Fields.Any(field=>field.Name=="enchant random"))
        {
            if(actions.Length!=0)throw new InvalidDataException("Mixed random ticket actions");
            return ReadRandomTicket(id,script,hash);
        }
        if(actions.Length==0)return null;
        if(actions.Length!=1)throw new InvalidDataException("Stackable item mixes equipment ticket resources");
        var action=actions[0];
        if(action.Name!="amplification random value")
            return ReadConsumable(id,script,action,hash);
        var tokens=CraftTokens(action.Value);
        if(tokens.Length<2 || tokens.Length%2!=0 || tokens.Length>64)
            throw new InvalidDataException("Amplification book random values require pairs");
        var values=ImmutableArray.CreateBuilder<(int Value,int Weight)>(tokens.Length/2);
        for(int at=0;at<tokens.Length;at+=2)
        {
            int value=CraftInt(tokens[at],31),weight=CraftInt(tokens[at+1],100000);
            if(value<1 || weight==0)throw new InvalidDataException("Amplification book random value is unsupported");
            values.Add((value,weight));
        }
        return new(id,LocalEquipmentTicketKind.Book,0,values.MoveToImmutable(),hash);
    }
    private static LocalEquipmentTicketDefinition ReadRandomTicket(uint id,GiftResourceScript script,string hash)
    {
        // The unsealed variants have a single counted (level, weight) table.
        // A different er_seal policy needs its own binding checks.
        if(script.Section("stackable type")!="`[etc]` 1"||script.Section("er_seal")!="0"
            ||script.Section("usable job")!="`[all]`"||script.Fields.Count(f=>f.Name=="enchant random")!=1
            ||script.Fields.Count(f=>f.Name=="/enchant random")!=1
            ||script.Fields.Any(f=>f.Name is "action usable place" or "action usable server type" or "check usable itemlevel"
                or "possible equipment part" or "unused rarity" or "possible job and grow type" or "reinforcement usable item list" or "stackable action limit index"))
            throw new InvalidDataException("Unsupported random reinforcement restrictions");
        var values=CraftTokens(script.Section("er_enchant"));
        if(values.Length<3||values.Length!=1+2*CraftInt(values[0],32))
            throw new InvalidDataException("Invalid random reinforcement count");
        var levels=ImmutableArray.CreateBuilder<(int,int)>();
        for(int i=1;i<values.Length;i+=2)
        {
            int level=CraftInt(values[i],31),weight=CraftInt(values[i+1],100000);
            if(level==0||weight==0)throw new InvalidDataException("Invalid random reinforcement pair");
            levels.Add((level,weight));
        }
        var rarities=CraftTokens(script.Section("er_grade")).Select(v=>CraftInt(v,7)).ToImmutableHashSet();
        int slot=CraftInt(script.Section("er_slot"),6);
        if(rarities.IsEmpty||slot is not (0 or 1 or 2 or 3 or 6))throw new InvalidDataException("Invalid random reinforcement targets");
        return new(id,LocalEquipmentTicketKind.Reinforce,0,levels.ToImmutable(),hash)
        {
            RandomSlot=slot,RandomRarities=rarities,
            MinimumCharacterLevel=script.Section("minimum level").Length==0?1:CraftScalar(script,"minimum level",100),
            MaximumCharacterLevel=script.Section("maximum level").Length==0?100:CraftScalar(script,"maximum level",100)
        };
    }
    private static LocalEquipmentTicketDefinition? ReadConsumable(uint id,GiftResourceScript script,GiftResourceScript.Field action,string hash)
    {
        var tokens=CraftTokens(action.Value);
        int level=0,chance=100,lower=0,upper=30,bonus=0;
        LocalEquipmentTicketKind kind;
        if(action.Name=="action type")
        {
            if(tokens.Length==0)return null;
            switch(tokens[0])
            {
                case "`[portable upgrade]`":case "`[new portable upgrade]`":kind=LocalEquipmentTicketKind.PortableReinforce;break;
                case "`[portable amplify]`":case "`[new portable amplify]`":kind=LocalEquipmentTicketKind.PortableAmplify;break;
                case "`[portable genuine damage upgrade upgrede]`":kind=LocalEquipmentTicketKind.PortableForge;break;
                case "`[portable inherit]`":kind=LocalEquipmentTicketKind.PortableInherit;break;
                case "`[portable texture change]`":kind=LocalEquipmentTicketKind.PortableTextureChange;break;
                case "`[protect equipment]`":kind=LocalEquipmentTicketKind.ProtectReinforce;break;
                case "`[amplify protect equipment]`":kind=LocalEquipmentTicketKind.ProtectAmplify;break;
                default:return null;
            }
            bool protection=kind is LocalEquipmentTicketKind.ProtectReinforce or LocalEquipmentTicketKind.ProtectAmplify;
            int expected=protection || kind==LocalEquipmentTicketKind.PortableForge?1:tokens[0].StartsWith("`[new ",StringComparison.Ordinal)?4:3;
            if(script.Section("stackable type")!=(protection?"`[material]` 0":"`[town and dungeon]` 0") || tokens.Length!=expected)
                throw new InvalidDataException("Invalid equipment crafting action");
            if(expected>=3){lower=CraftInt(tokens[1],30);upper=CraftInt(tokens[2],30);}
            if(expected==4)bonus=CraftInt(tokens[3],100000);
        }
        else
        {
            kind=action.Name switch
            {
                "equipment reinforcement ticket"=>LocalEquipmentTicketKind.Reinforce,
                "equipment amplify reinforcement ticket"=>LocalEquipmentTicketKind.Amplify,
                "equipment separate reinforcement ticket"=>LocalEquipmentTicketKind.Forge,
                _=>throw new InvalidDataException("Unsupported equipment ticket")
            };
            if(script.Section("stackable type")!="`[etc]` 1" || tokens.Length!=4 || tokens[2]!="`fixed`" || tokens[3]!="-1")
                throw new InvalidDataException("Equipment ticket requires an unambiguous fixed level");
            level=CraftInt(tokens[0],kind==LocalEquipmentTicketKind.Forge?8:31);
            chance=CraftInt(tokens[1],100);
            if(level<1 || chance<1)throw new InvalidDataException("Invalid equipment ticket level or success rate");
        }
        bool Has(string name)=>script.Fields.Any(field=>field.Name==name);
        int minimum=Has("minimum level")?CraftScalar(script,"minimum level",100):1;
        int maximum=Has("maximum level")?CraftScalar(script,"maximum level",100):100;
        var range=Has("check usable itemlevel")?CraftTokens(script.Section("check usable itemlevel")):["1","100"];
        var place=CraftTokens(script.Section("action usable place"));
        if(lower>upper || minimum>maximum || range.Length!=2 || script.Section("usable job")!="`[all]`"
            || (Has("action usable place") || action.Name=="action type" && kind is not (LocalEquipmentTicketKind.ProtectReinforce or LocalEquipmentTicketKind.ProtectAmplify))
                && (!place.Contains("`[village]`") || !place.Contains("`[seria room]`"))
            || Has("action usable server type") && script.Section("action usable server type")!="`[general server]`"
            || Has("possible equipment part") || Has("unused rarity") || Has("possible job and grow type"))
            throw new InvalidDataException("Unsupported equipment consumable restrictions");
        int minEquipment=CraftInt(range[0],100),maxEquipment=CraftInt(range[1],100);
        if(minEquipment>maxEquipment)throw new InvalidDataException("Invalid equipment consumable level range");
        var lists=script.Fields.Where(f=>f.Name is "reinforcement usable item list" or "stackable action limit index").ToArray();
        var targets=lists.Length==0?ImmutableHashSet<uint>.Empty:GiftResourceScript.Integers(lists[0].Value).ToImmutableHashSet();
        if(lists.Length>1 || targets.Contains(0))throw new InvalidDataException("Invalid equipment consumable target list");
        return new(id,kind,(byte)level,[],hash)
        {
            ChancePercent=chance,MinimumEquipmentLevel=minEquipment,MaximumEquipmentLevel=maxEquipment,TargetIds=targets,
            MinimumCharacterLevel=minimum,MaximumCharacterLevel=maximum,MinimumStage=lower,MaximumStage=upper,SuccessBonus=bonus
        };
    }
}
