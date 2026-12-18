using System.Collections.Generic;



namespace PvfLib;



public class KeyFile : PvfModelBase

{

	public List<string> Inputs { get; set; } = new List<string>();



	public List<string> StateChecks { get; set; } = new List<string>();



	public List<string> StateCheck2s { get; set; } = new List<string>();



	public List<string> DeleteInputs { get; set; } = new List<string>();



	public List<string> OrImportKeys { get; set; } = new List<string>();



	public List<string> ImportKeys { get; set; } = new List<string>();



	public int FixDirection { get; set; } = -1;



	public int Neutral { get; set; } = -1;



	public int UseWhenFree { get; set; } = -1;



	public int UseMyDirection { get; set; } = -1;



	public string ExcuteAction { get; set; }



	public string Percent { get; set; }



	public static KeyFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new KeyFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		KeyFile keyFile = new KeyFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = ((child.DataItems.Count > 0) ? child.GetFirstDataContent(content).Trim() : "");

			string text2 = child.Tag.ToLowerInvariant();

			if (text2 == null)

			{

				continue;

			}

			switch (text2.Length)

			{

			case 12:

				switch (text2[0])

				{

				case 's':

					if (text2 == "state check2")

					{

						keyFile.StateCheck2s.Add(text);

					}

					break;

				case 'd':

					if (text2 == "delete input")

					{

						keyFile.DeleteInputs.Add(text);

					}

					break;

				}

				break;

			case 13:

				switch (text2[0])

				{

				case 'o':

					if (text2 == "or import key")

					{

						keyFile.OrImportKeys.Add(PvfModelBase.StripBacktick(text));

					}

					break;

				case 'f':

					if (text2 == "fix direction")

					{

						keyFile.FixDirection = PvfModelBase.ParseInt(text);

					}

					break;

				case 'u':

					if (text2 == "use when free")

					{

						keyFile.UseWhenFree = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "excute action")

					{

						keyFile.ExcuteAction = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 7:

				switch (text2[0])

				{

				case 'n':

					if (text2 == "neutral")

					{

						keyFile.Neutral = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "percent")

					{

						keyFile.Percent = text;

					}

					break;

				}

				break;

			case 5:

				if (text2 == "input")

				{

					keyFile.Inputs.Add(text);

				}

				break;

			case 11:

				if (text2 == "state check")

				{

					keyFile.StateChecks.Add(text);

				}

				break;

			case 10:

				if (text2 == "import key")

				{

					keyFile.ImportKeys.Add(PvfModelBase.StripBacktick(text));

				}

				break;

			case 16:

				if (text2 == "use my direction")

				{

					keyFile.UseMyDirection = PvfModelBase.ParseInt(text);

				}

				break;

			}

		}

		return keyFile;

	}

}

