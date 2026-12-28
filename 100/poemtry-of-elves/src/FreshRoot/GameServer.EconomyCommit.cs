#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // All auction and mailbox writers share this lock, including the bot and GM.
    // If an already committed snapshot cannot be installed, no cached writer may
    // supersede it before startup recovery. Other gameplay can continue.
    private sealed class EconomyGate
    {
        private readonly SemaphoreSlim _mutex = new(1, 1);
        private bool _suspended;
        public async Task WaitAsync()
        {
            await _mutex.WaitAsync();
            if (!_suspended) return;
            _mutex.Release();
            throw new IOException("Pending economy recovery. Check state storage and restart the server.");
        }
        public void Suspend() => _suspended = true;
        public void Release() => _mutex.Release();
    }

    // Once the mailbox is split out, the Mails array in auction.json becomes
    // historical. Losing mails.json must never resurrect claims, including GM
    // and redemption receipts. A brand new store and legacy auction-only
    // stores have no marker until a valid independent mailbox actually exists.
    private string MailboxWitness => Path.Combine(_store.StateDir, "mails.authoritative");
    private bool MailboxAvailable() => !_gmMailboxReadFailed &&
        (!File.Exists(MailboxWitness) || File.Exists(MailFilePath()));

    private void WriteMailboxWitness()
    {
        using var file = new FileStream(MailboxWitness + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None);
        file.Write("mails.json"u8);
        file.Flush(true);
    }

    private void InstallStandaloneMailbox(string temp, bool recovering = false)
    {
        if (!recovering && !MailboxAvailable()) throw new IOException("Independent mailbox missing or unreadable");
        bool first = !File.Exists(MailboxWitness);
        if (first) WriteMailboxWitness();
        try { File.Move(temp, MailFilePath(), true); }
        catch
        {
            if (first) File.Delete(MailboxWitness + ".tmp");
            throw;
        }
        if (!first) return;
        try { File.Move(MailboxWitness + ".tmp", MailboxWitness, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The letter was already committed. Reporting a failed delivery
            // here would invite a second grant. Repair on the next startup.
            _gmMailboxReadFailed = true;
            _log.Write($"DIAG mailbox-witness-repair-required err={ex.Message}");
        }
    }

    private sealed record EconomyIntent(string Receipt, int Character, string Account, bool Postgres, bool Auction,
        bool SnapshotOnly = false, string? MailDigest = null, string? AuctionDigest = null);
    private string EconomyIntentFile => Path.Combine(_store.StateDir, "economy.pending.json");

    private static string StageEconomyFile<T>(string path, T value)
    {
        using var file = new FileStream(path + ".next", FileMode.Create, FileAccess.Write, FileShare.None);
        using var hash = SHA256.Create();
        using (var output = new CryptoStream(file, hash, CryptoStreamMode.Write, leaveOpen:true))
        {
            JsonSerializer.Serialize(output, value);
            output.FlushFinalBlock();
        }
        file.Flush(true);
        return Convert.ToHexString(hash.Hash!);
    }

    private EconomyIntent PrepareEconomy(EconomyIntent intent, AuctionState next)
    {
        intent = intent with {
            MailDigest = StageEconomyFile(MailFilePath(), next.Mails),
            AuctionDigest = intent.Auction ? StageEconomyFile(AuctionFilePath(), next) : null
        };
        StageEconomyFile(EconomyIntentFile, intent);
        File.Move(EconomyIntentFile + ".next", EconomyIntentFile);
        return intent;
    }

    private static void VerifySnapshot(string path, string? digest)
    {
        // Older requests did not record a digest. Do not break their recovery.
        if (digest == null) return;
        string pending = path + ".next";
        using var source = File.OpenRead(File.Exists(pending) ? pending : path);
        if (Convert.ToHexString(SHA256.HashData(source)) != digest)
            throw new InvalidDataException($"Missing or damaged economy snapshot: {Path.GetFileName(path)}");
    }

    // A missing staged file can be an already completed atomic rename OR data
    // loss. Validate the staged/final pair before publishing either side.
    private void FinishEconomy(EconomyIntent intent, bool committed, bool recovering = false)
    {
        void Finish(string path)
        {
            string stage = path + ".next";
            if (!committed) File.Delete(stage);
            else if (File.Exists(stage))
            {
                if (path == MailFilePath()) InstallStandaloneMailbox(stage, recovering);
                else File.Move(stage, path, true);
            }
            else if (!File.Exists(path)) throw new IOException("Missing economy snapshot");
        }
        if (recovering && committed)
        {
            VerifySnapshot(MailFilePath(), intent.MailDigest);
            if (intent.Auction) VerifySnapshot(AuctionFilePath(), intent.AuctionDigest);
        }
        Finish(MailFilePath());
        if (intent.Auction) Finish(AuctionFilePath());
        File.Delete(EconomyIntentFile);
    }

    private bool CheckEconomyReceipt(EconomyIntent intent) =>
        intent.SnapshotOnly || _store.EconomyCommitted(intent.Postgres, intent.Character, intent.Account, intent.Receipt);

    // Before reading either cached snapshot, while holding _auctionLock.
    private void RecoverEconomy()
    {
        EconomyIntent? intent;
        try { intent = JsonSerializer.Deserialize<EconomyIntent>(File.ReadAllText(EconomyIntentFile)); }
        catch (FileNotFoundException) { return; }
        if (intent == null || !Guid.TryParseExact(intent.Receipt, "N", out _) ||
            (intent.SnapshotOnly ? !intent.Auction || intent.Character != 0 :
                intent.Character <= 0 || string.IsNullOrEmpty(intent.Account))) throw new InvalidDataException("Invalid economy journal");
        bool committed = CheckEconomyReceipt(intent);
        FinishEconomy(intent, committed, recovering:true);
        _log.Write($"DIAG economy-recovery char={intent.Character} auction={intent.Auction} committed={committed}");
    }

    // Bot purchases and winning expired bids are paid from existing escrow,
    // with no second wallet debit. In this case the intent itself commits the pair.
    private void PublishAuctionMaintenance(AuctionState state)
    {
        if (!MailboxAvailable()) throw new IOException("Cannot settle into an unreadable mailbox");
        var intent = new EconomyIntent(Guid.NewGuid().ToString("N"), 0, "", _store.PostgresUp, true, true);
        try
        {
            intent = PrepareEconomy(intent, state);
            FinishEconomy(intent, true);
        }
        catch
        {
            _auctionLock.Suspend();
            throw;
        }
    }

    // The one outstanding journal is serialized by _auctionLock. Durable snapshots
    // precede the wallet CAS. Its stamp decides which snapshots survive a restart.
    // Caller changes only its private copies until all files are installed.
    private CharRow? PublishEconomy(AuctionState live, AuctionState next, bool auction,
        CharStore.EconomyChange buyer, CharStore.EconomyChange? seller = null)
    {
        if (!MailboxAvailable()) return null;
        _store.RequireGmRosterStorage();
        var intent = new EconomyIntent(Guid.NewGuid().ToString("N"), buyer.Before.Id, buyer.Before.AccountId,
            _store.PostgresUp, auction);
        buyer = buyer.Stamp(intent.Receipt);
        try
        {
            intent = PrepareEconomy(intent, next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Write($"DIAG economy-stage-failed char={intent.Character} err={ex.Message}");
            if (File.Exists(EconomyIntentFile)) _auctionLock.Suspend();
            return null;
        }

        try
        {
            bool committed;
            try { committed = _store.CommitEconomy(intent.Postgres, buyer, seller); }
            catch (Exception ex)
            {
                _log.Write($"DIAG economy-commit-uncertain char={intent.Character} err={ex.Message}");
                committed = false;
            }
            // A DB disconnect can happen after COMMIT was processed but before
            // the caller received confirmation. Resolve this on the original backend.
            if (!committed) committed = CheckEconomyReceipt(intent);
            FinishEconomy(intent, committed);
            if (!committed) return null;
            live.Mails = next.Mails;
            live.NextId = next.NextId;
            if (auction)
            {
                live.Listings = next.Listings;
                live.Bids = next.Bids;
                live.History = next.History;
                live.BotGoldPool = next.BotGoldPool;
            }
            return buyer.After;
        }
        catch (Exception ex)
        {
            _auctionLock.Suspend();
            _log.Write($"DIAG economy-recovery-required char={intent.Character} err={ex.Message}");
            throw;
        }
    }
}
