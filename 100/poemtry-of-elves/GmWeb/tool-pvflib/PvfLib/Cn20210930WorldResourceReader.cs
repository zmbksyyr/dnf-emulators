using System;

using System.Collections.Generic;

using System.Collections.Immutable;

using System.IO;

using System.Linq;

using System.Runtime.CompilerServices;

using System.Security.Cryptography;

using System.Text;



namespace PvfLib;



public sealed class Cn20210930WorldResourceReader

{

	private sealed class Index : IEquatable<Index>

	{

		[CompilerGenerated]

		private string Sha256__BackingField;



		[CompilerGenerated]

		private Dictionary<int, string> Entries__BackingField;



		[CompilerGenerated]

		private Type EqualityContract

		{

			[CompilerGenerated]

			get

			{

				return typeof(Index);

			}

		}



		public string Sha256

		{

			[CompilerGenerated]

			get

			{

				return Sha256__BackingField;

			}

			[CompilerGenerated]

			set

			{

				Sha256__BackingField = value;

			}

		}



		public Dictionary<int, string> Entries

		{

			[CompilerGenerated]

			get

			{

				return Entries__BackingField;

			}

			[CompilerGenerated]

			set

			{

				Entries__BackingField = value;

			}

		}



		public Index(string Sha256, Dictionary<int, string> Entries)

		{

			this.Sha256__BackingField = Sha256;

			this.Entries__BackingField = Entries;

		}



		[CompilerGenerated]

		public override string ToString()

		{

			StringBuilder stringBuilder = new StringBuilder();

			stringBuilder.Append("Index");

			stringBuilder.Append(" { ");

			if (A(stringBuilder))

			{

				stringBuilder.Append(' ');

			}

			stringBuilder.Append('}');

			return stringBuilder.ToString();

		}



		[CompilerGenerated]

		private bool A(StringBuilder P_0)

		{

			RuntimeHelpers.EnsureSufficientExecutionStack();

			P_0.Append("Sha256 = ");

			P_0.Append((object?)Sha256);

			P_0.Append(", Entries = ");

			P_0.Append(Entries);

			return true;

		}



		[CompilerGenerated]

		public static bool operator !=(Index? left, Index? right)

		{

			return !(left == right);

		}



		[CompilerGenerated]

		public static bool operator ==(Index? left, Index? right)

		{

			if ((object)left != right)

			{

				return left?.Equals(right) ?? false;

			}

			return true;

		}



		[CompilerGenerated]

		public override int GetHashCode()

		{

			return (EqualityComparer<Type>.Default.GetHashCode(EqualityContract) * -1521134295 + EqualityComparer<string>.Default.GetHashCode(Sha256__BackingField)) * -1521134295 + EqualityComparer<Dictionary<int, string>>.Default.GetHashCode(Entries__BackingField);

		}



		[CompilerGenerated]

		public override bool Equals(object? obj)

		{

			return Equals(obj as Index);

		}



		[CompilerGenerated]

		public bool Equals(Index? other)

		{

			if ((object)this != other)

			{

				if ((object)other != null && EqualityContract == other.EqualityContract && EqualityComparer<string>.Default.Equals(Sha256__BackingField, other.Sha256__BackingField))

				{

					return EqualityComparer<Dictionary<int, string>>.Default.Equals(Entries__BackingField, other.Entries__BackingField);

				}

				return false;

			}

			return true;

		}



		[CompilerGenerated]

		private Index(Index original)

		{

			Sha256__BackingField = original.Sha256__BackingField;

			Entries__BackingField = original.Entries__BackingField;

		}



		[CompilerGenerated]

		public void Deconstruct(out string Sha256, out Dictionary<int, string> Entries)

		{

			Sha256 = this.Sha256;

			Entries = this.Entries;

		}

	}



	public const string ChannelInfoPath = "etc/channel_info.etc";



	public const string ChannelNamesPath = "etc/channel_info.chn.str";



	private readonly PvfArchive archive;



	private readonly Dictionary<string, Index> indexes = new Dictionary<string, Index>(StringComparer.OrdinalIgnoreCase);



	private readonly Dictionary<(string Path, string Index, string IndexHash, int? Id), CnWorldDocument>? documents;



	public const string TutorialFlowPath = "etc/tutorial/tutorialflow.etc";



	public CnWorldDocument? ReadMapBasicAction(CnMapDefinition map)

	{

		ArgumentNullException.ThrowIfNull(map, "map");

		A();

		bool flag = map.Document.Source.Profile != PvfArchiveProfile.Cn20210930 || map.Document.Source.IndexPath != "list/map.lst";

		if (!flag)

		{

			int? resourceId = map.Document.Source.ResourceId;

			bool flag2 = ((!resourceId.HasValue || resourceId.GetValueOrDefault() <= 0) ? true : false);

			flag = flag2;

		}

		if (flag)

		{

			throw new InvalidDataException("Indexed target MAP source required.");

		}

		CnWorldField[] array = map.Document.Fields.Where((CnWorldField P_0) => P_0.Tag == "[basic action]").ToArray();

		if (array.Length == 0)

		{

			return null;

		}

		if (array.Length != 1 || array[0].Values.Length != 1 || array[0].Values[0].Type != 6 || string.IsNullOrWhiteSpace(array[0].Values[0].Reference))

		{

			throw new InvalidDataException("MAP requires a unique explicit basic ACT reference.");

		}

		string text = B(array[0].Values[0].Reference);

		if (!text.EndsWith(".act", StringComparison.Ordinal))

		{

			throw new InvalidDataException("Explicit .act reference required.");

		}

		string text2 = B(map.Document.Source.Path);

		string text3 = text2.Substring(0, text2.LastIndexOf('/') + 1) + text;

		string[] array2 = (from P_0 in new string[2] { text3, text }.Distinct(StringComparer.Ordinal)

			where archive.FindFileIndex(P_0) >= 0

			select P_0).ToArray();

		if (array2.Length != 1)

		{

			throw new InvalidDataException("Missing or ambiguous basic ACT source.");

		}

		return A(array2[0], "", "", null);

	}



	private static bool A(ImmutableArray<CnWorldToken> values, ref int P_1, out string P_2, out int? P_3, out ImmutableArray<string> affixes)

	{

		P_2 = "";

		P_3 = null;

		affixes = ImmutableArray<string>.Empty;

		bool flag = P_1 >= values.Length || values[P_1].Type != 6;

		string reference;

		if (!flag)

		{

			reference = values[P_1].Reference;

			bool flag2 = ((reference == "[normal]" || reference == "[boss]" || reference == "[champion]" || reference == "[super champion]") ? true : false);

			flag = !flag2;

		}

		if (flag)

		{

			return false;

		}

		P_2 = values[P_1++].Reference;

		reference = P_2;

		if ((reference == "[normal]" || reference == "[boss]") ? true : false)

		{

			return true;

		}

		if (P_1 >= values.Length || values[P_1].Type != 0)

		{

			return false;

		}

		int value = values[P_1++].Value;

		P_3 = value;

		if (value <= 0)

		{

			return true;

		}

		if (value > values.Length - P_1)

		{

			return false;

		}

		ImmutableArray<string>.Builder builder = ImmutableArray.CreateBuilder<string>(value);

		for (int i = 0; i < value; i++)

		{

			CnWorldToken cnWorldToken = values[P_1++];

			byte type = cnWorldToken.Type;

			flag = (uint)(type - 6) <= 1u;

			if (!flag || cnWorldToken.Reference == null)

			{

				return false;

			}

			builder.Add(cnWorldToken.Reference);

		}

		affixes = builder.MoveToImmutable();

		return true;

	}



	private static ImmutableArray<CnMapAiCharacter> A(CnWorldDocument P_0, List<CnWorldIssue> P_1)

	{

		ImmutableArray<CnWorldToken> immutableArray = A(P_0.Fields, "[ai character]", P_1);

		ImmutableArray<CnMapAiCharacter>.Builder builder = ImmutableArray.CreateBuilder<CnMapAiCharacter>();

		int num;

		for (num = 0; num < immutableArray.Length; num += 2)

		{

			int num2 = num;

			bool flag = immutableArray.Length - num2 < 8 || immutableArray.Skip(num2).Take(4).Any((CnWorldToken cnWorldToken) => cnWorldToken.Type != 0) || immutableArray[num2].Value <= 0 || immutableArray[num2 + 4].Type != 6;

			bool flag2;

			if (!flag)

			{

				string reference = immutableArray[num2 + 4].Reference;

				flag2 = ((reference == "[character]" || reference == "[monster]") ? true : false);

				flag = !flag2;

			}

			if (flag)

			{

				P_1.Add(A("ai-character-record", immutableArray[num2], "Incomplete APC template/position/team source."));

				break;

			}

			num = num2 + 5;

			flag = !A(immutableArray, ref num, out string typeToken, out int? championAffixCount, out ImmutableArray<string> affixes) || immutableArray.Length - num < 2 || immutableArray[num].Type != 0;

			if (!flag)

			{

				int value = immutableArray[num].Value;

				bool flag3 = ((value < 0 || value > 255) ? true : false);

				flag = flag3;

			}

			flag2 = flag || immutableArray[num + 1].Type != 0;

			if (!flag2)

			{

				int value = immutableArray[num + 1].Value;

				bool flag3 = ((value < 0 || value > 255) ? true : false);

				flag2 = flag3;

			}

			if (flag2)

			{

				P_1.Add(A("ai-character-record", immutableArray[num2], "Incomplete APC type, champion affixes or native tail bytes."));

				break;

			}

			builder.Add(new CnMapAiCharacter(immutableArray[num2].Value, immutableArray[num2 + 1].Value, immutableArray[num2 + 2].Value, immutableArray[num2 + 3].Value, immutableArray[num2 + 4].Reference, typeToken, (byte)immutableArray[num].Value, (byte)immutableArray[num + 1].Value, immutableArray[num2].ByteOffset)

			{

				ChampionAffixCount = championAffixCount,

				ChampionAffixes = affixes

			});

		}

		return builder.ToImmutable();

	}



