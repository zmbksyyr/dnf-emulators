using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfCubeContractCatalog
{
	public sealed record Choice(uint Material, uint Equipment, uint Count, int IntervalMilliseconds, int DurationMilliseconds);

	public const byte PremiumType = 97;

	public const string Path = "etc/premiumserviceeffect.etc";

	public IReadOnlyList<Choice> Choices { get; }

	public int SelectionCooldownMilliseconds { get; }

	public int DungeonChanges { get; }

	public PvfCubeContractCatalog(PvfContentSource source)
	{
		PvfDocuments pvfDocuments = new PvfDocuments(source);
		JsonElement[] array = pvfDocuments.Tokens("etc/premiumserviceeffect.etc").EnumerateArray().ToArray();
		int num = -1;
		for (int i = 0; i + 1 < array.Length; i++)
		{
			if (array[i][0].GetInt32() == 3 && array[i][1].GetString() == "[type]" && array[i + 1][1].GetInt32() == 97)
			{
				num = i;
				break;
			}
		}
		if (num < 0)
		{
			throw new InvalidDataException("Current PVF has no CN cube contract service");
		}
		int num2 = Array.FindIndex(array, num + 1, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/premium service]");
		if (num2 < 0)
		{
			throw new InvalidDataException("Unclosed cube contract service");
		}
		JsonElement jsonElement = PvfDocuments.Sections(JsonSerializer.SerializeToElement(array[num..num2]));
		SelectionCooldownMilliseconds = jsonElement.GetProperty("[cooldown time]")[0][0].GetInt32();
		DungeonChanges = jsonElement.GetProperty("[changable count at dungeon module]")[0][0].GetInt32();
		JsonElement jsonElement2 = jsonElement.GetProperty("[add selectAble equipment list]")[0];
		int arrayLength = jsonElement2.GetArrayLength();
		if (((arrayLength > 510 || arrayLength == 0) ? true : false) || jsonElement2.GetArrayLength() % 2 != 0 || SelectionCooldownMilliseconds < 0 || DungeonChanges < 0)
		{
			throw new InvalidDataException("Invalid cube contract catalog");
		}
		IReadOnlyDictionary<int, string> readOnlyDictionary = pvfDocuments.Index("equipment");
		SortedDictionary<uint, Choice> sortedDictionary = new SortedDictionary<uint, Choice>();
		for (int num3 = 0; num3 < jsonElement2.GetArrayLength(); num3 += 2)
		{
			uint uInt = jsonElement2[num3].GetUInt32();
			uint uInt2 = jsonElement2[num3 + 1].GetUInt32();
			if (!readOnlyDictionary.TryGetValue(checked((int)uInt2), out var value))
			{
				throw new InvalidDataException("Missing cube effect equipment");
			}
			JsonElement jsonElement3 = PvfDocuments.Sections(pvfDocuments.Tokens(pvfDocuments.Resolve("equipment", value)));
			JsonElement property = jsonElement3.GetProperty("[consume item]");
			if (property.GetArrayLength() != 1 || property[0].GetArrayLength() != 2 || property[0][0].GetUInt32() != uInt)
			{
				throw new InvalidDataException("Cube selection and effect consume different materials");
			}
			Choice choice = new Choice(uInt, uInt2, property[0][1].GetUInt32(), jsonElement3.GetProperty("[cooltime]")[0][0].GetInt32(), jsonElement3.GetProperty("[duration]")[0][0].GetInt32());
			if (choice.Count == 0 || choice.IntervalMilliseconds <= 0 || choice.DurationMilliseconds <= 0 || !sortedDictionary.TryAdd(uInt, choice))
			{
				throw new InvalidDataException("Invalid or duplicate cube effect");
			}
		}
		Choices = sortedDictionary.Values.ToArray();
	}
}
