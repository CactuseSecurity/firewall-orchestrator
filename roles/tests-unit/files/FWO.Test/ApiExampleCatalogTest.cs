using FWO.Middleware.Server.OpenApi;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test;

/// <summary>
/// Tests API documentation examples.
/// </summary>
[TestFixture]
public class ApiExampleCatalogTest
{
    private ApiExampleCatalog catalog = null!;
    private JsonSerializerOptions serializerOptions = null!;

    /// <summary>
    /// Initializes API example test dependencies.
    /// </summary>
    [SetUp]
    public void SetUp()
    {
        ServiceCollection services = new();
        services.AddOptions<JsonOptions>().Configure(ApiDocumentationJsonOptions.Configure);
        services.AddApiExamples();
        ServiceProvider provider = services.BuildServiceProvider();
        catalog = provider.GetRequiredService<ApiExampleCatalog>();
        serializerOptions = provider.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
    }

    /// <summary>
    /// Verifies typed examples serialize with production JSON names.
    /// </summary>
    [Test]
    public void TypedExamplesUseProductionJsonPropertyNames()
    {
        Assert.That(catalog.TryGetExample(typeof(CreateTicketRequest), out object? example), Is.True);

        string json = JsonSerializer.Serialize(example, example!.GetType(), serializerOptions);

        Assert.That(json, Does.Contain("\"requestorName\""));
        Assert.That(json, Does.Contain("\"timeObjectId\""));
        Assert.That(json, Does.Not.Contain("\"RequestorName\""));
        Assert.That(json, Does.Not.Contain("\"TimeObjectId\""));

        Assert.That(catalog.TryGetExample(typeof(ResolveZonesForObjectsRequest), out object? zoneExample), Is.True);
        string zoneJson = JsonSerializer.Serialize(zoneExample, zoneExample!.GetType(), serializerOptions);
        Assert.That(zoneJson, Does.Contain("\"objects\""));
        Assert.That(zoneJson, Does.Contain("\"members\""));

        Assert.That(catalog.TryGetExample(typeof(GetAddressObjectIdRequest), out object? addressLookupExample), Is.True);
        GetAddressObjectIdRequest addressLookup = (GetAddressObjectIdRequest)addressLookupExample!;
        Assert.That(addressLookup.IpHost, Is.EqualTo("192.0.2.10"));
    }

    /// <summary>
    /// Verifies the flow lookup example is a request the endpoint accepts, as it allows only one selector.
    /// </summary>
    [Test]
    public void FlowLookupExampleIsAValidRequest()
    {
        Assert.That(catalog.TryGetExample(typeof(GetFlowsByFilterRequest), out object? example), Is.True);

        RequestValidationErrorResponse errors = GetFlowsByFilterRequestValidator.Validate((GetFlowsByFilterRequest)example!, 1000);

        Assert.That(errors.Errors, Is.Empty);
    }

    /// <summary>
    /// Verifies list responses are built from typed item examples.
    /// </summary>
    [Test]
    public void CatalogCreatesListExamplesFromItemProviders()
    {
        Assert.That(catalog.TryGetExample(typeof(List<GetOwnerResponse>), out object? example), Is.True);

        List<GetOwnerResponse> owners = (List<GetOwnerResponse>)example!;

        Assert.That(owners, Has.Count.EqualTo(1));
        Assert.That(owners[0].Name, Is.EqualTo("Payments"));
    }

    /// <summary>
    /// Verifies fallback examples still create real DTO instances.
    /// </summary>
    [Test]
    public void CatalogCreatesFallbackDtoInstances()
    {
        Assert.That(catalog.TryGetExample(typeof(GetPolicyIdsRequest), out object? example), Is.True);

        Assert.That(example, Is.TypeOf<GetPolicyIdsRequest>());
    }

    /// <summary>
    /// Verifies production JSON options keep explicit JSON property names.
    /// </summary>
    [Test]
    public void ProductionJsonOptionsRespectJsonPropertyNameAttributes()
    {
        GetOwnersRequest request = new()
        {
            OwnerLifeCycleStateId = 2,
            AppIdExternal = "APP-2",
            ShowOnlyActiveState = true
        };

        string json = JsonSerializer.Serialize(request, serializerOptions);

        Assert.That(json, Does.Contain("\"ownerLifecycleStateId\""));
        Assert.That(json, Does.Contain("\"appIdExternal\""));
        Assert.That(json, Does.Not.Contain("\"OwnerLifeCycleStateId\""));
    }

