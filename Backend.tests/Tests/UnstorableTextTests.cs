using System.Net;
using System.Text;
using Backend.Errors;
using Backend.Models.Nodes;
using Backend.Services.Nodes;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
    const string TooLong = "Text is too long to be stored.";

    static Exception Wrapped(string sqlState, string message, string? routine = null)
        => new("Error executing 'UPDATE node'", new PostgresException(message, "ERROR", "ERROR", sqlState, routine: routine));

    static Exception NulRejection() => Wrapped("22021", "invalid byte sequence for encoding \"UTF8\": 0x00");

    static async Task<(HttpStatusCode Status, string Body)> GetNodeFailingWith(Exception failure, LogCapture log) {
        Mock<INodeService> nodes = new();
        nodes.Setup(service => service.GetNodeById(1, It.IsAny<long>(), It.IsAny<bool>())).ThrowsAsync(failure);
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory(configureServices: services => {
            services.AddSingleton(nodes.Object);
            services.AddSingleton<ILoggerProvider>(log);
        });
        IHttpService http = TestSetup.HttpServiceFor(factory);
        using HttpResponseMessage response = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "nodes", 1));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [TestCase("22021", "invalid byte sequence for encoding \"UTF8\": 0x00", null, NulText), Parallelizable]
    [TestCase("54000", "index row size 3216 exceeds btree version 4 maximum 2704", "_bt_check_third_page", TooLong)]
    [TestCase("54000", "index row requires 12816 bytes, maximum size is 8191", "index_form_tuple_context", TooLong)]
    [TestCase("54000", "index row requires 12816 bytes, maximum size is 8191", "index_form_tuple", TooLong)]
    public void Describe_RejectionOfCallerText_ReturnsCallerText(string sqlState, string message, string? routine, string expected) {
        Assert.That(UnstorableText.Describe(Wrapped(sqlState, message, routine)), Is.EqualTo(expected));
    }

    [Test, Parallelizable]
    public void Describe_EncoderFallback_ReturnsSurrogateText() {
        Exception failure = new("Error executing 'INSERT'", new EncoderFallbackException("no"));

        Assert.That(UnstorableText.Describe(failure), Is.EqualTo("Text contains an unpaired surrogate, which cannot be stored."));
    }

    [TestCase("54000", "database is not accepting commands that assign new transaction IDs", "GetNewTransactionId"), Parallelizable]
    [TestCase("22021", "invalid byte sequence for encoding \"UTF8\": 0xff", "report_invalid_encoding_int")]
    [TestCase("42501", "permission denied", null)]
    public void Describe_OtherDatabaseRejection_ReturnsNull(string sqlState, string message, string? routine) {
        Assert.That(UnstorableText.Describe(Wrapped(sqlState, message, routine)), Is.Null);
    }

    [Test, Parallelizable]
    public async Task InvokeAsync_UnstorableTextFailure_AnswersBadRequestAndLogsCause() {
        LogCapture log = new();

        (HttpStatusCode status, string body) = await GetNodeFailingWith(NulRejection(), log);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        Assert.That(error.Text, Is.EqualTo(NulText));
        Assert.That(body, Does.Not.Contain("UPDATE"));
        Exception logged = log.Entries.Single(entry => entry.Exception?.InnerException is PostgresException).Exception!;
        Assert.That(logged.ToString(), Does.Contain("UPDATE node").And.Contain("22021").And.Contain("   at "));
    }

    [Test, Parallelizable]
    public async Task InvokeAsync_OtherProgramLimit_StaysServerError() {
        LogCapture log = new();

        (HttpStatusCode status, string body) = await GetNodeFailingWith(
            Wrapped("54000", "database is not accepting commands that assign new transaction IDs", "GetNewTransactionId"), log);

        Assert.That(status, Is.EqualTo(HttpStatusCode.InternalServerError), body);
        Assert.That(Json.Read<ErrorResponse>(body).Code, Is.EqualTo("unhandled"));
        Assert.That(log.Messages, Has.Some.Contains("54000"));
    }
}
