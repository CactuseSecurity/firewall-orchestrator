using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using NUnit.Framework;
using System.Net;
using System.Reflection;
using static FWO.Basics.Placeholder;

namespace FWO.Test
{
    [TestFixture]
    internal class NotificationPlaceholderResolverTest
    {
        private const string kUiHostName = "https://fwo.example.test";
        private const string kUiLink = "https://fwo.example.test/networkmodelling/APP-1/99";
        private const string kForeignLink = "https://example.invalid/login";
        private static readonly List<string> kMarkupPayloads =
        [
            "<a href=\"https://example.invalid\">Login</a>",
            "x\" onmouseover=\"alert(1)",
            "it's <b>bold</b> & 'quoted'"
        ];
        private static readonly List<string> kTextPlaceholders =
        [
            APPNAME, APPID, REQUESTING_APPNAME, REQUESTING_APPID, REQUESTER, REQUESTDATE, INTERFACE_NAME, NEW_INTERFACE_NAME, REASON, USER_NAME
        ];
        private static readonly List<string> kOwnerPlaceholders = [APPNAME, APPID, TIME_INTERVAL];

        [Test]
        public void ReplaceNotificationPlaceholders_UsesRequestingOwnerWhenRequesterNameIsMissing()
        {
            FwoOwner application = new()
            {
                Name = "Selected",
                ExtAppId = "APP-1"
            };
            FwoOwner requestingOwner = new()
            {
                Name = "Requester",
                ExtAppId = "APP-2"
            };

            string text = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(
                REQUESTER,
                new NotificationPlaceholderResolver.NotificationPlaceholderValues
                {
                    Application = application,
                    RequestingOwner = requestingOwner
                });

            Assert.That(text, Is.EqualTo("Requester"));
        }

        [Test]
        public void ReplaceNotificationPlaceholders_RendersHtmlLinkWithoutLinkName()
        {
            FwoOwner application = new()
            {
                Name = "Selected",
                ExtAppId = "APP-1"
            };
            string interfaceUrl = "https://ui.example.test/networkmodelling/APP-1/99";

            string text = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(
                INTERFACE_LINK,
                new NotificationPlaceholderResolver.NotificationPlaceholderValues
                {
                    Application = application,
                    InterfaceLinkText = "Interface Request",
                    InterfaceLinkUrl = interfaceUrl
                },
                isHtmlBody: true);

            Assert.That(text, Is.EqualTo($"<a target=\"_blank\" href=\"{interfaceUrl}\">Interface Request</a>"));
        }

        [Test]
        public void ReplaceNotificationPlaceholders_EncodesHtmlLinkAttributesAndText()
        {
            string text = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(
                INTERFACE_LINK,
                new NotificationPlaceholderResolver.NotificationPlaceholderValues
                {
                    InterfaceLinkText = "Interface",
                    InterfaceLinkName = "x\"><script>alert(1)</script>",
                    InterfaceLinkUrl = "https://example.test/interface?id=\"&mode=full"
                },
                isHtmlBody: true);

            Assert.That(text, Is.EqualTo("<a target=\"_blank\" href=\"https://example.test/interface?id=&quot;&amp;mode=full\">Interface: x&quot;&gt;&lt;script&gt;alert(1)&lt;/script&gt;</a>"));
        }
        [TestCaseSource(nameof(kMarkupPayloads))]
        public void ReplaceNotificationPlaceholders_EncodesEveryValueInHtmlBodies(string payload)
        {
            string template = string.Join("|", kTextPlaceholders);

            string html = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(template, CreateValues(payload), isHtmlBody: true);
            string plain = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(template, CreateValues(payload));

            Assert.That(html.Split('|'), Is.All.EqualTo(WebUtility.HtmlEncode(payload)));
            Assert.That(plain.Split('|'), Is.All.EqualTo(payload));
        }

        [TestCaseSource(nameof(kMarkupPayloads))]
        public void ReplaceOwnerPlaceholders_EncodesEveryValueInHtmlBodies(string payload)
        {
            string template = string.Join("|", kOwnerPlaceholders);
            FwoOwner owner = new() { Name = payload, ExtAppId = payload };

            string html = NotificationPlaceholderResolver.ReplaceOwnerPlaceholders(template, owner, payload, isHtmlBody: true);
            string plain = NotificationPlaceholderResolver.ReplaceOwnerPlaceholders(template, owner, payload);

            Assert.That(html.Split('|'), Is.All.EqualTo(WebUtility.HtmlEncode(payload)));
            Assert.That(plain.Split('|'), Is.All.EqualTo(payload));
        }

