using System.Text.Json;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers the create-ticket request validation contract.
/// </summary>
[TestFixture]
internal class CreateTicketEndpointTest
{
    private static readonly List<string> kMultipleErrorPaths =
    [
        "requestorName", "requestorId", "ruleContactName", "ruleContactId", "title",
        "rules[0].sourceObjects"
    ];

    private static readonly List<string> kLoggingErrorPaths = ["rules[0].logging", "rules[1].logging"];

    [Test]
    public void ValidationReportsAllErrorsWithPrecisePaths()
    {
        const string invalidRequest =
            """{"requestorName":"","requestorId":"","ruleContactName":"","ruleContactId":"","title":"","rules":["""
            + """{"action":"accept","sourceObjects":[0]}]}""";
        CreateTicketRequest request = JsonSerializer.Deserialize<CreateTicketRequest>(invalidRequest)!;

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Is.EquivalentTo(kMultipleErrorPaths));
            Assert.That(result.Errors.Single(error => error.Path == "rules[0].sourceObjects").Message,
                Does.Contain("non-zero integers"));
        });
    }

    [TestCase("""{"action":"accept","sourceObjects":[-1]}""")]
    [TestCase("""{"action":"accept","logging":null,"sourceObjects":[-1]}""")]
    public void RuleLoggingDefaultsToLogWhenOmittedOrNull(string rule)
    {
        CreateTicketRequest request = JsonSerializer.Deserialize<CreateTicketRequest>("""{"rules":[""" + rule + "]}")!;

        Assert.That(request.Rules[0].Logging, Is.EqualTo(CreateTicketRequest.CreateTicketRuleRequest.kDefaultLogging));
    }

    [Test]
    public void ValidationRejectsEmptyAndOversizedRuleLogging()
    {
        CreateTicketRequest request = new()
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Logging validation",
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest { Action = "accept", Logging = " ", SourceObjects = [-1] },
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    Logging = new string('l', CreateTicketRequest.kMaxIdentifierLength + 1),
                    SourceObjects = [-1]
                }
            ]
        };

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.That(result.Errors.Select(error => error.Path), Is.EquivalentTo(kLoggingErrorPaths));
    }

    [Test]
    public async Task ControllerReturnsAggregatedValidationResponseBeforeCreatingTicket()
    {
        WorkflowTicketController controller = new(null!);

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "",
            RequestorId = "",
            RuleContactName = "",
            RuleContactId = "",
            Title = "",
            Rules = [new CreateTicketRequest.CreateTicketRuleRequest { SourceObjects = [0] }]
        });

        RequestValidationErrorResponse errors = (RequestValidationErrorResponse)((BadRequestObjectResult)result.Result!).Value!;
        Assert.That(errors.Errors.Select(error => error.Path), Does.Contain("rules[0].sourceObjects"));
    }

    [Test]
    public async Task ValidationRejectsOversizedPersistedStringsAndCollections()
    {
        CreateTicketRequest request = new()
        {
            RequestorName = new string('r', CreateTicketRequest.kMaxIdentifierLength + 1),
            RequestorId = "requestor",
            RuleContactName = "Contact",
            RuleContactId = "contact",
            Title = "Ticket",
            Notes = new string('n', CreateTicketRequest.kMaxTextLength + 1),
            Rules = Enumerable.Range(0, CreateTicketRequest.kMaxCollectionCount + 1)
                .Select(_ => new CreateTicketRequest.CreateTicketRuleRequest { Action = "accept" }).ToList(),
            AddressGroups =
            [
                new CreateTicketRequest.CreateAddressGroupRequest
                {
                    Id = -1,
                    Name = "group",
                    MemberIds = Enumerable.Range(1, CreateTicketRequest.kMaxCollectionCount + 1).Select(value => (long)-value).ToList()
                }
            ]
        };

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);
        ActionResult<CreateTicketResponse> controllerResult = await new WorkflowTicketController(null!).CreateTicket(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("requestorName"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("notes"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("rules"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("addressGroups[0].memberIds"));
            Assert.That(result.Errors.All(error => error.Message.Contains(CreateTicketRequest.kMaxCollectionCount.ToString())
                || error.Message.Contains(CreateTicketRequest.kMaxIdentifierLength.ToString())
                || error.Message.Contains(CreateTicketRequest.kMaxTextLength.ToString())), Is.True);
            Assert.That(controllerResult.Result, Is.TypeOf<BadRequestObjectResult>());
        });
    }

    [Test]
    public void ValidationNormalizesEveryAddressRepresentationForWorkflowConstruction()
    {
        CreateTicketRequest request = CreateValidRequest();
        request.AddressObjects =
        [
            new() { Id = -1, Name = "host", IpHost = "192.0.2.10" },
            new() { Id = -2, Name = "network", IpNetwork = "198.51.100.0/25" },
            new() { Id = -3, Name = "range", IpRange = ["2001:db8::1", "2001:db8::10"] }
        ];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);
        List<WorkflowTicketEntity> entities = request.AddressObjects
            .Select(address => WorkflowTicketEntity.FromAddressObject(address.Id, address))
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors, Is.Empty);
            Assert.That((entities[0].IpStart, entities[0].IpEnd), Is.EqualTo(("192.0.2.10", "192.0.2.10")));
            Assert.That((entities[1].IpStart, entities[1].IpEnd), Is.EqualTo(("198.51.100.0", "198.51.100.127")));
            Assert.That((entities[2].IpStart, entities[2].IpEnd), Is.EqualTo(("2001:db8::1", "2001:db8::10")));
        });
    }

    [Test]
    public void ValidationCoversAllNestedCreateTicketCollections()
    {
        CreateTicketRequest request = new()
        {
            PreWorkflowTicketReference = "previous-ticket",
            RequestorName = "Requester",
            RequestorId = "requester-id",
            RuleContactName = "Contact",
            RuleContactId = "contact-id",
            Title = "Ticket",
            Notes = "Ticket notes",
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Predicate = "create",
                    Action = "accept",
                    Name = "Rule",
                    Description = "Task description",
                    Reason = "Task reason",
                    ViolationJustification = "Justification",
                    SourceObjects = [1],
                    SourceGroups = [2],
                    DestinationObjects = [3],
                    DestinationGroups = [4],
                    ServiceObjects = [5],
                    ServiceGroups = [6]
                }
            ],
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Predicate = "create",
                    Name = "Address",
                    IpRange = ["192.0.2.1", "192.0.2.2"]
                }
            ],
            AddressGroups =
            [new CreateTicketRequest.CreateAddressGroupRequest { Name = "Address group", MemberIds = [1] }],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Predicate = "create",
                    Name = "Service",
                    Protocol = "tcp"
                }
            ],
            ServiceGroups =
            [new CreateTicketRequest.CreateServiceGroupRequest { Name = "Service group", MemberIds = [1] }],
            TimeObjects =
            [
                new CreateTicketRequest.CreateTimeObjectRequest
                {
                    Name = "Time object",
                    StartTime = "2026-01-01",
                    EndTime = "2026-01-31"
                }
            ]
        };

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.That(result.Errors, Is.Empty);
    }

    [Test]
    public void ValidationHandlesNullCollectionsAndMissingRules()
    {
        CreateTicketRequest request = new()
        {
            AddressObjects = null!,
            AddressGroups = null!,
            ServiceObjects = null!,
            ServiceGroups = null!,
            TimeObjects = null!,
            Rules = null!
        };

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("rules"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("addressObjects"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("addressGroups"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("serviceObjects"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("serviceGroups"));
            Assert.That(result.Errors.Select(error => error.Path), Does.Contain("timeObjects"));
        });
    }

    [Test]
    public void ValidationReportsAddressInputErrorsAtTheAddressObjectPath()
    {
        CreateTicketRequest request = CreateValidRequest();
        request.AddressObjects =
        [
            new()
            {
                Id = -1,
                Name = "ambiguous",
                IpHost = "192.0.2.10",
                IpNetwork = "192.0.2.0/24"
            }
        ];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.That(result.Errors.Single(error => error.Path == "addressObjects[0]").Message, Does.Contain("exactly one"));
    }

    [TestCase("ipStart")]
    [TestCase("ipEnd")]
    public void ValidationRejectsAddressObjectsWithOnlyRemovedLegacyFields(string legacyField)
    {
        string json = $$"""
        {
          "requestorName": "Alice",
          "requestorId": "alice",
          "ruleContactName": "Bob",
          "ruleContactId": "bob",
          "title": "Legacy address input",
          "addressObjects": [{"id":-1,"name":"legacy","{{legacyField}}":"192.0.2.10"}],
          "rules": [{"action":"accept"}]
        }
        """;
        CreateTicketRequest request = JsonSerializer.Deserialize<CreateTicketRequest>(json)!;

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.That(result.Errors.Single(error => error.Path == "addressObjects[0]").Message,
            Does.Contain("exactly one"));
    }

    [Test]
    public void GroupPredicateDefaultsToCreateAndAcceptsModify()
    {
        const string json =
            """{"addressGroups":[{"id":-1,"memberIds":[5]},{"predicate":"modify","id":42,"addMemberIds":[5],"removeMemberIds":[6]}],"serviceGroups":[{"id":-2,"memberIds":[7]}]}""";

        CreateTicketRequest request = JsonSerializer.Deserialize<CreateTicketRequest>(json)!;

        Assert.Multiple(() =>
        {
            Assert.That(request.AddressGroups[0].Predicate, Is.EqualTo(CreateTicketPredicates.kCreate));
            Assert.That(request.AddressGroups[1].Predicate, Is.EqualTo(CreateTicketPredicates.kModify));
            Assert.That(request.AddressGroups[1].AddMemberIds, Is.EqualTo(new List<long> { 5 }));
            Assert.That(request.AddressGroups[1].RemoveMemberIds, Is.EqualTo(new List<long> { 6 }));
            Assert.That(request.AddressGroups[1].MemberIds, Is.Empty);
            Assert.That(request.ServiceGroups[0].Predicate, Is.EqualTo(CreateTicketPredicates.kCreate));
            Assert.That(request.ModifiesExistingGroups(), Is.True);
        });
    }

    [Test]
    public void ValidationAcceptsGroupModificationWithoutRules()
    {
        CreateTicketRequest request = CreateValidRequest();
        request.Rules = [];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "MODIFY", Id = 42, AddMemberIds = [7], RemoveMemberIds = [8] }
        ];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.That(result.Errors, Is.Empty);
    }

    [Test]
    public void ValidationRequiresRulesWithoutGroupModification()
    {
        CreateTicketRequest request = CreateValidRequest();
        request.Rules = [];
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Id = -1, Name = "new-group", MemberIds = [7] }
        ];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Single().Path, Is.EqualTo("rules"));
            Assert.That(result.Errors.Single().Message, Is.EqualTo(CreateTicketRequestValidator.kRulesRequiredMessage));
            Assert.That(request.ModifiesExistingGroups(), Is.False);
        });
    }

    [Test]
    public void ValidationRejectsNullRulesAndOversizedGroupPredicates()
    {
        CreateTicketRequest request = CreateValidRequest();
        request.Rules = null!;
        string oversizedPredicate = new('m', CreateTicketRequest.kMaxIdentifierLength + 1);
        request.AddressGroups = [new CreateTicketRequest.CreateAddressGroupRequest { Predicate = oversizedPredicate, Id = 42 }];
        request.ServiceGroups = [new CreateTicketRequest.CreateServiceGroupRequest { Predicate = oversizedPredicate, Id = 43 }];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path),
                Is.EquivalentTo(["rules", "addressGroups[0].predicate", "serviceGroups[0].predicate"]));
            Assert.That(result.Errors.Single(error => error.Path == "rules").Message, Does.Contain("must be an array"));
        });
    }

    [Test]
    public void ValidationRejectsMemberIdsWithModifyAndChangeListsWithCreate()
    {
        CreateTicketRequest request = CreateValidRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = 42, MemberIds = [7], AddMemberIds = [8] },
            new CreateTicketRequest.CreateAddressGroupRequest { Id = -1, Name = "new-group", MemberIds = [7], RemoveMemberIds = [8] }
        ];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = 43, MemberIds = [7] },
            new CreateTicketRequest.CreateServiceGroupRequest { Id = -2, Name = "new-services", MemberIds = [7], AddMemberIds = [8] }
        ];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Is.EquivalentTo(
                ["addressGroups[0].memberIds", "addressGroups[1]", "serviceGroups[0].memberIds", "serviceGroups[1]"]));
            Assert.That(result.Errors.Single(error => error.Path == "addressGroups[0].memberIds").Message,
                Does.Contain("only allowed with the predicate 'create'"));
            Assert.That(result.Errors.Single(error => error.Path == "serviceGroups[1]").Message,
                Does.Contain("only allowed with the predicate 'modify'"));
        });
    }

    [Test]
    public void ValidationRejectsConflictingAndNegativeRemovals()
    {
        CreateTicketRequest request = CreateValidRequest();
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = 42, AddMemberIds = [7, 9, -1], RemoveMemberIds = [9, 7] }
        ];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = 43, RemoveMemberIds = [-2] }
        ];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Is.EquivalentTo(
                ["addressGroups[0].removeMemberIds", "serviceGroups[0].removeMemberIds"]));
            Assert.That(result.Errors.Single(error => error.Path == "addressGroups[0].removeMemberIds").Message,
                Does.Contain("must not contain the same id: 7, 9"));
            Assert.That(result.Errors.Single(error => error.Path == "serviceGroups[0].removeMemberIds").Message,
                Does.Contain("only positive Flow object ids"));
        });
    }

    [Test]
    public void ValidationRejectsNullAndOversizedChangeLists()
    {
        CreateTicketRequest request = CreateValidRequest();
        List<long> oversized = [.. Enumerable.Range(1, CreateTicketRequest.kMaxCollectionCount + 1).Select(value => (long)value)];
        request.AddressGroups =
        [
            new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = 42, AddMemberIds = null!, RemoveMemberIds = [0] }
        ];
        request.ServiceGroups =
        [
            new CreateTicketRequest.CreateServiceGroupRequest { Predicate = "modify", Id = 43, AddMemberIds = oversized }
        ];

        RequestValidationErrorResponse result = CreateTicketRequestValidator.Validate(request);

        Assert.Multiple(() =>
        {
            Assert.That(result.Errors.Select(error => error.Path), Is.EquivalentTo(
                ["addressGroups[0].addMemberIds", "addressGroups[0].removeMemberIds", "serviceGroups[0].addMemberIds"]));
            Assert.That(result.Errors.Single(error => error.Path == "addressGroups[0].addMemberIds").Message, Does.Contain("must be an array"));
            Assert.That(result.Errors.Single(error => error.Path == "addressGroups[0].removeMemberIds").Message, Does.Contain("non-zero"));
            Assert.That(result.Errors.Single(error => error.Path == "serviceGroups[0].addMemberIds").Message, Does.Contain("more than"));
        });
    }

    private static CreateTicketRequest CreateValidRequest()
    {
        return new CreateTicketRequest
        {
            RequestorName = "Alice",
            RequestorId = "alice",
            RuleContactName = "Bob",
            RuleContactId = "bob",
            Title = "Address input test",
            Rules = [new CreateTicketRequest.CreateTicketRuleRequest { Action = "accept" }]
        };
    }

}
