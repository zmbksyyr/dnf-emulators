namespace DNF115CN.Persistence;

public sealed record StoredMail(long Id, MailAttachment Attachment, string Sender, long CreatedAt, long ExpiresAt, int Status);
