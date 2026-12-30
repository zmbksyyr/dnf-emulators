using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>[SERVER_POLICY] Count successful committed invocations for pinned recovery foods. Native input quantity is unused.</summary>
public sealed partial class Cn115TitleUseRuntime : IInventoryUseCommitParticipant
{
    public const string ProfileVariable = "DFO_TITLE_USE_PROFILE";
    public const string Profile = "recovery-food-use-v1";
    public const string OrdinaryAdapter = "c44.ordinary-success-v1";
    public const string BridgeAdapter = "c44.bridge-plain-consume-v1";
    public const uint SourceItem = 1000;
    public const int QuestId = 6575;
    public const string SourcePath = "stackable/food_strawberry.stk";
    public const string SourceSha256 = "b8c2359db035085a46139edb6906be95afa229ae865be3d8a106655e8d096119";
    private static readonly IReadOnlyDictionary<uint, (string Path, string Sha256)> SourcePins =
        new Dictionary<uint, (string, string)>
    {
        [1000] = ("stackable/food_strawberry.stk", "b8c2359db035085a46139edb6906be95afa229ae865be3d8a106655e8d096119"),
        [1055] = ("stackable/food_orstraw.stk", "dff18985c352000d2ef4545ad9f6622d430eed767d27419b0cde57d80c17aef0"),
        [1089] = ("stackable/strawberry_mutant.stk", "5020baa14713fa2f0420321c203fc610fdc9f6157a3f7343c5ff0f7c5b0690ac"),
    };
    private static readonly uint[] CoveredSources = [1000, 1055, 1089];
    private const string QuestSha256 = "D90FFDE42962A360CBD91E54A44884C04A29DC48512C2628BF14B10EDF4BA0CD";
    private readonly SqliteConnectionFactory factory;
    private readonly PvfContentStore content;
    private readonly PvfTitleCollectionCatalog catalog;
    private readonly Func<bool> pinnedContentStillCurrent;
    private readonly IProtocolLog log;
    private readonly object gate = new();
    private Cn115TitleUseProgress? progress;
    private Cn115TitleMoveCandidateStore? titles;
    private Cn115TitleUseProjection? projection;
    private Cn115TitleSharedMaterialUse? sharedUse;
    private readonly Cn115TitleUseRuleset sharedRules;
    public Cn115TitleUseRuleset Ruleset { get; }
    public Cn115TitleUseProjection Projection => projection ?? throw new InvalidOperationException("Title use runtime is not bound");

    public static Cn115TitleUseRuntime? FromEnvironment(SqliteConnectionFactory factory, IProtocolLog log)
    {
        string profile = Environment.GetEnvironmentVariable(ProfileVariable)?.Trim() ?? Profile;
        if (profile.Length == 0 || profile.Equals("off", StringComparison.OrdinalIgnoreCase)) return null;
        if (!profile.Equals(Profile, StringComparison.Ordinal))
            throw new InvalidDataException("Unknown title use profile: " + profile);
        return new Cn115TitleUseRuntime(factory,
            PvfGameContent.Current ?? throw new InvalidOperationException("Enabled title use requires installed PVF"), log);
    }

    public Cn115TitleUseRuntime(SqliteConnectionFactory factory, PvfGameContent content, IProtocolLog log)
        : this(factory, content.Items, PvfTitleCollectionCatalog.FromContent(content.TitleBook),
            Pin(content), log, enableExtraUses: true) { }

    private static Func<bool> Pin(PvfGameContent content)
    {
        string fingerprint = content.Source.Fingerprint;
        return () => ReferenceEquals(PvfGameContent.Current, content)
            && string.Equals(content.Source.Fingerprint, fingerprint, StringComparison.Ordinal);
    }

