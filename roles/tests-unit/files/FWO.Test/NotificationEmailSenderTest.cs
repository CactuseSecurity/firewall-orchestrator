using FWO.Mail;
using FWO.Middleware.Server.Services;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class NotificationEmailSenderTest
{
    [Test]
    public async Task SendAsync_ReturnsFalseWhenSmtpConnectionFails()
    {
        MailData mail = new(["recipient@example.test"], "subject") { Body = "body" };
        EmailConnection connection = new("127.0.0.1", 1, EmailEncryptionMethod.None, "", "", "sender@example.test");

        bool result = await new NotificationEmailSender().SendAsync(mail, connection, html: false);

        Assert.That(result, Is.False);
    }
}
