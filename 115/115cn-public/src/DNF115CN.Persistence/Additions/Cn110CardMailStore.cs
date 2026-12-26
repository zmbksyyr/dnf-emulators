using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    private static bool QueueCardMail(SqliteConnection connection, SqliteTransaction transaction,
        long account, long character, SpecialDungeonMail? mail)
    {
        if (mail == null) return true;
        try
        {
            return QueueMail(connection, transaction, account, character, mail.Request,
                mail.Sender, mail.Attachments, mail.CreatedAt, mail.ExpiresAt);
        }
        catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
        {
            // Caller owns the transaction: inventory, gold, contract charge and
            // receipt all roll back; the frozen card remains available to retry.
            return false;
        }
    }
}
