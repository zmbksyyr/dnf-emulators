using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record ActivityRewardMail(Guid Request, string Sender, IReadOnlyList<MailAttachment> Attachments, long ExpiresAt, string Body)
{
	public ActivityRewardMail(Guid Request, string Sender, IReadOnlyList<MailAttachment> Attachments, long ExpiresAt)
		: this(Request, Sender, Attachments, ExpiresAt, "")
	{
	}

	public void Deconstruct(out Guid request, out string sender, out IReadOnlyList<MailAttachment> attachments, out long expiresAt)
	{
		request = Request;
		sender = Sender;
		attachments = Attachments;
		expiresAt = ExpiresAt;
	}
}
