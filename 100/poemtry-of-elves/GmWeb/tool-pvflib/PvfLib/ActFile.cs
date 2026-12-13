using System;

using System.Collections.Generic;

using System.Linq;

using System.Runtime.CompilerServices;



namespace PvfLib;



public class ActFile : PvfModelBase

{

	public string BaseAnimation { get; set; }



	public bool HoldPosition { get; set; }



	public List<string> MotionSummaries { get; set; } = new List<string>();



	public List<string> TriggerSummaries { get; set; } = new List<string>();



	public List<string> BehaviorSummaries { get; set; } = new List<string>();



	public List<ActTriggerInfo> Triggers { get; set; } = new List<ActTriggerInfo>();



	public List<ActBehaviorInfo> Behaviors { get; set; } = new List<ActBehaviorInfo>();



	public bool HasNpcItemDrop

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public int MotionCount => MotionSummaries.Count;



	public int TriggerCount => TriggerSummaries.Count;



	public int BehaviorCount => BehaviorSummaries.Count;



	public static ActFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new ActFile

			{

				Content = (content ?? string.Empty),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		ActFile actFile = new ActFile

		{

			Root = scriptNode,

			Content = content

		};

		actFile.HasNpcItemDrop = B(scriptNode, "npc item drop");

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "motion"))

			{

				if (!(text == "hold position"))

				{

					if (!(text == "trigger"))

					{

						if (text == "behavior")

						{

							actFile.BehaviorSummaries.Add(b(child, content));

							actFile.Behaviors.Add(A(child, content, actFile.Behaviors.Count));

						}

					}

					else

					{

						actFile.TriggerSummaries.Add(b(child, content));

						actFile.Triggers.Add(A(child, content));

					}

				}

				else

				{

					actFile.HoldPosition = true;

				}

			}

			else

			{

				if (string.IsNullOrWhiteSpace(actFile.BaseAnimation))

				{

					string text2 = C(child, content);

					actFile.BaseAnimation = ((!string.IsNullOrWhiteSpace(text2)) ? PvfModelBase.StripBacktick(text2) : A(child, "base ani", content));

				}

				string text3 = b(child, content);

				if (!string.IsNullOrWhiteSpace(text3))

				{

					actFile.MotionSummaries.Add(text3);

				}

			}

		}

		return actFile;

	}



	private static ActTriggerInfo A(ScriptNode P_0, string P_1)

	{

		ActTriggerInfo actTriggerInfo = new ActTriggerInfo();

		List<int> list = a(C(P_0.GetChild("frame"), P_1));

		if (list.Count > 0)

		{

			actTriggerInfo.FrameStart = list[0];

			actTriggerInfo.FrameEnd = ((list.Count > 1) ? list[1] : list[0]);

		}

		ScriptNode child = P_0.GetChild("which");

		if (child != null)

		{

			A(child, actTriggerInfo.Selectors);

			A(P_0.Children, P_0.Children.IndexOf(child), actTriggerInfo.Selectors);

		}

		ScriptNode child2 = P_0.GetChild("checkup");

		if (child2 != null)

		{

			List<int> list2 = a(C(a(child2, "is index"), P_1));

			if (list2.Count > 0)

			{

				actTriggerInfo.ObjectIndex = list2[0];

			}

			ScriptNode scriptNode = a(child2, "is object type");

			if (scriptNode != null)

			{

				A(scriptNode, actTriggerInfo.ObjectTypes);

			}

		}

		actTriggerInfo.CheckedNo = B(P_0, "checked no");

		actTriggerInfo.ComparisonPercent = B(P_0, "%");

		foreach (ScriptNode child3 in P_0.Children)

		{

			if (B(child3.Tag))

			{

				actTriggerInfo.Comparison = child3.Tag.Trim();

				List<int> list3 = a(C(child3, P_1));

				if (list3.Count > 0)

				{

					actTriggerInfo.ComparisonValue = list3[0];

				}

				break;

			}

		}

		for (int i = 0; i < P_0.Children.Count; i++)

		{

			ScriptNode scriptNode2 = P_0.Children[i];

			if (!string.Equals(scriptNode2.Tag, "do behavior", StringComparison.OrdinalIgnoreCase))

			{

				continue;

			}

			foreach (ScriptNode child4 in scriptNode2.Children)

			{

				A(child4, P_1, actTriggerInfo.BehaviorReferences);

			}

			if (i + 1 < P_0.Children.Count && !A(P_0.Children[i + 1].Tag))

			{

				A(P_0.Children[i + 1], P_1, actTriggerInfo.BehaviorReferences);

			}

		}

		return actTriggerInfo;

	}



	private static ActBehaviorInfo A(ScriptNode P_0, string P_1, int P_2)

	{

		ActBehaviorInfo actBehaviorInfo = new ActBehaviorInfo

		{

			Index = P_2,

			SetsAction = B(P_0, "set action")

		};

		List<int> list = a(C(a(P_0, "custom"), P_1));

		if (list.Count > 0)

		{

			actBehaviorInfo.CustomActionIndex = list[0];

		}

		if (a(P_0, "restore") != null)

		{

			ScriptNode scriptNode = a(P_0, "hp");

			List<int> list2 = a(C(scriptNode, P_1));

			actBehaviorInfo.RestoresHp = scriptNode != null;

			if (list2.Count > 0)

			{

				actBehaviorInfo.RestoreHpValue = list2[0];

			}

			actBehaviorInfo.RestoreHpPercent = B(P_0, "%");

		}

		return actBehaviorInfo;

	}



	private static void A(IReadOnlyList<ScriptNode> P_0, int P_1, ICollection<string> P_2)

	{

		if (P_0 == null || P_1 < 0)

		{

			return;

		}

		for (int i = P_1 + 1; i < P_0.Count; i++)

		{

			ScriptNode scriptNode = P_0[i];

			if (!A(scriptNode.Tag))

			{

				string text = b(scriptNode.Tag);

				if (!string.IsNullOrWhiteSpace(text))

				{

					P_2.Add(text);

				}

				continue;

			}

			break;

		}

	}



	private static void A(ScriptNode P_0, string P_1, ICollection<ActBehaviorReference> P_2)

	{

		List<int> list = a(C(P_0, P_1));

		if (list.Count != 0)

		{

			P_2.Add(new ActBehaviorReference

			{

				Target = b(P_0.Tag),

				BehaviorIndex = list[0]

			});

		}

	}



	private static bool A(string P_0)

	{

		if (!string.Equals(P_0, "frame", StringComparison.OrdinalIgnoreCase) && !string.Equals(P_0, "which", StringComparison.OrdinalIgnoreCase) && !string.Equals(P_0, "checkup", StringComparison.OrdinalIgnoreCase) && !string.Equals(P_0, "checked no", StringComparison.OrdinalIgnoreCase) && !string.Equals(P_0, "do behavior", StringComparison.OrdinalIgnoreCase))

		{

			return B(P_0);

		}

		return true;

	}



	private static void A(ScriptNode P_0, ICollection<string> P_1)

	{

		foreach (ScriptNode child in P_0.Children)

		{

			string text = b(child.Tag);

			if (!string.IsNullOrWhiteSpace(text))

			{

				P_1.Add(text);

			}

		}

	}



	private static ScriptNode a(ScriptNode P_0, string P_1)

	{

		if (P_0 == null)

		{

			return null;

		}

		if (string.Equals(P_0.Tag, P_1, StringComparison.OrdinalIgnoreCase))

		{

			return P_0;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			ScriptNode scriptNode = a(child, P_1);

			if (scriptNode != null)

			{

				return scriptNode;

			}

		}

		return null;

	}



	private static List<int> a(string P_0)

	{

		List<int> list = new List<int>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		string[] array = P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		for (int i = 0; i < array.Length; i++)

		{

			if (int.TryParse(array[i], out var result))

			{

				list.Add(result);

			}

		}

		return list;

	}



	private static bool B(string P_0)

	{

		if (!(P_0 == "<") && !(P_0 == "<=") && !(P_0 == "=") && !(P_0 == ">="))

		{

			return P_0 == ">";

		}

		return true;

	}



	private static bool B(ScriptNode P_0, string P_1)

	{

		if (P_0 == null)

		{

			return false;

		}

		if (string.Equals(P_0.Tag, P_1, StringComparison.OrdinalIgnoreCase))

		{

			return true;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			if (B(child, P_1))

			{

				return true;

			}

		}

		return false;

	}



	private static string b(ScriptNode P_0, string P_1)

	{

		List<string> list = new List<string>();

		foreach (ScriptNode child in P_0.Children)

		{

			string text = C(child, P_1);

			if (child.Children != null && child.Children.Count > 0)

			{

				string text2 = string.Join(", ", child.Children.Select((ScriptNode scriptNode) => b(scriptNode.Tag)).Take(4));

				if (child.Children.Count > 4)

				{

					text2 += ", ...";

				}

				if (string.IsNullOrEmpty(text))

				{

					list.Add(b(child.Tag) + ": " + text2);

					continue;

				}

				list.Add(b(child.Tag) + "=" + C(text) + " (" + text2 + ")");

			}

			else if (!string.IsNullOrEmpty(text))

			{

				list.Add(b(child.Tag) + "=" + C(text));

			}

			else

			{

				list.Add(b(child.Tag));

			}

		}

		string text3 = string.Join(" | ", list.Where((string value) => !string.IsNullOrWhiteSpace(value)));

		if (!string.IsNullOrWhiteSpace(text3))

		{

			return text3;

		}

		return b(P_0.Tag);

	}



	private static string b(string P_0)

	{

		return P_0?.Trim(new char[2] { '[', ']' }) ?? string.Empty;

	}



	private static string C(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return P_0;

		}

		P_0 = PvfModelBase.StripBacktick(P_0);

		if (P_0.Length <= 80)

		{

			return P_0;

		}

		return P_0.Substring(0, 80) + "...";

	}



	private static string C(ScriptNode P_0, string P_1)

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



	private static string A(ScriptNode P_0, string P_1, string P_2)

	{

		if (P_0 == null)

		{

			return null;

		}

		if (string.Equals(P_0.Tag, P_1, StringComparison.OrdinalIgnoreCase))

		{

			string text = C(P_0, P_2);

			if (!string.IsNullOrWhiteSpace(text))

			{

				return PvfModelBase.StripBacktick(text);

			}

			return null;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text2 = A(child, P_1, P_2);

			if (!string.IsNullOrWhiteSpace(text2))

			{

				return text2;

			}

		}

		return null;

	}

}

