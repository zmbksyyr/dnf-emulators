using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BlackDiamond(SqliteBlackDiamondStore store, TimeProvider? time = null)
{
	public TimeProvider Clock { get; } = time ?? TimeProvider.System;

	public long Until(long account)
	{
		return store.Until(account);
	}

	public bool Active(long account, DateTimeOffset? now = null)
	{
		return Until(account) > (now ?? Clock.GetUtcNow()).ToUnixTimeSeconds();
	}

	public byte[][] SelectionPrivileges(long account)
	{
		return BlackDiamondCn115.SelectionPrivileges(Until(account) - Clock.GetUtcNow().ToUnixTimeSeconds());
	}

	public async Task ObserveAsync(GameConnectionState c, ICharacterStore characters, Cn115Inventory inventory, Cn115Fatigue fatigue, CancellationToken ct)
	{
		byte[] keys = c.Cn115KeyMaterial;
		if (keys != null)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if (c.QuestTownId.HasValue)
					{
						CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
						if ((object)character != null)
						{
							DateTimeOffset utcNow = Clock.GetUtcNow();
							(long id, bool, string) current = (id: valueOrDefault2, Active(valueOrDefault, utcNow), fatigue.Day(utcNow));
							(long, bool, string)? blackDiamondProjection = c.BlackDiamondProjection;
							if (blackDiamondProjection.HasValue)
							{
								(long, bool, string) valueOrDefault3 = blackDiamondProjection.GetValueOrDefault();
								if (valueOrDefault3.Item1 == valueOrDefault2)
								{
									(long, bool, string) tuple = valueOrDefault3;
									(long, bool, string) tuple2 = current;
									if (tuple.Item1 != tuple2.Item1 || tuple.Item2 != tuple2.Item2 || tuple.Item3 != tuple2.Item3)
									{
										if (valueOrDefault3.Item2 != current.Item2)
										{
											await c.Sink.SendAsync(GamePacketCn115.Seal(0, 66, Cn115PacketCipher.Transform(keys, 66, PremiumContractCn115.Build(56, Math.Max(0L, Until(valueOrDefault) - utcNow.ToUnixTimeSeconds())), encrypt: true)), "CN115 Black Diamond service expiry", ct);
											byte[][] array = inventory.BuildRefresh(c, character);
											foreach (byte[] array2 in array)
											{
												await c.Sink.SendAsync(array2, "CN115 Black Diamond expiry", ct);
											}
										}
										byte[] lastFatigueEnvelope = c.LastFatigueEnvelope;
										if (lastFatigueEnvelope != null)
										{
											await c.Sink.SendAsync(GamePacketCn115.Seal(0, 36, Cn115PacketCipher.Transform(keys, 36, SkillLearningCn115.Pad(fatigue.Project(c, lastFatigueEnvelope, onlyExisting: false), 8), encrypt: true)), "CN115 daily entitlement fatigue", ct);
										}
									}
								}
							}
							c.BlackDiamondProjection = current;
							return;
						}
					}
				}
			}
		}
		c.BlackDiamondProjection = null;
	}
}
