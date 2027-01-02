using Serve100.Protocol;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>Connection identity shared by CHANNELINFO and all local actor modes.</summary>
public static class LocalActorProjection
{
    public static byte Channel(RouteContext context)
    {
        // CHANNELINFO carries the byte-sized channel identity for every
        // published catalog row, not only the previously hand-picked subset.
        if(context.ChannelId is <=0 or >byte.MaxValue)
            throw new ProtocolException("No native local actor identity for channel");
        return checked((byte)context.ChannelId);
    }
    private static LocalCharacterView Bind(RouteContext context,LocalCharacterView character)
        =>character with {ServerGroup=Serve100.Protocol.LocalChannelInformationPackets.ServerGroup,Channel=context.NativeChannelInformation?Channel(context):(byte)0};
    public static byte[] Mode0(RouteContext context,LocalCharacterView character)
    {
        if(context.Guilds is {} guilds)character=guilds.WithMembership(character);
        // 和 N105 一致，只在模板摘要和实例都匹配时省略默认名，保留角色自定义的名字。
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled && character.Pet is {} pet && context.PetNames is {} names
            && context.Session.Snapshot.Get<Serve100.Game.LocalAccountSnapshot>()?.Selected is {} selected && selected.Id==character.Id
            && selected.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3 && x.Slot==26) is {} row
            && row.Pet?.NativeSerial==pet.NativeSerial && row.Template.TemplateId==pet.TemplateId
            && names.DefaultName(pet.TemplateId,row.Template.ResourceHash)==pet.Name)
            character=character with {Pet=pet with {Name=""}};
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} owner&&owner.Selected?.Id==character.Id)
        {
            var now=DateTimeOffset.UtcNow;
            character=character with {AdventureLevel=LocalAdventureModule.Level(context.Session),
                AdventureName=LocalAdventureModule.SceneName(context.Session),
                DisplayFlags=LocalGameOptionPackets.DisplayFlags(owner.GameOptions.AsSpan()),
                Privilege=owner.Premium.Privilege.Active(now),
                BlackDiamond=owner.Premium.BlackDiamondExpiresAt>now.ToUnixTimeSeconds()};
        }
        return LocalEntryPackets.Mode0(Bind(context,LocalUniqueAvatarActionModule.Decorate(context,LocalDisguiseModule.Decorate(context,LocalMoodModule.Decorate(context,character)))),context.NativeTownProfile140);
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
    public static byte[] Mode1(RouteContext context,LocalCharacterView character,bool full=false,bool duelLoading=false)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} current&&current.Id==character.Id)
            character=character with {Proficiency=Proficiency(context,current),AdventureLevel=LocalAdventureModule.Level(context.Session)};
        // FreshRoot DuelBurstAsync uses SelectedUserInfo549For with zero equipment.
        // Native Mode1 serializes all supplied rows even when full is false.
        character=duelLoading?character with {Weapon=null,Worn=[],Pet=null,PetSkin=null,NameTag=null,CloneTitle=0,
            Talismans=[],SocketedRunes=[],Jades=[]}:LocalWeiyangModule.Decorate(context,LocalTalismanModule.Decorate(context,character));
        if(!duelLoading)character=LocalElfJewelProjection.Combat(context,character);
        return LocalEntryPackets.Mode1(Bind(context,character),full);
    }
    // 背包和称号簿穿脱共用城镇外观路径。先发实物摘要，再发包含替换动画的装备详情。
    internal static async ValueTask TitleAsync(RouteContext context,LocalCharacter hero,ushort sequence,LocalPartyWorld? world,
        bool worn,CancellationToken token)
    {
        bool native=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        if(!worn&&!native)return;
        var view=LocalEntryModule.View(hero);
        var profile=worn?Mode0(context,view):null;
        var binding=Mode1(context,view,true);
        if(profile!=null)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,sequence,profile),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,sequence,binding),token);
        if(world!=null&&native)await world.TitleChangedAsync(context.Session,view,binding,token,profile);
    }
    public static byte[] Mode3(RouteContext context,LocalCharacterView character)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} current&&current.Id==character.Id)
            character=character with {AdventureLevel=LocalAdventureModule.Level(context.Session)};
        return LocalEntryPackets.Mode3(Bind(context,LocalWeiyangModule.Decorate(context,LocalTalismanModule.Decorate(context,character))));
    }
    public static byte[] ActorDisplayRemove(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayRemove(Bind(context,character),nativePartyNotices);
    public static byte[] ActorDisplayAdd(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayAdd(Bind(context,character),nativePartyNotices);
}
