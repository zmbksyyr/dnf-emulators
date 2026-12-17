using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static class UniqueAvatars
{
    public sealed record Part(string[] Jobs, int[] Options, string Name, int Season, int Effect, long Other);
    public static readonly IReadOnlyDictionary<long,Part> Parts = Load();
    private static Dictionary<long,Part> Load()
    {
        using var stream=typeof(UniqueAvatars).Assembly.GetManifestResourceStream("FreshRoot.unique-avatars.json")!;
        return JsonSerializer.Deserialize<Dictionary<long,Part>>(stream)!;
    }

    // First-series equipment [effect part set index] 1000..1013 -> [unique avatar type].
    private static readonly byte[] BeastTypes=[0,3,4,7,8,5,10,2,6,1,11,12,9,13];
    // Season 2 shares effect 1014. The PVF unique avatar type is job-specific.
    private static readonly byte[] AngelTypes=[14,17,18,21,22,19,24,16,20,14,21,15,25,26,23,27];
    private static byte BeastType(CharRow row)
    {
        int index=Equipped(row).Effect-1000;
        // Gale has its own UB record. Never substitute the first mount.
        if(index==40 && row.Job==11)return 29;
        if(index==14 && (uint)row.Job<AngelTypes.Length)return AngelTypes[row.Job];
        return (uint)index<BeastTypes.Length ? BeastTypes[index] : byte.MaxValue;
    }

    public static bool RequestBeast(GameSession session,ReadOnlySpan<byte> body)
    {
        if(session.Phase!="Town" || session.Selected is not {} row || body.Length!=20)return false;
        int action=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body[16..]);
        var type=BeastType(row);
        if(action is <1 or >3 || type==byte.MaxValue)return false;
        session.ActiveAvatarType=type;
        session.BeastCharacter=row.Id;
        session.BeastSet=Equipped(row).Effect;
        session.BeastAction=(byte)action;
        return true;
    }

    public static void FillBeast(byte[] summary,GameSession session)
    {
        // Mode 0 reads a 140-byte profile after its five-byte header.
        // Profile bytes 131/132 feed the local and remote actor's state and type.
        byte type=session.Selected is {} row ? BeastType(row) : byte.MaxValue;
        if(type==byte.MaxValue || session.Selected?.Id!=session.BeastCharacter || session.ActiveAvatarType!=type ||
           session.BeastSet!=Equipped(session.Selected).Effect)
            session.BeastAction=0;
        summary[136]=type==byte.MaxValue ? (byte)0 : session.BeastAction==0 ? (byte)1 : session.BeastAction;
        summary[137]=type;
    }

    public static (int Pieces,int Effect) Equipped(CharRow row)
    {
        var parts=CharStore.GetWornAvatars(row).Where(a=>a.Slot is >=0 and <8 &&
            Parts.ContainsKey(a.ItemId) && GiftCatalog.AvatarSlot(a.ItemId)==a.Slot &&
            AvatarOptionRules.CanWear(row,a.ItemId,a.Ability)).DistinctBy(a=>a.Slot).ToArray();
        int effect=parts.Length==8 && parts.All(a=>Parts[a.ItemId].Effect==Parts[parts[0].ItemId].Effect)
            ? Parts[parts[0].ItemId].Effect : 0;
        // Female swordman's first clone set keeps its clone category and gets Gale only as a complete set.
        if (row.Job == 11 && parts.Length == 8 && parts.All(a => a.ItemId is
            412550192 or 412560118 or 412570084 or 412500151 or 412510125 or 412540126 or 412520110 or 412530102))
            effect = 1040;
        return (parts.Length,effect);
    }
}

public sealed partial class CharStore
{
    // One ticket converts one unequipped item. Check the original ID to reject a repeated request.
    public CharRow? ExchangeUniqueAvatar(CharRow row,int slot,long source)
    {
        if (!UniqueAvatars.Parts.TryGetValue(source,out var part) || part.Other==0) return null;
        var bag=GetAvatarInventory(row);
        int index=bag.FindIndex(a=>a.Slot==slot && a.ItemId==source && a.Count==1 && a.Period==3);
        if (index<0) return null;
        var a=bag[index];
        if (!AvatarOptionRules.CanWear(row,part.Other,a.Ability)) return null;
        var inv=GetInventory(row);
        int at=inv.FindIndex(i=>i.ItemId==490710395 && i.Count>0);
        if (at<0) return null;
        var ticket=inv[at];
        if (ticket.Count==1) inv.RemoveAt(at);
        else inv[at]=(ticket.Slot,ticket.ItemId,ticket.Count-1);
        bag[index]=(a.Slot,part.Other,a.Period,a.PurchasedAt,a.Count,a.Ability);
        return CommitCharacterState(row,WithAvatarInventory(WithInventory(row.StateJson,inv),bag));
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task HandleBeastAsync(System.IO.Stream stream,GameSession s,byte[] body)
    {
        if(!CurrentPlayer(s)||!UniqueAvatars.RequestBeast(s,body))
        {
            _log.Write($"DIAG avatar1786 denied phase={s.Phase} effect={ (s.Selected==null ? 0 : UniqueAvatars.Equipped(s.Selected).Effect) } action={(body.Length==20 ? BitConverter.ToInt32(body,16) : -1)}");
            await SendAsync(stream,s,1,1786,Packets.Fail(19),"beast-rejected1786");
            return;
        }
        var summary=UserInfo637For(s,2);
        await SendAsync(stream,s,1,1786,new byte[]{1},"beast-ack1786");
        await SendAsync(stream,s,0,2,summary,"beast-summary2");
        _log.Write($"DIAG beast1786 char={s.Selected.Id} action={summary[136]} type={summary[137]}");
        foreach(var peer in _online.Values.Distinct().Where(p=>SharesTown(s,p)))
            await SendToSessionAsync(peer,0,2,UserInfo637For(s,2,peer:true),"peer-beast-summary2");
    }
}
