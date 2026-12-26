using System;
using System.Collections.Generic;
using DNF115CN.Persistence.Model;

namespace DNF115CN.Persistence;

public interface IAccountStore
{
	int CountAccounts();

	AccountRecord? FindAccount(string accountName);

	AccountRecord? CreateAccount(string accountName, string saltHex, string hashHex, int iterations);

	bool UpdatePassword(long accountId, string saltHex, string hashHex, int iterations);

	void MarkLogin(long accountId, DateTimeOffset at);

	void ReplaceSession(LoginSessionRecord session);

	LoginSessionRecord? FindSession(string token);

	LoginSessionRecord? RedeemSession(string token, DateTimeOffset at);

	IReadOnlyList<LoginSessionRecord> ActiveSessions();

	void AttachProcess(string token, uint processId);

	void MarkChannelSeen(string token, DateTimeOffset at);

	void RecordLaunch(long? accountId, string? token, string launchEvent, uint? processId, int? exitCode, string? detail);

	int PurgeExpiredSessions(DateTimeOffset now);
}