	public CnChannelCatalogDefinition ReadChannelInfo()

	{

		CnWorldDocument document = A("etc/channel_info.etc", "", "", null);

		int num = archive.FindFileIndex("etc/channel_info.chn.str");

		if (num < 0)

		{

			throw new InvalidDataException("CN channel names entry unavailable.");

		}

		byte[] fileRawData = archive.GetFileRawData(num);

		CnWorldSource namesSource = new CnWorldSource(PvfArchiveProfile.Cn20210930, "", "", null, "etc/channel_info.chn.str", fileRawData.Length, Convert.ToHexString(SHA256.HashData(fileRawData)));

		CnChannelCatalogDefinition result = ParseChannelInfo(document, namesSource, archive.GetFileContent(num));

		A();

		return result;

	}



	public static CnChannelCatalogDefinition ParseChannelInfo(CnWorldDocument document, CnWorldSource namesSource, string namesText)

	{

		ArgumentNullException.ThrowIfNull(document, "document");

		ArgumentNullException.ThrowIfNull(namesSource, "namesSource");

		ArgumentNullException.ThrowIfNull(namesText, "namesText");

		if (document.Source.Profile != PvfArchiveProfile.Cn20210930 || document.Source.Path != "etc/channel_info.etc" || namesSource.Profile != PvfArchiveProfile.Cn20210930 || namesSource.Path != "etc/channel_info.chn.str")

		{

			throw new InvalidDataException("Explicit CN channel script and localized-name sources required.");

		}

		ImmutableArray<CnWorldToken> tokens = document.Tokens;

		if (tokens.IsDefaultOrEmpty || document.Source.PayloadBytes != checked(tokens.Length * 5))

		{

			throw A(document, 0, "Channel source is empty or has inconsistent token width.");

		}

		for (int i = 0; i < tokens.Length; i++)

		{

			if (tokens[i].ByteOffset != i * 5)

			{

				throw A(document, tokens[i].ByteOffset, "Noncontiguous channel source offsets.");

			}

		}

		Dictionary<string, (string, int)> names = A(namesText);

		ImmutableArray<CnChannelDungeonCategory>.Builder builder = ImmutableArray.CreateBuilder<CnChannelDungeonCategory>();

		ImmutableArray<CnChannelGroup>.Builder builder2 = ImmutableArray.CreateBuilder<CnChannelGroup>();

		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);

		HashSet<int> hashSet2 = new HashSet<int>();

		int num = 0;

		while (num < tokens.Length)

		{

			int num2 = num;

			if (A(tokens[num], "[dungeon]"))

			{

				num++;

				A(document, num, 6);

				string text = A(document, tokens[num++]);

				A(document, num, 8);

				CnChannelName name = A(document, tokens[num++], names);

				if (text == "[none]" || !hashSet.Add(text))

				{

					throw A(document, tokens[num2].ByteOffset, "Reserved or duplicate dungeon category.");

				}

				ImmutableArray<int>.Builder builder3 = ImmutableArray.CreateBuilder<int>();

				HashSet<int> hashSet3 = new HashSet<int>();

				while (num < tokens.Length && !A(tokens[num], "[/dungeon]"))

				{

					A(document, num, 0);

					if (tokens[num].Value <= 0 || !hashSet3.Add(tokens[num].Value))

					{

						throw A(document, tokens[num].ByteOffset, "Nonpositive or duplicate category dungeon ID.");

					}

					builder3.Add(tokens[num++].Value);

				}

				if (num == tokens.Length || builder3.Count == 0)

				{

					throw A(document, tokens[num2].ByteOffset, "Empty or unclosed dungeon category.");

				}

				num++;

				builder.Add(new CnChannelDungeonCategory(builder.Count, tokens[num2].ByteOffset, num * 5, text, name, builder3.ToImmutable(), tokens.Slice(num2, num - num2)));

				continue;

			}

			if (A(tokens[num], "[server]"))

			{

				num++;

				A(document, num, 0);

				int value = tokens[num++].Value;

				if (value <= 0 || !hashSet2.Add(value))

				{

					throw A(document, tokens[num2].ByteOffset, "Nonpositive or duplicate channel group.");

				}

				ImmutableArray<CnChannelDefinition>.Builder builder4 = ImmutableArray.CreateBuilder<CnChannelDefinition>();

				HashSet<int> hashSet4 = new HashSet<int>();

				while (num < tokens.Length && !A(tokens[num], "[/server]"))

				{

					int num3 = num;

					if (tokens.Length - num < 15)

					{

						throw A(document, tokens[num].ByteOffset, "Incomplete 15-token channel row.");

					}

					A(document, num, 0);

					int value2 = tokens[num++].Value;

					if (value2 <= 0 || !hashSet4.Add(value2))

					{

						throw A(document, tokens[num3].ByteOffset, "Nonpositive or duplicate channel ID within group.");

					}

					A(document, num, 8);

					CnChannelName name2 = A(document, tokens[num++], names);

					A(document, num, 0);

					int value3 = tokens[num++].Value;

					if (value3 < 0)

					{

						throw A(document, tokens[num - 1].ByteOffset, "Negative resource channel type.");

					}

					A(document, num, 6);

					string dungeonTag = A(document, tokens[num++]);

					ImmutableArray<CnChannelNumber>.Builder builder5 = ImmutableArray.CreateBuilder<CnChannelNumber>(11);

					int num4 = 0;

					while (num4 < 11)

					{

						CnWorldToken cnWorldToken = tokens[num];

						byte type = cnWorldToken.Type;

						bool flag = ((type == 0 || type == 2) ? true : false);

						if (!flag || cnWorldToken.Reference != null || (cnWorldToken.Type == 2 && !float.IsFinite(BitConverter.Int32BitsToSingle(cnWorldToken.Value))))

						{

							throw A(document, cnWorldToken.ByteOffset, "Channel numeric tail requires an integer or finite float token.");

						}

						builder5.Add(new CnChannelNumber(cnWorldToken.Type, cnWorldToken.Value, cnWorldToken.ByteOffset));

						num4++;

						num++;

					}

					builder4.Add(new CnChannelDefinition(builder4.Count, tokens[num3].ByteOffset, num * 5, value2, name2, value3, dungeonTag, builder5.ToImmutable(), tokens.Slice(num3, 15)));

				}

				if (num == tokens.Length || builder4.Count == 0)

				{

					throw A(document, tokens[num2].ByteOffset, "Empty or unclosed channel group.");

				}

				num++;

				builder2.Add(new CnChannelGroup(builder2.Count, tokens[num2].ByteOffset, num * 5, value, builder4.ToImmutable(), tokens.Slice(num2, num - num2)));

				continue;

			}

			throw A(document, tokens[num].ByteOffset, "Unknown channel scope or values outside a scope.");

		}

		if (builder.Count == 0 || builder2.Count == 0)

		{

			throw A(document, 0, "Channel source requires categories and server groups.");

		}

		foreach (CnChannelDefinition item in builder2.SelectMany((CnChannelGroup P_0) => P_0.Channels))

		{

			if (item.DungeonTag != "[none]" && !hashSet.Contains(item.DungeonTag))

			{

				throw A(document, item.ByteOffset, "Channel references an undeclared dungeon category.");

			}

		}

		CnWorldDocument cnWorldDocument = document._003CClone_003E_0024();

		cnWorldDocument.Fields = A(tokens);

