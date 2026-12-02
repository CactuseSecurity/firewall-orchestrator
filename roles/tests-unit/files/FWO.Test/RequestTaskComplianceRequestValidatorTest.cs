using FWO.Basics;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class RequestTaskComplianceRequestValidatorTest
    {
        private const int kMaxLimit = GlobalConst.kDefaultMaxRestResponseObjectLimit;

        [Test]
        public void Validate_AcceptsOmittedOptionsWithDefaults()
        {
            RequestTaskComplianceRequest request = Deserialize("""{"ticketId": 7}""");

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request, kMaxLimit);

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors, Is.Empty);
                Assert.That(request.Options.Limit, Is.Null);
                Assert.That(request.Options.Offset, Is.Null);
                Assert.That(request.Options.RecheckAll, Is.Null);
                Assert.That(request.Options.Filter, Is.Null);
            });
        }

        [Test]
        public void Validate_TreatsNullOptionsAndNullFilterKeysAsUnrestricted()
        {
            RequestTaskComplianceRequest withNullOptions = Deserialize("""{"ticketId": 7, "options": null}""");
            RequestTaskComplianceRequest withNullFilterKeys = Deserialize(
                """{"ticketId": 7, "options": {"recheckAll": null, "limit": null, "offset": null, "filter": {"taskId": null, "isCompliant": null, "reason": null, "reasonsTruncated": null}}}""");

            Assert.Multiple(() =>
            {
                Assert.That(RequestTaskComplianceRequestValidator.Validate(withNullOptions, kMaxLimit).Errors, Is.Empty);
                Assert.That(withNullOptions.Options, Is.Not.Null);
                Assert.That(RequestTaskComplianceRequestValidator.Validate(withNullFilterKeys, kMaxLimit).Errors, Is.Empty);
            });
        }

        [Test]
        public void Validate_RequiresABody()
        {
            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(null, kMaxLimit);

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors, Has.Count.EqualTo(1));
                Assert.That(result.Errors[0].Path, Is.EqualTo(RequestTaskComplianceValidationSchema.kRootPath));
                Assert.That(result.Errors[0].Message, Does.Contain("ticketId"));
            });
        }

        [TestCase("{}", "is required")]
        [TestCase("""{"ticketId": 0}""", "greater than 0")]
        [TestCase("""{"ticketId": -3}""", "greater than 0")]
        public void Validate_RejectsMissingOrInvalidTicketId(string json, string expectedMessage)
        {
            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(Deserialize(json), kMaxLimit);

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors, Has.Count.EqualTo(1));
                Assert.That(result.Errors[0].Path, Is.EqualTo(RequestTaskComplianceValidationSchema.kTicketIdPath));
                Assert.That(result.Errors[0].Message, Does.Contain(expectedMessage));
            });
        }

        [TestCase(1, true)]
        [TestCase(kMaxLimit, true)]
        [TestCase(0, false)]
        [TestCase(kMaxLimit + 1, false)]
        public void Validate_ChecksTheLimitBounds(int limit, bool valid)
        {
            RequestTaskComplianceRequest request = Deserialize($$$"""{"ticketId": 7, "options": {"limit": {{{limit}}}}}""");

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request, kMaxLimit);

            Assert.That(result.Errors.Select(error => error.Path),
                valid ? Is.Empty : Is.EqualTo(new List<string> { RequestTaskComplianceValidationSchema.kLimitPath }));
        }

        [Test]
        public void Validate_BoundsTheLimitByTheGivenMaximum()
        {
            int configuredMaxLimit = GlobalConst.kMinRestResponseObjectLimit;
            RequestTaskComplianceRequest atMaximum = new() { TicketId = 7, Options = new() { Limit = configuredMaxLimit } };
            RequestTaskComplianceRequest aboveMaximum = new() { TicketId = 7, Options = new() { Limit = configuredMaxLimit + 1 } };

            RequestValidationErrorResponse aboveErrors = RequestTaskComplianceRequestValidator.Validate(aboveMaximum, configuredMaxLimit);

            Assert.Multiple(() =>
            {
                Assert.That(RequestTaskComplianceRequestValidator.Validate(atMaximum, configuredMaxLimit).Errors, Is.Empty);
                Assert.That(aboveErrors.Errors.Single().Path, Is.EqualTo(RequestTaskComplianceValidationSchema.kLimitPath));
                Assert.That(aboveErrors.Errors.Single().Message, Does.Contain($"between 1 and {configuredMaxLimit}"));
            });
        }

        [Test]
        public void Validate_ReportsAllErrorsTogether()
        {
            string tooLongReason = new('x', RequestTaskComplianceFilter.kMaxReasonLength + 1);
            RequestTaskComplianceRequest request = Deserialize(
                "{\"ticketId\": 0, \"unknown\": 1, \"options\": {\"limit\": 0, \"offset\": -1, \"sort\": \"x\", \"filter\": {\"reason\": \"" + tooLongReason + "\", \"state\": 3}}}");

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request, kMaxLimit);

            Assert.That(result.Errors.Select(error => error.Path), Is.EquivalentTo(
            [
                RequestTaskComplianceValidationSchema.kTicketIdPath,
                RequestTaskComplianceValidationSchema.kLimitPath,
                RequestTaskComplianceValidationSchema.kOffsetPath,
                RequestTaskComplianceValidationSchema.kReasonFilterPath,
                "unknown",
                "options.sort",
                "options.filter.state"
            ]));
        }

        [Test]
        public void ValidationMessages_UseTheSchemaDescriptions()
        {
            RequestTaskComplianceRequest request = Deserialize(
                "{\"ticketId\": 7, \"options\": {\"limit\": 0, \"filter\": {\"reason\": \"" + new string('x', RequestTaskComplianceFilter.kMaxReasonLength + 1) + "\"}}}");

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request, kMaxLimit);

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors.Single(error => error.Path == RequestTaskComplianceValidationSchema.kLimitPath).Message,
                    Is.EqualTo(ListPaging.BuildLimitError(RequestTaskComplianceValidationSchema.kLimitPath, kMaxLimit)));
                Assert.That(result.Errors.Single(error => error.Path == RequestTaskComplianceValidationSchema.kReasonFilterPath).Message,
                    Does.Contain(RequestTaskComplianceValidationSchema.kReasonFilterDescription));
                Assert.That(RequestTaskComplianceValidationSchema.OptionsKeys.Single(key => key.JsonName == "limit").Description,
                    Does.EndWith(ListPaging.kLimitDescription));
                Assert.That(RequestTaskComplianceValidationSchema.FilterKeys.Single(key => key.JsonName == "reason").Description,
                    Is.EqualTo(RequestTaskComplianceValidationSchema.kReasonFilterDescription));
            });
        }

        [Test]
        public void BuildUnknownTicketError_NamesTheTicketId()
        {
            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.BuildUnknownTicketError(99);

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors.Single().Path, Is.EqualTo(RequestTaskComplianceValidationSchema.kTicketIdPath));
                Assert.That(result.Errors.Single().Message, Does.Contain("99").And.Contain("not accessible"));
            });
        }

        private static RequestTaskComplianceRequest Deserialize(string json)
        {
            return JsonSerializer.Deserialize<RequestTaskComplianceRequest>(json)!;
        }
    }
}