    /// <summary>
    /// Verifies the owner request example includes the complete filter surface.
    /// </summary>
    [Test]
    public void OwnerRequestExampleIncludesLifecycleFilter()
    {
        Assert.That(catalog.TryGetExample(typeof(GetOwnersRequest), out object? example), Is.True);

        GetOwnersRequest request = (GetOwnersRequest)example!;

        Assert.That(request.OwnerLifeCycleStateId, Is.EqualTo(1));
        Assert.That(request.ShowDetails, Is.True);
        Assert.That(request.ShowOnlyActiveState, Is.True);
    }

    /// <summary>
    /// Verifies every registered provider yields a serializable example of its declared type.
    /// </summary>
    [Test]
    public void AllRegisteredProvidersProduceExamplesOfTheirDeclaredType()
    {
        ServiceCollection services = new();
        services.AddOptions<JsonOptions>().Configure(ApiDocumentationJsonOptions.Configure);
        services.AddApiExamples();
        using ServiceProvider provider = services.BuildServiceProvider();
        List<IApiExampleProvider> exampleProviders = [.. provider.GetServices<IApiExampleProvider>()];

        Assert.That(exampleProviders, Is.Not.Empty);
        Assert.Multiple(() =>
        {
            Assert.That(exampleProviders.Select(exampleProvider => exampleProvider.ExampleType), Is.Unique);
            foreach (IApiExampleProvider exampleProvider in exampleProviders)
            {
                object example = exampleProvider.GetExampleObject();
                Assert.That(example, Is.InstanceOf(exampleProvider.ExampleType),
                    $"Example for {exampleProvider.ExampleType.Name} has an unexpected type.");
                string json = JsonSerializer.Serialize(example, example.GetType(), serializerOptions);
                Assert.That(json, Is.Not.Empty, $"Example for {exampleProvider.ExampleType.Name} did not serialize.");
            }
        });
    }

    /// <summary>
    /// Verifies request and response examples describe the same documented scenario.
    /// </summary>
    [Test]
    public void ComplianceExamplesUseConsistentPolicyIdentifiers()
    {
        Assert.That(catalog.TryGetExample(typeof(GetFlowComplianceStateRequest), out object? requestExample), Is.True);
        Assert.That(catalog.TryGetExample(typeof(FlowComplianceStateResponse), out object? responseExample), Is.True);
        Assert.That(catalog.TryGetExample(typeof(GetPolicyIdsResponse), out object? policyIdsExample), Is.True);

        GetFlowComplianceStateRequest request = (GetFlowComplianceStateRequest)requestExample!;
        FlowComplianceStateResponse response = (FlowComplianceStateResponse)responseExample!;
        GetPolicyIdsResponse policyIds = (GetPolicyIdsResponse)policyIdsExample!;

        Assert.Multiple(() =>
        {
            Assert.That(request.Policies, Does.Contain(response.Policy!.Id));
            Assert.That(policyIds.Policies.Select(policy => policy.Id), Does.Contain(response.Policy!.Id));
            Assert.That(response.Violations, Is.Not.Empty);
        });
    }

    /// <summary>
    /// Verifies group examples reference the matching member object examples.
    /// </summary>
    [Test]
    public void GroupExamplesReferenceMemberObjectExamples()
    {
        Assert.That(catalog.TryGetExample(typeof(AddressObjectResponse), out object? addressExample), Is.True);
        Assert.That(catalog.TryGetExample(typeof(AddressGroupResponse), out object? addressGroupExample), Is.True);
        Assert.That(catalog.TryGetExample(typeof(ServiceObjectResponse), out object? serviceExample), Is.True);
        Assert.That(catalog.TryGetExample(typeof(ServiceGroupResponse), out object? serviceGroupExample), Is.True);

        AddressObjectResponse addressObject = (AddressObjectResponse)addressExample!;
        AddressGroupResponse addressGroup = (AddressGroupResponse)addressGroupExample!;
        ServiceObjectResponse serviceObject = (ServiceObjectResponse)serviceExample!;
        ServiceGroupResponse serviceGroup = (ServiceGroupResponse)serviceGroupExample!;

        Assert.Multiple(() =>
        {
            AddressGroupResponse.AddressGroupMemberResponse addressMember = addressGroup.Members.Single();
            ServiceGroupResponse.ServiceGroupMemberResponse serviceMember = serviceGroup.Members.Single();
            Assert.That(addressMember.Id, Is.EqualTo(addressObject.Id));
            Assert.That(addressMember.Name, Is.EqualTo(addressObject.Name));
            Assert.That(addressMember.Type, Is.EqualTo(addressObject.Type));
            Assert.That(addressMember.IpRange, Is.EqualTo(addressObject.IpRange));
            Assert.That(addressMember.State, Is.EqualTo(addressObject.State));
            Assert.That(addressMember.ShowInRequest, Is.EqualTo(addressObject.ShowInRequest));
            Assert.That(addressMember.IncludeTechnicalDetails, Is.True);
            Assert.That(serviceMember.Id, Is.EqualTo(serviceObject.Id));
            Assert.That(serviceMember.Name, Is.EqualTo(serviceObject.Name));
            Assert.That(serviceMember.PortStart, Is.EqualTo(serviceObject.PortStart));
            Assert.That(serviceMember.PortEnd, Is.EqualTo(serviceObject.PortEnd));
            Assert.That(serviceMember.Protocol, Is.EqualTo(serviceObject.Protocol));
            Assert.That(serviceMember.State, Is.EqualTo(serviceObject.State));
            Assert.That(serviceMember.ShowInRequest, Is.EqualTo(serviceObject.ShowInRequest));
            Assert.That(serviceMember.IncludeTechnicalDetails, Is.True);
        });
    }

