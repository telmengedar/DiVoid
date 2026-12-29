#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks how PATCH treats the type of a value.</summary>
[TestFixture, Parallelizable]
public class NodePatchValueTypeHttpTests
{
    static IEnumerable<TestCaseData> UnconvertibleValues()
    {
        yield return new TestCaseData("/name", new Dictionary<string, object> { ["a"] = 1 }).SetName("Patch_ObjectAsName_Returns400NamingField");
        yield return new TestCaseData("/severity", "abc").SetName("Patch_TextAsSeverity_Returns400NamingField");
        yield return new TestCaseData("/severity", 3000000000L).SetName("Patch_OverflowingSeverity_Returns400NamingField");
        yield return new TestCaseData("/x", "abc").SetName("Patch_TextAsX_Returns400NamingField");
        yield return new TestCaseData("/access", "Everyone").SetName("Patch_UnknownAccessName_Returns400NamingField");
        yield return new TestCaseData("/organizationId", "abc").SetName("Patch_TextAsOrganizationId_Returns400NamingField");
        yield return new TestCaseData("/access", "").SetName("Patch_EmptyTextAsAccess_Returns400NamingField");
        yield return new TestCaseData("/x", "NaN").SetName("Patch_NotANumberAsX_Returns400NamingField");
        yield return new TestCaseData("/y", "-Infinity").SetName("Patch_InfinityAsY_Returns400NamingField");
        yield return new TestCaseData("/type", 5).SetName("Patch_NumberAsType_Returns400NamingField");
        yield return new TestCaseData("/type", true).SetName("Patch_BooleanAsType_Returns400NamingField");
        yield return new TestCaseData("/type", new Dictionary<string, object> { ["a"] = 1 }).SetName("Patch_ObjectAsType_Returns400NamingField");
        yield return new TestCaseData("/type", new object[] { "bug" }).SetName("Patch_ArrayAsType_Returns400NamingField");
    }

    static async Task<long> CreateNode(IHttpService http)
    {
        NodeDetails created = await http.Post<NodeDetails, NodeDetails>(Rest.Path(TestSetup.BaseUrl, "api", "nodes"), new NodeDetails { Type = "task", Name = "target" }, new HttpOptions());
        return created.Id!.Value;
    }

    static Task<string> Read(IHttpService http, long id)
        => http.Get<string>(Rest.Path(TestSetup.BaseUrl, "api", "nodes", id.ToString()));

    static string LinkPath(long source, long target)
        => Rest.Path(TestSetup.BaseUrl, "api", "nodes", source.ToString(), "links", target.ToString());

    static async Task<(long, long)> CreateLink(IHttpService http)
    {
        long source = await CreateNode(http);
        long target = await CreateNode(http);
        using HttpResponseMessage linked = await http.Post<long, HttpResponseMessage>(Rest.PathQuery(new QueryParameters("linkType", LinkType.Bidirectional), TestSetup.BaseUrl, "api", "nodes", source.ToString(), "links"), target);
        linked.EnsureSuccessStatusCode();
        return (source, target);
    }

    static Task<HttpResponseMessage> PatchLink(IHttpService http, long source, long target, object? value)
        => http.Patch<PatchOperation[], HttpResponseMessage>(LinkPath(source, target), [new PatchOperation { Op = "replace", Path = "/linkType", Value = value }]);

    static Task<HttpResponseMessage> Patch(IHttpService http, long id, string path, object? value)
        => http.Patch<PatchOperation[], HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "nodes", id.ToString()), [new PatchOperation { Op = "replace", Path = path, Value = value }]);

    [TestCaseSource(nameof(UnconvertibleValues)), Parallelizable]
    public async Task Patch_UnconvertibleValue_Returns400NamingField(string path, object value)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        long id = await CreateNode(http);
        string before = await Read(http, id);

        using HttpResponseMessage response = await Patch(http, id, path, value);
        ErrorResponse error = Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync());
        string after = await Read(http, id);

        Assert.Multiple(() => {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Is.EqualTo($"Invalid value for '{path}'."));
            Assert.That(after, Is.EqualTo(before));
        });
    }

    [TestCase("add", "bug", "'/type' takes 'replace' only."), Parallelizable]
    [TestCase("remove", "bug", "'/type' takes 'replace' only.")]
    [TestCase("flag", "bug", "'/type' takes 'replace' only.")]
    [TestCase("unflag", "bug", "'/type' takes 'replace' only.")]
    [TestCase("copy", "bug", "'/type' takes 'replace' only.")]
    [TestCase("Replace", "bug", "'/type' takes 'replace' only.")]
    [TestCase(null, "bug", "'/type' takes 'replace' only.")]
    [TestCase("replace", 5, "Invalid value for '/type'.")]
    public async Task Patch_RefusedTypeOperationAfterNameReplace_Returns400AndKeepsNode(string? op, object value, string text)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        long id = await CreateNode(http);
        string before = await Read(http, id);

        using HttpResponseMessage response = await http.Patch<PatchOperation[], HttpResponseMessage>(
            Rest.Path(TestSetup.BaseUrl, "api", "nodes", id.ToString()),
            [new PatchOperation { Op = "replace", Path = "/name", Value = "renamed" }, new PatchOperation { Op = op, Path = "/type", Value = value }]);
        ErrorResponse error = Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync());
        string after = await Read(http, id);

        Assert.Multiple(() => {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Is.EqualTo(text));
            Assert.That(after, Is.EqualTo(before));
        });
    }

    [TestCase(null), Parallelizable]
    [TestCase("")]
    public async Task Patch_ReplaceTypeWithNoName_ClearsType(string? value)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        long id = await CreateNode(http);

        using HttpResponseMessage response = await Patch(http, id, "/type", value);
        NodeDetails after = Json.Read<NodeDetails>(await Read(http, id))!;

        Assert.Multiple(() => {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Type, Is.Null);
        });
    }

    [Test, Parallelizable]
    public async Task PatchLink_EmptyTextAsLinkType_Returns400NamingField()
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        (long source, long target) = await CreateLink(http);

        using HttpResponseMessage response = await PatchLink(http, source, target, "");
        ErrorResponse error = Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync());
        string links = await http.Get<string>(Rest.PathQuery(new QueryParameters("ids", source), TestSetup.BaseUrl, "api", "nodes", "links"));

        Assert.Multiple(() => {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Is.EqualTo("Invalid value for '/linkType'."));
            Assert.That(Json.Read<Page<NodeLink>>(links)!.Result.Single().LinkType, Is.EqualTo(LinkType.Bidirectional));
        });
    }

    [Test, Parallelizable]
    public async Task PatchLink_NullAsLinkType_Returns200()
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        (long source, long target) = await CreateLink(http);

        using HttpResponseMessage response = await PatchLink(http, source, target, null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase("/name", 7), Parallelizable]
    [TestCase("/severity", "5")]
    [TestCase("/x", "1.5")]
    [TestCase("/access", "read")]
    [TestCase("/access", "3")]
    [TestCase("/access", null)]
    [TestCase("/x", null)]
    [TestCase("/ownerId", null)]
    public async Task Patch_ConvertibleValue_Returns200(string path, object? value)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        long id = await CreateNode(http);

        using HttpResponseMessage response = await Patch(http, id, path, value);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