        [Test]
        public void RestrictCallerPlaceholderData_KeepsOnlyWhatTheCallerMayDecide()
        {
            NotificationPlaceholderData callerData = new()
            {
                InterfaceName = "Interface 1",
                InterfaceLinkUrl = kForeignLink,
                NewInterfaceLinkUrl = kUiLink,
                Content = "rejected because",
                Reason = "forged reason",
                RequesterName = "forged requester",
                UserName = "forged user",
                RequestDate = "01.02.2026"
            };

            NotificationPlaceholderData? restricted = NotificationPlaceholderResolver.RestrictCallerPlaceholderData(callerData, "caller", kUiHostName, out string? error);

            Assert.That(error, Is.Null);
            Assert.That(restricted, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(restricted!.InterfaceName, Is.EqualTo("Interface 1"));
                Assert.That(restricted.InterfaceLinkUrl, Is.Empty);
                Assert.That(restricted.NewInterfaceLinkUrl, Is.EqualTo(kUiLink));
                Assert.That(restricted.Content, Is.EqualTo("rejected because"));
                Assert.That(restricted.Reason, Is.Empty);
                Assert.That(restricted.RequesterName, Is.Empty);
                Assert.That(restricted.UserName, Is.EqualTo("caller"));
                Assert.That(restricted.RequestDate, Is.EqualTo("01.02.2026"));
            });
        }

        [Test]
        public void ReplaceNotificationPlaceholders_InsertsStateChangeCommentAndEncodesItInHtmlBodies()
        {
            NotificationPlaceholderResolver.NotificationPlaceholderValues values = new()
            {
                Reason = "request reason",
                StateChangeComment = "obsolete <b>\"now\"</b> & 'later'"
            };
            const string kTemplate = "@@REASON@@ | @@STATECHANGE_COMMENT@@";

            string plain = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(kTemplate, values);
            string html = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(kTemplate, values, isHtmlBody: true);

            Assert.Multiple(() =>
            {
                Assert.That(plain, Is.EqualTo("request reason | obsolete <b>\"now\"</b> & 'later'"));
                Assert.That(html, Does.Not.Contain("<b>"));
                Assert.That(html, Does.Not.Contain("\"now\""));
                Assert.That(html, Does.Contain("&lt;b&gt;"));
                Assert.That(html, Does.StartWith("request reason | obsolete "));
            });
        }

        [Test]
        public void ReplaceWorkflowPlaceholders_KeepsRequestReasonAndStateChangeCommentApart()
        {
            WfTicket ticket = new() { Id = 7, Reason = "needed for backup" };
            NotificationPlaceholderData data = new() { StateChangeComment = "interface is obsolete" };

            string subject = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(
                "Rejected: @@STATECHANGE_COMMENT@@ (requested for: @@REASON@@)", ticket, null, data);
            string withoutComment = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders("[@@STATECHANGE_COMMENT@@]", ticket, null);

            Assert.Multiple(() =>
            {
                Assert.That(subject, Is.EqualTo("Rejected: interface is obsolete (requested for: needed for backup)"));
                Assert.That(withoutComment, Is.EqualTo("[]"));
            });
        }

        [Test]
        public void ReplaceWorkflowPlaceholders_UsesTheCalendarDayOfTheGivenZoneForTheRequestDate()
        {
            WfTicket ticket = new() { Id = 7, CreationDate = new DateTime(2026, 6, 30, 22, 30, 0, DateTimeKind.Utc) };
            TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

            string inBerlin = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(REQUESTDATE, ticket, null, format: new(berlin));
            string inUtc = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(REQUESTDATE, ticket, null);
            string withoutDate = NotificationPlaceholderResolver.ReplaceWorkflowPlaceholders(REQUESTDATE, new WfTicket(), null, format: new(berlin));

            Assert.Multiple(() =>
            {
                Assert.That(inBerlin, Is.EqualTo("01.07.2026"));
                Assert.That(inUtc, Is.EqualTo("30.06.2026"));
                Assert.That(withoutDate, Is.Empty);
            });
        }

