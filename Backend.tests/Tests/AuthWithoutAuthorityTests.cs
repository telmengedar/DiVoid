#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.Auth;
using Backend.Init;
using Backend.Services.Auth;
using Backend.Services.ChangeStreams;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

[TestFixture, Parallelizable]
public class AuthWithoutAuthorityTests {
    const string Pepper = "no-authority-test-pepper-32-bytes-minimum-0000";
    const string JwtShapedToken = "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ0ZXN0In0.signature";

    static WebApplicationFactory<Program> CreateFactory(string? authority, ListLogger<StartupWarningService>? logger = null, bool authEnabled = true) {
        Dictionary<string, string?> values = new() {
            ["Auth:Enabled"] = authEnabled ? "true" : "false",
            ["DIVOID_KEY_PEPPER"] = Pepper
        };
        if (authority != null)
            values["Keycloak:Authority"] = authority;
        return TestSetup.CreateTestFactory(
            configureServices: logger == null ? null : services => services.AddSingleton<ILogger<StartupWarningService>>(logger),
            configuration: values);
    }

    static async Task<string> CreateApiKeyAsync(WebApplicationFactory<Program> factory) {
        IEntityManager db = factory.Services.GetRequiredService<IEntityManager>();
        long userId = await db.Insert<User>()
                              .Columns(u => u.Name, u => u.Enabled, u => u.CreatedAt)
                              .Values($"no-authority-user-{Guid.NewGuid():N}", true, DateTime.UtcNow)
                              .ReturnID()
                              .ExecuteAsync();
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DIVOID_KEY_PEPPER"] = Pepper, ["Auth:Enabled"] = "true" })
            .Build();
        ApiKeyService service = new(db, new KeyGenerator(), config, NullLogger<ApiKeyService>.Instance, new UnitOfWorkRunner(db, new ChangeHub(), []));
        ApiKeyDetails key = await service.CreateApiKey(new ApiKeyParameters { UserId = userId, Permissions = ["read"] }, null);
        return key.PlaintextKey!;
    }

    static Task<HttpResponseMessage> GetNodes(WebApplicationFactory<Program> factory, string token) {
        IHttpService http = TestSetup.HttpServiceFor(factory);
        return http.Get<HttpResponseMessage>("http://localhost/api/nodes", new HttpOptions { TokenProvider = new NodeChangeTokenProvider(token) });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [Parallelizable]
    public async Task ConfigureServices_NoAuthority_RegistersNoJwtBearerScheme(string? authority) {
        using WebApplicationFactory<Program> factory = CreateFactory(authority);
        IAuthenticationSchemeProvider schemes = factory.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        string[] registered = (await schemes.GetAllSchemesAsync()).Select(s => s.Name).ToArray();

        Assert.Multiple(() => {
            Assert.That(registered, Does.Contain("DiVoidBearer"), "the authentication pipeline must be registered");
            Assert.That(registered, Does.Contain(ApiKeyAuthenticationHandler.SchemeName), "the api key scheme must be registered");
            Assert.That(registered, Does.Not.Contain(JwtBearerDefaults.AuthenticationScheme));
        });
    }

    [Test]
    [Parallelizable]
    public async Task ConfigureServices_NoAuthority_AcceptsApiKey() {
        using WebApplicationFactory<Program> factory = CreateFactory(null);
        string key = await CreateApiKeyAsync(factory);

        HttpResponseMessage response = await GetNodes(factory, key);

        Assert.That((int)response.StatusCode, Is.EqualTo(200), await response.Content.ReadAsStringAsync());
    }

    [Test]
    [Parallelizable]
    public async Task ConfigureServices_NoAuthority_RejectsJwtShapedBearerWith401() {
        using WebApplicationFactory<Program> factory = CreateFactory(null);
        string key = await CreateApiKeyAsync(factory);
        Assert.That((int)(await GetNodes(factory, key)).StatusCode, Is.EqualTo(200), "an api key must work before the jwt is rejected");

        HttpResponseMessage response = await GetNodes(factory, JwtShapedToken);
        string json = await response.Content.ReadAsStringAsync();
        ErrorResponse error = Json.Read<ErrorResponse>(json);

        Assert.Multiple(() => {
            Assert.That((int)response.StatusCode, Is.EqualTo(401), json);
            Assert.That(error.Code, Is.EqualTo("authorization_invalidtoken"));
            Assert.That(error.Text, Is.Not.Empty);
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [Parallelizable]
    public void StartAsync_NoAuthority_LogsJwtAuthenticationOffAsInformation(string? authority) {
        ListLogger<StartupWarningService> logger = new();
        using WebApplicationFactory<Program> factory = CreateFactory(authority, logger);

        _ = factory.Server;

        string[] messages = logger.Messages;
        int index = Array.FindIndex(messages, m => m.Contains("JWT authentication is off"));
        Assert.Multiple(() => {
            Assert.That(messages.Count(m => m.Contains("JWT authentication is off")), Is.EqualTo(1));
            Assert.That(logger.Levels[index], Is.EqualTo(LogLevel.Information));
        });
    }

    [Test]
    [Parallelizable]
    public void StartAsync_WithAuthority_LogsNoJwtAuthenticationOff() {
        ListLogger<StartupWarningService> logger = new();
        using WebApplicationFactory<Program> factory = CreateFactory("https://authority.test/realms/test", logger);

        _ = factory.Server;

        Assert.Multiple(() => {
            Assert.That(logger.Messages, Is.Not.Empty, "the startup service must have run");
            Assert.That(logger.Messages, Has.None.Contains("JWT authentication is off"));
        });
    }

    [Test]
    [Parallelizable]
    public void StartAsync_AuthDisabledWithoutAuthority_LogsNoJwtAuthenticationOff() {
        ListLogger<StartupWarningService> logger = new();
        using WebApplicationFactory<Program> factory = CreateFactory(null, logger, authEnabled: false);

        _ = factory.Server;

        Assert.Multiple(() => {
            Assert.That(logger.Messages, Is.Not.Empty, "the startup service must have run");
            Assert.That(logger.Messages, Has.None.Contains("JWT authentication is off"));
        });
    }
}
