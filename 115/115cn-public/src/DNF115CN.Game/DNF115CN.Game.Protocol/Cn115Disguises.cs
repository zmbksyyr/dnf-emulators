using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Disguises(Cn115Inventory inventory, TimeProvider? time = null)
{
	private sealed record Active(GameConnectionState Owner, uint Item, uint Monster, DateTimeOffset Until, bool Applied, byte Kind = 2);

	private readonly ConcurrentDictionary<long, Active> active = new ConcurrentDictionary<long, Active>();

	private readonly TimeProvider clock = time ?? TimeProvider.System;
    public Cn110AccountItems? AccountItems { get; set; }

	public void Arm(GameConnectionState c, CharacterRecord character, uint item, PvfClientDisguise.Rule rule, byte kind = 2)
	{
		active[character.Id] = new Active(c, item, rule.Monster, clock.GetUtcNow().AddSeconds(rule.Seconds), Applied: false, Kind: kind);
		c.ResetDisguise = () =>
		{
			if (active.TryGetValue(character.Id, out Active value) && value.Owner == c)
			{
				active.TryRemove(new KeyValuePair<long, Active>(character.Id, value));
			}
		};
	}

	private bool Owned(CharacterRecord character, Active saved)
	{
		if (!saved.Owner.Disconnected.IsCancellationRequested && saved.Owner.Session.SelectedCharacterId == character.Id)
		{
			return saved.Owner.Session.AccountId == character.AccountId;
		}
		return false;
	}

	public bool Activate(GameConnectionState c, CharacterRecord character, DisguiseCn115.Request request)
	{
		if (!active.TryGetValue(character.Id, out Active value) || c != value.Owner || !Owned(character, value) || clock.GetUtcNow() >= value.Until || value.Item != request.Item || value.Monster != request.Monster || value.Kind != request.Kind)
		{
			return false;
		}
		return active.TryUpdate(character.Id, value with
		{
			Applied = true
		}, value);
	}

	public bool Clear(GameConnectionState c, CharacterRecord character)
	{
		if (active.TryGetValue(character.Id, out Active value) && c == value.Owner)
		{
			return active.TryRemove(new KeyValuePair<long, Active>(character.Id, value));
		}
		return false;
	}

	public byte[] Project(CharacterRecord character, byte[] tail)
	{
		uint monster = ((active.TryGetValue(character.Id, out Active value) && Owned(character, value) && value.Applied && clock.GetUtcNow() < value.Until) ? value.Monster : 0u);
		return Cn110AccountItemRules.DisguiseTail(tail, value?.Kind ?? 2, monster);
	}

	public async Task SendAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
	{
		await c.Sink.SendAsync(inventory.BuildAppearance(c, character), "CN115 monster disguise appearance", ct);
		if (c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent))
		{
			await c.Sink.SendAsync(GamePacketCn115.Seal(0, 3, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 3, UserStateCn115.Scene(checked((ushort)character.Id)), encrypt: true)), "CN115 preserve disguise scene", ct);
		}
	}

	public async Task TickAsync(GameConnectionState c, ICharacterStore characters, CancellationToken ct)
	{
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
		long valueOrDefault2 = accountId.GetValueOrDefault();
		if (active.TryGetValue(valueOrDefault2, out Active value) && c == value.Owner && !(clock.GetUtcNow() < value.Until))
		{
			CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
			if ((object)characterRecord != null && Clear(c, characterRecord) && value.Applied)
			{
				await SendAsync(c, characterRecord, ct);
			}
		}
	}
}
