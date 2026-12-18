

namespace PvfLib;



public class AttackFile : PvfModelBase

{

	public string AttackType { get; set; }



	public string ElementalProperty { get; set; }



	public string DamageReaction { get; set; }



	public int WeaponDamageApply { get; set; } = -1;



	public int AttackEnemy { get; set; } = -1;



	public int AttackFriend { get; set; } = -1;



	public int AttackMyself { get; set; } = -1;



	public string HitInfo { get; set; }



	public string HitWav { get; set; }



	public string AttackDirection { get; set; }



	public int PushAside { get; set; } = -1;



	public int LiftUp { get; set; } = -1;



	public int KnuckBack { get; set; } = -1;



	public int DamageBonus { get; set; } = -1;



	public int AbsoluteDamage { get; set; } = -1;



	public int IgnoreDefense { get; set; } = -1;



	public int IgnoreWeight { get; set; } = -1;



	public string MonsterDamageRate { get; set; }



	public string ActiveStatus { get; set; }



	public bool HasStuck { get; set; }



	public bool HasStun { get; set; }



	public bool NoBlood { get; set; }



	public bool HasBlood { get; set; }



	public string Pvp { get; set; }



	public static AttackFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new AttackFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		AttackFile attackFile = new AttackFile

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

			case 15:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "damage reaction")

					{

						attackFile.DamageReaction = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'a':

					if (text2 == "absolute damage")

					{

						attackFile.AbsoluteDamage = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 19:

				switch (text2[0])

				{

				case 'w':

					if (text2 == "weapon damage apply")

					{

						attackFile.WeaponDamageApply = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "monster damage rate")

					{

						attackFile.MonsterDamageRate = text;

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "attack enemy")

					{

						attackFile.AttackEnemy = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "damage bonus")

					{

						attackFile.DamageBonus = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 13:

				switch (text2[7])

				{

				case 'f':

					if (text2 == "attack friend")

					{

						attackFile.AttackFriend = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "attack myself")

					{

						attackFile.AttackMyself = PvfModelBase.ParseInt(text);

					}

					break;

				case 'w':

					if (text2 == "ignore weight")

					{

						attackFile.IgnoreWeight = PvfModelBase.ParseInt(text);

					}

					break;

				case 's':

					if (text2 == "active status")

					{

						attackFile.ActiveStatus = text;

					}

					break;

				}

				break;

			case 8:

				switch (text2[0])

				{

				case 'h':

					if (text2 == "hit info")

					{

						attackFile.HitInfo = text;

					}

					break;

				case 'n':

					if (text2 == "no blood")

					{

						attackFile.NoBlood = true;

					}

					break;

				}

				break;

			case 7:

				switch (text2[0])

				{

				case 'h':

					if (text2 == "hit wav")

					{

						attackFile.HitWav = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'l':

					if (text2 == "lift up")

					{

						attackFile.LiftUp = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "push aside")

					{

						attackFile.PushAside = PvfModelBase.ParseInt(text);

					}

					break;

				case 'k':

					if (text2 == "knuck back")

					{

						attackFile.KnuckBack = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 's':

					if (text2 == "stuck")

					{

						attackFile.HasStuck = true;

					}

					break;

				case 'b':

					if (text2 == "blood")

					{

						attackFile.HasBlood = true;

					}

					break;

				}

				break;

			case 11:

				if (text2 == "attack type")

				{

					attackFile.AttackType = PvfModelBase.StripBacktick(text);

				}

				break;

			case 18:

				if (text2 == "elemental property")

				{

					attackFile.ElementalProperty = PvfModelBase.StripBacktick(text);

				}

				break;

			case 16:

				if (text2 == "attack direction")

				{

					attackFile.AttackDirection = PvfModelBase.StripBacktick(text);

				}

				break;

			case 14:

				if (text2 == "ignore defense")

				{

					attackFile.IgnoreDefense = PvfModelBase.ParseInt(text);

				}

				break;

			case 4:

				if (text2 == "stun")

				{

					attackFile.HasStun = true;

				}

				break;

			case 3:

				if (text2 == "pvp")

				{

					attackFile.Pvp = text;

				}

				break;

			}

		}

		return attackFile;

	}

}

