using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ArtifactAvatarHandler(ICharacterStore characters, Cn115Inventory inventory, Cn115ArtifactAvatars avatars, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1787;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29)
		{
			return;
		}
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, id);
		if ((object)characterRecord == null)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
		if (stamp.Account != characterRecord.AccountId || stamp.Character != characterRecord.Id || !c.Session.Owns(stamp))
		{
			return;
		}
		byte? form = ArtifactAvatarCn115.Request(Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false));
		(long, ushort) item = (id, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		if (c.ArtifactAvatarRequests.Contains(item))
		{
			return;
		}
		if (!form.HasValue || !avatars.Set(c, characterRecord, form.Value))
		{
			log.Write(ProtocolLogLevel.Warn, "ARTIFACT-AVATAR", "Rejected state, town or equipped PVF set", c.ConnectionId);
			return;
		}
		if (c.ArtifactAvatarRequests.Count >= 256)
		{
			c.ArtifactAvatarRequests.Clear();
		}
		c.ArtifactAvatarRequests.Add(item);
		if (c.Session.Owns(stamp))
		{
			await c.Sink.SendAsync(inventory.BuildAppearance(c, characterRecord), "CN115 artifact avatar form", ct);
			byte[] array = new byte[16]
			{
				1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
				0, 0, 0, 0, 0, 0
			};
			if (c.Session.Owns(stamp))
			{
				await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array, encrypt: true)), "CN115 artifact avatar accepted", ct);
				log.Write(ProtocolLogLevel.Info, "ARTIFACT-AVATAR", $"character={id} form={form}; owned complete PVF set", c.ConnectionId);
			}
		}
	}
}
