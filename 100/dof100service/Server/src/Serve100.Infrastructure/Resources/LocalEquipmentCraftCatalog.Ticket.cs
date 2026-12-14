using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    // Ticket use is an ordinary item action, not an NPC quote. The resource
    // field determines the guaranteed effect; the client packet only names the
    // target equipment and the ticket slot.
    private void PrepareTickets(uint[] ids)
    {
        PrepareAmplifyBooks();
        var next=_tickets.ToBuilder();
        // Every registered amplification book is preparsed so a purchase, mail or
        // GM grant can be used without another catalog write.
        foreach(uint id in ids.Concat(_amplifyBooks.Keys))
        {
            if(next.ContainsKey(id) || _resources.TryResolve("stackable",id) is not {} path)continue;
            try
            {
                string text=_resources.Text(path);
                var ticket=ParseTicket(id,path,text);
                ticket=ticket is null?RegisteredBook(id,path,text):ticket.Kind==LocalEquipmentTicketKind.Book?AttachRegistration(ticket):ticket;
                if(ticket is not null)next[id]=ticket;
            }
            catch(InvalidDataException){/* A malformed ticket cannot authorize item use. */}
        }
        _tickets=next.ToImmutable();
    }
    private LocalEquipmentTicketDefinition? ParseTicket(uint id,string path,string text)
    {
        string reinforce=CommerceResourceTexts.Section(text,"equipment reinforcement ticket").Trim();
        string amplify=CommerceResourceTexts.Section(text,"equipment amplify reinforcement ticket").Trim();
        string random=CommerceResourceTexts.Section(text,"amplification random value").Trim();
        int present=(reinforce.Length>0?1:0)+(amplify.Length>0?1:0)+(random.Length>0?1:0);
        if(present==0)return null;
        if(present!=1)throw new InvalidDataException("Stackable item mixes equipment ticket resources");
        if(reinforce.Length>0)return Fixed(id,path,reinforce,LocalEquipmentTicketKind.Reinforce);
        if(amplify.Length>0)return Fixed(id,path,amplify,LocalEquipmentTicketKind.Amplify);
        var tokens=CraftTokens(random);
        if(tokens.Length<2 || tokens.Length%2!=0 || tokens.Length>64)
            throw new InvalidDataException("Amplification book random values require pairs");
        var values=ImmutableArray.CreateBuilder<(int Value,int Weight)>(tokens.Length/2);
        for(int at=0;at<tokens.Length;at+=2)
        {
            int value=CraftInt(tokens[at],31),weight=CraftInt(tokens[at+1],100000);
            if(value<1 || weight==0)throw new InvalidDataException("Amplification book random value is unsupported");
            values.Add((value,weight));
        }
        return new(id,LocalEquipmentTicketKind.Book,0,values.MoveToImmutable(),_resources.Hash(path));
    }
    private LocalEquipmentTicketDefinition Fixed(uint id,string path,string body,LocalEquipmentTicketKind kind)
    {
        var tokens=CraftTokens(body);
        if(tokens.Length is <3 or >4 || tokens[2]!="`fixed`")
            throw new InvalidDataException("Equipment ticket requires a fixed level");
        int level=CraftInt(tokens[0],31),chance=CraftInt(tokens[1],100);
        if(level<1 || chance<1)throw new InvalidDataException("Equipment ticket level or success rate is unsupported");
        return new(id,kind,checked((byte)level),ImmutableArray<(int Value,int Weight)>.Empty,_resources.Hash(path))
            {ChancePercent=chance};
    }
}
