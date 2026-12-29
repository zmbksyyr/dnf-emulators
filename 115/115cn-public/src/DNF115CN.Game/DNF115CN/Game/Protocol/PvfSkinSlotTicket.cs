using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class PvfSkinSlotTicket
{
	public sealed record Rule(ushort Slot, byte Mask, PvfConsumableRules.Rule Use, int? PeriodDays, bool WindowOnly = false);

	private static readonly HashSet<string> Metadata = new HashSet<string> { "[action type]", "[use action packet]", "[action usable place]", "[item category]", "[purchase limit]", "[need material]", "[icon marks]", "[impossible contents]", "[usable period]" };

	public static Rule Read(PvfContentRecord item, bool permanent)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(item, "[action type]");
		if (item.Id == 490700411 && item.Path == "stackable/cash/chn_490700411.stk" && !item.Sections.TryGetProperty("[action type]", out var _))
		{
			PvfConsumableRules.Rule rule = PvfConsumableRules.Read(item, permanent);
			if (rule.Type != "[material]" || rule.StackLimit != 1 || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null || rule.Dungeons.Length != 0 || rule.UnhandledSections.Any((string s) =>
			{
				bool flag = ((s == "[need material]" || s == "[purchase limit]") ? true : false);
				return !flag;
			}))
			{
				throw new InvalidDataException("Unsupported legacy CN aura voucher");
			}
			return new Rule(11, SkinSlotCn115.Mask(11), rule, null, WindowOnly: true);
		}
		if (array.Length == 1)
		{
			string text = array[0].GetString();
			ushort num;
			if (!(text == "[open aura skin slot]"))
			{
				if (!(text == "[open creature skin slot]"))
				{
					throw new InvalidDataException("Item is not a skin-slot ticket");
				}
				num = 33;
			}
			else
			{
				num = 11;
			}
			ushort num2 = num;
			ushort slot = num2;
			PvfConsumableRules.Rule rule2 = PvfConsumableRules.Read(item, permanent);
			JsonElement[] source = PvfUpgradeTicket.Values(item, "[action usable place]");
			JsonElement[] array2 = PvfUpgradeTicket.Values(item, "[use action packet]");
			JsonElement[] array3 = PvfUpgradeTicket.Values(item, "[usable period]");
			if (rule2.Type != "[etc]" || rule2.Package.Length != 0 || (object)rule2.Hp != null || (object)rule2.Mp != null || (object)rule2.Cure != null || (object)rule2.Sanity != null || rule2.Dungeons.Length != 0 || rule2.UnhandledSections.Any((string s) => !Metadata.Contains(s)) || !source.Any((JsonElement p) =>
			{
				string text2 = p.GetString();
				return (text2 == "[village]" || text2 == "[seria room]") ? true : false;
			}) || source.Any((JsonElement p) =>
			{
				bool flag;
				switch (p.GetString())
				{
				case "[village]":
				case "[seria room]":
				case "[dont use assult]":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				return !flag;
			}) || array2.Length != 1 || array2[0].GetInt32() != 0 || array3.Length > 1 || (array3.Length == 1 && (!array3[0].TryGetInt32(out var value2) || value2 <= 0)))
			{
				throw new InvalidDataException($"Unsupported skin-slot ticket rule for {item.Id}");
			}
			return new Rule(slot, SkinSlotCn115.Mask(slot), rule2, (array3.Length == 0) ? ((int?)null) : new int?(array3[0].GetInt32()));
		}
		throw new InvalidDataException("Ambiguous skin-slot action");
	}
}
