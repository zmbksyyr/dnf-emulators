using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Buffers.Binary;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Explicit trusted server adapter identity, never a client-supplied increment.</summary>
public sealed record InventoryUseOptIn(string Adapter, int Revision)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Adapter) || Adapter.Length > 128 || Revision <= 0)
            throw new ArgumentException("Invalid successful-use adapter identity");
        foreach (char ch in Adapter)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_' or ':'))
                throw new ArgumentException("Invalid successful-use adapter identity");
    }
}

/// <summary>One committed operation invocation; not native input2 and not consumed quantity.</summary>
public sealed record InventoryUseCommitFact(
    long Account, long Character, string OperationKey, byte[] RequestHash,
    InventoryItemRecord VerifiedSource, int ActorLevelBeforeEffect,
    int ActorTownStateBeforeEffect, InventoryUseOptIn OptIn)
{
    public int Invocations => 1;
}

/// <summary>
/// Trusted synchronous SQL participant. Use only the supplied live connection/transaction;
/// never open, commit, roll back, dispose, send packets or retain handles for later work.
/// Throwing aborts the outer use, its receipt and all participant writes together.
/// </summary>
public interface IInventoryUseCommitParticipant
{
    void Apply(SqliteConnection connection, SqliteTransaction transaction, InventoryUseCommitFact fact);
}

public sealed partial class SqliteInventoryStore
{
    public IInventoryUseCommitParticipant? UseCommitParticipant { get; init; }

    private static void ApplyUseCommitParticipant(IInventoryUseCommitParticipant participant,
        SqliteConnection connection, SqliteTransaction transaction, InventoryUseCommitFact fact)
    {
        if (connection.State != ConnectionState.Open || !ReferenceEquals(transaction.Connection, connection))
            throw new InvalidOperationException("Successful use requires the supplied active transaction");
        participant.Apply(connection, transaction, fact);
        if (connection.State != ConnectionState.Open || !ReferenceEquals(transaction.Connection, connection))
            throw new InvalidOperationException("Successful-use participant changed outer transaction ownership");
    }

    private static InventoryUseCommitFact ReadUseCommitFact(SqliteConnection connection,
        SqliteTransaction transaction, long account, long character, string key, byte[] requestHash,
        InventoryItemRecord verifiedSource, InventoryUseOptIn optIn)
    {
        if (verifiedSource.Instance <= 0 || verifiedSource.Item is 0 or uint.MaxValue
            || verifiedSource.Address.Slot < 0 || verifiedSource.State.Length != 212
            || verifiedSource.Sockets.Length > 65536 || verifiedSource.Auxiliary.Length > 65536
            || BinaryPrimitives.ReadUInt32LittleEndian(verifiedSource.State.AsSpan(2)) != verifiedSource.Item)
            throw new InvalidDataException("Invalid verified successful-use source");
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT level,town_state,typeof(level),typeof(town_state) FROM character WHERE character_id=$character AND account_id=$account";
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$account", account);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetString(2) != "integer" || reader.GetString(3) != "integer")
            throw new InvalidDataException("Invalid successful-use actor snapshot");
        long level = reader.GetInt64(0), townState = reader.GetInt64(1);
        if (level is < 1 or > 150 || townState < int.MinValue || townState > int.MaxValue)
            throw new InvalidDataException("Invalid successful-use actor snapshot");
        var source = verifiedSource with
        {
            State = verifiedSource.State.ToArray(),
            Sockets = verifiedSource.Sockets.ToArray(),
            Auxiliary = verifiedSource.Auxiliary.ToArray(),
            Fusion = verifiedSource.Fusion?.ToArray()
        };
        return new InventoryUseCommitFact(account, character, key, requestHash.ToArray(), source,
            (int)level, (int)townState, optIn);
    }
}
