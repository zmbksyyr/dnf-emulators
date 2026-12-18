using System.Collections.Generic;



namespace PvfLib;



public class ParticleFile : PvfModelBase

{

	public string MoveType { get; set; }



	public string MoveVariable1 { get; set; }



	public string MoveVariable2 { get; set; }



	public string LandingType { get; set; }



	public int Gravity { get; set; } = -1;



	public string XAxis { get; set; }



	public string YAxis { get; set; }



	public string ZAxis { get; set; }



	public int LifeTime { get; set; } = -1;



	public int MaximumCreateNumber { get; set; } = -1;



	public int MaximumCreateTime { get; set; } = -1;



	public int CreationFrequency { get; set; } = -1;



	public string CreationPos { get; set; }



	public string CreateAreaSize { get; set; }



	public string CreatePosCorrect { get; set; }



	public string CreateAreaRotationAngle { get; set; }



	public string HowToCreateObject { get; set; }



	public string RotationAngle { get; set; }



	public string RotationAngleVariable { get; set; }



	public string RotationAngleRangeType { get; set; }



	public string RotationRandomAngle { get; set; }



	public string ChangingType { get; set; }



	public int ChangingTerm { get; set; } = -1;



	public int KeepChanging { get; set; } = -1;



	public string TransparentValue { get; set; }



	public string ExpansionRate { get; set; }



	public string ObjectType { get; set; }



	public List<string> Objects { get; set; } = new List<string>();



	public int DisplayEffectRate { get; set; } = -1;



	public int ImageRandomRotate { get; set; } = -1;



	public int ImageRandomScale { get; set; } = -1;



	public string Layer { get; set; }



	public string RandomRange { get; set; }



	public string Rectangle { get; set; }



	public string StartSound { get; set; }



	public static ParticleFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new ParticleFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		ParticleFile particleFile = new ParticleFile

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

			case 9:

				switch (text2[0])

				{

				case 'm':

					if (text2 == "move type")

					{

						particleFile.MoveType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'l':

					if (text2 == "life time")

					{

						particleFile.LifeTime = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "rectangle")

					{

						particleFile.Rectangle = text;

					}

					break;

				}

				break;

			case 15:

				switch (text2[14])

				{

				case '1':

					if (text2 == "move variable 1")

					{

						particleFile.MoveVariable1 = text;

					}

					break;

				case '2':

					if (text2 == "move variable 2")

					{

						particleFile.MoveVariable2 = text;

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "landing type")

					{

						particleFile.LandingType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (text2 == "creation pos")

					{

						particleFile.CreationPos = text;

					}

					break;

				case 'r':

					if (text2 == "random range")

					{

						particleFile.RandomRange = text;

					}

					break;

				}

				break;

			case 6:

				switch (text2[0])

				{

				case 'x':

					if (text2 == "x axis")

					{

						particleFile.XAxis = text;

					}

					break;

				case 'y':

					if (text2 == "y axis")

					{

						particleFile.YAxis = text;

					}

					break;

				case 'z':

					if (text2 == "z axis")

					{

						particleFile.ZAxis = text;

					}

					break;

				case 'o':

					if (text2 == "object")

					{

						particleFile.Objects.Add(text);

					}

					break;

				}

				break;

			case 21:

				switch (text2[0])

				{

				case 'm':

					if (text2 == "maximum create number")

					{

						particleFile.MaximumCreateNumber = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "rotation random angle")

					{

						particleFile.RotationRandomAngle = text;

					}

					break;

				}

				break;

			case 19:

				switch (text2[0])

				{

				case 'm':

					if (text2 == "maximum create time")

					{

						particleFile.MaximumCreateTime = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "display effect rate")

					{

						particleFile.DisplayEffectRate = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "image random rotate")

					{

						particleFile.ImageRandomRotate = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 18:

				switch (text2[5])

				{

				case 'i':

					if (text2 == "creation frequency")

					{

						particleFile.CreationFrequency = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "create pos correct")

					{

						particleFile.CreatePosCorrect = text;

					}

					break;

				case ' ':

					if (text2 == "image random scale")

					{

						particleFile.ImageRandomScale = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 14:

				switch (text2[0])

				{

				case 'r':

					if (text2 == "rotation angle")

					{

						particleFile.RotationAngle = text;

					}

					break;

				case 'e':

					if (text2 == "expansion rate")

					{

						particleFile.ExpansionRate = text;

					}

					break;

				}

				break;

			case 13:

				switch (text2[10])

				{

				case 'y':

					if (text2 == "changing type")

					{

						particleFile.ChangingType = text;

					}

					break;

				case 'e':

					if (text2 == "changing term")

					{

						particleFile.ChangingTerm = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "keep changing")

					{

						particleFile.KeepChanging = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 11:

				switch (text2[0])

				{

				case 'o':

					if (text2 == "object type")

					{

						particleFile.ObjectType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 's':

					if (text2 == "start sound")

					{

						particleFile.StartSound = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 7:

				if (text2 == "gravity")

				{

					particleFile.Gravity = PvfModelBase.ParseInt(text);

				}

				break;

			case 16:

				if (text2 == "create area size")

				{

					particleFile.CreateAreaSize = text;

				}

				break;

			case 26:

				if (text2 == "create area rotation angle")

				{

					particleFile.CreateAreaRotationAngle = text;

				}

				break;

			case 20:

				if (text2 == "how to create object")

				{

					particleFile.HowToCreateObject = text;

				}

				break;

			case 23:

				if (text2 == "rotation angle variable")

				{

					particleFile.RotationAngleVariable = text;

				}

				break;

			case 25:

				if (text2 == "rotation angle range type")

				{

					particleFile.RotationAngleRangeType = text;

				}

				break;

			case 17:

				if (text2 == "transparent value")

				{

					particleFile.TransparentValue = text;

				}

				break;

			case 5:

				if (text2 == "layer")

				{

					particleFile.Layer = PvfModelBase.StripBacktick(text);

				}

				break;

			}

		}

		return particleFile;

	}

}

