using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using NUnit.Framework;
using System.Text.Json;
using Schema = FWO.Middleware.Server.Requests.ResolveAddressZonesValidationSchema;

namespace FWO.Test;

[TestFixture]
internal class ResolveAddressZonesRequestValidatorTest
{
    private const int kMaxLimit = GlobalConst.kDefaultMaxRestResponseObjectLimit;

    [Test]
    public void Validate_AcceptsOmittedOptionsWithDefaults()
    {
        ResolveAddressZonesRequest request = Deserialize("""{"addresses": [{"ipHost": "10.0.0.1"}]}""");

        RequestValidationErrorResponse result = ResolveAddressZonesRequestValidator.Validate(request, kMaxLimit);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors, Is.Empty);
            Assert.That(request.Options.Limit, Is.Null);
            Assert.That(request.Options.Offset, Is.Null);
            Assert.That(request.Options.Filter, Is.Null);
        });
    }

    [Test]
    public void Validate_TreatsNullOptionsAndNullFilterKeysAsUnrestricted()
    {
        ResolveAddressZonesRequest withNullOptions = Deserialize("""{"addresses": [{"ipNetwork": "10.0.0.0/24"}], "options": null}""");
        ResolveAddressZonesRequest withNullFilterKeys = Deserialize(
            """{"addresses": [{"ipRange": ["10.0.0.1", "10.0.0.9"]}], "options": {"limit": null, "offset": null, "filter": {"addressIndex": null, "zoneId": null, "zoneName": null}}}""");

        Assert.Multiple(() =>
        {
            Assert.That(ResolveAddressZonesRequestValidator.Validate(withNullOptions, kMaxLimit).Errors, Is.Empty);
            Assert.That(withNullOptions.Options, Is.Not.Null);
            Assert.That(ResolveAddressZonesRequestValidator.Validate(withNullFilterKeys, kMaxLimit).Errors, Is.Empty);
        });
    }

    [Test]
    public void Validate_RequiresABody()
    {
        RequestValidationErrorResponse result = ResolveAddressZonesRequestValidator.Validate(null, kMaxLimit);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors, Has.Count.EqualTo(1));
            Assert.That(result.Errors[0].Path, Is.EqualTo(Schema.kRootPath));
            Assert.That(result.Errors[0].Message, Does.Contain("addresses"));
        });
    }

    [TestCase("{}", "is required")]
    [TestCase("""{"addresses": []}""", "must not be empty")]
    public void Validate_RejectsMissingOrEmptyAddresses(string json, string expectedMessage)
    {
        RequestValidationErrorResponse result = ResolveAddressZonesRequestValidator.Validate(Deserialize(json), kMaxLimit);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors, Has.Count.EqualTo(1));
            Assert.That(result.Errors[0].Path, Is.EqualTo(Schema.kAddressesPath));
            Assert.That(result.Errors[0].Message, Does.Contain(expectedMessage));
        });
    }

    [Test]
    public void Validate_RejectsMoreThanTheMaximumOfAddresses()
    {
        ResolveAddressZonesRequest request = new()
        {
            Addresses = [.. Enumerable.Range(0, ResolveAddressZonesParameters.kMaxAddresses + 1)
                .Select(_ => (AddressInputRequest?)new AddressInputRequest { IpHost = "10.0.0.1" })]
        };
        ResolveAddressZonesRequest maximum = new()
        {
            Addresses = [.. Enumerable.Range(0, ResolveAddressZonesParameters.kMaxAddresses)
                .Select(_ => (AddressInputRequest?)new AddressInputRequest { IpHost = "10.0.0.1" })]
        };

        RequestValidationErrorResponse result = ResolveAddressZonesRequestValidator.Validate(request, kMaxLimit);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Is.EqualTo(new List<string> { Schema.kAddressesPath }));
            Assert.That(result.Errors[0].Message, Does.Contain(ResolveAddressZonesParameters.kMaxAddresses.ToString()));
            Assert.That(ResolveAddressZonesRequestValidator.Validate(maximum, kMaxLimit).Errors, Is.Empty);
        });
    }

    [TestCase(1, null, true)]
    [TestCase(kMaxLimit, 0, true)]
    [TestCase(0, null, false)]
    [TestCase(kMaxLimit + 1, null, false)]
    [TestCase(null, -1, false)]
    public void Validate_ChecksLimitAndOffsetBounds(int? limit, int? offset, bool valid)
    {
        ResolveAddressZonesRequest request = Deserialize("""{"addresses": [{"ipHost": "10.0.0.1"}]}""");
        request.Options = new ResolveAddressZonesRequestOptions { Limit = limit, Offset = offset };

        RequestValidationErrorResponse result = ResolveAddressZonesRequestValidator.Validate(request, kMaxLimit);

        Assert.That(result.Errors, valid ? Is.Empty : Has.Count.EqualTo(1));
    }

    [Test]
    public void Validate_ReportsEveryErrorOfTheRequestTogether()
    {
        string tooLongName = new('x', ResolveAddressZonesFilter.kMaxZoneNameLength + 1);
        ResolveAddressZonesRequest request = Deserialize(
            $$"""
            {
              "addresses": [null, {"ipHost": "10.0.0.1", "ipNetwork": "10.0.0.0/24"}, {"ipHost": "999.0.0.1", "mask": 1}],
              "unknown": 1,
              "options": {
                "limit": 0,
                "offset": -1,
                "sort": "x",
                "filter": {"addressIndex": -1, "zoneId": 0, "zoneName": "{{tooLongName}}", "zone": 1}
              }
            }
            """);

        RequestValidationErrorResponse result = ResolveAddressZonesRequestValidator.Validate(request, kMaxLimit);

        Assert.That(result.Errors.Select(error => error.Path), Is.SupersetOf(
        [
            "addresses[0]", "addresses[1]", "addresses[2]", "unknown",
            Schema.kLimitPath, Schema.kOffsetPath, "options.sort",
            Schema.kAddressIndexFilterPath, Schema.kZoneIdFilterPath, Schema.kZoneNameFilterPath, "options.filter.zone"
        ]));
    }

    [TestCase("")]
    [TestCase("   ")]
    public void Validate_RejectsAnEmptyZoneNameFilter(string zoneName)
    {
        ResolveAddressZonesRequest request = Deserialize("""{"addresses": [{"ipHost": "10.0.0.1"}]}""");
        request.Options = new ResolveAddressZonesRequestOptions { Filter = new ResolveAddressZonesFilter { ZoneName = zoneName } };

        RequestValidationErrorResponse result = ResolveAddressZonesRequestValidator.Validate(request, kMaxLimit);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Is.EqualTo(new List<string> { Schema.kZoneNameFilterPath }));
            Assert.That(result.Errors[0].Message, Does.Contain(Schema.kZoneNameFilterDescription));
        });
    }

    [Test]
    public void Schema_DescribesEveryFilterKeyOfTheResponse()
    {
        List<string> responseFields = [.. typeof(AddressZoneResponse).GetProperties()
            .Select(property => char.ToLowerInvariant(property.Name[0]) + property.Name[1..])];

        Assert.That(Schema.FilterKeys.Select(key => key.JsonName), Is.EquivalentTo(responseFields));
    }

    private static ResolveAddressZonesRequest Deserialize(string json)
    {
        return JsonSerializer.Deserialize<ResolveAddressZonesRequest>(json)!;
    }
}
