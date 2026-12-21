using FWO.Data.Workflow;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class WorkflowTicketElementValidationTest
{
    [Test]
    public void AppendReferencedElements_SkipsInvalidIdsAndRecordsBuilderErrors()
    {
        List<WfReqElement> elements = [];
        List<RequestValidationError> errors = [];
        WorkflowTicketElementContext context = new(
            [2L], errors, "references",
            id => id == 3
                ? throw new ArgumentException("missing entity")
                : new WfReqElement { Id = id });

        WorkflowTicketElementValidation.AppendReferencedElements(elements, [1, 2, 3], context);

        Assert.Multiple(() =>
        {
            Assert.That(elements.Select(element => element.Id), Is.EqualTo([1]));
            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0].Path, Is.EqualTo("references[2]"));
            Assert.That(errors[0].Message, Is.EqualTo("missing entity"));
        });
    }

    [Test]
    public void BuildGroupMemberElements_SkipsInvalidMembers()
    {
        List<RequestValidationError> errors = [];
        WorkflowTicketElementContext context = new(
            [9L], errors, "members",
            id => id == 8
                ? throw new ArgumentException("invalid member")
                : new WfReqElement { Id = id });

        List<WfReqElement> elements = WorkflowTicketElementValidation.BuildGroupMemberElements([7, 8, 9], context);

        Assert.Multiple(() =>
        {
            Assert.That(elements.Select(element => element.Id), Is.EqualTo([7]));
            Assert.That(errors.Single().Path, Is.EqualTo("members[1]"));
            Assert.That(errors.Single().Message, Is.EqualTo("invalid member"));
        });
    }
}