    /// <summary>Explicit dependency form for offline hosts; same fixed profile, no arbitrary rule enablement.</summary>
    public Cn115TitleUseRuntime(SqliteConnectionFactory factory, PvfContentStore content,
        PvfTitleCollectionCatalog catalog, Func<bool> pinnedContentStillCurrent, IProtocolLog log, bool enableExtraUses = false)
    {
        ArgumentNullException.ThrowIfNull(factory); ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(catalog); ArgumentNullException.ThrowIfNull(pinnedContentStillCurrent);
        ArgumentNullException.ThrowIfNull(log);
        this.factory = factory; this.content = content; this.catalog = catalog;
        this.pinnedContentStillCurrent = pinnedContentStillCurrent; this.log = log;
        foreach (uint item in CoveredSources)
            ValidateSource(content.FindStackable(checked((int)item)) ?? throw new InvalidDataException($"Title use source{item} missing"));
        var quest = content.FindQuest(QuestId) ?? throw new InvalidDataException("Title use quest6575 missing");
        if (!quest.Sha256.Equals(QuestSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Title use quest6575 is outside pinned profile");
        Ruleset = Cn115TitleUseRuleset.Compile(catalog, content, new[] { QuestId });
        var rule = Ruleset.Rules.Single();
        if (rule.QuestId != QuestId || rule.Required != 1000 || rule.RewardItem != 26683
            || rule.Category != 1 || rule.Index != 60 || !rule.Targets.SetEquals(new uint[] { 1000, 1055, 1089 }))
            throw new InvalidDataException("Title use profile PVF mapping mismatch");
        var material = content.FindStackable(Cn115TitleSharedMaterialUse.Material) ?? throw new InvalidDataException("Shared title material missing");
        if (material.Path != "stackable/material/cubepiece_clear.stk") throw new InvalidDataException("Shared title material identity changed");
        sharedRules = Cn115TitleUseRuleset.Compile(catalog, content, new[] { Cn115TitleSharedMaterialUse.Quest });
        var shared = sharedRules.Rules.Single();
        if (shared.Required != 10000 || shared.RewardItem != 26648 || shared.MinimumLevel != 10
            || !shared.Targets.SetEquals(new uint[] { Cn115TitleSharedMaterialUse.Material }))
            throw new InvalidDataException("Shared material title PVF mapping mismatch");
        if (enableExtraUses) InitializeExtraUses();
    }

    public void Bind(SqliteConnectionFactory titleFactory, Cn115TitleMoveCandidateStore titles,
        PvfTitleCollectionCatalog catalog, PvfGameContent content)
    {
        if (!ReferenceEquals(this.content, content.Items)) throw new InvalidOperationException("Title use PVF instance changed");
        Bind(titleFactory, titles, catalog, content.Items);
    }

    public void Bind(SqliteConnectionFactory titleFactory, Cn115TitleMoveCandidateStore titles,
        PvfTitleCollectionCatalog catalog, PvfContentStore content)
    {
        ArgumentNullException.ThrowIfNull(titleFactory); ArgumentNullException.ThrowIfNull(titles);
        lock (gate)
        {
            if (progress is not null) throw new InvalidOperationException("Title use runtime already bound");
            if (!string.Equals(factory.DatabasePath, titleFactory.DatabasePath, StringComparison.OrdinalIgnoreCase)
                || !ReferenceEquals(this.content, content) || !pinnedContentStillCurrent())
                throw new InvalidOperationException("Title use requires pinned PVF and authoritative main database");
            var bound = Cn115TitleUseRuleset.Compile(catalog, content, new[] { QuestId });
            if (bound.Hash != Ruleset.Hash) throw new InvalidDataException("Title use bound catalog mismatch");
            Cn115TitleUseProgress.InstallSchema(factory);
            this.titles = titles;
            var sharedBound = Cn115TitleUseRuleset.Compile(catalog, content, new[] { Cn115TitleSharedMaterialUse.Quest });
            if (sharedBound.Hash != sharedRules.Hash) throw new InvalidDataException("Shared title bound catalog mismatch");
            sharedUse = new Cn115TitleSharedMaterialUse(factory, titles, content, catalog, sharedRules);
            sharedUse.InstallSchema();
            BindExtraUses(titles);
            projection = new Cn115TitleUseProjection(factory, Ruleset);
            progress = new Cn115TitleUseProgress(factory, titles, Ruleset, new[] {
                new Cn115TitleUseAdapter(OrdinaryAdapter, 1, CoveredSources),
                new Cn115TitleUseAdapter(BridgeAdapter, 1, CoveredSources) });
            log.Write(ProtocolLogLevel.Info, "TITLE-USE", $"profile={Profile} policy={Cn115TitleUseRule.Policy} rules=1 sources=1000,1055,1089 ruleset={Ruleset.Hash} db={factory.DatabasePath}", null);
        }
    }

    public void RequireReady()
    {
        if (Volatile.Read(ref progress) is null || (extraRules is not null && extraProgress is null) || !pinnedContentStillCurrent())
            throw new InvalidOperationException("Enabled title use runtime is unready or pinned PVF changed");
    }

    public InventoryUseOptIn? Marker(string adapter, int revision, uint sourceItem, PvfContentRecord sourceScript)
    {
        if (!SourcePins.ContainsKey(sourceItem)) return ExtraMarker(adapter, revision, sourceItem, sourceScript);
        RequireCoveredOperationReady();
        if (revision != 1 || adapter is not (OrdinaryAdapter or BridgeAdapter))
            throw new InvalidDataException("Title use covered operation has unapproved adapter");
        ValidateSource(sourceScript);
        return new InventoryUseOptIn(adapter, revision);
    }

    private void RequireCoveredOperationReady()
    {
        try { RequireReady(); }
        catch (InvalidOperationException ex) { throw new InvalidDataException("Title use covered operation closed: pinned runtime changed or unavailable", ex); }
    }

    private static void ValidateSource(PvfContentRecord source)
    {
        if (!SourcePins.TryGetValue(checked((uint)source.Id), out var pin) || source.Path != pin.Path
            || !source.Sha256.Equals(pin.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Title use source is outside pinned profile");
    }

    public void Apply(SqliteConnection connection, SqliteTransaction transaction, InventoryUseCommitFact fact)
    {
        RequireCoveredOperationReady();
        if (fact.OptIn.Adapter is ExtraOrdinaryAdapter or ExtraBridgeAdapter or ExtraLotteryAdapter or ExtraFatigueAdapter or ExtraBoosterAdapter or ExtraTeleportAdapter)
            (extraProgress ?? throw new InvalidDataException("Extra title use is not bound")).Apply(connection, transaction, fact);
        else progress!.Apply(connection, transaction, fact);
    }

    public TitleProgressCn115.State? Read(long account, long character, uint key)
    {
        RequireReady();
        // This is a completion-only read from the original PVF catalogue and the
        // committed canonical grant. An unsupported counter is never initialized.
        if (key == Cn115TitleSharedMaterialUse.Quest) return ReadShared(account, character);
        if (extraRules?.Rules.Any(rule => rule.QuestId == key) == true) return extraProjection!.Read(account, character, key);
        return Ruleset.Rules.Any(rule => rule.QuestId == key)
            ? Projection.Read(account, character, key)
            : Cn115TitleGrantedProgress.Read(factory, content, catalog, account, character, key);
    }

    internal TitleProgressCn115.State? ReadShared(SqliteConnection db, SqliteTransaction tx, long account, long character)
    {
        RequireReady(); return sharedUse!.Read(db, tx, account, character);
    }

    public TitleProgressCn115.State? ReadShared(long account, long character)
    {
        RequireReady();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=factory.DatabasePath, Mode=SqliteOpenMode.ReadOnly, Pooling=false }.ToString());
        db.Open(); using var tx=db.BeginTransaction(deferred:true);
        var state=sharedUse!.Read(db,tx,account,character); tx.Commit(); return state;
    }

    public bool ApplySharedMaterial(SqliteConnection db, SqliteTransaction tx, long account, long character, string operation, byte[] identity)
    {
        RequireCoveredOperationReady(); return sharedUse!.Apply(db,tx,account,character,operation,identity);
    }

    public async Task PublishSharedMaterialAsync(GameConnectionState connection, long account, long character,
        string operation, CancellationToken ct, Cn115TitleSync.SelectionToken selection, Func<bool> isCurrent)
    {
        try
        {
            if (!isCurrent()) return;
            bool completed;
            using (var db=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=factory.DatabasePath, Mode=SqliteOpenMode.ReadOnly, Pooling=false }.ToString()))
            {
                db.Open(); using var c=db.CreateCommand(); c.CommandText="SELECT EXISTS(SELECT 1 FROM title_shared_use_complete WHERE character_id=$c AND quest_id=6532 AND completing_operation_key=$k)";
                c.Parameters.AddWithValue("$c",character); c.Parameters.AddWithValue("$k",operation); completed=Convert.ToInt64(c.ExecuteScalar())==1;
            }
            var state=ReadShared(account,character); if (state is null || !isCurrent()) return;
            var rule=sharedRules.Rules.Single();
            if (completed) Cn115TitleIncremental.Stage(connection,account,character,new[] { (rule.Category,rule.Index,checked((uint)rule.RewardItem)) },selection,isCurrent);
            if (!await Cn115TitleReplies.TrySendAsync(connection,TitleProgressCn115.ProgressOpCode,TitleProgressCn115.BuildSuccess(state),"TITLE-SHARED-PROGRESS",log,ct,1,isCurrent).ConfigureAwait(false)) return;
            if (isCurrent()) await Cn115TitleIncremental.PublishAsync(connection,titles!,account,character,
                completed ? new[] { rule.Category } : Array.Empty<int>(),log,ct,selection,isCurrent,projectedProgress:new[] { state.Key }.ToHashSet()).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or SqliteException)
        { log.Write(ProtocolLogLevel.Warn,"TITLE-SHARED",$"character={character} committed projection failed: {ex.Message}",connection.ConnectionId); }
    }

