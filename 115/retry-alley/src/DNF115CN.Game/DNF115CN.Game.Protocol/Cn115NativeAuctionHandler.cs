using System;

using System.Buffers.Binary;

using System.Collections.Generic;

using System.IO;

using System.Linq;

using System.Threading;

using System.Threading.Tasks;

using DNF115CN.Game.Diagnostics;

using DNF115CN.Game.Protocol.Handlers;

using DNF115CN.Game.Sessions;

using DNF115CN.Protocol.Game;

using DNF115CN.Persistence;



namespace DNF115CN.Game.Protocol;



/// <summary>Verified native auction contracts; unsupported operations retain their exact failure callback.</summary>

public sealed class Cn115NativeAuctionHandler(ushort opcode, Cn115AuctionStore? store, IProtocolLog log,

    Cn115Inventory? inventory = null, ICharacterStore? characters = null,

    Cn115NativeGoldReadService? goldRead = null, Cn115NativeAuctionPublish? publish = null,

    Cn115GoldConsignment? goldCancel = null, Cn115NativeAuctionTrade? ordinaryTrade = null,

    Cn115NativeGoldTrade? goldTrade = null, Cn115CashBalanceHandler? balances = null,

    PvfAuctionBundleCatalog? bundleCatalog = null) : IGameMessageHandler

