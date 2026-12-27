using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangLoot(PvfWeiyangCatalog catalog, PvfWeiyangRewardCatalog rewards, PvfWeiyangCompoundOutcomeCatalog outputs, Cn115Inventory inventory, Cn115WeiyangInstances instances)
{
	public sealed record Selection(int Group, int Entry, uint Quality, string? Trade = null, WeiyangOddCn115.Option[]? OddOptions = null, byte[]? CompassData = null);

	public Func<WeiyangRunInfo, string, PvfWeiyangRewardCatalog.DropGroup[], IReadOnlyList<Selection>>? Draws { get; set; }

	public Func<WeiyangRunInfo, string, IReadOnlyList<(uint Item, uint Count)>>? ExtraMaterials { get; set; }

	public Func<WeiyangRunInfo, byte[], PvfWeiyangRewardCatalog.DropGroup[]?>? TreasureGroups { get; set; }

	public byte[][] Generate(WeiyangRunInfo run, byte[] actor)
	{
		if (actor.Length != 22 || !rewards.Floors.TryGetValue(run.Floor, out PvfWeiyangRewardCatalog.Floor value))
		{
			throw new InvalidDataException("Missing current Weiyang loot context");
		}
		string text = ((actor[15] != 1) ? (actor[13] switch
		{
			3 => "[boss]", 
			2 => "[follower]", 
			0 => "[common]", 
			_ => throw new InvalidDataException("Unresolved Weiyang drop actor kind"), 
		}) : "[villain]");
		string text2 = text;
		PvfWeiyangRewardCatalog.DropGroup[]? array = TreasureGroups?.Invoke(run, actor);
		PvfWeiyangRewardCatalog.DropGroup[] array2 = array ?? value.Drops[text2];
		if (array != null)
		{
			text2 = "[treasure]";
		}
		IReadOnlyList<Selection> obj = Draws?.Invoke(run, text2, array2) ?? throw new InvalidDataException("Unresolved Weiyang generation rule: drop.denominator/group-draw-count/replacement");
		if (obj.Count > 255)
		{
			throw new InvalidDataException("Too many selected Weiyang ground instances");
		}
		List<byte[]> list = new List<byte[]>();
		foreach (Selection item4 in obj)
		{
			if (item4.Group >= 0 && item4.Group < array2.Length && item4.Entry >= 0 && item4.Entry < array2[item4.Group].Entries.Length)
			{
				PvfWeiyangRewardCatalog.Drop drop = array2[item4.Group].Entries[item4.Entry];
				if ((object)drop != null && drop.RawWeight > 0)
				{
					uint item = drop.Item;
					(short, short)? tuple = inventory.OddBagRange(item);
					if (tuple.HasValue)
					{
						(short, short) valueOrDefault = tuple.GetValueOrDefault();
						PvfWeiyangCompoundOutcomeCatalog.Odd[] source = ((valueOrDefault.Item1 == 0) ? outputs.Real : outputs.Virtual).Where((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Item == item).ToArray();
						string text3 = item4.Trade;
						if (text3 == null)
						{
							if (!source.All((PvfWeiyangCompoundOutcomeCatalog.Odd c) => c.Trade == "trade"))
							{
								throw new InvalidDataException("Unresolved Weiyang generation rule: drop.odd-seal-state");
							}
							text3 = "trade";
						}
						string trade = text3;
						PvfWeiyangCompoundOutcomeCatalog.Odd odd = source.SingleOrDefault((PvfWeiyangCompoundOutcomeCatalog.Odd o) => o.Trade == trade) ?? throw new InvalidDataException("Unresolved Weiyang generation rule: drop.odd-instance-layout:" + item);
						WeiyangOddCn115.Option[] options = item4.OddOptions ?? throw new InvalidDataException("Unresolved Weiyang generation rule: drop.odd-option-count/selection/value/duplicates");
						if (options.Length != odd.Options)
						{
							throw new InvalidDataException("Generated drop odd count differs from current output metadata");
						}
						int n;
						for (n = 0; n < options.Length; n++)
						{
							text = ((valueOrDefault.Item1 != 0) ? (odd.Mounts[n] switch
							{
								PvfWeiyangOddCatalog.Mount.Red => "[virtual red]", 
								PvfWeiyangOddCatalog.Mount.Blue => "[virtual blue]", 
								PvfWeiyangOddCatalog.Mount.Green => "[virtual green]", 
								_ => throw new InvalidDataException("Invalid odd pool color"), 
							}) : "[real]");
							string key = text;
							if (!value.Odds[key].Bands.Any((PvfWeiyangRewardCatalog.OddBand b) => b.RawWeight > 0 && b.Option == options[n].Id && options[n].Value >= b.Minimum && options[n].Value <= b.Maximum))
							{
								throw new InvalidDataException("Generated drop odd is outside its authored floor option bands");
							}
						}
						list.Add(instances.Odd(odd, valueOrDefault.Item1, options, item4.Quality).State);
					}
					else if (PvfStackableInventoryRules.Read(inventory.Stackable(item) ?? throw new InvalidDataException("Drop item has no current instance definition")).Type == "[compass]")
					{
						if (!catalog.Routes.TryGetValue(checked((int)item), out (PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) value2))
						{
							throw new InvalidDataException("Generated compass has no current route");
						}
						byte[] array3 = item4.CompassData ?? throw new InvalidDataException("Unresolved Weiyang generation rule: drop.compass-options/extra-eight-bytes");
						HashSet<byte> candidates = (from c in rewards.Floors[value2.Item1.Number].Compasses.Where((PvfWeiyangRewardCatalog.CompassGroup g) => g.RawWeight > 0).SelectMany((PvfWeiyangRewardCatalog.CompassGroup g) => g.Choices.Where((PvfWeiyangRewardCatalog.CompassChoice c) => c.RawWeight > 0))
							select c.Option).ToHashSet();
						if (array3.Length != 16 || array3.Take(8).Any((byte o) => o != 0 && !candidates.Contains(o)))
						{
							throw new InvalidDataException("Generated compass is outside current floor choices");
						}
						byte[] array4 = inventory.NewGroundState(item, 1u);
						array3.CopyTo(array4, 128);
						list.Add(array4);
					}
					else
					{
						if (item4.OddOptions != null || item4.CompassData != null || item4.Trade != null)
						{
							throw new InvalidDataException("Material drop cannot carry special-instance decisions");
						}
						list.Add(inventory.NewGroundState(item, 1u));
					}
					continue;
				}
			}
			throw new InvalidDataException("Selected drop is not a positive current PVF row");
		}
		foreach (var item5 in ExtraMaterials?.Invoke(run, text2) ?? Array.Empty<(uint, uint)>())
		{
			uint item2 = item5.Item;
			uint item3 = item5.Count;
			PvfContentRecord source2 = inventory.Stackable(item2) ?? throw new InvalidDataException("Extra Weiyang material has no current PVF definition");
			bool flag = item3 == 0 || item3 > 100;
			if (!flag)
			{
				text = PvfStackableInventoryRules.Read(source2).Type;
				bool flag2 = ((text == "[material]" || text == "[booster]") ? true : false);
				flag = !flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Invalid extra Weiyang material");
			}
			list.Add(inventory.NewGroundState(item2, item3));
		}
		if (list.Count > 255)
		{
			throw new InvalidDataException("Too many Weiyang ground instances including extras");
		}
		return list.ToArray();
	}
}
