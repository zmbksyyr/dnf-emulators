using System.Collections.Immutable;
using System.Text;

namespace Serve100.Game;

public enum LocalSpecialItemKind { Avatar,Pet,PetArtifact }
// WornSlot always belongs to the pinned100 native actor space, including aura-skin11 and creature26.
public sealed record LocalSpecialTemplate(uint TemplateId,LocalSpecialItemKind Kind,ushort WornSlot,
    ushort MaximumDurability,byte MinimumLevel,ushort UsableJobs,string ResourceHash)
{
    // Frozen PVF creation model; existing instances retain their complete detail independently.
    public byte InitialAvatarSocketCount {get;init;}
    public ushort InitialAvatarSocketType {get;init;}
}
public sealed record LocalAvatarDetail(Guid DetailId,ImmutableArray<byte> Sockets,ImmutableArray<byte> Colors,uint Option);
public sealed record LocalPetDetail(Guid DetailId,uint NativeSerial,string Name,byte Level,uint Exp,byte Satiety,
    long SatietyMicros,byte ModeFlag,byte Evolution,byte EvolutionProgress,byte TailFlag);
public sealed record LocalPetArtifactDetail(Guid DetailId,byte Color);
public sealed record LocalSpecialAsset(Guid InstanceId,LocalSpecialTemplate Template,byte Location,ushort Slot,
    LocalItemAttributes Attributes,ImmutableArray<byte> Core153,LocalAvatarDetail? Avatar=null,LocalPetDetail? Pet=null,
    LocalPetArtifactDetail? Artifact=null);
public sealed record LocalSpecialAssetGrant(LocalSpecialTemplate Template,LocalItemAttributes Attributes,
    ImmutableArray<byte> Core153,LocalAvatarDetail? Avatar=null,LocalPetDetail? Pet=null,LocalPetArtifactDetail? Artifact=null);
public sealed record LocalSpecialAssetsState(ImmutableArray<LocalSpecialAsset> Items,bool TownDisplay=false)
{ public static LocalSpecialAssetsState Empty {get;}=new([]); }
public sealed partial record LocalGameplayProfile
{
    public LocalSpecialAssetsState SpecialAssets {get;init;}=LocalSpecialAssetsState.Empty;
    // Called by the one actual prepared transaction. The native32 serial has its own durable allocator.
    public LocalGameplayProfile MaterializeSpecialAssets(Func<Guid> allocateIdentity,Func<uint> allocatePetSerial)
        =>this with {SpecialAssets=SpecialAssets with {Items=SpecialAssets.Items.Select(row=>row.InstanceId!=Guid.Empty?row:row with
        {InstanceId=allocateIdentity(),Avatar=row.Avatar is {} a?a with {DetailId=allocateIdentity()}:null,
            Pet=row.Pet is {} p?p with {DetailId=allocateIdentity(),NativeSerial=allocatePetSerial()}:null,
            Artifact=row.Artifact is {} r?r with {DetailId=allocateIdentity()}:null}).ToImmutableArray()}};
}

