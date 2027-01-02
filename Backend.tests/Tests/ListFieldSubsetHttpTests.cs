using System.Net;
using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Models.Organizations;
using Backend.Models.Users;
using Backend.Services.Auth;
using Backend.Services.Nodes;
using Backend.Services.Organizations;
using Backend.Services.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks the API key, user and organization lists answer a field subset with exactly those fields.</summary>
[TestFixture, Parallelizable]
public class ListFieldSubsetHttpTests {

    static async Task<List<Dictionary<string, object>>> Rows(WebApplicationFactory<Program> factory, string resource, params string[] fields) {
        QueryParameters query = new();
        foreach (string field in fields)
            query.Add("fields", field);
        string path = fields.Length > 0 ? Rest.PathQuery(query, TestSetup.BaseUrl, "api", resource) : Rest.Path(TestSetup.BaseUrl, "api", resource);
        using HttpResponseMessage response = await TestSetup.HttpServiceFor(factory).Get<HttpResponseMessage>(path);
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<Page<Dictionary<string, object>>>(body).Result.ToList();
    }

    static async Task AssertSubset(WebApplicationFactory<Program> factory, string resource, string[] fields, string[] keys) {
        Dictionary<string, object> full = (await Rows(factory, resource)).Single();
        Dictionary<string, object> subset = (await Rows(factory, resource, fields)).Single();

        Assert.That(subset.Keys, Is.EquivalentTo(keys));
        foreach (string key in keys)
            Assert.That(subset[key], Is.EqualTo(full[key]), key);
    }

    /// <summary>Checks a subset of the API key list, in an order other than the mapper's.</summary>
    /// <param name="fields">The requested fields.</param>
    /// <param name="keys">The keys each row has to carry.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(new[] { "enabled", "id" }, new[] { "enabled", "id" })]
    [TestCase(new[] { "createdat", "permissions", "user.id" }, new[] { "createdAt", "permissions", "userId" })]
    [TestCase(new[] { "keyid" }, new[] { "keyId" })]
    [Parallelizable]
    public async Task ListApiKeys_FieldSubset_ReturnsExactlyThoseFields(string[] fields, string[] keys) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        long userId = (await factory.Services.GetRequiredService<IUserService>().CreateUser(new UserParameters { Name = "owner" })).Id!.Value;
        await factory.Services.GetRequiredService<IApiKeyService>().CreateApiKey(new ApiKeyParameters { UserId = userId, Permissions = ["read"] }, null);

        await AssertSubset(factory, "apikeys", fields, keys);
    }

    /// <summary>Checks a subset of the user list, in an order other than the mapper's.</summary>
    /// <param name="fields">The requested fields.</param>
    /// <param name="keys">The keys each row has to carry.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(new[] { "enabled", "id" }, new[] { "enabled", "id" })]
    [TestCase(new[] { "createdat", "email", "organizationId" }, new[] { "createdAt", "email", "organizationId" })]
    [TestCase(new[] { "name" }, new[] { "name" })]
    [Parallelizable]
    public async Task ListUsers_FieldSubset_ReturnsExactlyThoseFields(string[] fields, string[] keys) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        long organizationId = (await factory.Services.GetRequiredService<IOrganizationService>().Create(new Organization { Name = "members" })).Id;
        await factory.Services.GetRequiredService<IUserService>().CreateUser(new UserParameters { Name = "listed", Email = "listed@test.com", OrganizationId = organizationId });

        await AssertSubset(factory, "users", fields, keys);
    }

    /// <summary>Checks a subset of the organization list, in an order other than the mapper's.</summary>
    /// <param name="fields">The requested fields.</param>
    /// <param name="keys">The keys each row has to carry.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(new[] { "name", "id" }, new[] { "name", "id" })]
    [TestCase(new[] { "name" }, new[] { "name" })]
    [TestCase(new[] { "homeNodeId", "name" }, new[] { "homeNodeId", "name" })]
    [Parallelizable]
    public async Task List_FieldSubset_ReturnsExactlyThoseFields(string[] fields, string[] keys) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        long homeNodeId = (await factory.Services.GetRequiredService<INodeService>().CreateNode(new NodeDetails { Type = "task", Name = "anchor" }, 1, true)).Id!.Value;
        await factory.Services.GetRequiredService<IOrganizationService>().Create(new Organization { Name = "listed", HomeNodeId = homeNodeId });

        Assert.That((await Rows(factory, "organizations")).Single()["homeNodeId"], Is.EqualTo(homeNodeId));
        await AssertSubset(factory, "organizations", fields, keys);
    }
}
