using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class RequestTaskComplianceRequestValidatorTest
    {
        [Test]
        public void Validate_AcceptsOmittedOptionsWithDefaults()
        {
            RequestTaskComplianceRequest request = Deserialize("""{"ticketId": 7}""");

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request);

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors, Is.Empty);
                Assert.That(request.Options.Limit, Is.EqualTo(RequestTaskComplianceRequestOptions.kMaxLimit));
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
                Assert.That(RequestTaskComplianceRequestValidator.Validate(withNullOptions).Errors, Is.Empty);
                Assert.That(withNullOptions.Options, Is.Not.Null);
                Assert.That(RequestTaskComplianceRequestValidator.Validate(withNullFilterKeys).Errors, Is.Empty);
            });
        }

        [Test]
        public void Validate_RequiresABody()
        {
            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(null);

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
            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(Deserialize(json));

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors, Has.Count.EqualTo(1));
                Assert.That(result.Errors[0].Path, Is.EqualTo(RequestTaskComplianceValidationSchema.kTicketIdPath));
                Assert.That(result.Errors[0].Message, Does.Contain(expectedMessage));
            });
        }

        [TestCase(1, true)]
        [TestCase(RequestTaskComplianceRequestOptions.kMaxLimit, true)]
        [TestCase(0, false)]
        [TestCase(RequestTaskComplianceRequestOptions.kMaxLimit + 1, false)]
        public void Validate_ChecksTheLimitBounds(int limit, bool valid)
        {
            RequestTaskComplianceRequest request = Deserialize($$$"""{"ticketId": 7, "options": {"limit": {{{limit}}}}}""");

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request);

            Assert.That(result.Errors.Select(error => error.Path),
                valid ? Is.Empty : Is.EqualTo(new List<string> { RequestTaskComplianceValidationSchema.kLimitPath }));
        }

        [Test]
        public void Validate_ReportsAllErrorsTogether()
        {
            string tooLongReason = new('x', RequestTaskComplianceFilter.kMaxReasonLength + 1);
            RequestTaskComplianceRequest request = Deserialize(
                "{\"ticketId\": 0, \"unknown\": 1, \"options\": {\"limit\": 0, \"offset\": -1, \"sort\": \"x\", \"filter\": {\"reason\": \"" + tooLongReason + "\", \"state\": 3}}}");

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request);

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

            RequestValidationErrorResponse result = RequestTaskComplianceRequestValidator.Validate(request);

            Assert.Multiple(() =>
            {
                Assert.That(result.Errors.Single(error => error.Path == RequestTaskComplianceValidationSchema.kLimitPath).Message,
                    Does.Contain(RequestTaskComplianceValidationSchema.kLimitDescription));
                Assert.That(result.Errors.Single(error => error.Path == RequestTaskComplianceValidationSchema.kReasonFilterPath).Message,
                    Does.Contain(RequestTaskComplianceValidationSchema.kReasonFilterDescription));
                Assert.That(RequestTaskComplianceValidationSchema.OptionsKeys.Single(key => key.JsonName == "limit").Description,
                    Is.EqualTo(RequestTaskComplianceValidationSchema.kLimitDescription));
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