		return new CnChannelCatalogDefinition(cnWorldDocument, namesSource, builder.ToImmutable(), builder2.ToImmutable());

	}



	private static bool A(CnWorldToken P_0, string P_1)

	{

		if (P_0.Type == 3)

		{

			return P_0.Reference == P_1;

		}

		return false;

	}



	private static void A(CnWorldDocument P_0, int P_1, byte P_2)

	{

		if (P_1 >= P_0.Tokens.Length || P_0.Tokens[P_1].Type != P_2 || (P_2 == 0 && P_0.Tokens[P_1].Reference != null))

		{

			throw A(P_0, P_1 * 5, "Unexpected or missing channel token kind.");

		}

	}



	private static string A(CnWorldDocument P_0, CnWorldToken P_1)

	{

		string reference = P_1.Reference;

		if (reference != null && reference.Length >= 3 && reference[0] == '[')

		{

			if (reference[reference.Length - 1] == ']' && reference.IndexOfAny(new char[4] { '\0', '\r', '\n', '`' }) < 0)

			{

				return reference;

			}

		}

		throw A(P_0, P_1.ByteOffset, "Invalid channel category literal.");

	}



	private static CnChannelName A(CnWorldDocument P_0, CnWorldToken P_1, Dictionary<string, (string Value, int Line)> names)

	{

		string reference = P_1.Reference;

		if (reference == null || !reference.StartsWith("<4::", StringComparison.Ordinal) || !reference.EndsWith(">", StringComparison.Ordinal))

		{

			throw A(P_0, P_1.ByteOffset, "Only the exact channel namespace-4 name reference is supported.");

		}

		string text = reference.Substring(4, reference.Length - 5);

		if (!names.TryGetValue(text, out (string, int) value))

		{

			throw A(P_0, P_1.ByteOffset, "Missing channel localized-name key: " + text);

		}

		return new CnChannelName(reference, text, value.Item1, value.Item2);

	}



	private static Dictionary<string, (string Value, int Line)> A(string P_0)

	{

		P_0 = P_0.TrimEnd('\0');

		if (P_0.IndexOf('\0') >= 0)

		{

			throw new InvalidDataException("Interior NUL in channel names.");

		}

		Dictionary<string, (string, int)> dictionary = new Dictionary<string, (string, int)>(StringComparer.Ordinal);

		using StringReader stringReader = new StringReader(P_0);

		int num = 0;

		string text;

		while ((text = stringReader.ReadLine()) != null)

		{

			num++;

			if (!string.IsNullOrWhiteSpace(text) && !text.TrimStart().StartsWith("//", StringComparison.Ordinal))

			{

				int num2 = text.IndexOf('>');

				if (num2 <= 0)

				{

					throw new InvalidDataException("Malformed channel name line " + num);

				}

				string text2 = text.Substring(0, num2);

				string text3 = text.Substring(num2 + 1);

				if (text2.Any((char c) =>

				{

					bool flag;

					switch (c)

					{

					case '0':

					case '1':

					case '2':

					case '3':

					case '4':

					case '5':

					case '6':

					case '7':

					case '8':

					case '9':

					case 'A':

					case 'B':

					case 'C':

					case 'D':

					case 'E':

					case 'F':

					case 'G':

					case 'H':

					case 'I':

					case 'J':

					case 'K':

					case 'L':

					case 'M':

					case 'N':

					case 'O':

					case 'P':

					case 'Q':

					case 'R':

					case 'S':

					case 'T':

					case 'U':

					case 'V':

					case 'W':

					case 'X':

					case 'Y':

					case 'Z':

					case '_':

					case 'a':

					case 'b':

					case 'c':

					case 'd':

					case 'e':

					case 'f':

					case 'g':

					case 'h':

					case 'i':

					case 'j':

					case 'k':

					case 'l':

					case 'm':

					case 'n':

					case 'o':

					case 'p':

					case 'q':

					case 'r':

					case 's':

					case 't':

					case 'u':

					case 'v':

					case 'w':

					case 'x':

					case 'y':

					case 'z':

						flag = true;

						break;

					default:

						flag = false;

						break;

					}

					return !flag;

				}) || string.IsNullOrWhiteSpace(text3) || !dictionary.TryAdd(text2, (text3, num)))

				{

					throw new InvalidDataException("Invalid or duplicate channel name key at line " + num);

				}

			}

		}

		if (dictionary.Count == 0)

		{

			throw new InvalidDataException("No channel localized names.");

		}

		return dictionary;

	}



	public CnWorldDocument ReadCinematic(int id)

	{

		if (id <= 0)

		{

			throw new ArgumentOutOfRangeException("id");

		}

		A();

		if (!indexes.TryGetValue("list/cinematic.lst", out Index value))

		{

			CnWorldDocument cnWorldDocument = A("list/cinematic.lst", "", "", null);

			if (cnWorldDocument.Tokens.Length % 2 != 0)

			{

				throw A(cnWorldDocument, 0, "Odd cinematic index token count.");

			}

			Dictionary<int, string> dictionary = new Dictionary<int, string>();

			for (int i = 0; i < cnWorldDocument.Tokens.Length; i += 2)

			{

				CnWorldToken cnWorldToken = cnWorldDocument.Tokens[i];

				CnWorldToken cnWorldToken2 = cnWorldDocument.Tokens[i + 1];

				if (cnWorldToken.Type != 0 || cnWorldToken.Value < 0 || cnWorldToken2.Type != 6 || string.IsNullOrWhiteSpace(cnWorldToken2.Reference))

				{

					throw A(cnWorldDocument, cnWorldToken.ByteOffset, "Cinematic index requires nonnegative ID and type6 path.");

				}

				string text = cnWorldToken2.Reference.Replace('\\', '/');

				if (text.StartsWith('/') || text.EndsWith('/'))

				{

					throw A(cnWorldDocument, cnWorldToken2.ByteOffset, "Cinematic path must be archive-relative, with no empty endpoint.");

				}

				string text2 = B(string.Join("/", text.Split('/', StringSplitOptions.RemoveEmptyEntries)));

				if (!text2.EndsWith(".cmt", StringComparison.Ordinal))

				{

					throw A(cnWorldDocument, cnWorldToken2.ByteOffset, "Cinematic index must name an explicit .cmt entry.");

				}

				if (!dictionary.TryAdd(cnWorldToken.Value, text2))

				{

					throw A(cnWorldDocument, cnWorldToken.ByteOffset, "Duplicate cinematic ID in authoritative index.");

				}

			}

			value = new Index(cnWorldDocument.Source.PayloadSha256, dictionary);

			indexes.Add("list/cinematic.lst", value);

		}

		if (!value.Entries.TryGetValue(id, out string value2))

		{

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(15, 2);

			defaultInterpolatedStringHandler.AppendLiteral("CN ");

			defaultInterpolatedStringHandler.AppendFormatted("list/cinematic.lst");

			defaultInterpolatedStringHandler.AppendLiteral(" has no id ");

			defaultInterpolatedStringHandler.AppendFormatted(id);

			defaultInterpolatedStringHandler.AppendLiteral(".");

			throw new KeyNotFoundException(defaultInterpolatedStringHandler.ToStringAndClear());

		}

		return A(value2, "list/cinematic.lst", value.Sha256, id);

	}



	public Cn20210930WorldResourceReader(PvfArchive archive)

		: this(archive, cacheDocuments: false)

	{

	}



	public Cn20210930WorldResourceReader(PvfArchive archive, bool cacheDocuments)

	{

		this.archive = archive ?? throw new ArgumentNullException("archive");

		A();

		if (cacheDocuments)

		{

			documents = new Dictionary<(string, string, string, int?), CnWorldDocument>();

		}

	}



	public CnTownDefinition ReadTown(int id)

	{

		CnWorldDocument cnWorldDocument = A("town", id);

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		List<CnTownArea> list2 = new List<CnTownArea>();

		foreach (ImmutableArray<CnWorldToken> item in A(cnWorldDocument.Tokens, "[area]", "[/area]"))

		{

			if (item.Length < 4 || item[1].Type != 0 || item[2].Type != 6)

			{

				throw A(cnWorldDocument, item[0].ByteOffset, "Malformed town area identity/path.");

			}

			List<CnWorldIssue> list3 = new List<CnWorldIssue>();

			string text = B(item[2].Reference ?? "");

			if (!text.StartsWith("map/", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("commonmap/", StringComparison.OrdinalIgnoreCase) && archive.FindFileIndex(text) < 0)

			{

				text = "map/" + text;

			}

			a(text);

			(CnWorldToken, int)[] array = item.Select((CnWorldToken P_0, int P_1) => (t: P_0, i: P_1)).Where(((CnWorldToken t, int i) x) =>

			{

				byte type = x.t.Type;

				bool flag = ((type == 3 || type == 6) ? true : false);

				bool flag2 = flag;

				if (flag2)

				{

					string reference = x.t.Reference;

					bool flag3 = ((reference == "[normal]" || reference == "[gate]" || reference == "[dungeon gate]") ? true : false);

					flag2 = flag3;

				}

				return flag2;

			}).ToArray();

			string text2 = null;

			ImmutableArray<int> typeArguments = ImmutableArray<int>.Empty;

			if (array.Length != 1)

			{

				list3.Add(A("area-type", item[0], "Expected exactly one supported area type."));

			}

			else

			{

				(CnWorldToken, int) tuple = array[0];

				text2 = tuple.Item1.Reference;

				CnWorldToken[] source = item.Skip(tuple.Item2 + 1).TakeWhile((CnWorldToken P_0) => P_0.Type != 3).ToArray();

				if (source.Any((CnWorldToken P_0) => P_0.Type != 0))

				{

					list3.Add(A("area-type-arguments", tuple.Item1, "Non-integer type arguments."));

				}

				else

				{

					typeArguments = source.Select((CnWorldToken P_0) => P_0.Value).ToImmutableArray();

				}

				bool num;

				if (!(text2 == "[gate]"))

				{

					if (!(text2 == "[dungeon gate]"))

					{

						goto IL_0381;

					}

					num = typeArguments.IsDefaultOrEmpty;

				}

				else

				{

					num = typeArguments.Length != 2;

				}

				if (num)

				{

					list3.Add(A("area-type-arity", tuple.Item1, "Unexpected argument count; retain raw scope."));

				}

			}

			goto IL_0381;

			IL_0381:

			ImmutableArray<CnWorldToken>[] array2 = A(item, "[permission]", "[/permission]").ToArray();

			CnTownPermission permission = null;

			if (array2.Length > 1)

			{

				list3.Add(A("permission-count", item[0], "Repeated permission scopes require explicit interpretation."));

			}

			else if (array2.Length == 1)

			{

				ImmutableArray<CnWorldToken> immutableArray = array2[0];

				ImmutableArray<CnWorldField> immutableArray2 = A(immutableArray);

				List<CnWorldIssue> list4 = new List<CnWorldIssue>();

				int? needLevel = B(immutableArray2, "[need level]", list4);

				ImmutableArray<int> needQuests = a(immutableArray2, "[need quest]", list4);

				ImmutableArray<int> needQuestsOr = a(immutableArray2, "[need quest or]", list4);

				ImmutableArray<int> exceptQuests = a(immutableArray2, "[except quest]", list4);

				ImmutableArray<int> offQuests = a(immutableArray2, "[off quest]", list4);

				ImmutableArray<int> inProgressQuests = a(immutableArray2, "[in progress quest]", list4);

				foreach (CnWorldField item2 in immutableArray2.Where((CnWorldField P_0) =>

				{

					string tag = P_0.Tag;

					bool flag;

					if (tag != null)

					{

						switch (tag.Length)

						{

						case 12:

						{

							char c = tag[1];

							if (c != '/')

							{

								if (c != 'n')

								{

									if (c != 'p' || !(tag == "[permission]"))

									{

										break;

									}

								}

								else if (!(tag == "[need level]") && !(tag == "[need quest]"))

								{

									break;

								}

							}

							else if (!(tag == "[/off quest]"))

							{

								break;

							}

							goto IL_0234;

						}

						case 13:

						{

							char c = tag[2];

							if (c != 'n')

							{

								if (c != 'p' || !(tag == "[/permission]"))

								{

									break;

								}

							}

							else if (!(tag == "[/need quest]"))

							{

								break;

							}

							goto IL_0234;

						}

						case 15:

						{

							char c = tag[1];

							if (c != '/')

							{

								if (c != 'n' || !(tag == "[need quest or]"))

								{

									break;

								}

							}

							else if (!(tag == "[/except quest]"))

							{

								break;

							}

							goto IL_0234;

						}

						case 16:

							if (!(tag == "[/need quest or]"))

							{

								break;

							}

							goto IL_0234;

						case 14:

							if (!(tag == "[except quest]"))

							{

								break;

							}

							goto IL_0234;

						case 11:

							if (!(tag == "[off quest]"))

							{

								break;

							}

							goto IL_0234;

						case 19:

							if (!(tag == "[in progress quest]"))

							{

								break;

							}

							goto IL_0234;

						case 20:

							{

								if (!(tag == "[/in progress quest]"))

								{

									break;

								}

								goto IL_0234;

							}

							IL_0234:

							flag = true;

							goto IL_024b;

						}

					}

					flag = false;

					goto IL_024b;

					IL_024b:

					return !flag;

				}))

				{

					list4.Add(new CnWorldIssue("permission-field", item2.ByteOffset, item2.Tag + " is retained, not evaluated."));

				}

				permission = new CnTownPermission(needLevel, needQuests, immutableArray, list4.ToImmutableArray())

				{

					NeedQuestsOr = needQuestsOr,

					ExceptQuests = exceptQuests,

					OffQuests = offQuests,

					InProgressQuests = inProgressQuests

				};

			}

			A(A(item), list3);

			list2.Add(new CnTownArea(item[1].Value, text, text2, typeArguments, permission, item, list3.ToImmutableArray()));

		}

		if (list2.Count == 0 || list2.Select((CnTownArea P_0) => P_0.Id).Distinct().Count() != list2.Count)

		{

			throw A(cnWorldDocument, 0, "Missing or duplicate town area IDs.");

		}

		A(cnWorldDocument.Fields, list);

		return new CnTownDefinition(cnWorldDocument, B(cnWorldDocument.Fields, "[dungeon what must be cleared]", list), list2.ToImmutableArray(), list.ToImmutableArray());

	}



	public CnDungeonDefinition ReadDungeon(int id)

	{

		CnWorldDocument cnWorldDocument = A("dungeon", id);

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		(CnWorldField, int)[] array = (from x in cnWorldDocument.Fields.Select((CnWorldField P_0, int P_1) => (f: P_0, i: P_1))

			where x.f.Tag == "[maze info]"

			select x).ToArray();

		ImmutableArray<CnWorldField> fields = cnWorldDocument.Fields.Take((array.Length == 0) ? cnWorldDocument.Fields.Length : array[0].Item2).ToImmutableArray();

		List<CnDungeonMaze> list2 = new List<CnDungeonMaze>();

		for (int num = 0; num < array.Length; num++)

		{

			int num2 = ((num + 1 < array.Length) ? array[num + 1].Item2 : cnWorldDocument.Fields.Length);

			ImmutableArray<CnWorldField> immutableArray = cnWorldDocument.Fields.Skip(array[num].Item2).Take(num2 - array[num].Item2).ToImmutableArray();

			List<CnWorldIssue> list3 = new List<CnWorldIssue>();

			ImmutableArray<int> size = a(immutableArray, "[size]", list3);

			if (size.Length != 2 || size.Any((int P_0) => P_0 <= 0))

			{

				list3.Add(new CnWorldIssue("maze-size", array[num].Item1.ByteOffset, "Expected two positive dimensions."));

			}

			List<CnMazeMap> list4 = new List<CnMazeMap>();

			ImmutableArray<CnMazeMapSelection> immutableArray2 = A(A(immutableArray, "[map specification]", list3), list3);

			foreach (CnMazeMapSelection item in immutableArray2)

			{

				string kind = item.Kind;

				bool flag = ((kind == "map" || kind == "boss") ? true : false);

				if (!flag || item.Candidates.Length != 1)

				{

					list3.Add(new CnWorldIssue("map-specification", item.ByteOffset, "MAP candidate/layer selection needs an explicit admitted policy; all candidates are retained."));

				}

				else

				{

					list4.Add(new CnMazeMap(item.Kind, item.X, item.Y, item.Candidates[0].MapId, item.ByteOffset));

				}

			}

			if (list4.Count == 0)

			{

				list3.Add(new CnWorldIssue("map-specification-empty", array[num].Item1.ByteOffset, "No projected map records."));

			}

			if (size.Length == 2 && immutableArray2.Any((CnMazeMapSelection P_0) => P_0.X < 0 || P_0.Y < 0 || P_0.X >= size[0] || P_0.Y >= size[1]))

			{

				list3.Add(new CnWorldIssue("map-coordinate", array[num].Item1.ByteOffset, "Map outside the declared grid."));

			}

			if (list4.Select((CnMazeMap P_0) => (X: P_0.X, Y: P_0.Y)).Distinct().Count() != list4.Count)

			{

				list3.Add(new CnWorldIssue("map-coordinate-duplicate", array[num].Item1.ByteOffset, "Repeated grid locations require explicit selection semantics."));

			}

			A(immutableArray, list3, true);

			list2.Add(new CnDungeonMaze(num, array[num].Item1.ByteOffset, (num + 1 < array.Length) ? array[num + 1].Item1.ByteOffset : cnWorldDocument.Source.PayloadBytes, size, b(immutableArray, "[greed]", list3), list4.ToImmutableArray(), a(immutableArray, "[start map]", list3), a(immutableArray, "[boss map]", list3), a(immutableArray, "[quest connection]", list3), immutableArray, list3.ToImmutableArray())

			{

				MapSelections = immutableArray2

			});

		}

		if (list2.Count == 0)

		{

			list.Add(new CnWorldIssue("maze-missing", 0, "No supported maze info blocks."));

		}

		A(fields, list);

		return new CnDungeonDefinition(cnWorldDocument, B(fields, "[minimum required level]", list), B(fields, "[basis level]", list), B(cnWorldDocument.Fields, "[designate dungeon difficulty]", list), list2.ToImmutableArray(), list.ToImmutableArray());

	}



	public CnMapDefinition ReadMap(int id)

	{

		return ProjectMap(A("map", id));

	}



	public CnMapDefinition ReadMapPath(string archiveRelativePath)

	{

		string text = B(archiveRelativePath);

		if (!text.EndsWith(".map", StringComparison.OrdinalIgnoreCase))

		{

			throw new InvalidDataException("Explicit .map archive entry required.");

		}

		return ProjectMap(A(text, "", "", null));

	}



	public CnMonsterDefinition ReadMonster(int id)

	{

		CnWorldDocument cnWorldDocument = A("monster", id);

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		A(cnWorldDocument.Fields, list);

		return new CnMonsterDefinition(cnWorldDocument, list.ToImmutableArray());

	}



	public static CnMapDefinition ProjectMap(CnWorldDocument doc)

	{

		ArgumentNullException.ThrowIfNull(doc, "doc");

		if (doc.Source.Profile != PvfArchiveProfile.Cn20210930)

		{

			throw new InvalidDataException("Explicit CN map source required.");

		}

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		List<CnMapMonster> list2 = new List<CnMapMonster>();

		ImmutableArray<CnWorldToken> immutableArray = A(doc.Fields, "[monster]", list);

		int num = 0;

		while (num < immutableArray.Length)

		{

			int num2 = num;

			if (immutableArray.Length - num2 < 10 || immutableArray.Skip(num2).Take(8).Any((CnWorldToken P_0) => P_0.Type != 0) || immutableArray[num2 + 8].Type != 6 || immutableArray[num2 + 8].Reference != "[fixed]")

			{

				list.Add(A("monster-record", immutableArray[num2], "Incomplete or unsupported ordinary actor header; raw suffix retained without resynchronizing guessed rows."));

				break;

			}

			num = num2 + 9;

			int? npcOperand = null;

			if (immutableArray[num].Type == 6 && immutableArray[num].Reference == "[NPC]")

			{

				if (num + 1 >= immutableArray.Length || immutableArray[num + 1].Type != 0)

				{

					list.Add(A("monster-record", immutableArray[num2], "NPC modifier lacks its integer operand. Raw suffix retained."));

					break;

				}

				npcOperand = immutableArray[num + 1].Value;

				num += 2;

			}

			bool flag = num < immutableArray.Length && immutableArray[num].Type == 6 && immutableArray[num].Reference == "[dummy]";

			if (flag)

			{

				num++;

			}

			bool flag2 = num < immutableArray.Length && immutableArray[num].Type == 6 && immutableArray[num].Reference == "[displayhuntdummy]";

			if (flag2)

			{

				num++;

			}

			if (!A(immutableArray, ref num, out string typeToken, out int? championAffixCount, out ImmutableArray<string> affixes))

			{

				list.Add(A("monster-record", immutableArray[num2], "Unsupported actor type/modifier or incomplete champion count/string payload. Raw suffix retained."));

				break;

			}

			list2.Add(new CnMapMonster(immutableArray[num2].Value, immutableArray[num2 + 1].Value, immutableArray[num2 + 2].Value, immutableArray[num2 + 3].Value, immutableArray[num2 + 4].Value, immutableArray[num2 + 5].Value, immutableArray[num2 + 6].Value, immutableArray[num2 + 7].Value, immutableArray[num2 + 8].Reference, typeToken, immutableArray[num2].ByteOffset, flag)

			{

				NpcOperand = npcOperand,

				DisplayHuntDummy = flag2,

				ChampionAffixCount = championAffixCount,

				ChampionAffixes = affixes

			});

		}

		List<CnTownTransition> list3 = new List<CnTownTransition>();

		ImmutableArray<CnWorldToken> immutableArray2 = A(doc.Fields, "[town movable area]", list);

		if (immutableArray2.Length % 6 != 0 || immutableArray2.Any((CnWorldToken P_0) => P_0.Type != 0))

		{

			list.Add(new CnWorldIssue("town-transition-record", 0, "Only exact six-integer transition rows are projected."));

		}

		else

		{

			for (int num3 = 0; num3 < immutableArray2.Length; num3 += 6)

			{

				list3.Add(new CnTownTransition(immutableArray2[num3].Value, immutableArray2[num3 + 1].Value, immutableArray2[num3 + 2].Value, immutableArray2[num3 + 3].Value, immutableArray2[num3 + 4].Value, immutableArray2[num3 + 5].Value, immutableArray2[num3].ByteOffset));

			}

		}

		A(doc.Fields, list);

		ImmutableArray<CnMapAiCharacter> aiCharacters = A(doc, list);

		return new CnMapDefinition(doc, b(doc.Fields, "[type]", list), a(doc.Fields, "[dungeon start area]", list), a(doc.Fields, "[pathgate pos]", list), a(doc.Fields, "[virtual movable area]", list), list3.ToImmutableArray(), list2.ToImmutableArray(), list.ToImmutableArray())

		{

			AiCharacters = aiCharacters

		};

	}



	private CnWorldDocument A(string P_0, int P_1)

	{

		A();

		string text = "list/" + P_0 + ".lst";

		if (!indexes.TryGetValue(text, out Index value))

		{

			CnWorldDocument cnWorldDocument = A(text, "", "", null);

			Dictionary<int, string> dictionary = new Dictionary<int, string>();

			if (cnWorldDocument.Tokens.Length % 2 != 0)

			{

				throw A(cnWorldDocument, 0, "Odd index token count.");

			}

			for (int i = 0; i < cnWorldDocument.Tokens.Length; i += 2)

			{

				CnWorldToken cnWorldToken = cnWorldDocument.Tokens[i];

				CnWorldToken cnWorldToken2 = cnWorldDocument.Tokens[i + 1];

				if (cnWorldToken.Type != 0 || cnWorldToken.Value < 0 || cnWorldToken2.Type != 6 || string.IsNullOrWhiteSpace(cnWorldToken2.Reference))

				{

					throw A(cnWorldDocument, cnWorldToken.ByteOffset, "Index requires nonnegative id and type6 path.");

				}

				string value2 = B(cnWorldToken2.Reference);

				if (!dictionary.TryAdd(cnWorldToken.Value, value2))

				{

					throw A(cnWorldDocument, cnWorldToken.ByteOffset, "Duplicate resource ID in authoritative index.");

				}

			}

			value = new Index(cnWorldDocument.Source.PayloadSha256, dictionary);

			indexes.Add(text, value);

		}

		if (!value.Entries.TryGetValue(P_1, out string value3))

		{

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(15, 2);

			defaultInterpolatedStringHandler.AppendLiteral("CN ");

			defaultInterpolatedStringHandler.AppendFormatted(text);

			defaultInterpolatedStringHandler.AppendLiteral(" has no id ");

			defaultInterpolatedStringHandler.AppendFormatted(P_1);

			defaultInterpolatedStringHandler.AppendLiteral(".");

			throw new KeyNotFoundException(defaultInterpolatedStringHandler.ToStringAndClear());

		}

		return A(value3, text, value.Sha256, P_1);

	}



	private CnWorldDocument A(string P_0, string P_1, string P_2, int? P_3)

	{

		A();

		(string, string, string, int?) key = (P_0, P_1, P_2, P_3);

		if (documents != null && documents.TryGetValue(key, out CnWorldDocument value))

		{

			return value;

		}

		int fileIndex = a(P_0);

		byte[] fileRawData = archive.GetFileRawData(fileIndex);

		ImmutableArray<CnWorldToken> immutableArray = (from pvfScriptToken in archive.ReadScriptTokens(P_0)

			select new CnWorldToken(pvfScriptToken.ByteOffset, pvfScriptToken.Type, pvfScriptToken.Value, pvfScriptToken.StringValue)).ToImmutableArray();

		if (immutableArray.Any((CnWorldToken cnWorldToken) =>

		{

			bool flag;

			switch (cnWorldToken.Type)

			{

			case 0:

			case 2:

			case 3:

			case 6:

			case 7:

			case 8:

			case 9:

			case 10:

				flag = true;

				break;

			default:

				flag = false;

				break;

			}

			return !flag;

		}))

		{

			throw new InvalidDataException("CN " + P_0 + " contains unsupported token type.");

		}

		CnWorldDocument cnWorldDocument = new CnWorldDocument(new CnWorldSource(PvfArchiveProfile.Cn20210930, P_1, P_2, P_3, P_0, fileRawData.Length, Convert.ToHexString(SHA256.HashData(fileRawData))), immutableArray, A(immutableArray));

		documents?.Add(key, cnWorldDocument);

		return cnWorldDocument;

	}



	private int a(string P_0)

	{

		int num = archive.FindFileIndex(P_0);

		if (num < 0 || archive.Files[num].Entry.DataType != 1)

		{

			throw new InvalidDataException("CN script entry unavailable: " + P_0 + ".");

		}

		return num;

	}



	private void A()

	{

		if (archive.Profile != PvfArchiveProfile.Cn20210930 || !archive.IsReadOnly || archive.HasModifications)

		{

			throw new InvalidOperationException("Explicit unmodified read-only Cn20210930 archive required.");

		}

	}



	private static string B(string P_0)

	{

		P_0 = P_0.Replace('\\', '/').ToLowerInvariant();

		if (P_0.Length == 0 || P_0.StartsWith('/') || P_0.Contains(':') || P_0.Split('/').Any((string text) => ((text != null && text.Length == 0) || text == "." || text == "..") ? true : false))

		{

			throw new InvalidDataException("An explicit normalized archive-relative path is required.");

		}

		return P_0;

	}



	private static ImmutableArray<CnWorldField> A(ImmutableArray<CnWorldToken> tokens)

	{

		ImmutableArray<CnWorldField>.Builder builder = ImmutableArray.CreateBuilder<CnWorldField>();

		for (int i = 0; i < tokens.Length; i++)

		{

			if (tokens[i].Type == 3)

			{

				int j;

				for (j = i + 1; j < tokens.Length && tokens[j].Type != 3; j++)

				{

				}

				string? tag = tokens[i].Reference ?? "";

				int byteOffset = tokens[i].ByteOffset;

				int endByteOffset;

				if (j >= tokens.Length)

				{

					endByteOffset = tokens[tokens.Length - 1].ByteOffset + 5;

				}

				else

				{

					endByteOffset = tokens[j].ByteOffset;

				}

				builder.Add(new CnWorldField(tag, byteOffset, endByteOffset, tokens.Skip(i + 1).Take(j - i - 1).ToImmutableArray()));

				i = j - 1;

			}

		}

		return builder.ToImmutable();

	}



	private static IEnumerable<ImmutableArray<CnWorldToken>> A(ImmutableArray<CnWorldToken> tokens, string P_1, string P_2)

	{

		for (int i = 0; i < tokens.Length; i++)

		{

			if (tokens[i].Type != 3 || !(tokens[i].Reference == P_1))

			{

				continue;

			}

			int num = 1;

			int end;

			for (end = i + 1; end < tokens.Length; end++)

			{

				if (tokens[end].Type == 3)

				{

					if (tokens[end].Reference == P_1)

					{

						num++;

					}

					else if (tokens[end].Reference == P_2 && --num == 0)

					{

						break;

					}

				}

			}

			if (end == tokens.Length)

			{

				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(14, 2);

				defaultInterpolatedStringHandler.AppendLiteral("Unclosed ");

				defaultInterpolatedStringHandler.AppendFormatted(P_1);

				defaultInterpolatedStringHandler.AppendLiteral(" at ");

				defaultInterpolatedStringHandler.AppendFormatted(tokens[i].ByteOffset);

				defaultInterpolatedStringHandler.AppendLiteral(".");

				throw new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

			}

			yield return tokens.Skip(i).Take(end - i + 1).ToImmutableArray();

			i = end;

		}

	}



	private static ImmutableArray<CnWorldToken> A(ImmutableArray<CnWorldField> fields, string P_1, List<CnWorldIssue> P_2)

	{

		CnWorldField[] array = fields.Where((CnWorldField cnWorldField) => cnWorldField.Tag.Equals(P_1, StringComparison.OrdinalIgnoreCase)).ToArray();

		if (array.Length > 1)

		{

			P_2.Add(new CnWorldIssue("repeated-field", array[0].ByteOffset, P_1 + " cannot collapse to one value."));

			return ImmutableArray<CnWorldToken>.Empty;

		}

		if (array.Length != 0)

		{

			return array[0].Values;

		}

		return ImmutableArray<CnWorldToken>.Empty;

	}



	private static ImmutableArray<int> a(ImmutableArray<CnWorldField> fields, string P_1, List<CnWorldIssue> P_2)

	{

		ImmutableArray<CnWorldToken> immutableArray = A(fields, P_1, P_2);

		if (immutableArray.Any((CnWorldToken cnWorldToken) => cnWorldToken.Type != 0))

		{

			P_2.Add(A("integer-type", immutableArray[0], P_1 + " contains non-type0 values; type9 is not inferred."));

			return ImmutableArray<int>.Empty;

		}

		return immutableArray.Select((CnWorldToken cnWorldToken) => cnWorldToken.Value).ToImmutableArray();

	}



	private static int? B(ImmutableArray<CnWorldField> fields, string P_1, List<CnWorldIssue> P_2)

	{

		ImmutableArray<int> immutableArray = a(fields, P_1, P_2);

		if (immutableArray.Length > 1)

		{

			P_2.Add(new CnWorldIssue("integer-arity", 0, P_1 + " requires one integer."));

		}

		if (immutableArray.Length != 1)

		{

			return null;

		}

		return immutableArray[0];

	}



	private static string? b(ImmutableArray<CnWorldField> fields, string P_1, List<CnWorldIssue> P_2)

	{

		ImmutableArray<CnWorldToken> immutableArray = A(fields, P_1, P_2);

		if (immutableArray.Length == 0)

		{

			return null;

		}

		if (immutableArray.Length != 1 || immutableArray[0].Type != 6)

		{

			P_2.Add(A("reference-type", immutableArray[0], P_1 + " requires exactly one type6 literal."));

			return null;

		}

		return immutableArray[0].Reference;

	}



	private static void A(ImmutableArray<CnWorldField> fields, List<CnWorldIssue> P_1, bool P_2 = false)

	{

		foreach (CnWorldField item in fields)

		{

			string text = item.Tag.ToLowerInvariant();

			if (item.Values.Any((CnWorldToken cnWorldToken) => cnWorldToken.Type == 9))

			{

				P_1.Add(new CnWorldIssue("type9-uninterpreted", item.ByteOffset, "Raw type9 retained; no numeric interpretation."));

			}

			bool flag;

			if (text != null)

			{

				switch (text.Length)

				{

				case 15:

				{

					char c = text[1];

					if (c != 'i')

					{

						if (c != 'r' || !(text == "[required item]"))

						{

							break;

						}

					}

					else if (!(text == "[import script]"))

					{

						break;

					}

					goto IL_0263;

				}

				case 17:

				{

					char c = text[1];

					if (c != 'c')

					{

						if (c != 'q' || !(text == "[quest condition]"))

						{

							break;

						}

					}

					else if (!(text == "[clear condition]"))

					{

						break;

					}

					goto IL_0263;

				}

				case 7:

					if (!(text == "[phase]"))

					{

						break;

					}

					goto IL_0263;

				case 13:

					if (!(text == "[phase shift]"))

					{

						break;

					}

					goto IL_0263;

				case 11:

					if (!(text == "[condition]"))

					{

						break;

					}

					goto IL_0263;

				case 19:

					if (!(text == "[monster condition]"))

					{

						break;

					}

					goto IL_0263;

				case 28:

					if (!(text == "[conditional summon monster]"))

					{

						break;

					}

					goto IL_0263;

				case 24:

					{

						if (!(text == "[special passive object]"))

						{

							break;

						}

						goto IL_0263;

					}

					IL_0263:

					flag = true;

					goto IL_027a;

				}

			}

			flag = false;

			goto IL_027a;

			IL_027a:

			if (flag || (!P_2 && text == "[quest connection]"))

			{

				P_1.Add(new CnWorldIssue("condition-uninterpreted", item.ByteOffset, item.Tag + " retained; caller needs explicit policy/format support."));

			}

		}

	}



	private static CnWorldIssue A(string P_0, CnWorldToken P_1, string P_2)

	{

		return new CnWorldIssue(P_0, P_1.ByteOffset, P_2);

	}



	private static InvalidDataException A(CnWorldDocument P_0, int P_1, string P_2)

	{

		DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(8, 3);

		defaultInterpolatedStringHandler.AppendLiteral("CN ");

		defaultInterpolatedStringHandler.AppendFormatted(P_0.Source.Path);

		defaultInterpolatedStringHandler.AppendLiteral("+0x");

		defaultInterpolatedStringHandler.AppendFormatted(P_1, "X");

		defaultInterpolatedStringHandler.AppendLiteral(": ");

		defaultInterpolatedStringHandler.AppendFormatted(P_2);

		return new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

	}



	private static ImmutableArray<CnMazeMapSelection> A(ImmutableArray<CnWorldToken> tokens, List<CnWorldIssue> P_1)

	{

		ImmutableArray<CnMazeMapSelection>.Builder builder = ImmutableArray.CreateBuilder<CnMazeMapSelection>();

		int num = 0;

		while (num < tokens.Length)

		{

			CnWorldToken cnWorldToken = tokens[num];

			bool flag = cnWorldToken.Type != 6;

			if (!flag)

			{

				string reference = cnWorldToken.Reference;

				bool flag2 = ((reference == "map" || reference == "boss" || reference == "layered" || reference == "Beast") ? true : false);

				flag = !flag2;

			}

			if (flag)

			{

				P_1.Add(A("map-specification", cnWorldToken, "Unsupported MAP selector; remaining raw tokens are retained without guessed resynchronization."));

				break;

			}

			if (tokens.Length - num < 4 || tokens[num + 1].Type != 0 || tokens[num + 2].Type != 0)

			{

				P_1.Add(A("map-specification", cnWorldToken, "MAP selector requires X/Y and at least one candidate."));

				break;

			}

			int value = tokens[num + 1].Value;

			int value2 = tokens[num + 2].Value;

			num += 3;

			ImmutableArray<CnMazeMapCandidate>.Builder builder2 = ImmutableArray.CreateBuilder<CnMazeMapCandidate>();

			while (num < tokens.Length && tokens[num].Type == 0)

			{

				CnWorldToken cnWorldToken2 = tokens[num++];

				if (cnWorldToken2.Value <= 0)

				{

					P_1.Add(A("map-specification", cnWorldToken2, "MAP candidate ID must be positive."));

					return builder.ToImmutable();

				}

				builder2.Add(new CnMazeMapCandidate(cnWorldToken2.Value, cnWorldToken2.ByteOffset));

			}

			if (builder2.Count == 0)

			{

				P_1.Add(A("map-specification", cnWorldToken, "MAP selector has no integer candidate."));

				break;

			}

			builder.Add(new CnMazeMapSelection(cnWorldToken.Reference, value, value2, builder2.ToImmutable(), cnWorldToken.ByteOffset));

		}

		return builder.ToImmutable();

	}



	public CnWorldDocument ReadQuestDocument(int id)

	{

		return A("quest", id);

	}



	public CnWorldDocument ReadAiCharacter(int id)

	{

		return A("aicharacter", id);

	}



	public CnWorldDocument ReadExplicitScript(string path)

	{

		return A(B(path), "", "", null);

	}



	public CnWorldDocument ReadReferencedScript(CnWorldDocument owner, string reference)

	{

		if (!TryReadReferencedScript(owner, reference, out CnWorldDocument document))

		{

			throw new InvalidDataException("Missing explicit script edge from " + owner.Source.Path + ": " + reference);

		}

		return document;

	}



	public bool TryReadReferencedScript(CnWorldDocument owner, string reference, out CnWorldDocument? document)

	{

		ArgumentNullException.ThrowIfNull(owner, "owner");

		if (string.IsNullOrWhiteSpace(reference))

		{

			throw new InvalidDataException("An explicit nonblank script reference is required.");

		}

		string text = B(reference);

		string text2 = B(owner.Source.Path);

		string text3 = text2.Substring(0, text2.LastIndexOf('/') + 1) + text;

		string[] array = (from P_0 in new string[2] { text3, text }.Distinct(StringComparer.Ordinal)

			where archive.FindFileIndex(P_0) >= 0

			select P_0).ToArray();

		if (array.Length > 1)

		{

			throw new InvalidDataException("Ambiguous explicit script edge from " + owner.Source.Path + ": " + reference);

		}

		document = ((array.Length == 0) ? null : A(array[0], "", "", null));

		return document != null;

	}



	public CnWorldDocument ReadPassiveObject(int id)

	{

		if (id <= 0)

		{

			throw new ArgumentOutOfRangeException("id");

		}

		if (!indexes.TryGetValue("list/passiveobject.lst", out Index value))

		{

			CnWorldDocument cnWorldDocument = A("list/passiveobject.lst", "", "", null);

			if (cnWorldDocument.Tokens.Length % 2 != 0)

			{

				throw A(cnWorldDocument, 0, "Odd passive-object index.");

			}

			Dictionary<int, string> dictionary = new Dictionary<int, string>();

			for (int i = 0; i < cnWorldDocument.Tokens.Length; i += 2)

			{

				CnWorldToken cnWorldToken = cnWorldDocument.Tokens[i];

				CnWorldToken cnWorldToken2 = cnWorldDocument.Tokens[i + 1];

				if (cnWorldToken.Type != 0 || cnWorldToken.Value < 0 || cnWorldToken2.Type != 6 || cnWorldToken2.Reference == null || (cnWorldToken2.Reference.Length != 0 && string.IsNullOrWhiteSpace(cnWorldToken2.Reference)))

				{

					throw A(cnWorldDocument, cnWorldToken.ByteOffset, "Invalid passive-object index identity.");

				}

				string reference = cnWorldToken2.Reference;

				if (!dictionary.TryAdd(cnWorldToken.Value, reference))

				{

					throw A(cnWorldDocument, cnWorldToken.ByteOffset, "Duplicate passive-object index identity.");

				}

			}

			indexes.Add("list/passiveobject.lst", value = new Index(cnWorldDocument.Source.PayloadSha256, dictionary));

		}

		if (!value.Entries.TryGetValue(id, out string value2))

		{

			throw new KeyNotFoundException("Missing passive-object ID " + id);

		}

		if (value2.Length == 0)

		{

			throw new InvalidDataException("Passive-object ID " + id + " has an explicit empty source path in list/passiveobject.lst.");

		}

		value2 = B(value2);

		if (!value2.EndsWith(".obj", StringComparison.Ordinal))

		{

			throw new InvalidDataException("Passive-object ID " + id + " has an unsupported source path in list/passiveobject.lst: " + value2);

		}

		return A(value2, "list/passiveobject.lst", value.Sha256, id);

	}



	public CnTutorialFlowDefinition ReadTutorialFlow()

	{

		return ParseTutorialFlow(A("etc/tutorial/tutorialflow.etc", "", "", null));

	}



	public static CnTutorialFlowDefinition ParseTutorialFlow(CnWorldDocument document)

	{

		if (document == null)

		{

			throw new ArgumentNullException("document");

		}

		if (document.Source.Profile != PvfArchiveProfile.Cn20210930 || document.Source.Path != "etc/tutorial/tutorialflow.etc")

		{

			throw new InvalidDataException("Explicit CN TutorialFlow source identity required.");

		}

		if (document.Tokens.IsDefault || document.Source.PayloadBytes != checked(document.Tokens.Length * 5))

		{

			throw A(document, 0, "TutorialFlow payload/token width mismatch.");

		}

		for (int i = 0; i < document.Tokens.Length; i++)

		{

			if (document.Tokens[i].ByteOffset != i * 5)

			{

				throw A(document, document.Tokens[i].ByteOffset, "Noncontiguous source token offsets.");

			}

		}

		if (document.Tokens.Length != 0 && document.Tokens[0].Type != 3)

		{

			throw A(document, 0, "Values outside a TutorialFlow field.");

		}

		ImmutableArray<CnWorldField> fields = A(document.Tokens);

		ImmutableArray<CnTutorialFlowEntry>.Builder builder = ImmutableArray.CreateBuilder<CnTutorialFlowEntry>();

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		HashSet<(string, int)> hashSet = new HashSet<(string, int)>();

		for (int j = 0; j < fields.Length; j++)

		{

			if (fields[j].Tag != "[tutorial flow]")

			{

				A(document, fields, ref j, list);

				continue;

			}

			ImmutableArray<CnWorldField> scope = A(document, fields, ref j, "[tutorial flow]", "[/tutorial flow]");

			CnTutorialFlowEntry cnTutorialFlowEntry = A(document, scope, builder.Count);

			if (!hashSet.Add((cnTutorialFlowEntry.JobTag, cnTutorialFlowEntry.DeclaredGrowType.GetValueOrDefault())))

			{

				CnWorldIssue item = new CnWorldIssue("duplicate-flow-key", cnTutorialFlowEntry.ByteOffset, "Repeated job/grow row retained in source order; no last-row merge or default inheritance applied.");

				CnTutorialFlowEntry cnTutorialFlowEntry2 = cnTutorialFlowEntry._003CClone_003E_0024();

				cnTutorialFlowEntry2.Unsupported = cnTutorialFlowEntry.Unsupported.Add(item);

				cnTutorialFlowEntry = cnTutorialFlowEntry2;

			}

			builder.Add(cnTutorialFlowEntry);

			list.AddRange(cnTutorialFlowEntry.Unsupported);

		}

		if (builder.Count == 0)

		{

			list.Add(new CnWorldIssue("missing-tutorial-flows", 0, "No TutorialFlow rows; no job defaults supplied."));

		}

		return new CnTutorialFlowDefinition(document, builder.ToImmutable(), list.ToImmutableArray());

	}



	private static CnTutorialFlowEntry A(CnWorldDocument P_0, ImmutableArray<CnWorldField> scope, int P_2)

	{

		ImmutableArray<CnWorldToken> values = scope[0].Values;

		int length = values.Length;

		bool flag = ((length < 1 || length > 2) ? true : false);

		bool flag2 = flag || values[0].Type != 6 || string.IsNullOrWhiteSpace(values[0].Reference);

		if (!flag2)

		{

			bool flag3 = values.Length == 2;

			if (flag3)

			{

				bool flag4 = values[1].Type != 0;

				if (!flag4)

				{

					int value = values[1].Value;

					bool flag5 = ((value < 0 || value >= 15) ? true : false);

					flag4 = flag5;

				}

				flag3 = flag4;

			}

			flag2 = flag3;

		}

		if (flag2)

		{

			throw A(P_0, scope[0].ByteOffset, "Expected job type6 literal and optional grow integer in 0..14.");

		}

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		List<CnWorldField> list2 = new List<CnWorldField>();

		List<CnTutorialIntro> list3 = new List<CnTutorialIntro>();

		List<CnTutorialReturnTown> list4 = new List<CnTutorialReturnTown>();

		int num = 0;

		for (int i = 1; i < scope.Length - 1; i++)

		{

			string tag = scope[i].Tag;

			if (!(tag == "[dungeon index]"))

			{

				if (!(tag == "[intro]"))

				{

					if (!(tag == "[go town]"))

					{

						if (tag == "[only for evnet]")

						{

							A(P_0, scope[i], 0, 0);

							num++;

						}

						else

						{

							A(P_0, scope, ref i, list);

						}

					}

					else

					{

						list4.Add(a(P_0, A(P_0, scope, ref i, "[go town]", "[/go town]")));

					}

				}

				else

				{

					list3.Add(A(P_0, A(P_0, scope, ref i, "[intro]", "[/intro]")));

				}

			}

			else

			{

				A(P_0, scope[i], 1, 0);

				list2.Add(scope[i]);

			}

		}

		CnWorldField cnWorldField = A(list2, "[dungeon index]", scope[0].ByteOffset, list);

		CnTutorialIntro cnTutorialIntro = A(list3, "[intro]", scope[0].ByteOffset, list);

		CnTutorialReturnTown cnTutorialReturnTown = A(list4, "[go town]", scope[0].ByteOffset, list);

		if (cnTutorialIntro != null)

		{

			list.AddRange(cnTutorialIntro.Unsupported);

		}

		if (cnTutorialReturnTown != null)

		{

			list.AddRange(cnTutorialReturnTown.Unsupported);

		}

		if (num > 1)

		{

			list.Add(new CnWorldIssue("repeated-field", scope[0].ByteOffset, "Repeated [only for evnet] marker retained."));

		}

		return new CnTutorialFlowEntry(P_2, scope[0].ByteOffset, scope[scope.Length - 1].EndByteOffset, values[0].Reference, (values.Length == 2) ? new int?(values[1].Value) : ((int?)null), cnWorldField?.Values[0].Value, cnTutorialIntro, cnTutorialReturnTown, num != 0, B(P_0, scope), list.ToImmutableArray());

	}



	private static CnTutorialIntro A(CnWorldDocument P_0, ImmutableArray<CnWorldField> scope)

	{

		A(P_0, scope[0], 0, 0);

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		List<CnWorldField> list2 = new List<CnWorldField>();

		List<CnWorldField> list3 = new List<CnWorldField>();

		for (int i = 1; i < scope.Length - 1; i++)

		{

			if (scope[i].Tag == "[after tutorial]")

			{

				A(P_0, scope[i], 1, 0);

				list2.Add(scope[i]);

			}

			else if (scope[i].Tag == "[intro path]")

			{

				A(P_0, scope[i], 1, 6);

				if (scope[i].Values[0].Reference == null)

				{

					throw A(P_0, scope[i].ByteOffset, "Missing intro path literal.");

				}

				list3.Add(scope[i]);

			}

			else

			{

				A(P_0, scope, ref i, list);

			}

		}

		return new CnTutorialIntro(A(list2, "[after tutorial]", scope[0].ByteOffset, list)?.Values[0].Value, A(list3, "[intro path]", scope[0].ByteOffset, list)?.Values[0].Reference, B(P_0, scope), list.ToImmutableArray());

	}



	private static CnTutorialReturnTown a(CnWorldDocument P_0, ImmutableArray<CnWorldField> scope)

	{

		A(P_0, scope[0], 0, 0);

		List<CnWorldIssue> list = new List<CnWorldIssue>();

		List<CnWorldField> list2 = new List<CnWorldField>();

		List<CnWorldField> list3 = new List<CnWorldField>();

		for (int i = 1; i < scope.Length - 1; i++)

		{

			if (scope[i].Tag == "[town]")

			{

				A(P_0, scope[i], 2, 0);

				list2.Add(scope[i]);

			}

			else if (scope[i].Tag == "[startPos]")

			{

				A(P_0, scope[i], 2, 0);

				list3.Add(scope[i]);

			}

			else

			{

				A(P_0, scope, ref i, list);

			}

		}

		CnWorldField cnWorldField = A(list2, "[town]", scope[0].ByteOffset, list);

		CnWorldField cnWorldField2 = A(list3, "[startPos]", scope[0].ByteOffset, list);

		return new CnTutorialReturnTown(cnWorldField?.Values[0].Value, cnWorldField?.Values[1].Value, cnWorldField2?.Values[0].Value, cnWorldField2?.Values[1].Value, B(P_0, scope), list.ToImmutableArray());

	}



	private static ImmutableArray<CnWorldField> A(CnWorldDocument P_0, ImmutableArray<CnWorldField> fields, ref int P_2, string P_3, string P_4)

	{

		int num = P_2;

		for (int i = num + 1; i < fields.Length; i++)

		{

			if (fields[i].Tag == P_3)

			{

				throw A(P_0, fields[i].ByteOffset, "Nested " + P_3 + " scope.");

			}

			if (!(fields[i].Tag != P_4))

			{

				A(P_0, fields[i], 0, 0);

				P_2 = i;

				return fields.Skip(num).Take(i - num + 1).ToImmutableArray();

			}

		}

		throw A(P_0, fields[num].ByteOffset, "Unclosed " + P_3 + " scope.");

	}



	private static void A(CnWorldDocument P_0, ImmutableArray<CnWorldField> fields, ref int P_2, List<CnWorldIssue> P_3)

	{

		CnWorldField cnWorldField = fields[P_2];

		if (cnWorldField.Tag.StartsWith("[/", StringComparison.Ordinal) || b(cnWorldField.Tag))

		{

			throw A(P_0, cnWorldField.ByteOffset, "Tutorial field in the wrong scope: " + cnWorldField.Tag);

		}

		P_3.Add(new CnWorldIssue("tutorial-field-uninterpreted", cnWorldField.ByteOffset, cnWorldField.Tag + " retained without projecting nested values."));

		string text = (cnWorldField.Tag.StartsWith('[') ? ("[/" + cnWorldField.Tag.Substring(1)) : "");

		int num = 1;

		int num2 = P_2 + 1;

		while (text.Length != 0 && num2 < fields.Length)

		{

			if (fields[num2].Tag == cnWorldField.Tag)

			{

				num++;

			}

			else if (fields[num2].Tag == text && --num == 0)

			{

				P_2 = num2;

				break;

			}

			num2++;

		}

	}



	private static bool b(string P_0)

	{

		if (P_0 != null)

		{

			switch (P_0.Length)

			{

			case 15:

			{

				char c = P_0[1];

				if (c != 'd')

				{

					if (c != 't' || !(P_0 == "[tutorial flow]"))

					{

						break;

					}

				}

				else if (!(P_0 == "[dungeon index]"))

				{

					break;

				}

				goto IL_018f;

			}

			case 16:

			{

				char c = P_0[1];

				if (c != 'a')

				{

					if (c != 'o' || !(P_0 == "[only for evnet]"))

					{

						break;

					}

				}

				else if (!(P_0 == "[after tutorial]"))

				{

					break;

				}

				goto IL_018f;

			}

			case 7:

				if (!(P_0 == "[intro]"))

				{

					break;

				}

				goto IL_018f;

			case 12:

				if (!(P_0 == "[intro path]"))

				{

					break;

				}

				goto IL_018f;

			case 9:

				if (!(P_0 == "[go town]"))

				{

					break;

				}

				goto IL_018f;

			case 6:

				if (!(P_0 == "[town]"))

				{

					break;

				}

				goto IL_018f;

			case 10:

				{

					if (!(P_0 == "[startPos]"))

					{

						break;

					}

					goto IL_018f;

				}

				IL_018f:

				return true;

			}

		}

		return false;

	}



	private static void A(CnWorldDocument P_0, CnWorldField P_1, int P_2, byte P_3)

	{

		if (P_1.Values.Length != P_2 || P_1.Values.Any((CnWorldToken cnWorldToken) => cnWorldToken.Type != P_3))

		{

			int byteOffset = P_1.ByteOffset;

			string tag = P_1.Tag;

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(33, 2);

			defaultInterpolatedStringHandler.AppendLiteral(" requires exactly ");

			defaultInterpolatedStringHandler.AppendFormatted(P_2);

			defaultInterpolatedStringHandler.AppendLiteral(" type");

			defaultInterpolatedStringHandler.AppendFormatted(P_3);

			defaultInterpolatedStringHandler.AppendLiteral(" operands.");

			throw A(P_0, byteOffset, tag + defaultInterpolatedStringHandler.ToStringAndClear());

		}

	}



	private static CnWorldField? A(List<CnWorldField> P_0, string P_1, int P_2, List<CnWorldIssue> P_3)

	{

		if (P_0.Count == 1)

		{

			return P_0[0];

		}

		P_3.Add(new CnWorldIssue((P_0.Count == 0) ? "missing-field" : "repeated-field", P_2, P_1 + " is absent or ambiguous; no value or native constructor default supplied."));

		return null;

	}



	private static A? A<A>(List<A> P_0, string P_1, int P_2, List<CnWorldIssue> P_3) where A : class

	{

		if (P_0.Count == 1)

		{

			return P_0[0];

		}

		if (P_0.Count > 1)

		{

			P_3.Add(new CnWorldIssue("repeated-field", P_2, P_1 + " repeated; no block selected."));

		}

		return null;

	}



	private static ImmutableArray<CnWorldToken> B(CnWorldDocument P_0, ImmutableArray<CnWorldField> scope)

	{

		return P_0.Tokens.Where((CnWorldToken cnWorldToken) =>

		{

			if (cnWorldToken.ByteOffset >= scope[0].ByteOffset)

			{

				int byteOffset = cnWorldToken.ByteOffset;

				ref ImmutableArray<CnWorldField> reference = ref scope;

				return byteOffset < reference[reference.Length - 1].EndByteOffset;

			}

			return false;

		}).ToImmutableArray();

	}



	public CnWorldDocument ReadWorldMapDocument(int id)

	{

		return A("worldmap", id);

	}



	public static ImmutableArray<CnWorldMapDungeonEntry> ProjectWorldMapDungeons(CnWorldDocument world)

	{

		ArgumentNullException.ThrowIfNull(world, "world");

		ImmutableArray<CnWorldMapDungeonEntry>.Builder builder = ImmutableArray.CreateBuilder<CnWorldMapDungeonEntry>();

		Stack<string> stack = new Stack<string>();

		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);

		ImmutableArray<CnWorldToken> tokens = world.Tokens;

		int num = 0;

		while (num < tokens.Length)

		{

			CnWorldToken cnWorldToken = tokens[num++];

			if (cnWorldToken.Type != 3)

			{

				continue;

			}

			if (cnWorldToken.Reference == "[extra map]")

			{

				bool flag = num == tokens.Length;

				if (!flag)

				{

					byte type = tokens[num].Type;

					bool flag2 = (uint)(type - 6) <= 1u;

					flag = !flag2;

				}

				if (flag || tokens[num].Reference == null)

				{

					throw new InvalidDataException("WDM extra-map scope has no native name.");

				}

				stack.Push(tokens[num++].Reference);

			}

			else if (cnWorldToken.Reference == "[/extra map]")

			{

				if (stack.Count == 0)

				{

					throw new InvalidDataException("WDM extra-map scope closes without an owner.");

				}

				stack.Pop();

			}

			else

			{

				if (cnWorldToken.Reference != "[dungeon]")

				{

					continue;

				}

				string item = ((stack.Count == 0) ? string.Empty : string.Join("/", stack));

				if (!hashSet.Add(item))

				{

					throw new NotSupportedException("Repeated WDM dungeon declaration in the same map scope.");

				}

				while (num < tokens.Length && tokens[num].Type == 0)

				{

					CnWorldToken cnWorldToken2 = tokens[num++];

					if (num == tokens.Length)

					{

						throw new InvalidDataException("WDM dungeon row has no quest condition.");

					}

					int conditionType = 0;

					CnWorldToken cnWorldToken3 = tokens[num++];

					byte type = cnWorldToken3.Type;

					if ((type == 3 || type == 6) ? true : false)

					{

						string reference = cnWorldToken3.Reference;

						int num2;

						if (!(reference == "[in progress]"))

						{

							if (!(reference == "[is clear quest]"))

							{

								throw new NotSupportedException("Unknown native WDM quest condition: " + cnWorldToken3.Reference);

							}

							num2 = 2;

						}

						else

						{

							num2 = 1;

						}

						conditionType = num2;

						if (num == tokens.Length)

						{

							throw new InvalidDataException("WDM condition has no quest ID.");

						}

						cnWorldToken3 = tokens[num++];

					}

					if (cnWorldToken3.Type != 0)

					{

						throw new InvalidDataException("WDM quest condition has no integer quest ID.");

					}

					builder.Add(new CnWorldMapDungeonEntry(cnWorldToken2.Value, cnWorldToken3.Value, conditionType, -1, cnWorldToken2.ByteOffset, (stack.Count == 0) ? null : stack.Peek()));

				}

			}

		}

		if (stack.Count != 0)

		{

			throw new InvalidDataException("WDM extra-map scope remains unclosed.");

		}

		return builder.ToImmutable();

	}



	[CompilerGenerated]

	private bool C(string P_0)

	{

		return archive.FindFileIndex(P_0) >= 0;

	}



	[CompilerGenerated]

	private bool c(string P_0)

	{

		return archive.FindFileIndex(P_0) >= 0;

	}

}

