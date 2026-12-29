using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

// 优享礼遇装备租赁（C1769/S1769）。租赁包由本版 etc/chn_privilegeservice.etc 动态解析：
// [group] 名称对应职业、[select type] 序号对应 index，[default package]/[buff package] 各 12×(item,upgrade,forge,card)。
public readonly record struct LocalPrivilegeRentalPiece(uint Item,int Upgrade,byte Forge,uint Card);

public interface ILocalPrivilegeRentalCatalog
{
    int GroupCount {get;}
    int SelectTypeCount {get;}
    int PackageCount {get;}
    ImmutableArray<LocalPrivilegeRentalPiece> Find(int job,int index,bool buff);
}

public sealed record LocalPrivilegeRentRequest(byte Job,byte Index,bool Buff,bool Auto);

public static class LocalPrivilegeLeaseRules
{
    public const byte MainKind=9,BuffKind=10;
    public const string ExpiryReceiptPrefix="privilege:lease-expiry:";
    public static byte Kind(bool buff)=>buff?BuffKind:MainKind;
    public static bool IsLeaseKind(int kind)=>kind is MainKind or BuffKind;

    public static bool IsLease(LocalItemAsset row)
        =>row.Template.Kind!=LocalItemKind.Stackable&&IsLeaseKind(row.Attributes.PrivilegeLease);
    // 只有服务端标记过的租件才会被回收；三条限制同时成立才当作租件，避免误删玩家自有装备。
    public static bool Marked(LocalItemAsset row)=>row.Attributes is {DisjointRestricted:true,EpicExchangeInstance:true,BanTransportStone:true};
    public static bool ExpiredLease(LocalItemAsset row,long now)
        =>IsLease(row)&&Marked(row)&&row.Attributes.ExpiresAt is {} end&&end<=now;

    public static long End(LocalPrivilegeState state,DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        if(reset<=local)reset=reset.AddDays(1);
        return Math.Min(reset.ToUnixTimeSeconds(),state.ExpiresAt);
    }

    // 参照台湾 PlanPrivilegeLease：12 件都在装备栏内、彼此不争同一穿戴槽，
    // 其余状态（锁定、扩充、附魔层数、神话/融合等）保持普通新装备的约束。
    public static LocalAssetGrant Grant(LocalItemTemplate template,LocalPrivilegeRentalPiece piece,byte kind,long end,DateTimeOffset now,uint? qualitySeed=null)
    {
        if(template.Kind==LocalItemKind.Stackable||template.TemplateId!=piece.Item||!IsLeaseKind(kind)
            ||piece.Upgrade is <0 or >31||piece.Forge>8||end<=now.ToUnixTimeSeconds()||end>int.MaxValue)
            throw new InvalidDataException("Privilege rental package piece is outside the native equipment range");
        var grant=LocalGiftBoxRules.Grant(template,1,now,qualitySeed);
        var attributes=grant.Attributes with
        {
            Reinforcement=checked((byte)piece.Upgrade),Forge=piece.Forge,Enchantment=piece.Card,EnchantUpgradeCount=0,
            DisjointRestricted=true,EpicExchangeInstance=true,BanTransportStone=true,ExpiresAt=end,PrivilegeLease=kind
        };
        var raw=grant.Raw119.ToArray();
        raw[10]=checked((byte)piece.Upgrade);raw[0x57]=piece.Forge;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),piece.Card);raw[18]=0;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)end));
        return grant with {Attributes=attributes,Raw119=raw.ToImmutableArray()};
    }

    // 新发放的租件必须能从自己的 Attribute 与 Raw119 互相核对，不能借租赁标记夹带其它附加数据。
    public static bool NewLease(LocalItemAsset row)
    {
        if(row.Template.Kind==LocalItemKind.Stackable||!IsLeaseKind(row.Attributes.PrivilegeLease)||!Marked(row))return false;
        var a=row.Attributes;
        if(a.ExpiresAt is not (>0 and <=int.MaxValue))return false;
        if(row.Template.ResourceExpiration is {} expiry&&a.ExpiresAt>expiry)return false;
        if(a.Locked||a.NativeLockOverlay||a.NativeSortLocked||a.InitialAmplification||a.AmplificationType!=0||a.AmplificationValue!=0
            ||a.MagicSeal is not null||a.Mythology is not null||a.ChangeAbility!=0||a.PendingChangeAbility!=0
            ||a.Amalgamation!=0||a.FusionGrades!=0||a.FusionSource is not null||a.EnchantUpgradeCount!=0
            ||a.InheritedTransportRestriction||a.Reinforce11!=0||a.Reinforce12!=0)return false;
        if(a.Reinforcement>31||a.Forge>8||row.Raw119.IsDefault||row.Raw119.Length!=119)return false;
        if(!row.Detail.IsDefault&&!row.Detail.IsEmpty)return false;
        if(row.Raw119[10]!=a.Reinforcement||row.Raw119[0x57]!=a.Forge||row.Raw119[13]!=a.Binding
            ||row.Raw119[18]!=a.EnchantUpgradeCount
            ||BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4))!=a.Enchantment
            ||BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))!=a.ExpiresAt)return false;
        for(int i=0;i<row.Raw119.Length;i++)
        {
            if(i<=18||i is >=56 and <=59||i==0x57)continue;
            if(row.Raw119[i]!=0)return false;
        }
        return true;
    }

    // 从发放后的快照按租赁包顺序取回 12 个背包槽位（0-based），供 S1769 逐件回填。
    public static ImmutableArray<ushort> Slots(LocalAssetsSnapshot before,LocalAssetsSnapshot after,
        ImmutableArray<LocalPrivilegeRentalPiece> pieces,byte kind)
    {
        if(pieces.IsDefaultOrEmpty)throw new InvalidDataException("Privilege rental package is empty");
        var owned=LocalItemRules.All(before).Select(row=>row.InstanceId).ToHashSet();
        var fresh=LocalItemRules.All(after).Where(row=>row.Location==0&&row.Attributes.PrivilegeLease==kind
            &&!owned.Contains(row.InstanceId)).ToArray();
        if(fresh.Length!=pieces.Length)throw new InvalidDataException("Privilege rental grant count differs from its package");
        var used=new bool[fresh.Length];var slots=ImmutableArray.CreateBuilder<ushort>(pieces.Length);
        foreach(var piece in pieces)
        {
            int at=-1;
            for(int i=0;i<fresh.Length;i++)
                if(!used[i]&&fresh[i].Template.TemplateId==piece.Item&&fresh[i].Attributes.Reinforcement==piece.Upgrade
                    &&fresh[i].Attributes.Forge==piece.Forge&&fresh[i].Attributes.Enchantment==piece.Card){at=i;break;}
            if(at<0)throw new InvalidDataException("Privilege rental grant does not match its package order");
            used[at]=true;slots.Add(fresh[at].Slot);
        }
        return slots.MoveToImmutable();
    }
}