    /// <summary>
    /// Verifies the group filter example opts into member technical details.
    /// </summary>
    [Test]
    public void FlowCatalogGroupFilterExampleEnablesTechnicalDetails()
    {
        Assert.That(catalog.TryGetExample(typeof(FlowCatalogGroupFilter), out object? example), Is.True);

        FlowCatalogGroupFilter filter = (FlowCatalogGroupFilter)example!;
        Assert.Multiple(() =>
        {
            Assert.That(filter.VisibleInRequest, Is.True);
            Assert.That(filter.IncludeTechnicalDetails, Is.True);
        });
    }

    /// <summary>
    /// Verifies the flow catalog response example documents portless protocol-only services.
    /// </summary>
    [Test]
    public void FlowCatalogExamplesIncludePortlessServices()
    {
        Assert.That(catalog.TryGetExample(typeof(List<ServiceObjectResponse>), out object? responseExample), Is.True);

        List<ServiceObjectResponse> response = (List<ServiceObjectResponse>)responseExample!;
        string responseJson = JsonSerializer.Serialize(response, serializerOptions);

        Assert.Multiple(() =>
        {
            Assert.That(response.Any(service => service.PortStart is null && service.PortEnd is null), Is.True);
            Assert.That(responseJson, Does.Contain("\"portStart\":null"));
            Assert.That(responseJson, Does.Contain("\"portEnd\":null"));
        });
    }

    /// <summary>
    /// Verifies the address group request example documents detailed members without zone separation.
    /// </summary>
    [Test]
    public void AddressGroupRequestExampleDocumentsDetailedMembersWithoutZoneSeparation()
    {
        Assert.That(catalog.TryGetExample(typeof(GetAddressGroupsRequest), out object? example), Is.True);

        GetAddressGroupsRequest request = (GetAddressGroupsRequest)example!;
        string json = JsonSerializer.Serialize(request, serializerOptions);

        Assert.Multiple(() =>
        {
            Assert.That(request.Option, Is.Not.Null);
            Assert.That(request.Option!.SeparateZoneGroups, Is.False);
            Assert.That(request.Filter!.VisibleInRequest, Is.True);
            Assert.That(request.Filter.IncludeTechnicalDetails, Is.True);
            Assert.That(json, Does.Contain("\"separateZoneGroups\":false"));
            Assert.That(json, Does.Contain("\"visibleInRequest\":true"));
            Assert.That(json, Does.Contain("\"includeTechnicalDetails\":true"));
        });
    }

    /// <summary>
    /// Verifies the owner response example covers detailed response fields.
    /// </summary>
    [Test]
    public void OwnerResponseExampleIncludesDetailFields()
    {
        Assert.That(catalog.TryGetExample(typeof(GetOwnerResponse), out object? example), Is.True);

        GetOwnerResponse owner = (GetOwnerResponse)example!;

        Assert.Multiple(() =>
        {
            Assert.That(owner.LastRecertCheck, Is.Not.Null);
            Assert.That(owner.RecertCheckParams, Is.Not.Empty);
            Assert.That(owner.Criticality, Is.EqualTo("high"));
            Assert.That(owner.OwnerLifecycleStateId, Is.EqualTo(1));
            Assert.That(owner.LastRecertified, Is.Not.Null);
            Assert.That(owner.LastRecertifier, Is.EqualTo(7));
            Assert.That(owner.NextRecertDate, Is.Not.Null);
            Assert.That(owner.DecommDate, Is.Not.Null);
        });
    }
}
