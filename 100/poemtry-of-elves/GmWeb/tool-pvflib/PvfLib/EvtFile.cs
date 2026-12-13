using System.Collections.Generic;

using System.Linq;



namespace PvfLib;



public class EvtFile : PvfModelBase

{

	public int Id { get; set; } = -1;



	public int PurchaseGold { get; set; } = -1;



	public int DayForExpiration { get; set; } = -1;



	public int RewardItem { get; set; } = -1;



	public int EntryCount { get; set; }



	public int EventCount { get; set; }



	public int StepCount { get; set; }



	public List<string> ServerStateSummaries { get; set; } = new List<string>();



	public List<string> EntrySummaries { get; set; } = new List<string>();



	public List<string> EventSummaries { get; set; } = new List<string>();



	public List<string> StepSummaries { get; set; } = new List<string>();



	public static EvtFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new EvtFile

			{

				Content = (content ?? string.Empty),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		EvtFile evtFile = new EvtFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string s = a(child, content);

			string text = child.Tag.ToLowerInvariant();

			if (text == null)

			{

				continue;

			}

			switch (text.Length)

			{

			case 2:

			{

				char c = text[0];

				if (c != 'i')

				{

					if (c != 'o' || !(text == "on"))

					{

						continue;

					}

					break;

				}

				if (text == "id")

				{

					evtFile.Id = PvfModelBase.ParseInt(s);

				}

				continue;

			}

			case 18:

			{

				char c = text[0];

				if (c != 'd')

				{

					if (c != 'g')

					{

						if (c != 's' || !(text == "starter server off"))

						{

							continue;

						}

					}

					else if (!(text == "general server off"))

					{

						continue;

					}

					break;

				}

				if (text == "day for expiration")

				{

					evtFile.DayForExpiration = PvfModelBase.ParseInt(s);

				}

				continue;

			}

			case 5:

				switch (text[1])

				{

				case 'n':

					if (text == "entry")

					{

						evtFile.EntryCount++;

						evtFile.EntrySummaries.Add(A(child, content));

					}

					break;

				case 'v':

					if (text == "event")

					{

						evtFile.EventCount++;

						evtFile.EventSummaries.Add(A(child, content));

					}

					break;

				}

				continue;

			case 17:

			{

				char c = text[0];

				if (c != 'g')

				{

					if (c != 's' || !(text == "starter server on"))

					{

						continue;

					}

				}

				else if (!(text == "general server on"))

				{

					continue;

				}

				break;

			}

			case 13:

				if (text == "purchase gold")

				{

					evtFile.PurchaseGold = PvfModelBase.ParseInt(s);

				}

				continue;

			case 11:

				if (text == "reward item")

				{

					evtFile.RewardItem = PvfModelBase.ParseInt(s);

				}

				continue;

			case 4:

				if (text == "step")

				{

					evtFile.StepCount++;

					evtFile.StepSummaries.Add(A(child, content));

				}

				continue;

			case 15:

				if (!(text == "event server on"))

				{

					continue;

				}

				break;

			case 16:

				if (!(text == "event server off"))

				{

					continue;

				}

				break;

			case 3:

				if (!(text == "off"))

				{

					continue;

				}

				break;

			default:

				continue;

			}

			evtFile.ServerStateSummaries.Add(A(child.Tag) + ": " + A(child, content));

		}

		return evtFile;

	}



	private static string A(ScriptNode P_0, string P_1)

	{

		List<string> list = new List<string>();

		foreach (ScriptNode child in P_0.Children)

		{

			string text = a(child, P_1);

			if (child.Children != null && child.Children.Count > 0)

			{

				string text2 = string.Join(", ", child.Children.Select((ScriptNode scriptNode) => A(scriptNode.Tag)).Take(4));

				if (child.Children.Count > 4)

				{

					text2 += ", ...";

				}

				if (string.IsNullOrWhiteSpace(text))

				{

					list.Add(A(child.Tag) + ": " + text2);

					continue;

				}

				list.Add(A(child.Tag) + "=" + a(text) + " (" + text2 + ")");

			}

			else if (!string.IsNullOrWhiteSpace(text))

			{

				list.Add(A(child.Tag) + "=" + a(text));

			}

			else

			{

				list.Add(A(child.Tag));

			}

		}

		string text3 = a(P_0, P_1);

		if (!string.IsNullOrWhiteSpace(text3))

		{

			list.Insert(0, a(text3));

		}

		string text4 = string.Join(" | ", list.Where((string value) => !string.IsNullOrWhiteSpace(value)));

		if (!string.IsNullOrWhiteSpace(text4))

		{

			return text4;

		}

		return A(P_0.Tag);

	}



	private static string a(ScriptNode P_0, string P_1)

	{

		if (P_0 == null || P_0.DataItems == null || P_0.DataItems.Count == 0)

		{

			return string.Empty;

		}

		return string.Join(" ", from scriptDataItem in P_0.DataItems

			select scriptDataItem.GetContent(P_1).Trim() into value

			where !string.IsNullOrWhiteSpace(value)

			select value);

	}



	private static string A(string P_0)

	{

		return P_0?.Trim(new char[2] { '[', ']' }) ?? string.Empty;

	}



	private static string a(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return P_0;

		}

		P_0 = PvfModelBase.StripBacktick(P_0);

		if (P_0.Length <= 100)

		{

			return P_0;

		}

		return P_0.Substring(0, 100) + "...";

	}

}

