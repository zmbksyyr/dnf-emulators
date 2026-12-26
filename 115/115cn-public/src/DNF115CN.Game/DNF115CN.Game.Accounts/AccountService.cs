using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using DNF115CN.Persistence.Model;

namespace DNF115CN.Game.Accounts;

public sealed class AccountService(IAccountStore store, AccountOptions options)
{
	public const int Iterations = 100000;

	public const int SaltBytes = 16;

	public const int HashBytes = 32;

	private static readonly ConcurrentDictionary<string, byte> VerifiedLogins = new ConcurrentDictionary<string, byte>();

    public bool UsesRandomLoginTickets => options.TokenMode != TokenMode.Fixed;

    internal bool ChannelLoginStillCurrent(LoginSessionRecord session)
    {
        var owner = store.FindAccount(session.AccountName);
        // MarkLogin and the launch ticket share the same issue timestamp. An
        // active game connection can outlast its launch ticket but a newer
        // launcher login or an account disable must supersede it.
        return owner is { Disabled: false } && owner.AccountId == session.AccountId && owner.LastLogin == session.IssuedAt;
    }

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

	// The original three-in-one GM page verifies an existing account without creating a new session.
	public long? VerifyGmAccount(string account, string password)
	{
		var result = VerifyCredentials(account, password);
		return result.Outcome == LoginOutcome.Ok ? result.Account?.AccountId : null;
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
			string cacheKey = VerifiedKey(accountRecord, password);
			if (!VerifiedLogins.ContainsKey(cacheKey))
			{
				byte[] array2 = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(accountRecord.SaltHex), accountRecord.Iterations, HashAlgorithmName.SHA256, array.Length);
				if (!CryptographicOperations.FixedTimeEquals(array, array2))
				{
					return new LoginAttempt(LoginOutcome.BadPassword, null);
				}
				if (VerifiedLogins.Count >= 64)
				{
					VerifiedLogins.Clear();
				}
				VerifiedLogins.TryAdd(cacheKey, 0);
			}
		}
		DateTimeOffset now = DateTimeOffset.Now;
		LoginSessionRecord session = new LoginSessionRecord(NewToken(), accountRecord.AccountId, accountRecord.AccountName, now, now.AddSeconds(Math.Clamp(options.LoginTicketTtlSeconds, 30, 900)), null, null, null);
		store.ReplaceSession(session);
		store.MarkLogin(accountRecord.AccountId, now);
		return new LoginAttempt(outcome, session);
	}

	/// <summary>
	/// Verifies account credentials without issuing or revoking any login_session ticket
	/// and without updating LastLogin. Used by launcher auxiliary endpoints (e.g. AI Party UI)
	/// so they never invalidate a booting or active game client session.
	/// </summary>
	public (LoginOutcome Outcome, AccountRecord? Account) VerifyCredentials(string account, string password)
	{
		if (!IsValidAccountName(account) || !IsValidPassword(password))
		{
			return (LoginOutcome.Invalid, null);
		}
		AccountRecord? accountRecord = store.FindAccount(account);
		if (accountRecord == null)
		{
			return (LoginOutcome.UnknownAccount, null);
		}
		if (accountRecord.Disabled)
		{
			return (LoginOutcome.Disabled, null);
		}
		byte[] expectedHash = Convert.FromHexString(accountRecord.HashHex);
		string cacheKey = VerifiedKey(accountRecord, password);
		if (!VerifiedLogins.ContainsKey(cacheKey))
		{
			byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
				password,
				Convert.FromHexString(accountRecord.SaltHex),
				accountRecord.Iterations,
				HashAlgorithmName.SHA256,
				expectedHash.Length);
			if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
			{
				return (LoginOutcome.BadPassword, null);
			}
			if (VerifiedLogins.Count >= 64)
			{
				VerifiedLogins.Clear();
			}
			VerifiedLogins.TryAdd(cacheKey, 0);
		}
		return (LoginOutcome.Ok, accountRecord);
	}

	public LoginOutcome ChangePassword(string account, string currentPassword, string newPassword)
	{
		if (!IsValidAccountName(account) || !IsValidPassword(currentPassword) || !IsValidPassword(newPassword))
		{
			return LoginOutcome.Invalid;
		}
		AccountRecord? accountRecord = store.FindAccount(account);
		if (accountRecord == null)
		{
			return LoginOutcome.UnknownAccount;
		}
		if (accountRecord.Disabled)
		{
			return LoginOutcome.Disabled;
		}
		byte[] expectedHash = Convert.FromHexString(accountRecord.HashHex);
		byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
			currentPassword,
			Convert.FromHexString(accountRecord.SaltHex),
			accountRecord.Iterations,
			HashAlgorithmName.SHA256,
			expectedHash.Length);
		if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
		{
			return LoginOutcome.BadPassword;
		}
		byte[] newSalt = RandomNumberGenerator.GetBytes(SaltBytes);
		string newSaltHex = Convert.ToHexString(newSalt);
		string newHashHex = Convert.ToHexString(Derive(newPassword, newSalt));
		if (!store.UpdatePassword(accountRecord.AccountId, newSaltHex, newHashHex, Iterations))
		{
			return LoginOutcome.Disabled;
		}
		string accountPrefix = accountRecord.AccountId.ToString("x") + "|";
		foreach (string key in VerifiedLogins.Keys.ToArray())
		{
			if (key.StartsWith(accountPrefix, StringComparison.Ordinal))
			{
				VerifiedLogins.TryRemove(key, out _);
			}
		}
		return LoginOutcome.Ok;
	}

	public LoginSessionRecord? FindSession(string token)
	{
		return store.FindSession(NormalizeToken(token));
	}

	public LoginSessionRecord? RedeemLoginTicket(string token, DateTimeOffset at)
	{
		return store.RedeemSession(NormalizeToken(token), at);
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

	private static string VerifiedKey(AccountRecord account, string password)
	{
		byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(password));
		return account.AccountId.ToString("x") + "|" + account.Iterations.ToString() + "|" + account.SaltHex + "|" + account.HashHex + "|" + Convert.ToHexString(bytes);
	}
}
