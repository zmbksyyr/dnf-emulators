using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DNF115CN.Game.Accounts;

public static class LocalLoginJwt
{
	public sealed class Credentials(string account, string password)
	{
		public string Account { get; } = account;

		public string Password { get; } = password;

		public override string ToString()
		{
			return "Local login credentials (redacted)";
		}
	}

	public static bool TryRead(string token, ReadOnlySpan<byte> secret, DateTimeOffset now, out Credentials? credentials)
	{
		credentials = null;
		int length = secret.Length;
		bool flag = ((length < 32 || length > 64) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int length2 = token.Length;
			bool flag3 = ((length2 < 3 || length2 > 1023) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			return false;
		}
		try
		{
			string[] array = token.Split('.');
			if (array.Length != 3)
			{
				flag2 = false;
			}
			else
			{
				byte[] array2 = Decode(array[2]);
				if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes(array[0] + "." + array[1])), array2))
				{
					flag2 = false;
				}
				else
				{
					using JsonDocument jsonDocument = JsonDocument.Parse(Decode(array[0]));
					using JsonDocument jsonDocument2 = JsonDocument.Parse(Decode(array[1]));
					JsonElement rootElement = jsonDocument.RootElement;
					JsonElement rootElement2 = jsonDocument2.RootElement;
					if (!HasExactly(rootElement, new string[2] { "alg", "typ" }) || rootElement.GetProperty("alg").GetString() != "HS256" || rootElement.GetProperty("typ").GetString() != "JWT")
					{
						flag2 = false;
					}
					else if (!HasExactly(rootElement2, new string[8] { "v", "iss", "aud", "sub", "password", "iat", "exp", "jti" }))
					{
						flag2 = false;
					}
					else if (rootElement2.GetProperty("v").GetInt32() != 1 || rootElement2.GetProperty("iss").GetString() != "gf115-local-dll" || rootElement2.GetProperty("aud").GetString() != "gf115-local-server")
					{
						flag2 = false;
					}
					else
					{
						long @int = rootElement2.GetProperty("iat").GetInt64();
						long int2 = rootElement2.GetProperty("exp").GetInt64();
						long num = now.ToUnixTimeSeconds();
						if (@int <= 0 || @int > num + 30 || int2 <= num || int2 <= @int || (decimal)int2 - (decimal)@int > 86400m)
						{
							flag2 = false;
						}
						else
						{
							string text = rootElement2.GetProperty("jti").GetString();
							if (text == null || text.Length != 32 || text.Any(delegate(char c)
							{
								switch (c)
								{
								default:
									return true;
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
								case 'a':
								case 'b':
								case 'c':
								case 'd':
								case 'e':
								case 'f':
									return false;
								}
							}))
							{
								flag2 = false;
							}
							else
							{
								string text2 = rootElement2.GetProperty("sub").GetString();
								string text3 = rootElement2.GetProperty("password").GetString();
								if (text2 == null || text3 == null || !AccountService.IsValidAccountName(text2) || !AccountService.IsValidPassword(text3))
								{
									flag2 = false;
								}
								else
								{
									credentials = new Credentials(text2, text3);
									flag2 = true;
								}
							}
						}
					}
				}
			}
		}
		catch (Exception ex) when (((ex is FormatException || ex is JsonException || ex is InvalidOperationException || ex is OverflowException) ? 1 : 0) != 0)
		{
			flag2 = false;
		}
		return flag2;
		static byte[] Decode(string part)
		{
			if (part.Length == 0 || part.Any((char c) => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
			{
				throw new FormatException();
			}
			byte[] array3 = Convert.FromBase64String(part.Replace('-', '+').Replace('_', '/') + new string('=', (4 - part.Length % 4) % 4));
			if (Convert.ToBase64String(array3).TrimEnd('=').Replace('+', '-')
				.Replace('/', '_') != part)
			{
				throw new FormatException();
			}
			return array3;
		}
		static bool HasExactly(JsonElement value, params string[] names)
		{
			if (value.ValueKind == JsonValueKind.Object)
			{
				return (from p in value.EnumerateObject()
					select p.Name).Order().SequenceEqual(names.Order());
			}
			return false;
		}
	}
}
