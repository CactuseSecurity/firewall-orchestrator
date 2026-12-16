using System.Reflection;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using FWO.Middleware.Server.Requests;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Guards the XML documentation of the middleware request DTOs, which becomes the field description of the
/// generated OpenAPI document. A caller sends these fields, so a summary must describe the field and must not
/// use the C# accessor wording "Gets ..." or "Gets or sets ...".
/// </summary>
[TestFixture]
internal class RequestDtoDocumentationTest
{
    private const string kRequestNamespace = "FWO.Middleware.Server.Requests";
    private const string kPropertyMemberPrefix = "P:";

    private const string kAccessorWord = "Gets";

    [Test]
    public void RequestFieldSummariesDescribeTheFieldInsteadOfTheAccessor()
    {
        Dictionary<string, string> summaries = LoadPropertySummaries();
        List<PropertyInfo> requestFields = RequestFields();
        List<string> violations = [];

        foreach (PropertyInfo field in requestFields)
        {
            string memberName = MemberName(field);
            if (!summaries.TryGetValue(memberName, out string? summary) || summary.Length == 0)
            {
                violations.Add($"{memberName}: missing summary");
            }
            else if (StartsWithAccessorWording(summary))
            {
                violations.Add($"{memberName}: \"{summary}\"");
            }
        }

        Assert.That(requestFields, Is.Not.Empty);
        Assert.That(violations, Is.Empty, string.Join(Environment.NewLine, violations));
    }

    [Test]
    public void RequestFieldsIncludeInheritedGroupMembers()
    {
        List<string> memberNames = RequestFields().Select(MemberName).ToList();

        Assert.That(memberNames, Does.Contain(
            $"{kPropertyMemberPrefix}{kRequestNamespace}.CreateTicketRequest.CreateGroupRequest.AddMemberIds"));
    }

    /// <summary>
    /// The documentation guard only sees properties that declare their JSON name. A request DTO property without
    /// <see cref="JsonPropertyNameAttribute"/> is still bound from the body, under its C# name, so it would escape
    /// the guard. Every settable property of a request DTO must therefore declare its JSON name, collect extension
    /// data or be excluded with <see cref="JsonIgnoreAttribute"/>.
    /// </summary>
    [Test]
    public void RequestDtoPropertiesDeclareTheirJsonName()
    {
        const BindingFlags kDeclaredInstanceProperties = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        List<string> unnamedProperties = RequestDtoTypes()
            .SelectMany(type => type.GetProperties(kDeclaredInstanceProperties))
            .Where(property => property.SetMethod?.IsPublic == true)
            .Where(property => !IsSerialized(property) && property.GetCustomAttribute<JsonIgnoreAttribute>() == null)
            .Select(MemberName)
            .ToList();

        Assert.That(unnamedProperties, Is.Empty, string.Join(Environment.NewLine, unnamedProperties));
    }

    [Test]
    public void RequestFieldsIncludeResolveFlowGroupsLists()
    {
        List<string> memberNames = RequestFields().Select(MemberName).ToList();

        Assert.That(memberNames, Does.Contain($"{kPropertyMemberPrefix}{kRequestNamespace}.ResolveFlowGroupsRequest.NetworkGroupIds"));
    }

    [Test]
    public void AddMemberIdsSummaryDescribesTheModifyPredicate()
    {
        Dictionary<string, string> summaries = LoadPropertySummaries();
        string memberName = MemberName(typeof(CreateTicketRequest.CreateGroupRequest)
            .GetProperty(nameof(CreateTicketRequest.CreateGroupRequest.AddMemberIds))!);

        Assert.That(summaries[memberName], Does.StartWith("Members to add to the existing group"));
    }

    /// <summary>
    /// Checks whether a summary starts with the accessor word "Gets" as a whole word.
    /// </summary>
    private static bool StartsWithAccessorWording(string summary)
    {
        string firstWord = summary.Split(' ', 2)[0];
        return firstWord == kAccessorWord;
    }

    /// <summary>
    /// Returns the serialized properties of all request DTO classes, each from the class that declares it.
    /// </summary>
    private static List<PropertyInfo> RequestFields()
    {
        const BindingFlags kDeclaredInstanceProperties = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        IEnumerable<Type> requestTypes = typeof(CreateTicketRequest).Assembly.GetTypes()
            .Where(type => type.IsClass && type.Namespace == kRequestNamespace);
        return requestTypes
            .SelectMany(type => type.GetProperties(kDeclaredInstanceProperties))
            .Where(IsSerialized)
            .ToList();
    }

    /// <summary>
    /// Returns the request DTO classes: classes of the request namespace that carry extension data or at least one
    /// serialized property, declared or inherited.
    /// </summary>
    private static List<Type> RequestDtoTypes()
    {
        return typeof(CreateTicketRequest).Assembly.GetTypes()
            .Where(type => type.IsClass && type.Namespace == kRequestNamespace)
            .Where(type => typeof(IRequestWithAdditionalData).IsAssignableFrom(type)
                || type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(IsSerialized))
            .ToList();
    }

    /// <summary>
    /// Checks whether a property is part of the JSON contract.
    /// </summary>
    private static bool IsSerialized(PropertyInfo property)
    {
        return property.GetCustomAttribute<JsonPropertyNameAttribute>() != null
            || property.GetCustomAttribute<JsonExtensionDataAttribute>() != null;
    }

    /// <summary>
    /// Builds the XML documentation member name of a property, e.g. <c>P:Namespace.Outer.Inner.Property</c>.
    /// </summary>
    private static string MemberName(PropertyInfo property)
    {
        string typeName = property.DeclaringType!.FullName!.Replace('+', '.');
        return $"{kPropertyMemberPrefix}{typeName}.{property.Name}";
    }

    /// <summary>
    /// Reads the property summaries of the middleware XML documentation file, with whitespace collapsed.
    /// </summary>
    private static Dictionary<string, string> LoadPropertySummaries()
    {
        string documentationPath = Path.ChangeExtension(typeof(CreateTicketRequest).Assembly.Location, ".xml");
        Assert.That(File.Exists(documentationPath), Is.True, $"XML documentation not found at {documentationPath}.");

        Dictionary<string, string> summaries = [];
        foreach (XElement member in XDocument.Load(documentationPath).Descendants("member"))
        {
            string? name = member.Attribute("name")?.Value;
            XElement? summary = member.Element("summary");
            if (name != null && name.StartsWith(kPropertyMemberPrefix, StringComparison.Ordinal) && summary != null)
            {
                summaries[name] = string.Join(' ', summary.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            }
        }
        return summaries;
    }
}
