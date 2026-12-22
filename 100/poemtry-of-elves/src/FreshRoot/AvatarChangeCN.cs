#nullable enable annotations
using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class AvatarChangeCN
{
    private sealed record Batch(int Grade,int Part,int Jobs,int[] Options,long[] Items);
    private static readonly Lazy<Dictionary<long,Batch>> Rules=new(() =>
    {
        using var input=new MemoryStream(Convert.FromBase64String(Tables));
        using var archive=new GZipStream(input,CompressionMode.Decompress);
        var groups=JsonSerializer.Deserialize<Batch[]>(archive)!;
        var result=new Dictionary<long,Batch>();
        foreach (var group in groups)
            foreach (long key in group.Items)result.Add(key,group);
        return result;
    });

    internal static int Tool(long ticket)=>ticket switch
    {
        2660834 or 490019056 or 490707646=>2,
        2660452 or 490016131 or 490019055 or 490707647=>3,
        490706391 or 490707648=>4,
        _=>0
    };

    internal static bool Allowed(CharRow row,long ticket,long avatar,int option,out string reason)
    {
        reason="该装扮尚无可确认的属性表，请选择其他装扮。";
        if (!Rules.Value.TryGetValue(avatar,out var group) || GiftCatalog.AvatarSlot(avatar)!=group.Part) return false;
        int kind=Tool(ticket);
        reason=kind switch
        {
            2=>"高级调整箱仅适用于普通和高级装扮。",
            3=>"稀有调整箱仅适用于稀有装扮。",
            4=>"神器调整箱仅适用于神器装扮。",
            _=>"请使用装扮属性调整箱。"
        };
        if (kind!=group.Grade && !(kind==2 && group.Grade==1)) return false;
        reason="请选择本职业装扮可用的属性。";
        return row.Job is >=0 and <16 && (group.Jobs & (1<<row.Job))!=0 &&
            group.Options.Contains(option) && AvatarOptionRules.CanWear(row,avatar,option);
    }
}

public sealed partial class CharStore
{
    internal CharRow? ChangeAvatarOption(CharRow row,int source,long ticket,int slot,long item,int choice,
        out string reason)
    {
        reason="请确认调整箱和装扮仍在所选位置。";
        if (slot is <0 or >ushort.MaxValue || !GearSlotsOpen(row,AvatarSortLockBase+slot) ||
            AvatarChangeCN.Tool(ticket)==0) return null;
        var outfits=GetAvatarInventory(row);
        var target=outfits.FirstOrDefault(i=>i.Slot==slot);
        if (target.ItemId!=item || target.Count!=1 || outfits.Count(x=>x.Slot==slot)!=1) return null;
        reason="装扮期限已过，无法调整。";
        if (Packets.AvatarExpiry(target.Period,target.PurchasedAt,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AvatarValue==uint.MaxValue) return null;
        if (!AvatarChangeCN.Allowed(row,ticket,item,choice,out reason))return null;
        reason="已是这个属性，请选择其他属性。";
        if (target.Ability==choice) return null;
        reason="调整箱或装扮已锁定，或位置已变化。";
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if (bag.Select(i=>i.Slot).Distinct().Count()!=bag.Count || !EpicSpend(root,bag,source,ticket,1) ||
            root["avatar_inventory"] is not JsonArray cells || cells.Count!=outfits.Count) return null;
        int index=outfits.FindIndex(i=>i.Slot==slot);
        if (cells[index] is not JsonArray outfit || outfit.Count<6 ||
            outfit[0]?.GetValue<int>()!=slot || outfit[1]?.GetValue<long>()!=item) return null;
        // Change only the option. Dye, expiration, slots and extra data stay
        // with this exact copy, including a second costume of the same ID.
        outfit[5]=choice;
        string state=WithInventory(root.ToJsonString(),bag);
        reason="装扮或BUFF强化登记已经变化，请重新打开窗口。";
        // The multiplayer switch is keyed by slot and template. Do not
        // rewrite its other slots or remove a binding during an option change.
        var preview=row with {StateJson=state};
        if(!ProjectSkillSwitch(row).Rows.SequenceEqual(ProjectSkillSwitch(preview).Rows) ||
            !GetInventory(preview).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot)))return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private async Task ChangeAvatarOptionAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        CharRow? saved=null;
        string error="请在普通城镇使用当前可用的装扮属性调整箱。";
        ushort slot=0;
        byte option=0;
        if (body.Length==13 && StandardEquipmentTown(s) && !EpicReplay(s,451,s.EpicSequence))
        {
            ushort source=BitConverter.ToUInt16(body,0);
            uint ticket=BitConverter.ToUInt32(body,2);
            slot=BitConverter.ToUInt16(body,6);
            uint item=BitConverter.ToUInt32(body,8);
            option=body[12];
            if (AvatarChangeCN.Tool(ticket)!=0 && PortableEquipmentReady(s,ticket,source) &&
                CurrentPlayer(s) && before==s.Selected)
                saved=_store.ChangeAvatarOption(before,source,ticket,slot,item,option,out error);
        }
        if (saved==null)
        {
            await SendAsync(stream,s,1,451,Packets.Fail(17),"avatar-ability-denied451");
            _log.Write("avatar-option refused: "+error);
            return;
        }
        RememberEpic(s,451,s.EpicSequence);
        ApplyTicketRow(s,saved);
        var costume=CharStore.GetAvatarInventory(saved).First(i=>i.Slot==slot);
        await SendAsync(stream,s,1,451,Packets.Ack((byte)slot,(byte)(slot>>8),option),"avatar-ability451");
        await SendCraftChangesAsync(stream,s,before);
        var data=Packets.UpdateAvatar14(slot,costume.ItemId,costume.Period,costume.PurchasedAt,
            costume.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),CharStore.GetAvatarBagSocket(saved,slot));
        await SendAsync(stream,s,0,14,AvatarTintRows.Bag(data,CharStore.AvatarTints(saved)),"avatar-option14");
        if (CharStore.ProjectSkillSwitch(saved).Rows.Any(r=>r.List==1 && r.Slot==slot))
            await SendSkillSwitchAsync(stream,s,"avatar-option1361");
    }
}
