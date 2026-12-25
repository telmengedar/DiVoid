using System.Net;
using System.Text;
using Backend.Errors;
using Backend.Models.Nodes;
using Backend.Services.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Which failures count as unstorable text and how the pipeline answers them.</summary>
[TestFixture, Parallelizable]
public class UnstorableTextTests {
    const string NulText = "Text contains a NUL character (U+0000), which cannot be stored.";

    static Exception Wrapped(string sqlState)
        => new("Error executing 'UPDATE node'", new PostgresException("rejected", "ERROR", "ERROR", sqlState));

    static async Task<(HttpStatusCode Status, string Body)> GetNodeFailingWith(Exception failure) {
        Mock<INodeService> nodes = new();
        nodes.Setup(service => service.GetNodeById(1, It.IsAny<long>(), It.IsAny<bool>())).ThrowsAsync(failure);
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory(configureServices: services => services.AddSingleton(nodes.Object));
        IHttpService http = TestSetup.HttpServiceFor(factory);
        using HttpResponseMessage response = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "nodes", 1));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [TestCase("22021", NulText), Parallelizable]
    [TestCase("54000", "Text is too long to be stored.")]
    public void Describe_WrappedDatabaseRejection_ReturnsCallerText(string sqlState, string expected) {
        Assert.That(UnstorableText.Describe(Wrapped(sqlState)), Is.EqualTo(expected));
    }

    [Test, Parallelizable]
    public void Describe_EncoderFallback_ReturnsSurrogateText() {
        Exception failure = new("Error executing 'INSERT'", new EncoderFallbackException("no"));

        Assert.That(UnstorableText.Describe(failure), Is.EqualTo("Text contains an unpaired surrogate, which cannot be stored."));
    }

    [Test, Parallelizable]
    public void Describe_OtherDatabaseRejection_ReturnsNull() {
        Assert.That(UnstorableText.Describe(Wrapped("42501")), Is.Null);
    }

    [Test, Parallelizable]
    public async Task InvokeAsync_UnstorableTextFailure_AnswersBadRequestWithoutStatement() {
        (HttpStatusCode status, string body) = await GetNodeFailingWith(Wrapped("22021"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        Assert.That(error.Text, Is.EqualTo(NulText));
        Assert.That(body, Does.Not.Contain("UPDATE"));
    }

    [Test, Parallelizable]
    public async Task InvokeAsync_OtherFailure_StaysServerError() {
        (HttpStatusCode status, string body) = await GetNodeFailingWith(Wrapped("42501"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.InternalServerError), body);
        Assert.That(Json.Read<ErrorResponse>(body).Code, Is.EqualTo("unhandled"));
    }
}
