using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Connection identity shared by CHANNELINFO and all local actor modes.</summary>
public static class LocalActorProjection
{
    public static byte Channel(RouteContext context)
    {
        if(context.ChannelId is not (LocalChannelCatalog.TownId or LocalChannelCatalog.FreeDuelId
            or LocalChannelCatalog.RankedDuelId or LocalChannelCatalog.OculusId or LocalChannelCatalog.PreyId or LocalChannelCatalog.SirocoId))
            throw new ProtocolException("No native local actor identity for channel");
        return checked((byte)context.ChannelId);
    }
    private static LocalCharacterView Bind(RouteContext context,LocalCharacterView character)
        =>character with {ServerGroup=Serve100.Protocol.LocalChannelInformationPackets.ServerGroup,Channel=context.NativeChannelInformation?Channel(context):(byte)0};
    public static byte[] Mode0(RouteContext context,LocalCharacterView character)
        =>LocalEntryPackets.Mode0(Bind(context,LocalUniqueAvatarActionModule.Decorate(context,LocalDisguiseModule.Decorate(context,character))),context.NativeTownProfile140);
    public static byte[] Mode1(RouteContext context,LocalCharacterView character,bool full=false)
        =>LocalEntryPackets.Mode1(Bind(context,character),full);
    public static byte[] Mode3(RouteContext context,LocalCharacterView character)
        =>LocalEntryPackets.Mode3(Bind(context,character));
    public static byte[] ActorDisplayRemove(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayRemove(Bind(context,character),nativePartyNotices);
    public static byte[] ActorDisplayAdd(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayAdd(Bind(context,character),nativePartyNotices);
}
