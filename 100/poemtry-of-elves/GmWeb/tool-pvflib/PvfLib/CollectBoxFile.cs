using System;

using System.Collections.Generic;

using System.Linq;



namespace PvfLib;



public class CollectBoxFile : PvfModelBase

{

	public List<CollectBoxEntry> Entries { get; } = new List<CollectBoxEntry>();



	public static CollectBoxFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new CollectBoxFile

			{

				Root = new ScriptNode

				{

					Tag = "ROOT"

				},

				Content = (content ?? "")

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		CollectBoxFile collectBoxFile = new CollectBoxFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.GetChildren("Collect Box Info"))

		{

			collectBoxFile.Entries.Add(a(child, content));

		}

		return collectBoxFile;

	}



	public CollectBoxEntry GetByIndex(int index)

	{

		return Entries.FirstOrDefault((CollectBoxEntry P_0) => P_0.Index == index);

	}



	private static IEnumerable<string> A(ScriptNode P_0, string P_1)

	{

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string content = dataItem.GetContent(P_1);

			string[] array = content.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

			for (int i = 0; i < array.Length; i++)

			{

				yield return array[i];

			}

		}

	}



	private static CollectBoxEntry a(ScriptNode P_0, string P_1)

	{

		CollectBoxEntry collectBoxEntry = new CollectBoxEntry();

		ScriptNode child = P_0.GetChild("Index");

		if (child != null)

		{

			collectBoxEntry.Index = PvfModelBase.ParseInt(child.GetFirstDataContent(P_1));

		}

		ScriptNode child2 = P_0.GetChild("base expiration date");

		if (child2 != null)

		{

			collectBoxEntry.BaseExpirationDate = PvfModelBase.StripBacktick(child2.GetFirstDataContent(P_1));

		}

		ScriptNode child3 = P_0.GetChild("max expiration date");

		if (child3 != null)

		{

			collectBoxEntry.MaxExpirationDate = PvfModelBase.StripBacktick(child3.GetFirstDataContent(P_1));

		}

		ScriptNode child4 = P_0.GetChild("Extend Item");

		if (child4 != null)

		{

			List<string> list = A(child4, P_1).ToList();

			for (int i = 0; i + 1 < list.Count; i += 2)

			{

				if (int.TryParse(list[i], out var result))

				{

					collectBoxEntry.ExtendItemIds.Add(result);

				}

			}

		}

		ScriptNode child5 = P_0.GetChild("Item Position Info");

		if (child5 != null)

		{

			List<string> list2 = A(child5, P_1).ToList();

			if (list2.Count >= 2 && int.TryParse(list2[0], out var result2) && int.TryParse(list2[1], out var result3))

			{

				int num = (collectBoxEntry.SlotCount = result2 * result3);

				collectBoxEntry.SlotsPerRow = result3;

				int num3 = 2;

				int num4 = 0;

				while (num4 < num && num3 + 1 < list2.Count)

				{

					if (int.TryParse(list2[num3], out var result4) && int.TryParse(list2[num3 + 1], out var result5))

					{

						collectBoxEntry.Slots.Add(new CollectBoxItemSlot

						{

							ItemId = result4,

							Count = result5

						});

					}

					num4++;

					num3 += 2;

				}

			}

		}

		return collectBoxEntry;

	}

}