        [Test]
        public void RestrictCallerPlaceholderData_KeepsStateChangeCommentAndLimitsItsLength()
        {
            NotificationPlaceholderData callerData = new() { StateChangeComment = "interface is obsolete" };
            NotificationPlaceholderData maximum = new() { StateChangeComment = new string('c', NotificationPlaceholderResolver.kMaxCallerContentLength) };
            NotificationPlaceholderData tooLong = new() { StateChangeComment = new string('c', NotificationPlaceholderResolver.kMaxCallerContentLength + 1) };

            NotificationPlaceholderData? restricted = NotificationPlaceholderResolver.RestrictCallerPlaceholderData(callerData, "caller", kUiHostName, out string? error);

            Assert.Multiple(() =>
            {
                Assert.That(error, Is.Null);
                Assert.That(restricted?.StateChangeComment, Is.EqualTo("interface is obsolete"));
                Assert.That(NotificationPlaceholderResolver.RestrictCallerPlaceholderData(maximum, "caller", kUiHostName, out string? maximumError), Is.Not.Null);
                Assert.That(maximumError, Is.Null);
                Assert.That(NotificationPlaceholderResolver.RestrictCallerPlaceholderData(tooLong, "caller", kUiHostName, out string? tooLongError), Is.Null);
                Assert.That(tooLongError, Does.Contain(NotificationPlaceholderResolver.kMaxCallerContentLength.ToString()));
            });
        }

        [Test]
        public void Copy_ReturnsIndependentValues()
        {
            NotificationPlaceholderData original = new() { InterfaceName = "Interface 1", Content = "content" };

            NotificationPlaceholderData copy = original.Copy();
            copy.StateChangeComment = "comment";

            Assert.Multiple(() =>
            {
                Assert.That(copy, Is.Not.SameAs(original));
                Assert.That(copy.InterfaceName, Is.EqualTo("Interface 1"));
                Assert.That(copy.Content, Is.EqualTo("content"));
                Assert.That(original.StateChangeComment, Is.Empty);
            });
        }

        [Test]
        public void RestrictCallerPlaceholderData_RejectsOversizedValuesAndAcceptsNone()
        {
            NotificationPlaceholderData longName = new() { InterfaceName = new string('n', NotificationPlaceholderResolver.kMaxCallerTextLength + 1) };
            NotificationPlaceholderData longContent = new() { Content = new string('c', NotificationPlaceholderResolver.kMaxCallerContentLength + 1) };
            NotificationPlaceholderData maximum = new()
            {
                InterfaceName = new string('n', NotificationPlaceholderResolver.kMaxCallerTextLength),
                Content = new string('c', NotificationPlaceholderResolver.kMaxCallerContentLength)
            };

            Assert.Multiple(() =>
            {
                Assert.That(NotificationPlaceholderResolver.RestrictCallerPlaceholderData(longName, "caller", kUiHostName, out string? nameError), Is.Null);
                Assert.That(nameError, Does.Contain(NotificationPlaceholderResolver.kMaxCallerTextLength.ToString()));
                Assert.That(NotificationPlaceholderResolver.RestrictCallerPlaceholderData(longContent, "caller", kUiHostName, out string? contentError), Is.Null);
                Assert.That(contentError, Does.Contain(NotificationPlaceholderResolver.kMaxCallerContentLength.ToString()));
                Assert.That(NotificationPlaceholderResolver.RestrictCallerPlaceholderData(maximum, "caller", kUiHostName, out string? maximumError), Is.Not.Null);
                Assert.That(maximumError, Is.Null);
                Assert.That(NotificationPlaceholderResolver.RestrictCallerPlaceholderData(null, "caller", kUiHostName, out string? noneError), Is.Null);
                Assert.That(noneError, Is.Null);
            });
        }

        [Test]
        public void ReplaceNotificationPlaceholders_EncodesLinkUrlWithoutLinkTextInHtmlBodies()
        {
            const string kMarkupUrl = "https://fwo.example.test/x\"><img src=x>";

            string html = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(INTERFACE_LINK,
                new NotificationPlaceholderResolver.NotificationPlaceholderValues { InterfaceLinkUrl = kMarkupUrl }, isHtmlBody: true);
            string plain = NotificationPlaceholderResolver.ReplaceNotificationPlaceholders(INTERFACE_LINK,
                new NotificationPlaceholderResolver.NotificationPlaceholderValues { InterfaceLinkUrl = kMarkupUrl });

            Assert.That(html, Is.EqualTo(WebUtility.HtmlEncode(kMarkupUrl)));
            Assert.That(plain, Is.EqualTo(kMarkupUrl));
        }

        [Test]
        public void RestrictCallerPlaceholderData_KeepsOnlyTheNormalisedUiLink()
        {
            NotificationPlaceholderData callerData = new() { InterfaceLinkUrl = kUiHostName + "/x\"><img src=x>" };

            NotificationPlaceholderData? restricted = NotificationPlaceholderResolver.RestrictCallerPlaceholderData(callerData, "caller", kUiHostName, out _);

            Assert.That(restricted!.InterfaceLinkUrl, Does.StartWith(kUiHostName + "/x"));
            Assert.That(restricted.InterfaceLinkUrl, Does.Not.Contain("\"").And.Not.Contain("<").And.Not.Contain(">"));
        }