public static class LocalSpecialAssetsRules
{
    public static (byte List,ushort First,ushort Last) Bag(LocalSpecialItemKind kind)=>kind switch
    {LocalSpecialItemKind.Avatar=>(1,0,209),LocalSpecialItemKind.Pet=>(7,100,139),LocalSpecialItemKind.PetArtifact=>(7,140,188),
        _=>throw new InvalidDataException("Unknown special asset kind")};
    public static Guid DetailIdentity(LocalSpecialAsset row)=>row.Avatar?.DetailId??row.Pet?.DetailId??row.Artifact?.DetailId??Guid.Empty;
    public static bool ValidTemplate(LocalSpecialTemplate t)=>t.TemplateId is >0 and <uint.MaxValue && t.MinimumLevel>0 && t.UsableJobs>0
        && (t.InitialAvatarSocketCount==0 && t.InitialAvatarSocketType==0
            || t.Kind==LocalSpecialItemKind.Avatar && t.InitialAvatarSocketCount is >=1 and <=5
                && t.InitialAvatarSocketType is 1 or 2 or 4 or 8 or 16 or 0xFFEF)
        && t.ResourceHash is {Length:64} && t.ResourceHash.All(Uri.IsHexDigit) && t.Kind switch
        {LocalSpecialItemKind.Avatar=>t.WornSlot<=11 && t.MaximumDurability>0,LocalSpecialItemKind.Pet=>t.WornSlot==26 && t.MaximumDurability==0,
            LocalSpecialItemKind.PetArtifact=>t.WornSlot is >=27 and <=29 && t.MaximumDurability>0,_=>false};
    public static void Validate(LocalSpecialAssetsState state,bool pending=false)
    {
        if(state.Items.IsDefault || state.Items.Length>315 || state.Items.Select(r=>(r.Location,r.Slot)).Distinct().Count()!=state.Items.Length)
            throw new InvalidDataException("Special asset containers or slots are invalid");
        var identities=new HashSet<Guid>();var serials=new HashSet<uint>();
        foreach(var row in state.Items)
        {
            var bag=Bag(row.Template.Kind);bool creating=pending && row.InstanceId==Guid.Empty;
            if(!ValidTemplate(row.Template) || (!creating && (!identities.Add(row.InstanceId) || row.InstanceId==Guid.Empty))
                || row.Core153.IsDefault || row.Core153.Length!=153
                || (row.Template.Kind==LocalSpecialItemKind.Avatar?row.Attributes.Durability>254:row.Attributes.Durability>row.Template.MaximumDurability)
                || row.Template.Kind!=LocalSpecialItemKind.Pet && (row.Core153[0x27]>2 || row.Core153[0x3c]>2 || row.Core153[0x47]>3)
                || row.Template.Kind!=LocalSpecialItemKind.Pet && row.Attributes.QualitySeed is 0 or >=999999999
                || !(row.Location==bag.List && row.Slot>=bag.First && row.Slot<=bag.Last || row.Location==3 && row.Slot==row.Template.WornSlot)
                || (row.Avatar is not null?1:0)+(row.Pet is not null?1:0)+(row.Artifact is not null?1:0)!=1)
                throw new InvalidDataException("Special asset complete core, instance or position is invalid");
            Guid detail=DetailIdentity(row);if(creating?detail!=Guid.Empty:detail==Guid.Empty || !identities.Add(detail))
                throw new InvalidDataException("Special detail identity is absent, duplicated or mismatched");
            switch(row.Template.Kind)
            {
                case LocalSpecialItemKind.Avatar:
                    if(row.Avatar is not {} a || a.Sockets.IsDefault || a.Sockets.Length>30 || a.Colors.IsDefault || a.Colors.Length>4)
                        throw new InvalidDataException("Avatar requires bounded socket and color details");break;
                case LocalSpecialItemKind.Pet:
                    if(row.Pet is not {} p || (creating?p.NativeSerial!=0:p.NativeSerial==0 || !serials.Add(p.NativeSerial))
                        || p.Level is <1 or >100 || p.Satiety>100 || p.SatietyMicros<0 || p.ModeFlag>1 || p.TailFlag>1)
                        throw new InvalidDataException("Pet complete state or serial is invalid");
                    Text(p.Name);break;
                case LocalSpecialItemKind.PetArtifact:
                    if(row.Artifact is not {} artifact || artifact.Color!=row.Template.WornSlot)
                        throw new InvalidDataException("Pet artifact detail color does not match its native endpoint");break;
            }
        }
    }
    private static void Text(string name)
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);if(name is null || Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(name)>29)
            throw new InvalidDataException("Pet name exceeds pinned100 native capacity");}
    public static bool Same(LocalSpecialAsset a,LocalSpecialAsset b)=>a.InstanceId==b.InstanceId && a.Template==b.Template
        && a.Location==b.Location && a.Slot==b.Slot && a.Attributes==b.Attributes && LocalItemRules.Bytes(a.Core153,b.Core153)
        && (a.Avatar is null && b.Avatar is null || a.Avatar is {} x && b.Avatar is {} y && x.DetailId==y.DetailId && x.Option==y.Option
            && LocalItemRules.Bytes(x.Sockets,y.Sockets) && LocalItemRules.Bytes(x.Colors,y.Colors)) && a.Pet==b.Pet && a.Artifact==b.Artifact;
    public static bool SameState(LocalSpecialAssetsState a,LocalSpecialAssetsState b)=>a.TownDisplay==b.TownDisplay && a.Items.Length==b.Items.Length
        && a.Items.All(x=>b.Items.Any(y=>Same(x,y)));
    // Ordinary creation is the source mailbox baseline: no unknown detail, expiry, mutation or borrowed look.
    private static bool NewBaseline(LocalSpecialAsset row)=>row.Location==Bag(row.Template.Kind).List
        && !row.Attributes.Locked && row.Attributes.ExpiresAt is null && row.Attributes.Reinforcement==0 && row.Attributes.Forge==0
        && row.Attributes.AmplificationType==0 && row.Attributes.AmplificationValue==0 && row.Attributes.Enchantment==0 && row.Attributes.Binding==0
        && row.Core153.Where((_,i)=>i is not (>=0 and <=9) and not (11 or 12)).All(b=>b==0)
        && (row.Avatar is null || LocalItemRules.Bytes(row.Avatar.Sockets,InitialAvatarSockets(row.Template)) && row.Avatar.Colors.IsEmpty && row.Avatar.Option==0)
        && (row.Pet is null || row.Pet is {NativeSerial:0,Level:1,Exp:0,Satiety:100,SatietyMicros:0,ModeFlag:0,Evolution:0,EvolutionProgress:0,TailFlag:0});
    public static void ValidateSpecialTransition(LocalGameplayProfile before,LocalGameplayProfile next)
    {
        Validate(before.SpecialAssets);Validate(next.SpecialAssets,true);
        if(before.SpecialAssets.TownDisplay!=next.SpecialAssets.TownDisplay)throw new InvalidDataException("Pet display mutation is outside ordinary move/grant scope");
        foreach(var row in before.SpecialAssets.Items)
        {
            var actual=next.SpecialAssets.Items.SingleOrDefault(x=>x.InstanceId==row.InstanceId);
            if(actual is null || !Same(row with {Location=actual.Location,Slot=actual.Slot},actual))
                throw new InvalidDataException("Special move must preserve complete instance, core and detail identity");
        }
        foreach(var row in next.SpecialAssets.Items.Where(x=>before.SpecialAssets.Items.All(b=>b.InstanceId!=x.InstanceId)))
            if(row.InstanceId!=Guid.Empty || !NewBaseline(row))throw new InvalidDataException("Special creation must use complete pending ordinary details");
    }
    public static ImmutableArray<byte> InitialAvatarSockets(LocalSpecialTemplate template)
    {
        if(!ValidTemplate(template))throw new InvalidDataException("Avatar socket creation model is invalid");
        if(template.InitialAvatarSocketCount==0)return [];
        var data=new byte[30];
        for(int i=0;i<template.InitialAvatarSocketCount;i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i*6),template.InitialAvatarSocketType);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(i*6+2),-1);
        }
        return data.ToImmutableArray();
    }
    public static bool MatchesSpecialMaterialization(LocalGameplayProfile planned,LocalGameplayProfile actual)
    {
        try{Validate(actual.SpecialAssets);}catch(InvalidDataException){return false;}
        if(planned.SpecialAssets.TownDisplay!=actual.SpecialAssets.TownDisplay || planned.SpecialAssets.Items.Length!=actual.SpecialAssets.Items.Length)return false;
        foreach(var row in planned.SpecialAssets.Items)
        {
            var real=actual.SpecialAssets.Items.SingleOrDefault(x=>x.Location==row.Location && x.Slot==row.Slot);if(real is null)return false;
            if(row.InstanceId!=Guid.Empty){if(!Same(row,real))return false;continue;}
            var normalized=real with {InstanceId=Guid.Empty,Avatar=real.Avatar is {} a?a with {DetailId=Guid.Empty}:null,
                Pet=real.Pet is {} p?p with {DetailId=Guid.Empty,NativeSerial=0}:null,Artifact=real.Artifact is {} r?r with {DetailId=Guid.Empty}:null};
            if(!Same(row,normalized))return false;
        }
        return true;
    }
    public static LocalGameplayProfile PlanGrant(LocalGameplayProfile before,ImmutableArray<LocalSpecialAssetGrant> grants)
    {
        if(grants.IsDefault || grants.Length is <1 or >255)throw new InvalidDataException("Special grant batch is invalid");
        var rows=before.SpecialAssets.Items.ToList();foreach(var grant in grants)
        {
            var bag=Bag(grant.Template.Kind);int slot=Enumerable.Range(bag.First,bag.Last-bag.First+1).FirstOrDefault(n=>rows.All(x=>x.Location!=bag.List || x.Slot!=n),-1);
            if(slot<0)throw new InvalidDataException("Special destination category is full");
            rows.Add(new(Guid.Empty,grant.Template,bag.List,(ushort)slot,grant.Attributes,grant.Core153,grant.Avatar,grant.Pet,grant.Artifact));
        }
        var next=before with {SpecialAssets=before.SpecialAssets with {Items=rows.ToImmutableArray()}};ValidateSpecialTransition(before,next);return next;
    }
}