    /// <summary>Only a matching immutable committed receipt/fact qualifies for postcommit projection.</summary>
    public Cn115TitleUseCommitView? ReadCommitted(long account, long character, string operationKey, byte[] requestIdentity)
    {
        RequireReady();
        if (account <= 0 || character <= 0 || string.IsNullOrWhiteSpace(operationKey) || requestIdentity.Length == 0) return null;
        var extra = ReadExtraCommitted(account, character, operationKey, requestIdentity);
        if (extra is not null) return extra;
        bool completedByOperation;
        int actorLevel;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = factory.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            connection.Open();
            using (var setup = connection.CreateCommand()) { setup.CommandText = "PRAGMA query_only=ON; PRAGMA busy_timeout=5000;"; setup.ExecuteNonQuery(); }
            using var transaction = connection.BeginTransaction(deferred: true);
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = """
                SELECT r.request_hash,f.request_hash,f.fact_hash,f.adapter,f.adapter_revision,f.item_id,f.ruleset_hash,f.actor_level,
                  EXISTS(SELECT 1 FROM title_use_complete t WHERE t.character_id=f.character_id AND t.quest_id=6575 AND t.completing_operation_key=f.operation_key)
                FROM character_item_use r JOIN title_use_fact f USING(character_id,operation_key)
                JOIN character c ON c.character_id=f.character_id
                WHERE c.account_id=$a AND f.character_id=$c AND f.operation_key=$k
                """;
            command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$k", operationKey);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            byte[] hash = SHA256.HashData(requestIdentity);
            if (!reader.GetFieldValue<byte[]>(0).AsSpan().SequenceEqual(hash)
                || !reader.GetFieldValue<byte[]>(1).AsSpan().SequenceEqual(hash)
                || reader.GetFieldValue<byte[]>(2).Length != 32 || reader.GetString(3) is not (OrdinaryAdapter or BridgeAdapter)
                || reader.GetInt64(4) != 1 || !SourcePins.ContainsKey(checked((uint)reader.GetInt64(5))) || reader.GetString(6) != Ruleset.Hash)
                throw new InvalidDataException("Title use committed receipt/fact mismatch");
            actorLevel = reader.GetInt32(7); completedByOperation = reader.GetInt64(8) == 1;
            reader.Close(); transaction.Commit();
        }
        var rule = Ruleset.Rules.Single();
        if (actorLevel < rule.MinimumLevel || actorLevel > rule.MaximumLevel) return null;
        // Fact/receipt are immutable authority. A later independent read deliberately projects the
        // current state, rather than claiming an old fact and progress share the same snapshot.
        var state = Projection.Read(account, character, QuestId);
        return state is null ? null : new Cn115TitleUseCommitView(new[] { state }, completedByOperation);
    }

    public Task PublishCommittedAsync(GameConnectionState connection, long account, long character,
        string operationKey, byte[] requestIdentity, CancellationToken ct, Cn115TitleSync.SelectionToken selection)
        => PublishCommittedAsync(connection, account, character, operationKey, requestIdentity, ct, selection, null);

    public Task PublishCommittedAsync(GameConnectionState connection, long account, long character,
        string operationKey, byte[] requestIdentity, CancellationToken ct, Cn115TitleSync.SelectionToken selection,
        Func<bool>? isCurrent)
        => PublishCommittedAsync(connection, account, character, operationKey, requestIdentity, ct, selection, isCurrent, null);

    public void StageCommitted(GameConnectionState connection, long account, long character,
        string operationKey, byte[] requestIdentity, Cn115TitleSync.SelectionToken selection,
        Func<bool>? isCurrent, bool? replayed)
    {
        // Unknown legacy/bridge outcomes and historical receipt replay never invent a new event.
        if (replayed != false || isCurrent?.Invoke() == false) return;
        try
        {
            if (ReadCommitted(account, character, operationKey, requestIdentity) is not { CompletedByOperation: true } view) return;
            var completed = view.CompletedRules ?? Ruleset.Rules;
            Cn115TitleIncremental.Stage(connection, account, character,
                completed.Select(rule => (rule.Category, rule.Index, checked((uint)rule.RewardItem))).ToArray(), selection, isCurrent);
        }
        catch (Exception ex)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-USE", $"character={character} committed=1 stage failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
        }
    }

    public async Task PublishCommittedAsync(GameConnectionState connection, long account, long character,
        string operationKey, byte[] requestIdentity, CancellationToken ct, Cn115TitleSync.SelectionToken selection,
        Func<bool>? isCurrent, bool? replayed)
    {
        byte[]? operationKeys = connection.Cn115KeyMaterial;
        string? operationToken = connection.Session.Token;
        bool Current() => operationKeys is { Length: 334 }
            && Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
            && ReferenceEquals(connection.Cn115KeyMaterial, operationKeys)
            && ReferenceEquals(connection.Session.Token, operationToken)
            && isCurrent?.Invoke() != false;
        try
        {
            if (!Current()) return;
            using var sendLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
            var token = sendLifetime.Token;
            var view = ReadCommitted(account, character, operationKey, requestIdentity);
            if (view is null) return;
            StageCommitted(connection, account, character, operationKey, requestIdentity, selection, Current, replayed);
            foreach (var state in view.States)
            {
                if (!Current()) return;
                bool sent = await Cn115TitleReplies.TrySendAsync(connection, TitleProgressCn115.ProgressOpCode,
                    TitleProgressCn115.BuildSuccess(state), "TITLE-USE-PROGRESS", log, token, 1, Current).ConfigureAwait(false);
                if (!Current()) return;
                if (!sent)
                {
                    log.Write(ProtocolLogLevel.Warn, "TITLE-USE", $"character={character} committed=1 sync=pending key={operationKey}", connection.ConnectionId);
                    return;
                }
            }
            if (Current())
                await Cn115TitleIncremental.PublishAsync(connection, titles!, account, character,
                    view.CompletedByOperation ? (view.CompletedRules ?? Ruleset.Rules).Select(rule => rule.Category).Distinct().ToArray() : Array.Empty<int>(), log, token, selection, Current,
                    projectedProgress: view.States.Select(state => state.Key).ToHashSet()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-USE", $"character={character} committed=1 projection failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
        }
    }

}

public sealed record Cn115TitleUseCommitView(IReadOnlyList<TitleProgressCn115.State> States, bool CompletedByOperation,
    IReadOnlyList<Cn115TitleUseRule>? CompletedRules = null);
