using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Persistence.Model;

namespace DNF115CN.Game.Accounts;

public sealed class AccountService(IAccountStore store, AccountOptions options)
{
	public const int Iterations = 100000;

	public const int SaltBytes = 16;

	public const int HashBytes = 32;

	public int AccountCount => store.CountAccounts();

	public IReadOnlyList<LoginSessionRecord> ActiveSessions()
	{
		return store.ActiveSessions();
	}

	public static bool IsValidAccountName(string account)
	{
		if (!string.IsNullOrWhiteSpace(account))
		{
			int length = account.Length;
			if (length >= 3 && length <= 32)
			{
				return account.All((char c) =>
				{
					bool flag = char.IsLetterOrDigit(c);
					if (!flag)
					{
						bool flag2 = ((c == '-' || c == '.' || c == '_') ? true : false);
						flag = flag2;
					}
					return flag;
				});
			}
		}
		return false;
	}

	public static bool IsValidPassword(string password)
	{
		if (!string.IsNullOrEmpty(password))
		{
			int length = password.Length;
			if (length >= 4)
			{
				return length <= 64;
			}
			return false;
		}
		return false;
	}

	public LoginOutcome Register(string account, string password)
	{
		if (!IsValidAccountName(account) || !IsValidPassword(password))
		{
			return LoginOutcome.Invalid;
		}
		byte[] bytes = RandomNumberGenerator.GetBytes(16);
		if ((object)store.CreateAccount(account, Convert.ToHexString(bytes), Convert.ToHexString(Derive(password, bytes)), 100000) != null)
		{
			return LoginOutcome.Registered;
		}
		return LoginOutcome.BadPassword;
	}

	public LoginOutcome ChangePassword(string account, string password, string newPassword)
	{
		if (!IsValidAccountName(account) || !IsValidPassword(password) || !IsValidPassword(newPassword))
		{
			return LoginOutcome.Invalid;
		}
		AccountRecord accountRecord = store.FindAccount(account);
		if ((object)accountRecord == null)
		{
			return LoginOutcome.UnknownAccount;
		}
		if (accountRecord.Disabled)
		{
			return LoginOutcome.Disabled;
		}
		byte[] left = Convert.FromHexString(accountRecord.HashHex);
		byte[] right = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(accountRecord.SaltHex), accountRecord.Iterations, HashAlgorithmName.SHA256, left.Length);
		if (!CryptographicOperations.FixedTimeEquals(left, right))
		{
			return LoginOutcome.BadPassword;
		}
		byte[] salt = RandomNumberGenerator.GetBytes(16);
		store.UpdatePassword(accountRecord.AccountId, Convert.ToHexString(salt), Convert.ToHexString(Derive(newPassword, salt)), 100000);
		return LoginOutcome.Ok;
	}

	// GM portal verifies without auto-registration or replacing the game login session.
	public long? VerifyGmAccount(string account, string password)
	{
		if (!IsValidAccountName(account) || !IsValidPassword(password)) return null;
		AccountRecord record = store.FindAccount(account);
		if (record == null || record.Disabled) return null;
		byte[] expected = Convert.FromHexString(record.HashHex);
		byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(record.SaltHex), record.Iterations, HashAlgorithmName.SHA256, expected.Length);
		return CryptographicOperations.FixedTimeEquals(expected, actual) ? record.AccountId : null;
	}

	public LoginAttempt Login(string account, string password)
	{
		if (!IsValidAccountName(account) || !IsValidPassword(password))
		{
			return new LoginAttempt(LoginOutcome.Invalid, null);
		}
		AccountRecord accountRecord = store.FindAccount(account);
		LoginOutcome outcome = LoginOutcome.Ok;
		if ((object)accountRecord == null)
		{
			if (!options.AutoRegister)
			{
				return new LoginAttempt(LoginOutcome.UnknownAccount, null);
			}
			byte[] bytes = RandomNumberGenerator.GetBytes(16);
			accountRecord = store.CreateAccount(account, Convert.ToHexString(bytes), Convert.ToHexString(Derive(password, bytes)), 100000);
			if ((object)accountRecord == null)
			{
				return new LoginAttempt(LoginOutcome.Invalid, null);
			}
			outcome = LoginOutcome.Registered;
		}
		else
		{
			if (accountRecord.Disabled)
			{
				return new LoginAttempt(LoginOutcome.Disabled, null);
			}
			byte[] array = Convert.FromHexString(accountRecord.HashHex);
			byte[] array2 = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(accountRecord.SaltHex), accountRecord.Iterations, HashAlgorithmName.SHA256, array.Length);
			if (!CryptographicOperations.FixedTimeEquals(array, array2))
			{
				return new LoginAttempt(LoginOutcome.BadPassword, null);
			}
		}
		DateTimeOffset now = DateTimeOffset.Now;
		LoginSessionRecord session = new LoginSessionRecord(NewToken(), accountRecord.AccountId, accountRecord.AccountName, now, now.AddMinutes(Math.Max(1, options.SessionTtlMinutes)), null, null);
		store.ReplaceSession(session);
		store.MarkLogin(accountRecord.AccountId, now);
		return new LoginAttempt(outcome, session);
	}

	public LoginSessionRecord? FindSession(string token)
	{
		return store.FindSession(NormalizeToken(token));
	}

	public void AttachProcess(string token, uint processId)
	{
		store.AttachProcess(NormalizeToken(token), processId);
	}

	public void MarkChannelSeen(string token, DateTimeOffset at)
	{
		store.MarkChannelSeen(NormalizeToken(token), at);
	}

	public void RecordLaunch(long? accountId, string? token, string launchEvent, uint? processId, int? exitCode, string? detail)
	{
		store.RecordLaunch(accountId, (token == null) ? null : NormalizeToken(token), launchEvent, processId, exitCode, detail);
	}

	public int PurgeExpiredSessions()
	{
		return store.PurgeExpiredSessions(DateTimeOffset.Now);
	}

	private string NewToken()
	{
		if (options.TokenMode != TokenMode.Fixed)
		{
			return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
		}
		return NormalizeToken(options.FixedToken);
	}

	private static string NormalizeToken(string token)
	{
		return token.Trim().ToLowerInvariant();
	}

	private static byte[] Derive(string password, byte[] salt)
	{
		return Rfc2898DeriveBytes.Pbkdf2(password, salt, 100000, HashAlgorithmName.SHA256, 32);
	}
}