{

    public byte Category => 1;

    public ushort OpCode => opcode;



    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)

    {

        // The transport supplies a complete C2S header. Retain every proven

        // opcode-specific body extent; reject mismatched routing/length before mutation.

        if (frame.Length < 13 || frame.Span[0] != Category

            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1, 2)) != opcode

            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3, 4)) != (uint)frame.Length
            || (opcode == AuctionSearchPresetRequestCn115.OpCode
                && !AuctionSearchPresetRequestCn115.IsValidRequestFrame(frame.Span)))

        {

            log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"C{opcode} invalid complete frame header; no mutation or reply", connection.ConnectionId);

            return;

        }

        byte[]? keys = connection.Cn115KeyMaterial;

        if (keys is not { Length: 334 } || connection.Session.State != SessionState.CharacterSelected

            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character) return;

        string? sessionToken = connection.Session.Token;

        Cn115TitleSync.SelectionToken selection = Cn115TitleSync.CaptureSelection(connection);

        using CancellationTokenSource selectedRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected, selection.Cancellation);

        ct = selectedRequest.Token;

        bool Current() => !ct.IsCancellationRequested

            && ReferenceEquals(connection.Cn115KeyMaterial, keys)

            && ReferenceEquals(connection.Session.Token, sessionToken)

            && Cn115TitleSync.IsCurrentSelection(connection, account, character, selection);

        if (!Current()) return;

        byte[] response = Failure();

        byte responseCategory = 1;

        bool goldSelector = false;

        string outcome = "unsupported native auction operation";

        CharacterRecord? refreshCharacter = null;

        long? refreshCashAccount = null;

        try

        {

            byte[] body = frame.Length > 13

                ? Cn115PacketCipher.Transform(keys, opcode, frame.Span[13..], encrypt: false)

                : Array.Empty<byte>();

            if (opcode is >= 182 and <= 189 && body.Length > 0 && body[0] == 1)

            {

                goldSelector = true;

                response = Cn115NativeGoldReadService.Failure();

            }

            if (Current())

            {

                ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));

                // Only the eight native auction commands reach this handler. Retain a bounded

                // decrypted request prefix for crash diagnosis, never session keys or login data.

                log.Write(ProtocolLogLevel.Info, "AUCTION-NATIVE-REQ",

                    $"op={opcode} seq={sequence} len={body.Length} prefix={Convert.ToHexString(body.AsSpan(0, Math.Min(body.Length, 96)))}",

                    connection.ConnectionId);

            }

            if (!Current()) return;

            if (opcode == Cn115AuctionBundleBuyRequestCn115.OpCode)

            {

                if (store is null || bundleCatalog is null || characters is null)

                {

                    responseCategory = 0;

                    response = Cn115AuctionBundleWireCn115.BuildErrorContext();

                    outcome = "C1844 bundle dependencies unavailable";

                }

                else if (!RawTransfer1844Cn115.IsValidRequestFrame(frame.Span))
                {
                    responseCategory = 0;
                    response = Cn115AuctionBundleWireCn115.BuildErrorContext();
                    outcome = "C1844 invalid request: frame geometry";
                }
                else if (!Cn115AuctionBundleBuyRequestCn115.TryParse(body, out Cn115AuctionBundleBuyRequestCn115? bundleRequest, out string bundleError)

                    || bundleRequest is null)

                {

                    responseCategory = 0;

                    response = Cn115AuctionBundleWireCn115.BuildErrorContext();

                    outcome = "C1844 invalid request: " + bundleError;

                }

                else if (!bundleCatalog.TryGetBundle(bundleRequest.SelectedItemId, out PvfAuctionBundleCatalog.Bundle? bundle)

                    || bundle is null)

                {

                    responseCategory = 0;

                    response = Cn115AuctionBundleWireCn115.BuildErrorContext();

                    outcome = $"C1844 selected item {bundleRequest.SelectedItemId} is not in the pinned PVF bundle table";

                }

                else if (characters.Find(account, character) is null)

                {

                    responseCategory = 0;

                    response = Cn115AuctionBundleWireCn115.BuildErrorContext();

                    outcome = "C1844 selected owner no longer exists";

                }

                else

                {

                    long budget = bundleRequest.MaximumTotalPrice;

                    Cn115AuctionSearchPage page = store.SearchNative(bundle.ItemIds, 0, budget, 0,

                        DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                    Cn115AuctionListing[] rows = page.Rows

                        .Where(listing => listing.TotalPrice <= budget)

                        .Take(Cn115AuctionBundleWireCn115.MaximumRows)

                        .ToArray();

                    response = Cn115AuctionBundleWireCn115.BuildSuccess(bundleRequest, bundle, rows);

                    outcome = $"C1844 bundle preview item={bundleRequest.SelectedItemId} group={bundle.GroupId} mode={bundleRequest.Mode} budget={budget} rows={rows.Length} owner={account}";

                }

            }

            else if (opcode == 2012 && store is not null && characters is not null)

            {

                // 140853EF0 sends category:u8, slot:u8, record:741B. The reader

                // 140849B90 indexes exactly 741B records. Slot10 XOR-32 pads743->744.

                // [SERVER_POLICY] A preset is user-owned search data, not trusted

                // pricing/ownership state. Keep it byte-exact without interpreting

                // advisory names, price hints, or filters as asset authority.

                if (AuctionSearchPresetRequestCn115.TryRead(body, out var preset) && preset is not null

                    && preset.Category <= 6 && characters.Find(account, character) is not null)

                {

                    void VerifyPresetSelection()
                    {
                        if (!Current()) throw new OperationCanceledException("Auction preset selection changed");
                    }
                    bool changed;
                    try
                    {
                        changed = store.SaveSearchPreset(account, preset.Category, preset.Slot, preset.Payload,
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), VerifyPresetSelection);
                    }
                    catch (OperationCanceledException) when (!Current()) { return; }

                    response = new byte[] { 1 };

                    outcome = $"preset category={preset.Category} slot={preset.Slot} changed={changed} owner={account}";

                }

                else outcome = "invalid C2012 extent, padding, category, slot, or selected owner";

            }

            else if (opcode == 187 && Current())

            {

                // Shared-IDB sender 142E4F860 emits a fixed detail-filter

                // envelope (two 168-byte filter blocks plus bounded selectors).

                // The current category1/187 callback consumes no response body.

                // [SERVER_POLICY] Accept this client-local filter state as a

                // stateless control request; the authoritative listing query is

                // C186, which owns PVF validation and result projection.

                if (TryValidateC187(body, out string c187Error))

                {

                    responseCategory = 1;

                    response = Array.Empty<byte>();

                    outcome = $"C187 detail-filter envelope accepted offset={BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1, 4))} vectorCount={body[413]}";

                }

                else

                {

                    // Current category0/C187 callback consumes three u8 fields.

                    responseCategory = 0;

                    response = new byte[] { 0, 0, 0 };

                    outcome = "invalid C187 detail-filter envelope: " + c187Error;

                }

            }

            else if (opcode == 1839 && store is not null && inventory is not null && characters is not null)

            {

                // Current shared-IDB sender 142e5ed65..142e5ed87 emits exactly one u32.

                // Slot 5 (Skipjack) pads the four-byte request to eight bytes.

                // [SERVER_POLICY] Account-scoped set membership; a favorite cannot authorize

                // an asset or purchase, and the item must exist in the pinned current PVF.

                RawTransfer1839Request? favoriteRequest = null;
                bool geometry = RawTransfer1839Cn115.IsValidRequestFrame(frame.Span)
                    && RawTransfer1839Cn115.TryRead(body, out favoriteRequest);

                uint item = favoriteRequest?.Raw0 ?? 0;

                bool knownItem = item is not (0 or uint.MaxValue)

                    && (inventory.Equipment(item) is not null || inventory.Stackable(item) is not null);

                // [SERVER_POLICY] A favorites edit needs a current selected owner,

                // not a completed town transition. Ghost proved QuestTownId is

                // initially absent after selection. Keep ownership and PVF gates

                // without imposing the financial trade's town prerequisite.

                bool selectedOwner = account > 0 && character > 0

                    && connection.Session.AccountId == account

                    && connection.Session.SelectedCharacterId == character

                    && characters.Find(account, character) is not null;

                if (geometry && knownItem && selectedOwner)

                {

                    bool inserted = store.AddFavorite(account, item, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                    // Current S2C 1839 callback 144f8d3d0 reads no success tail.

                    response = new byte[] { 1 };

                    outcome = $"favorite item={item} added={inserted} owner={account}";

                }

                else outcome = "invalid favorite geometry, current PVF item, or town owner";

            }

            else if (goldRead != null && goldSelector)

            {

                if (characters?.Find(account, character) is not null)

                {

                    if (opcode == 182 && goldTrade is not null)

                    {

                        _ = goldTrade.Prepare(connection, body, out response, out outcome);

                    }

                    else if (opcode is 183 or 185 && goldTrade is not null && frame.Length >= 13

                        && (opcode != 185 || balances is not null))

                    {

                        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));

                        // Preserve a post-ACK currency refresh even when a cross-DB

                        // exception escapes after the paid-cash debit committed.

                        if (opcode == 185) refreshCashAccount = account;

                        Cn115AuctionOutcome result = goldTrade.Execute(connection, opcode, sequence, body, out outcome);

                        if (result.Ok) response = new byte[] { 1, 1 };

                        if (result.Ok || result.Reject is Cn115AuctionReject.Busy or Cn115AuctionReject.Unavailable or Cn115AuctionReject.MailboxFull)

                        {

                            if (opcode == 183) refreshCharacter = characters.Find(account, character);

                            else refreshCashAccount = account;

                        }

                    }

                    else if (opcode == 184 && goldCancel is not null)

                    {

                        bool geometry = body.Length == 9 || (body.Length == 16

                            && body.AsSpan(9).IndexOfAnyExcept((byte)0) < 0);

                        if (geometry && Cn115NativeAuctionTown.IsOwner(connection, characters, account, character))

                        {

                            ulong key = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(1));

                            if (key > 0 && key <= long.MaxValue)

                            {

                                Cn115AuctionOutcome result = goldCancel.Cancel(account, character, (long)key);

                                if (result.Ok) response = new byte[] { 1, 1 };

                                outcome = $"gold cancel order={key} outcome={result.Reject}";

                            }

                            else outcome = "invalid gold C184 listing key";

                        }

                        else outcome = "invalid gold C184 geometry or owner state";

                    }

                    else _ = goldRead.TryHandle(opcode, body, account, character, out response, out outcome);

                }

                else outcome = "selected gold owner missing from authoritative character store";

            }

            else if (opcode is 184 or 185 && ordinaryTrade is not null && frame.Length >= 13)

            {

                ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));

                Cn115AuctionOutcome result = ordinaryTrade.Execute(connection, opcode, sequence, body, out outcome);

                if (result.Ok) response = new byte[] { 1, 0 };

                if (opcode == 185 && Current()

                    && (result.Ok || result.Reject is Cn115AuctionReject.Busy or Cn115AuctionReject.Unavailable))

                    refreshCharacter = characters?.Find(account, character);

            }

            else if (opcode == AuctionPrepareRequestCn115.OpCode && store != null && inventory != null

                && Current())

            {

                // Selection can restore an open dungeon settlement. Diagnose that

                // lifecycle rejection without weakening the financial town gate.

                if (characters is null)

                {

                    outcome = "C182 authoritative character dependency unavailable";

                }

                else if (!Cn115NativeAuctionTown.IsOwner(connection, characters, account, character))

                {

                    outcome = $"C182 requires selected persisted town owner; town={connection.QuestTownId?.ToString() ?? "unset"} adventure={connection.QuestAdventure is not null} menu={connection.QuestDungeonMenu} scene={connection.SceneEntrySent} returned={connection.TutorialReturnSent}";

                }

                else if (AuctionPrepareRequestCn115.TryParse(body, out var prepare, out outcome)

                    && Cn115NativeAuctionPreview.TryCreate(inventory, store, account, character,

                        prepare!, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out var preview, out var snapshot, out outcome))

                {

                    if (publish is null || publish.Prepare(connection, account, character, snapshot!, out outcome))

                    {

                        response = preview!.BuildSuccessBody();

                        outcome = $"owned preview item={snapshot!.Item} instance={snapshot.Instance} slot={snapshot.Address.Slot}";

                    }

                }

            }

            else if (opcode == AuctionPublishRequestCn115.OpCode && publish is not null

                && frame.Length >= 13 && Current())

            {

                if (AuctionPublishRequestCn115.TryParse(body, out var request, out outcome))

                {

                    ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));

                    Cn115AuctionOutcome result = publish.Publish(connection, sequence, request!, out outcome);

                    if (result.Ok) response = new byte[] { 1, 0 };

                    if (result.Ok || result.Reject is Cn115AuctionReject.Busy or Cn115AuctionReject.Unavailable)

                        refreshCharacter = characters?.Find(account, character);

                }

            }

            else if (opcode == 188 && store != null && inventory != null

                && Current())

            {

                // Exact pinned sender142e4d6fa writes one selector0 byte.

                // C188 cipher slot6 pads only to the next8-byte boundary.

                bool geometry = body.Length == 1 || (body.Length == 8

                    && body.AsSpan(1).IndexOfAnyExcept((byte)0) < 0);

                if (geometry && body[0] == 0 && characters?.Find(account, character) is not null)

                {

                    IReadOnlyList<Cn115AuctionListing> rows = store.OwnNative(account, character,

                        DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                    response = BuildOwnSuccess(rows, inventory);

                    outcome = $"ordinary own-list rows={rows.Count} account={account} character={character}";

                }

                else outcome = "invalid ordinary C188 owner or geometry";

            }

            else if (opcode == 189 && store is not null && inventory is not null && Current())

            {

                // Current IDB: sender 142E4D3D0 sends one selector byte (cipher

                // slot 7); response consumer 144F80430 reads mode:u8, count:u16,

                // then count 245-byte rows. Its two UI consumers narrow count to

                // u8, so the shared query is bounded by SearchNative's 60-row page.

                // [SERVER_POLICY] selector0 is the ordinary unfiltered listing

                // view. Reuse the same active/unexpired query and exact common

                // row builder already used by C186, then apply only the proven

                // 258->245 copy map. Unsupported PVF extensions fail closed.

                bool geometry = AuctionList189Cn115.IsOrdinaryRequest(body);

                if (geometry && body[0] == 0 && characters?.Find(account, character) is not null)

                {

                    Cn115AuctionSearchPage page = store.SearchNative(Array.Empty<uint>(), 0,

                        int.MaxValue, 0, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                    response = BuildC189Success(page.Rows, inventory);

                    outcome = $"C189 [SERVER_POLICY] ordinary active listings rows={page.Rows.Count} eligibleTotal={page.Total} owner={account}";

                }

                else outcome = "invalid C189 ordinary selector/geometry or selected owner";

            }

            else if (opcode == AuctionSearchRequestCn115.OpCode && store != null && inventory != null

                && Current()

                && (characters is null || characters.Find(account, character) is not null)

                && frame.Length > 13)

            {

                if (AuctionSearchRequestCn115.TryParse(body, out var request, out outcome)

                    && request!.SupportsOrdinarySearch(out outcome))

                {

                    Cn115AuctionSearchPage page = store.SearchNative(request.ItemKeys.Select(k => k.ItemId).ToArray(),

                        request.MinimumPrice, request.MaximumPrice, (int)request.Offset, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                    response = BuildSearchSuccess(request.ViewKind, page, inventory);

                    outcome = $"real query total={page.Total} rows={page.Rows.Count} offset={request.Offset}";

                }

            }

        }

        catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException

            || ex is OverflowException || ex is Microsoft.Data.Sqlite.SqliteException)

        {

            if (opcode == Cn115AuctionBundleBuyRequestCn115.OpCode)

            {

                responseCategory = 0;

                response = Cn115AuctionBundleWireCn115.BuildErrorContext();

            }

            else if (opcode == 187)

            {

                responseCategory = 0;

                response = new byte[] { 0, 0, 0 };

            }

            else response = goldSelector ? Cn115NativeGoldReadService.Failure() : Failure();

            outcome = $"query rejected {ex.GetType().Name}: {ex.Message}";

        }

        catch (Exception ex) when (ex is not OperationCanceledException)

        {

            // A malformed native request or an incomplete PVF instance must not

            // escape the message loop and take down the channel process.  Keep

            // the failure envelope and leave any durable mutation to the

            // operation's recovery journal; never synthesize a success ACK.

            if (opcode == Cn115AuctionBundleBuyRequestCn115.OpCode)

            {

                responseCategory = 0;

                response = Cn115AuctionBundleWireCn115.BuildErrorContext();

            }

            else if (opcode == 187)

            {

                responseCategory = 0;

                response = new byte[] { 0, 0, 0 };

            }

            else response = goldSelector ? Cn115NativeGoldReadService.Failure() : Failure();

            outcome = $"native auction operation faulted {ex.GetType().Name}: {ex.Message}";

        }

        // A transaction above may already be durable. Superseding its selection

        // stops projection only; never roll it back or execute the financial write again.

        if (!Current()) return;

        bool responseSucceeded = opcode == Cn115AuctionBundleBuyRequestCn115.OpCode || opcode == 187

            ? responseCategory == 1

            : response.Length > 0 && response[0] == 1;

        log.Write(responseSucceeded ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn,

            "AUCTION-NATIVE", $"C{opcode} {outcome}", connection.ConnectionId);

        if (opcode == AuctionPrepareRequestCn115.OpCode && frame.Length >= 13

            && connection.Session.AccountId.HasValue && connection.Session.SelectedCharacterId.HasValue)

        {

            // C182 has a fixed, bounded response (70 bytes on success). Preserve

            // its exact plaintext beside the existing request prefix so a future

            // UI failure can be tied to the same connection and sequence.

            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));

            log.Write(ProtocolLogLevel.Info, "AUCTION-NATIVE-RESP",

                $"op={opcode} seq={sequence} len={response.Length} plain={Convert.ToHexString(response)}",

                connection.ConnectionId);

        }

        if (!Current()) return;

        byte[] packet = GamePacketCn115.Seal(responseCategory, opcode, Cn115PacketCipher.Transform(keys, opcode, response, encrypt: true));

        try

        {

            if (connection.Sink is IGuardedPacketSink guarded)

                await guarded.SendGuardedAsync(packet, $"CN115 native auction C{opcode} success={responseSucceeded}", Current, ct).ConfigureAwait(false);

            else

                await connection.Sink.SendAsync(packet, $"CN115 native auction C{opcode} success={responseSucceeded}", ct).ConfigureAwait(false);

        }

        catch (OperationCanceledException) when (!Current())

        {

            log.Write(ProtocolLogLevel.Info, "AUCTION-NATIVE", $"C{opcode} committed state retained; reply stopped for superseded selection", connection.ConnectionId);

            return;

        }

        if (!Current()) return;

        // The native C185 success callback subtracts cached paid cash. Send the

        // authoritative N53 only AFTER its ACK, including an ambiguous funded result.

        if (refreshCashAccount.HasValue && balances is not null)

        {

            if (!Current()) return;

            try { await balances.SendAsync(connection, refreshCashAccount.Value, ct).ConfigureAwait(false); }

            catch (OperationCanceledException) when (!Current()) { return; }

            catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)

            {

                log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"post-gold-purchase balance pending: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);

            }

        }

        if (!Current()) return;

        // Publish may debit inventory before an ambiguous cross-DB acknowledgement.

        // Always re-project authoritative bags for success and pending outcomes.

        if (refreshCharacter is not null && inventory is not null)

        {

            if (!Current()) return;

            try { await inventory.SendBagsAsync(connection, refreshCharacter, ct, Current).ConfigureAwait(false); }

            catch (OperationCanceledException) when (!Current()) { return; }

            catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)

            {

                log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"post-publish inventory projection pending: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);

            }

        }

    }



    private static bool TryValidateC187(ReadOnlySpan<byte> body, out string error)

    {

        const int FixedLength = 414;

        const int MaximumBody = 16384;

        error = "invalid C187 geometry";

        if (body.Length < FixedLength || body.Length > MaximumBody || body.Length % 8 != 0)

            return false;

        if (body[0] != 0)

        {

            error = "unsupported C187 view selector";

            return false;

        }

        // The sender only emits C187 when object+3084 is nonzero.

        if (BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(5, 2)) == 0)

        {

            error = "empty C187 filter scope";

            return false;

        }

        int vectorCount = body[413];

        int logicalLength = checked(FixedLength + vectorCount * sizeof(uint));

        int padding = body.Length - logicalLength;

        // C187 selects Skipjack (187 % 14 = slot5, block size 8); only a

        // zero-filled final partial block is admitted.

        if (padding < 0 || padding >= 8 || body.Slice(logicalLength).IndexOfAnyExcept((byte)0) >= 0)

        {

            error = "invalid C187 vector extent or nonzero block padding";

            return false;

        }

        error = string.Empty;

        return true;

    }



    // C182..189 error1 callbacks read one further u8 selector after the

    // dispatcher envelope. Zero explicitly selects the ordinary auction view.

    public static byte[] Failure() => new byte[] { 0, 1, 0, 0 };



    public static byte[] BuildSearchSuccess(byte viewKind, Cn115AuctionSearchPage page, Cn115Inventory? inventory = null)

    {

        List<byte[]> rows = new(page.Rows.Count);

        foreach (Cn115AuctionListing listing in page.Rows)

            rows.Add(BuildCommonRow(listing, inventory));

        byte[] payload = AuctionSearchRowCn115.BuildPayload(viewKind, page.Total, rows);

        byte[] response = new byte[payload.Length + 1];

        response[0] = 1;

        payload.CopyTo(response, 1);

        return response;

    }



    /// <summary>

    /// C189 ordinary-list policy projection. The current-client row map is shared

    /// with C186; C189 then applies its exact 258-to-245 copy ranges. This does

    /// not claim that the native server's query source or mode semantics are known.

    /// </summary>

    public static byte[] BuildC189Success(IReadOnlyList<Cn115AuctionListing> listings, Cn115Inventory inventory)

    {

        ArgumentNullException.ThrowIfNull(listings);

        ArgumentNullException.ThrowIfNull(inventory);

        if (listings.Count > AuctionList189Cn115.MaximumRows)

            throw new InvalidDataException("C189 ordinary list exceeds the current client's u8 row window");

        byte[][] rows = listings

            .Select(listing => AuctionList189Cn115.FromCommon(BuildCommonRow(listing, inventory)))

            .ToArray();

        return AuctionList189Cn115.BuildSuccess(0, rows);

    }



    public static byte[] BuildOwnSuccess(IReadOnlyList<Cn115AuctionListing> listings, Cn115Inventory inventory)

    {

        ArgumentNullException.ThrowIfNull(listings);

        ArgumentNullException.ThrowIfNull(inventory);

        if (listings.Count > byte.MaxValue) throw new InvalidDataException("Auction own-list exceeds client u8 count");

        byte[] response = new byte[checked(4 + listings.Count * 262)];

        response[0] = 1;

        // Exact C188 callback consumes selector/header/count. Header0 is an

        // explicit local policy; its business meaning is not established.

        response[1] = 0;

        response[2] = 0;

        response[3] = (byte)listings.Count;

        for (int i = 0; i < listings.Count; i++)

        {

            byte[] common = BuildCommonRow(listings[i], inventory);

            Span<byte> own = response.AsSpan(4 + i * 262, 262);

            // Ordinary mode1 1414eb576..1414eb708 projects own262 to common258.

            // Keep state110 metadata through own250; the gold-only projection

            // hardcodes that property and cannot be reused for ordinary rows.

            common.AsSpan(0, 8).CopyTo(own);

            common.AsSpan(9, 4).CopyTo(own[8..]);

            common.AsSpan(13, 4).CopyTo(own[12..]);

            own[29] = common[21];

            common.AsSpan(22, 186).CopyTo(own[30..]);

            common.AsSpan(208, 30).CopyTo(own[216..]);

            common.AsSpan(238, 4).CopyTo(own[246..]);

            common.AsSpan(17, 4).CopyTo(own[250..]);

            common.AsSpan(250, 8).CopyTo(own[254..]);

            // Region and first8 optional tail bytes have no ordinary own source.

            if (common[8] != 0 || common.AsSpan(242, 8).IndexOfAnyExcept((byte)0) >= 0)

                throw new InvalidDataException("Ordinary own row cannot preserve optional metadata");

        }

        return response;

    }



    private static byte[] BuildCommonRow(Cn115AuctionListing listing, Cn115Inventory? inventory)

    {

        if (listing.Sockets.Length != 0 || listing.Auxiliary.Length != 0 || listing.Fusion.Length != 0

            || listing.AvatarSuffix != 0 || listing.ListingId <= 0 || listing.TotalPrice > int.MaxValue)

            throw new InvalidDataException("Auction row has unsupported external extensions or total price");

        // Explicit minimal server policy: local region selector0, ordinary member0,

        // no optional tail. These are not asserted to be client business defaults.

        var metadata = new AuctionSearchRowCn115.Metadata(0, 0, new byte[30], 0, new byte[16]);

        if (inventory is not null && ((inventory.Equipment(listing.ItemId) is null) == (inventory.Stackable(listing.ItemId) is null)))

            throw new InvalidDataException("Auction row has missing or ambiguous real PVF type");

        return inventory?.Equipment(listing.ItemId) is not null

            ? AuctionSearchRowCn115.BuildEquipmentRow((ulong)listing.ListingId, listing.ItemId, listing.Quantity,

                -1, checked((int)listing.TotalPrice), listing.State, metadata)

            : AuctionSearchRowCn115.BuildRow((ulong)listing.ListingId, listing.ItemId, listing.Quantity,

                -1, checked((int)listing.TotalPrice), listing.State, metadata);

    }

}



