#nullable enable
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks which values boolean fields accept.</summary>
[TestFixture, Parallelizable]
public class BooleanValueHttpTests
{
    static readonly (string Name, string Json)[] Refused = [
        ("Null", "null"),
        ("EmptyText", "\"\""),
        ("UnrelatedText", "\"abc\""),
        ("No", "\"no\""),
        ("PaddedFalseText", "\" false \""),
        ("PaddedTrueText", "\" true \""),
        ("ZeroText", "\"0\""),
        ("OneText", "\"1\""),
        ("Zero", "0"),
        ("One", "1"),
        ("Fraction", "0.5"),
        ("Object", "{}")
    ];

    static readonly (string Name, string Json, bool Stored)[] Accepted = [
        ("True", "true", true),
        ("False", "false", false),
        ("TrueText", "\"true\"", true),
        ("UpperTrueText", "\"TRUE\"", true),
        ("UpperFalseText", "\"FALSE\"", false)
    ];

    static IEnumerable<TestCaseData> RefusedPatches()
    {
        foreach ((string name, string json) in Refused)
            yield return new TestCaseData(json).SetName($"Patch_{name}AsBoolean_Returns400NamingField");
    }

    static IEnumerable<TestCaseData> AcceptedPatches()
    {
        foreach ((string name, string json, bool stored) in Accepted)
            yield return new TestCaseData(json, stored).SetName($"Patch_{name}AsBoolean_StoresValue");
    }

    static IEnumerable<TestCaseData> RefusedCreations()
    {
        foreach ((string name, string json) in Refused)
            if (json != "null")
                yield return new TestCaseData(json).SetName($"CreateNode_{name}AsSkipEmbedding_Returns400NamingField");
    }

    static IEnumerable<TestCaseData> AcceptedCreations()
    {
        foreach ((string name, string json, bool stored) in Accepted)
            yield return new TestCaseData(json, stored).SetName($"CreateNode_{name}AsSkipEmbedding_StoresValue");
    }

    static string NodesPath => Rest.Path(TestSetup.BaseUrl, "api", "nodes");

    static async Task<string> CreateNodePath(IHttpService http, bool skipEmbedding)
    {
        NodeDetails created = await http.Post<NodeDetails, NodeDetails>(NodesPath, new NodeDetails { Type = "task", Name = "target", SkipEmbedding = skipEmbedding }, new HttpOptions());
        return Rest.Path(TestSetup.BaseUrl, "api", "nodes", created.Id.ToString());
    }

    static async Task<UserDetails> CreateUser(IHttpService http)
        => await http.Post<UserParameters, UserDetails>(Rest.Path(TestSetup.BaseUrl, "api", "users"), new UserParameters { Name = "target" }, new HttpOptions());

    static async Task<string> CreateUserPath(IHttpService http)
    {
        UserDetails user = await CreateUser(http);
        return Rest.Path(TestSetup.BaseUrl, "api", "users", user.Id.ToString());
    }

    static async Task<string> CreateKeyPath(IHttpService http)
    {
        UserDetails user = await CreateUser(http);
        ApiKeyDetails key = await http.Post<ApiKeyParameters, ApiKeyDetails>(Rest.Path(TestSetup.BaseUrl, "api", "apikeys"), new ApiKeyParameters { UserId = user.Id, Permissions = ["read"] }, new HttpOptions());
        return Rest.Path(TestSetup.BaseUrl, "api", "apikeys", key.Id.ToString());
    }

