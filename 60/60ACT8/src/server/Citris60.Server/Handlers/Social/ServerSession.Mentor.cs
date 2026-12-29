using System.Text;

namespace Citris60.Server;

/// <summary>
/// 师徒拜师请求、应答、断绝、列表查询与会话脉搏处理器（对应 C++ handlers/mentor.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_MENTOR(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        byte[] data = frame.Body;
        bool sent;

        if (frame.ProtocolId == (ushort)ClientCommand.REQUEST_MEMBER_ENTER ||
            frame.ProtocolId == (ushort)ClientCommand.MEMBER_SECEDE)
        {
            if (data.Length < 4)
                return DispatchResult.Continue;

            uint length = BinaryHelpers.RdU32(data.AsSpan(0, 4));
            if (length == 0 || length > 29 || !SocialSessionHelpers.ValidPaddedSize(data, (int)length + 4))
                return DispatchResult.Continue;

            ReadOnlySpan<byte> nameSpan = data.AsSpan(4, (int)length);
            if (nameSpan.IndexOf((byte)0) >= 0 || !ClientText.DecodeClientText(nameSpan, out _))
                return DispatchResult.Continue;

            string rawName = Encoding.Latin1.GetString(nameSpan);
            sent = frame.ProtocolId == (ushort)ClientCommand.MEMBER_SECEDE
                ? services.Mentors.Remove(services, character.actorConnection, rawName)
                : services.Mentors.Request(services, character.actorConnection, rawName);
        }
        else if (frame.ProtocolId == (ushort)ClientCommand.REQUEST_MEMBER_ENTER_REPLY)
        {
            if (!SocialSessionHelpers.ValidPaddedSize(data, 1) || data[0] > 4)
                return DispatchResult.Continue;

            sent = services.Mentors.Reply(services, character.actorConnection, data[0]);
        }
        else
        {
            if (!SocialSessionHelpers.ValidPaddedSize(data, 0))
                return DispatchResult.Continue;

            sent = services.Mentors.ListForCharacter(
                services,
                character.actorConnection,
                character.selectedCharacter.CharacterId);
            DnfLog.Info("mentor", $"Citris member list account={accountId} character={character.selectedCharacter.CharacterId} town_initialized={(character.townEntryInitialized ? 1u : 0u)} queued={(sent ? 1u : 0u)}");
        }

        return sent && flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal bool tickMentor()
    {
        ulong now = TickMs();
        if (character.nextMentorSettle == 0)
            character.nextMentorSettle = now + 600_000UL + (ulong)Random.Shared.Next(300) * 1000UL;

        if (now >= character.nextMentorSettle)
        {
            if (!services.Mentors.Settle(services, character.selectedCharacter.CharacterId))
                return false;
            character.nextMentorSettle = now + 600_000UL + (ulong)Random.Shared.Next(300) * 1000UL;
        }

        if (character.nextMentorPulse == 0)
        {
            character.nextMentorPulse = now + 600_000UL;
            return true;
        }

        if (now < character.nextMentorPulse)
            return true;

        if (!services.Mentors.Pulse(services, character.actorConnection))
            return false;

        character.nextMentorPulse = now + 600_000UL;
        return true;
    }
}