public static class Cn115NativeAuctionRegistration

{

    private static readonly object Gate = new();

    private static Cn115AuctionStore? store;

    private static IReadOnlyList<Cn115NativeAuctionHandler>? handlers;

    private static bool searchAttached;

    private static bool ordinaryAttached;

    private static bool ordinaryDependenciesReady;

    private static bool goldAttached;

    private static Cn115NativeGoldReadService? goldRead;

    private static Cn115GoldConsignment? goldCancelService;

    private static Cn115NativeGoldTrade? goldTradeService;

    private static Cn115CashBalanceHandler? cashBalanceService;

    private static Cn115NativeAuctionMaintenance? maintenance;



    static Cn115NativeAuctionRegistration() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();

    // [SERVER_POLICY V5-10] 2012 saves an opaque, account-owned search filter. The native
    // response stays unchanged. Only the selected owner may request this private summary.
    internal static string ReadLocalPreset(long account, string[] args, Action ensureSelected)
    {
        if (args.Length != 4 || !byte.TryParse(args[2], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var category) || category > 6 ||
            !byte.TryParse(args[3], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var slot))
            return "[畅玩预设] 格式 !畅玩 预设 分类(0-6) 槽位(0-255)";
        ensureSelected();
        byte[]? content;
        lock (Gate)
        {
            if (!searchAttached || store == null) return "[畅玩预设] 当前配置未启用";
            content = store.SearchPreset(account, category, slot);
        }
        ensureSelected();
        string label = $"[畅玩预设] 分类 {category} 槽位 {slot}";
        if (content == null) return label + " 未保存";
        if (content.Length != AuctionSearchPresetRequestCn115.PayloadLength)
            throw new InvalidDataException("Unexpected saved auction preset size");
        var checksum = System.Security.Cryptography.SHA256.HashData(content);
        return label + " 已保存 校验 " + Convert.ToHexString(checksum.AsSpan(0, 8));
    }