        [TestCase(kUiLink, kUiHostName, true)]
        [TestCase("https://FWO.example.test/x", kUiHostName, true)]
        [TestCase(kForeignLink, kUiHostName, false)]
        [TestCase("https://fwo.example.test.example.invalid/x", kUiHostName, false)]
        [TestCase("https://fwo.example.test@example.invalid/x", kUiHostName, false)]
        [TestCase("https://fwo.example.test:8443/x", kUiHostName, false)]
        [TestCase("javascript:alert(1)", kUiHostName, false)]
        [TestCase("/networkmodelling/APP-1/99", kUiHostName, false)]
        [TestCase("https://fwo.example.test/fwo/networkmodelling", "https://fwo.example.test/fwo/", true)]
        [TestCase("https://fwo.example.test/fwox/networkmodelling", "https://fwo.example.test/fwo", false)]
        [TestCase("", kUiHostName, false)]
        [TestCase(kUiLink, "", false)]
        public void IsUiLink_AcceptsOnlyLinksIntoTheConfiguredUi(string url, string uiHostName, bool expected)
        {
            Assert.That(NotificationPlaceholderResolver.IsUiLink(url, uiHostName), Is.EqualTo(expected));
        }

        [TestCase(NotificationLayout.HtmlInBody, true)]
        [TestCase(NotificationLayout.SimpleText, false)]
        public void BuildWorkflowActionBody_EncodesCallerContentForHtmlBodies(NotificationLayout layout, bool encoded)
        {
            const string kContent = "<a href=\"https://example.invalid\">Login</a>";
            FwoNotification notification = new() { Layout = layout, EmailBody = "Reason: " + CONTENT };
            MethodInfo buildBody = typeof(EmailHelper).GetMethod("BuildWorkflowActionBody", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(nameof(EmailHelper), "BuildWorkflowActionBody");

            object?[] arguments = [notification, null, new NotificationPlaceholderData { Content = kContent }];

            string body = (string)buildBody.Invoke(null, arguments)!;

            Assert.That(body, Is.EqualTo("Reason: " + (encoded ? WebUtility.HtmlEncode(kContent) : kContent)));
        }

        [TestCase("Rejected: " + STATECHANGE_COMMENT + ".", "Rejected: " + STATECHANGE_COMMENT + ".")]
        [TestCase("Rejected: " + STATECHANGE_COMMENT + ". " + CONTENT, "Rejected: " + STATECHANGE_COMMENT + ". obsolete")]
        [TestCase("Rejected: " + CONTENT, "Rejected: obsolete")]
        [TestCase("Rejected: ", "Rejected: obsolete")]
        public void BuildWorkflowActionBody_DoesNotAppendContentShownAsStateChangeComment(string template, string expectedBody)
        {
            FwoNotification notification = new() { Layout = NotificationLayout.SimpleText, EmailBody = template };
            NotificationPlaceholderData data = new() { Content = "obsolete", StateChangeComment = "obsolete" };

            string body = InvokeBuildWorkflowActionBody(notification, data);

            Assert.That(body, Is.EqualTo(expectedBody));
        }

        [Test]
        public void BuildWorkflowActionBody_AppendsContentThatDiffersFromTheStateChangeComment()
        {
            FwoNotification notification = new() { Layout = NotificationLayout.SimpleText, EmailBody = "Comment: " + STATECHANGE_COMMENT + ". " };
            NotificationPlaceholderData data = new() { Content = "other content", StateChangeComment = "obsolete" };

            string body = InvokeBuildWorkflowActionBody(notification, data);

            Assert.That(body, Is.EqualTo("Comment: " + STATECHANGE_COMMENT + ". other content"));
        }

        private static string InvokeBuildWorkflowActionBody(FwoNotification notification, NotificationPlaceholderData data)
        {
            MethodInfo buildBody = typeof(EmailHelper).GetMethod("BuildWorkflowActionBody", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(nameof(EmailHelper), "BuildWorkflowActionBody");
            object?[] arguments = [notification, null, data];
            return (string)buildBody.Invoke(null, arguments)!;
        }

        private static NotificationPlaceholderResolver.NotificationPlaceholderValues CreateValues(string payload)
        {
            return new NotificationPlaceholderResolver.NotificationPlaceholderValues
            {
                Application = new FwoOwner { Name = payload, ExtAppId = payload },
                RequestingOwner = new FwoOwner { Name = payload, ExtAppId = payload },
                RequesterName = payload,
                RequestDate = payload,
                InterfaceName = payload,
                NewInterfaceName = payload,
                Reason = payload,
                UserName = payload
            };
        }
    }
}
