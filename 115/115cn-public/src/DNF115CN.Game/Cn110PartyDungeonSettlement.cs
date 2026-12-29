using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110PartyDungeonSettlement
{
	internal static void CheckAdmission(GameConnectionState leader, IReadOnlyList<Cn115PartyDirectory.Member> roster)
	{
		if (!roster.Any((Cn115PartyDirectory.Member m) => m.Connection == leader))
		{
			throw new InvalidDataException("Admission leader is absent from roster");
		}
		foreach (Cn115PartyDirectory.Member item in roster)
		{
			GameConnectionState connection = item.Connection;
			if (connection != null)
			{
				LogicalSession.IdentityStamp? identity = item.Identity;
				if (identity.HasValue)
				{
					LogicalSession.IdentityStamp valueOrDefault = identity.GetValueOrDefault();
					if (connection.Session.Owns(valueOrDefault) && valueOrDefault.Account == item.Account && valueOrDefault.Character == item.Character && !connection.StreamBroken && !connection.Disconnected.IsCancellationRequested && connection.Cn115ServerNo == leader.Cn115ServerNo && connection.Cn115ChannelNo == leader.Cn115ChannelNo)
					{
						continue;
					}
				}
			}
			throw new InvalidDataException("Admission roster changed before payment");
		}
	}

	internal static bool CanLoad(bool succeeded, bool partyReady, bool entrySent, bool roomSent, bool requested, bool ownsScene)
	{
		if (ownsScene & entrySent & roomSent & requested)
		{
			return succeeded | partyReady;
		}
		return false;
	}

	internal static async Task OpenFreeCards(GameConnectionState c, SpecialDungeonOwner owner, Func<bool> claim, byte[] layout, Func<byte[]> selection, Func<Task> refresh, Func<ushort, byte[], Task> send, Func<Task>? onCardsClosed = null)
	{
		LogicalSession.IdentityStamp identity = c.Session.ReadIdentity();
		if (identity.Account != owner.Account || identity.Character != owner.Character || !Current())
		{
			return;
		}
		if (!claim())
		{
			byte[] array = new byte[layout.Length + 2];
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 4);
			layout.AsSpan(1).CopyTo(array.AsSpan(3));
			if (Current())
			{
				await send(70, array);
			}
		}
		else if (Current())
		{
			byte[] committed = selection();
			c.MailPollAt = 0L;
			await refresh();
			if (Current())
			{
				await send(70, layout);
			}
			if (Current())
			{
				await send(71, committed);
			}
			if (Current() && onCardsClosed != null)
			{
				await onCardsClosed();
			}
		}
		bool Current()
		{
			if (!c.StreamBroken && !c.Disconnected.IsCancellationRequested)
			{
				return c.Session.Owns(identity);
			}
			return false;
		}
	}
}