    public static void Shutdown()

    {

        lock (Gate)

        {

            // A registration owns its handlers, durable services and maintenance

            // together. Stop the previous owner before another Attach may build.

            maintenance?.Dispose();

            maintenance = null;

            handlers = null;

            store?.Dispose();

            store = null;

            searchAttached = false;

            ordinaryAttached = false;

            ordinaryDependenciesReady = false;

            goldAttached = false;

            goldRead = null;

            goldCancelService = null;

            goldTradeService = null;

            cashBalanceService = null;

        }

    }



    public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog log, IEnumerable<IGameMessageHandler> existing,

        string? authoritativeMainDatabasePath = null, Cn115Inventory? inventory = null, ICharacterStore? characters = null,

        Cn115CashBalanceHandler? balances = null, PvfAuctionBundleCatalog? bundleCatalog = null)

    {

        lock (Gate)

        {

            handlers ??= Build(log, authoritativeMainDatabasePath, inventory, characters, balances, bundleCatalog);

            List<IGameMessageHandler> all = new(existing);

            HashSet<(byte, ushort)> used = all.Select(h => (h.Category, h.OpCode)).ToHashSet();

            foreach (var handler in handlers)

            {

                if (used.Add((handler.Category, handler.OpCode)))

                {

                    all.Add(handler);

                }

                else log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"C{handler.OpCode} already registered", null);

            }

            searchAttached = all.Any(h => h.Category == 1 && h.OpCode == AuctionSearchRequestCn115.OpCode

                && handlers.Contains(h));

            ordinaryAttached = IsOrdinaryWiringReady(all, handlers, ordinaryDependenciesReady);

            goldAttached = IsGoldWiringReady(all, handlers, goldRead is not null,

                goldTradeService is not null, goldCancelService is not null, cashBalanceService is not null);

            return all;

        }

    }



    internal static bool IsOrdinaryWiringReady(IEnumerable<IGameMessageHandler> attachedHandlers,

        IReadOnlyList<Cn115NativeAuctionHandler> nativeHandlers, bool dependenciesReady)

    {

        if (!dependenciesReady) return false;

        IGameMessageHandler[] attached = attachedHandlers.ToArray();

        return new ushort[] { 182, 183, 184, 185, 186, 188 }.All(op =>

            attached.Any(h => h.Category == 1 && h.OpCode == op && nativeHandlers.Contains(h)));

    }



    internal static bool IsGoldWiringReady(IEnumerable<IGameMessageHandler> attachedHandlers,

        IReadOnlyList<Cn115NativeAuctionHandler> nativeHandlers, bool readReady, bool tradeReady,

        bool cancelReady, bool balancesReady)

    {

        if (!readReady || !tradeReady || !cancelReady || !balancesReady) return false;

        IGameMessageHandler[] attached = attachedHandlers.ToArray();

        return new ushort[] { 182, 183, 184, 185, 186, 188 }.All(op =>

            attached.Any(h => h.Category == 1 && h.OpCode == op && nativeHandlers.Contains(h)));

    }



    private static IReadOnlyList<Cn115NativeAuctionHandler> Build(IProtocolLog log,

        string? authoritativeMainDatabasePath, Cn115Inventory? inventory, ICharacterStore? characters, Cn115CashBalanceHandler? balances, PvfAuctionBundleCatalog? bundleCatalog)

    {

        Cn115NativeAuctionPublish? publish = null;

        Cn115GoldConsignment? goldCancel = null;

        Cn115NativeAuctionTrade? ordinaryTrade = null;

        Cn115NativeGoldTrade? goldTrade = null;

        try

        {

            string? main = authoritativeMainDatabasePath ?? Environment.GetEnvironmentVariable("DNF_AUCTION_MAIN_DB");

            if (string.IsNullOrWhiteSpace(main))

                main = new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }

                    .Select(root => Path.Combine(root, "data", "dnf115cn.db")).FirstOrDefault(File.Exists)

                    ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "dnf115cn.db");

            string path = Environment.GetEnvironmentVariable("DNF_AUCTION_DB")

                ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(main))!, "auction.db");

            store = new Cn115AuctionStore(path);

            _ = store.SearchNative(Array.Empty<uint>(), 0, uint.MaxValue, 0, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            if (characters is not null) goldRead = new Cn115NativeGoldReadService(store);

            if (characters is not null && inventory is not null)

            {

                publish = new Cn115NativeAuctionPublish(characters, inventory, store, log, new Cn115AuctionOptions

                {

                    MaxListings = Cn115AuctionOptions.IntFromEnv("DNF_AUCTION_MAX_LISTINGS", 10)

                });

                // Identical durable services and paid-cash ledger, UI-selected lifetime.

                var goldOptions = new Cn115GoldConsignmentOptions();

                var goldOptions48 = new Cn115GoldConsignmentOptions

                {

                    OrderSeconds = 172800, MinimumGold = goldOptions.MinimumGold,

                    MaximumGold = goldOptions.MaximumGold, MaxOrders = goldOptions.MaxOrders,

                    Commodity = goldOptions.Commodity, DeliveryAddress = goldOptions.DeliveryAddress,

                    MailLifetimeSeconds = goldOptions.MailLifetimeSeconds

                };

                var cash = new SqliteCashShopStore(new SqliteConnectionFactory(main));

                var ledger = new Cn115CashShopLedger(cash, goldOptions);

                goldCancel = new Cn115GoldConsignment(store, inventory.PersistenceStore, ledger, log, goldOptions);

                var gold48 = new Cn115GoldConsignment(store, inventory.PersistenceStore, ledger, log, goldOptions48);

                goldTrade = new Cn115NativeGoldTrade(characters, inventory, store, goldCancel, gold48, log);

                goldCancelService = goldCancel;

                goldTradeService = goldTrade;

                cashBalanceService = balances;

                ordinaryTrade = new Cn115NativeAuctionTrade(characters, inventory, store, log);

                maintenance = new Cn115NativeAuctionMaintenance(publish, log, goldReturns: goldCancel, ordinaryTrade: ordinaryTrade, goldTrade: goldTrade);

            }

            ordinaryDependenciesReady = store is not null && inventory is not null && characters is not null

                && publish is not null && ordinaryTrade is not null;

            log.Write(ProtocolLogLevel.Info, "AUCTION-NATIVE", $"Native auction C182/C183/C184/C185/C186/C188 and gold read C186/C188 registered db={path}; PVF free-trade publish, ordinary buyout/cancel, gold C182 preparation, C183 sale, C184 cancel and C185 paid-cash purchase enabled", null);

        }

        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException

            || ex is ArgumentException || ex is Microsoft.Data.Sqlite.SqliteException)

        {

            store = null;

            ordinaryDependenciesReady = false;

            log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"Native search unavailable: {ex.GetType().Name}: {ex.Message}", null);

        }

        // Each opcode has an exact-client registered consumer. Unclosed contracts

        // return the proven failure envelope and never invoke the legacy word parser.

        if (bundleCatalog is null) log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", "C1844 bundle query gated: current PVF catalog unavailable", null);

        else log.Write(ProtocolLogLevel.Info, "AUCTION-NATIVE", $"C1844 bundle query PVF groups={bundleCatalog.GroupCount} items={bundleCatalog.ItemCount} fingerprint={bundleCatalog.Fingerprint}", null);

        return Enumerable.Range(182, 8).Append(1839).Append(2012).Append(Cn115AuctionBundleBuyRequestCn115.OpCode).Select(op => new Cn115NativeAuctionHandler((ushort)op, store, log, inventory, characters, goldRead, publish, goldCancel, ordinaryTrade, goldTrade, balances, bundleCatalog)).ToArray();

    }



    public static async Task SendAvailabilityAsync(GameConnectionState connection, byte[] keys, IProtocolLog log, CancellationToken ct)

    {

        bool available, goldAvailable;

        Cn115AuctionStore? activeStore;

        Cn115NativeGoldReadService? activeGoldRead;

        lock (Gate)

        {

            activeStore = store;

            activeGoldRead = goldRead;

            available = searchAttached && ordinaryAttached && activeStore is not null;

            goldAvailable = goldAttached && activeGoldRead is not null;

        }

        if (available)

        {

            try { _ = activeStore!.SearchNative(Array.Empty<uint>(), 0, uint.MaxValue, 0, DateTimeOffset.UtcNow.ToUnixTimeSeconds()); }

            catch (Exception ex) when (ex is IOException || ex is Microsoft.Data.Sqlite.SqliteException)

            {

                available = false;

                log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"Availability probe failed: {ex.Message}", connection.ConnectionId);

            }

        }

        if (goldAvailable && !activeGoldRead!.Probe(out string outcome))

        {

            goldAvailable = false;

            log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", outcome, connection.ConnectionId);

        }

        foreach (var kind in new[] { AuctionServiceCn115.ServiceKind.Auction, AuctionServiceCn115.ServiceKind.GoldConsignment })

        {

            byte[] body = AuctionServiceCn115.BuildState(kind,

                kind == AuctionServiceCn115.ServiceKind.Auction ? available : goldAvailable);

            ushort op = AuctionServiceCn115.StateNotification;

            await connection.Sink.SendAsync(GamePacketCn115.Seal(0, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true)),

                $"CN115 auction service kind={(byte)kind} available={body[1]}", ct).ConfigureAwait(false);

        }

    }

}

