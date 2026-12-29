using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfImageCommunication
{
	public const string ScriptPath = "etc/imagecommunication.etc";

	public int Charge { get; }

	public int SummonMilliseconds { get; }

	public IReadOnlyList<ImageCommunicationTarget> Targets { get; }

	public IReadOnlyList<ushort> UnavailableQuests { get; }

	public PvfImageCommunication(JsonElement script, PvfContentStore content)
	{
		JsonElement[] tokens = script.GetProperty("tokens").EnumerateArray().ToArray();
		List<ImageCommunicationTarget> list = new List<ImageCommunicationTarget>();
		List<ushort> list2 = new List<ushort>();
		int? num = null;
		int? num2 = null;
		int? num3 = null;
		ushort? num4 = null;
		bool flag = false;
		for (int i = 0; i < tokens.Length; i++)
		{
			if (tokens[i][0].GetInt32() != 3)
			{
				continue;
			}
			switch (tokens[i][1].GetString())
			{
			case "[charge]":
				if (!num.HasValue)
				{
					num = Read(i);
				}
				break;
			case "[summon time]":
				if (!num2.HasValue)
				{
					num2 = Read(i);
				}
				break;
			case "[npc]":
				if (flag)
				{
					throw new InvalidDataException("Nested communication NPC");
				}
				flag = true;
				num3 = null;
				num4 = null;
				break;
			case "[npc index]":
				if (flag && !num3.HasValue)
				{
					num3 = Read(i);
				}
				break;
			case "[require quest]":
				if (flag && !num4.HasValue)
				{
					num4 = checked((ushort)Read(i));
				}
				break;
			case "[/npc]":
			{
				if (!flag || !num3.HasValue || num3.GetValueOrDefault() <= 0 || !num4.HasValue || num4.GetValueOrDefault() <= 0)
				{
					throw new InvalidDataException("Incomplete communication NPC binding");
				}
				PvfContentRecord pvfContentRecord = content.FindQuest(num4.Value);
				if ((object)pvfContentRecord == null)
				{
					list2.Add(num4.Value);
					flag = false;
					break;
				}
				if (!(PvfQuestObjectives.Read(pvfContentRecord.Sections).Rule is PvfQuestObjectives.MeetNpc { Npc: var npc }) || npc != num3 || !pvfContentRecord.Sections.TryGetProperty("[go guide]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() < 2 || !value[0][0].TryGetUInt32(out var value2) || !value[0][1].TryGetUInt32(out var value3))
				{
					throw new InvalidDataException("Communication NPC has no matching quest/town guide");
				}
				list.Add(new ImageCommunicationTarget(num4.Value, num3.Value, value2, value3));
				flag = false;
				break;
			}
			}
		}
		if (flag || !num.HasValue || num.GetValueOrDefault() <= 0 || !num2.HasValue || num2.GetValueOrDefault() <= 0 || list.Count == 0 || list.Select((ImageCommunicationTarget t) => t.Quest).Distinct().Count() != list.Count)
		{
			throw new InvalidDataException("Incomplete image communication PVF");
		}
		Charge = num.Value;
		SummonMilliseconds = num2.Value;
		Targets = list;
		UnavailableQuests = list2;
		int Read(int index)
		{
			if (index + 1 >= tokens.Length || tokens[index + 1][0].GetInt32() != 0)
			{
				throw new InvalidDataException("Invalid image communication PVF integer");
			}
			return tokens[index + 1][1].GetInt32();
		}
	}

	public ImageCommunicationTarget? Select(CharacterRecord character, PvfQuestChain chain, IReadOnlyList<QuestRecord> active, IReadOnlyList<uint> completed)
	{
		return Targets.FirstOrDefault((ImageCommunicationTarget target) => target.Town == character.TownId && target.Area == character.AreaId && active.Any((QuestRecord q) => q.Id == target.Quest && q.Remaining != 0) && chain.CanAccept(character, target.Quest, completed, active));
	}
}