    static HttpContent JsonBody(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    static Task<HttpResponseMessage> Patch(IHttpService http, string url, string path, string json)
        => http.Patch<HttpContent, HttpResponseMessage>(url, JsonBody($$"""[{"op":"replace","path":"{{path}}","value":{{json}}}]"""));

    static Task<HttpResponseMessage> CreateNodeWith(IHttpService http, string skipEmbedding)
        => http.Post<HttpContent, HttpResponseMessage>(NodesPath, JsonBody($$"""{"type":"task","name":"created","skipEmbedding":{{skipEmbedding}}}"""));

    static async Task AssertRefused(HttpResponseMessage response, string field)
    {
        ErrorResponse error = Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync());
        Assert.Multiple(() => {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Is.EqualTo($"Invalid value for '{field}'."));
        });
    }

    [TestCaseSource(nameof(RefusedPatches)), Parallelizable]
    public async Task Patch_UnclearValue_ChangesNothing(string json)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        string node = await CreateNodePath(http, true);
        string user = await CreateUserPath(http);
        string key = await CreateKeyPath(http);

        using HttpResponseMessage nodeResponse = await Patch(http, node, "/skipEmbedding", json);
        using HttpResponseMessage userResponse = await Patch(http, user, "/enabled", json);
        using HttpResponseMessage keyResponse = await Patch(http, key, "/enabled", json);

        await AssertRefused(nodeResponse, "/skipEmbedding");
        await AssertRefused(userResponse, "/enabled");
        await AssertRefused(keyResponse, "/enabled");
        Assert.That((await http.Get<NodeDetails>(node)).SkipEmbedding, Is.True);
        Assert.That((await http.Get<UserDetails>(user)).Enabled, Is.True);
        Assert.That((await http.Get<ApiKeyDetails>(key)).Enabled, Is.True);
    }

    [TestCaseSource(nameof(AcceptedPatches)), Parallelizable]
    public async Task Patch_ClearValue_StoresValue(string json, bool stored)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        string node = await CreateNodePath(http, !stored);
        string user = await CreateUserPath(http);
        string key = await CreateKeyPath(http);
        if (stored) {
            using HttpResponseMessage userDisabled = await Patch(http, user, "/enabled", "false");
            using HttpResponseMessage keyDisabled = await Patch(http, key, "/enabled", "false");
            userDisabled.EnsureSuccessStatusCode();
            keyDisabled.EnsureSuccessStatusCode();
        }

        using HttpResponseMessage nodeResponse = await Patch(http, node, "/skipEmbedding", json);
        using HttpResponseMessage userResponse = await Patch(http, user, "/enabled", json);
        using HttpResponseMessage keyResponse = await Patch(http, key, "/enabled", json);
        nodeResponse.EnsureSuccessStatusCode();
        userResponse.EnsureSuccessStatusCode();
        keyResponse.EnsureSuccessStatusCode();

        Assert.That((await http.Get<NodeDetails>(node)).SkipEmbedding, Is.EqualTo(stored));
        Assert.That((await http.Get<UserDetails>(user)).Enabled, Is.EqualTo(stored));
        Assert.That((await http.Get<ApiKeyDetails>(key)).Enabled, Is.EqualTo(stored));
    }

    [TestCaseSource(nameof(RefusedCreations)), Parallelizable]
    public async Task CreateNode_UnclearSkipEmbedding_CreatesNothing(string json)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);

        using HttpResponseMessage response = await CreateNodeWith(http, json);
        Page<NodeDetails> nodes = await http.Get<Page<NodeDetails>>(NodesPath);

        await AssertRefused(response, "skipEmbedding");
        Assert.That(nodes.Result, Is.Empty);
    }

    [TestCaseSource(nameof(AcceptedCreations)), Parallelizable]
    public async Task CreateNode_ClearSkipEmbedding_StoresValue(string json, bool stored)
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);

        using HttpResponseMessage response = await CreateNodeWith(http, json);
        response.EnsureSuccessStatusCode();
        NodeDetails created = Json.Read<NodeDetails>(await response.Content.ReadAsStringAsync());
        NodeDetails read = await http.Get<NodeDetails>(Rest.Path(TestSetup.BaseUrl, "api", "nodes", created.Id.ToString()));

        Assert.That(read.SkipEmbedding, Is.EqualTo(stored));
    }

    [Test, Parallelizable]
    public async Task CreateNode_NullSkipEmbedding_StoresFalse()
    {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        IHttpService http = TestSetup.HttpServiceFor(factory);

        using HttpResponseMessage response = await CreateNodeWith(http, "null");
        response.EnsureSuccessStatusCode();
        NodeDetails created = Json.Read<NodeDetails>(await response.Content.ReadAsStringAsync());
        NodeDetails read = await http.Get<NodeDetails>(Rest.Path(TestSetup.BaseUrl, "api", "nodes", created.Id.ToString()));

        Assert.That(read.SkipEmbedding, Is.False);
    }
}
