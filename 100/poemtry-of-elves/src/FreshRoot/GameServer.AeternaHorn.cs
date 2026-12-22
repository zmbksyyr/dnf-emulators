#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class AeternaCN
{
    internal const int Horn=490019630;
}

internal static class NativeSocialText
{
    private static readonly Encoding Codec=Encoding.GetEncoding(54936,
        EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);

    internal static bool Read(byte[] bytes,ref int at,int max,out string text)
    {
        text="";
        if(at<0 || at>bytes.Length-4) return false;
        int length=BitConverter.ToInt32(bytes,at);
        at+=4;
        if(length<0 || length>max || length>bytes.Length-at) return false;
        try { text=Codec.GetString(bytes,at,length); }
        catch(DecoderFallbackException) { return false; }
        at+=length;
        return !text.Any(char.IsControl);
    }

    internal static bool Write(BinaryWriter w,string value,int max)
    {
        if(value.Any(char.IsControl)) return false;
        byte[] bytes;
        try { bytes=Codec.GetBytes(value); }
        catch(EncoderFallbackException) { return false; }
        if(bytes.Length>max) return false;
        w.Write(bytes.Length);
        w.Write(bytes);
        return true;
    }
}

public sealed partial class GameServer
{
    private byte[]? HornSpeech(GameSession s,CharRow speaker,string text,byte kind)
    {
        var channel=ChannelOp1For(s);
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write(kind);
        w.Write(channel[7]);
        w.Write((byte)0); // Unspecified origin server: the client resolves the speaker by name.
        w.Write(channel[9]);
        w.Write((ushort)speaker.Id);
        if(!NativeSocialText.Write(w,speaker.Name,29) || !NativeSocialText.Write(w,text,511) ||
            !NativeSocialText.Write(w,"",16)) return null;
        return ms.ToArray();
    }

    private async Task ExpeditionSpeechAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        int at=7;
        if(op!=17 || !CurrentPlayer(s) || s.Selected is not {} row || !ExpeditionChannel(s) ||
            !(ExpeditionTown(s) || s.Phase=="Dungeon" && s.Expedition?.Matches(s)==true) ||
            body.Length<11 || BitConverter.ToUInt16(body,1)!=0 ||
            !NativeSocialText.Read(body,ref at,511,out var text) || at!=body.Length ||
            text.Length>=255 || text.Contains('%') || string.IsNullOrWhiteSpace(text) ||
            EpicReplay(s,op,s.EpicSequence) || s.NextHorn>Environment.TickCount64 ||
            HornSpeech(s,row,text,77) is not {} packet)return;
        int slot=BitConverter.ToInt32(body,3);
        if(_store.SpendExpeditionHorn(row,slot) is not {} saved)return;
        RememberEpic(s,op,s.EpicSequence);
        s.NextHorn=Environment.TickCount64+3000;
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,0,118,packet,"horn118");
        await SendCraftChangesAsync(stream,s,row);
        foreach(var peer in _online.Values)
            if(peer!=s && CurrentPlayer(peer) && peer.GamePort==s.GamePort &&
                peer.Phase is "Town" or "Dungeon" && !BlockedPair(s,peer))
                await SendToSessionAsync(peer,0,118,packet,"horn118-peer");
    }
}

public sealed partial class CharStore
{
    internal CharRow? SpendExpeditionHorn(CharRow row,int slot)
    {
        if(!AllowedBagPosition(row,AeternaCN.Horn,slot))return null;
        var node=PrepareBagRemoval(row,[(0u,slot,AeternaCN.Horn,1L)],out var bag);
        if(node==null || WriteReceivedItems(row,node.ToJsonString(),bag) is not {} state)return null;
        return CommitCharacterState(row,state);
    }

    internal CharRow? BlockMemo(CharRow row,byte[] body)
    {
        int at=0;
        if(!NativeSocialText.Read(body,ref at,16,out string group) || string.IsNullOrWhiteSpace(group) ||
            !NativeSocialText.Read(body,ref at,40,out string note) || at!=body.Length || note.Contains('%'))return null;
        var contacts=Contacts(row);
        var matches=contacts.Blocked.Where(c=>FindCharacter(c.Id) is {} p && GetAdventureGroup(p.AccountId)==group).ToArray();
        if(matches.Length!=1)return null;
        var target=matches[0];
        var root=System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)!;
        var block=root["menu_contacts"]!["Blocked"]![Array.IndexOf(contacts.Blocked,target)]!;
        block["Group"]=group;
        block["Note"]=note;
        return CommitCharacterState(row,root.ToJsonString());
    }
}
