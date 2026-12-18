using Serve100.Protocol;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>Connection identity shared by CHANNELINFO and all local actor modes.</summary>
public static class LocalActorProjection
{
    public static byte Channel(RouteContext context)
    {
        if(context.ChannelId is not (LocalChannelCatalog.TownId or LocalChannelCatalog.FreeDuelId
            or LocalChannelCatalog.RankedDuelId or LocalChannelCatalog.OculusId or LocalChannelCatalog.SirocoId or LocalChannelCatalog.OzmaId
            or LocalChannelCatalog.SirocoGuideId or LocalChannelCatalog.OzmaGroupId or LocalChannelCatalog.WeiyangId
            or LocalChannelCatalog.CapitalId or LocalChannelCatalog.CentralParkId or LocalChannelCatalog.HarlemId))
            throw new ProtocolException("No native local actor identity for channel");
        return checked((byte)context.ChannelId);
    }
    private static LocalCharacterView Bind(RouteContext context,LocalCharacterView character)
        =>character with {ServerGroup=Serve100.Protocol.LocalChannelInformationPackets.ServerGroup,Channel=context.NativeChannelInformation?Channel(context):(byte)0};
    public static byte[] Mode0(RouteContext context,LocalCharacterView character)
    {
        // 和 N105 一致，只在模板摘要和实例都匹配时省略默认名，保留角色自定义的名字。
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled && character.Pet is {} pet && context.PetNames is {} names
            && context.Session.Snapshot.Get<Serve100.Game.LocalAccountSnapshot>()?.Selected is {} selected && selected.Id==character.Id
            && selected.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3 && x.Slot==26) is {} row
            && row.Pet?.NativeSerial==pet.NativeSerial && row.Template.TemplateId==pet.TemplateId
            && names.DefaultName(pet.TemplateId,row.Template.ResourceHash)==pet.Name)
            character=character with {Pet=pet with {Name=""}};
        return LocalEntryPackets.Mode0(Bind(context,LocalUniqueAvatarActionModule.Decorate(context,LocalDisguiseModule.Decorate(context,character))),context.NativeTownProfile140);
    }
    private static LocalProficiencyView Proficiency(RouteContext context,LocalCharacter character)
    {
        if(!Serve100.Protocol.Native.NativeGameCodec.Enabled||character.Level!=LocalProgressionRules.MaximumLevel
            ||context.Proficiency is not {} table)return default;
        var value=table.Project(character.ExperienceBalance.Proficiency);
        return new(value.Level,value.Experience);
    }
    public static byte[] Experience(RouteContext context,LocalCharacter character)
    {
        var state=character.Gameplay.Progression;
        return LocalDungeonPackets.Loaded(character.Level,character.ExperienceBalance.Character,state.Sp,state.Tp,Proficiency(context,character));
    }
    public static byte[] Mode1(RouteContext context,LocalCharacterView character,bool full=false)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} current&&current.Id==character.Id)
            character=character with {Proficiency=Proficiency(context,current)};
        return LocalEntryPackets.Mode1(Bind(context,character),full);
    }
    public static byte[] Mode3(RouteContext context,LocalCharacterView character)
        =>LocalEntryPackets.Mode3(Bind(context,character));
    public static byte[] ActorDisplayRemove(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayRemove(Bind(context,character),nativePartyNotices);
    public static byte[] ActorDisplayAdd(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayAdd(Bind(context,character),nativePartyNotices);
}
