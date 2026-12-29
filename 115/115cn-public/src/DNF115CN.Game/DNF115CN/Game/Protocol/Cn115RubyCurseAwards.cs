using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RubyCurseAwards(SqliteInventoryStore inventory, Cn115ContentRewards rewards)
{
	public SpecialDungeonEconomy? QuoteCustom(RubyCurseRun run, DateTimeOffset now)
	{
		if ((object)run.GmMaterials == null)
		{
			throw new InvalidDataException("Ruby has no frozen custom reward");
		}
		Cn115ContentRewards.Draw[] draws = rewards.ResolveSelections(run.CustomMaterials(), "ruby-gm-clear", Cn115WatcherRandomPolicy.Draw(run.Seed, "ruby-instances"));
		return Allocate(run.Owner, draws, $"ruby-gm:{run.Id}:{run.Floor}:{run.Hidden}", now);
	}

	public SpecialDungeonEconomy? Quote(SpecialDungeonOwner owner, string period, long revision, int[] boxes, DateTimeOffset now)
	{
		Cn115ContentRewards.Draw[] draws = rewards.ResolveSelections(boxes.Select((int i) => new PvfContentRewardRecipe.Selection(checked((uint)i), 1u, null)).ToArray(), "ruby-chest", new Random(0));
		return Allocate(owner, draws, $"ruby-claim:{owner.Account}:{period}:{revision}", now);
	}

	private SpecialDungeonEconomy? Allocate(SpecialDungeonOwner owner, Cn115ContentRewards.Draw[] draws, string identity, DateTimeOffset now)
	{
		Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(inventory.List(owner.Account, owner.Character), draws, avatarLastSlot: rewards.AvatarLastSlot(owner.Account, owner.Character));
		if ((object)delivery == null)
		{
			return null;
		}
		if (delivery.Direct.Gold != 0)
		{
			throw new InvalidDataException("Ruby claim expanded a chest into currency");
		}
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
		long num = now.ToUnixTimeSeconds();
		return checked(new SpecialDungeonEconomy(owner, (uint)inventory.Gold(owner.Account, owner.Character), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), delivery.Direct.Inventory.NewItems, delivery.Direct.Inventory.Updates, Array.Empty<SpecialDungeonUsage>())
		{
			Mail = ((delivery.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "红玉的诅咒奖励", num, num + 2592000, delivery.Mail))
		});
	}
}
