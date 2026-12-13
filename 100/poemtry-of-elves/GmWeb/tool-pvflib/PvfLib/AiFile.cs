using System.Collections.Generic;

using System.Runtime.CompilerServices;



namespace PvfLib;



public class AiFile

{

	public bool HasAiPattern { get; set; }



	public int ThinkCount { get; set; }



	public List<string> ImportAis { get; set; } = new List<string>();



	public string ReturnValue { get; set; }



	public ScriptNode Root

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public string Content

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public string GetValue(string tag)

	{

		return Root.GetChild(tag)?.GetFirstDataContent(Content).Trim();

	}



	public bool HasTag(string tag)

	{

		return Root.GetChild(tag) != null;

	}



	public static AiFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new AiFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		AiFile aiFile = new AiFile

		{

			Root = scriptNode,

			Content = content

		};

		ScriptNode child = scriptNode.GetChild("ai pattern");

		if (child != null)

		{

			aiFile.HasAiPattern = true;

			A(child, aiFile, content);

		}

		else

		{

			A(scriptNode, aiFile, content);

		}

		return aiFile;

	}



	private static void A(ScriptNode P_0, AiFile P_1, string P_2)

	{

		if (P_0.Children == null)

		{

			return;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			string text2 = ((child.DataItems.Count > 0) ? child.GetFirstDataContent(P_2).Trim() : "");

			if (!(text == "think"))

			{

				if (!(text == "import ai"))

				{

					if (text == "return" && P_1.ReturnValue == null)

					{

						P_1.ReturnValue = text2;

					}

				}

				else

				{

					P_1.ImportAis.Add(A(text2));

				}

			}

			else

			{

				P_1.ThinkCount++;

			}

		}

	}



	private static string A(string P_0)

	{

		if (P_0 != null && P_0.Length >= 2 && P_0[0] == '`' && P_0[P_0.Length - 1] == '`')

		{

			return P_0.Substring(1, P_0.Length - 2);

		}

		return P_0;

	}

}

