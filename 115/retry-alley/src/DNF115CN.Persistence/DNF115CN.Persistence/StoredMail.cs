namespace DNF115CN.Persistence;

public sealed record StoredMail(long Id, MailAttachment Attachment, string Sender, long CreatedAt, long ExpiresAt, int Status, string Body)
{
	public StoredMail(long Id, MailAttachment Attachment, string Sender, long CreatedAt, long ExpiresAt, int Status)
		: this(Id, Attachment, Sender, CreatedAt, ExpiresAt, Status, "")
	{
	}

	public void Deconstruct(out long id, out MailAttachment attachment, out string sender, out long createdAt, out long expiresAt, out int status)
	{
		id = Id;
		attachment = Attachment;
		sender = Sender;
		createdAt = CreatedAt;
		expiresAt = ExpiresAt;
		status = Status;
	}
}
