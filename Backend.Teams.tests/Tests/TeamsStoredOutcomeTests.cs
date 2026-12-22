using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks the rows that outbound outcomes and the background worker leave behind.</summary>
[TestFixture, Parallelizable]
public sealed class TeamsStoredOutcomeTests {
    static TeamsRoutingFixture WorkerFixture(TeamsRoutingDatabase database) => new(database,
        configureServices: services => services.AddHostedService<TeamsAttachmentCaptureWorker>());

    static async Task Ok(Task<HttpResponseMessage> request) {
        using HttpResponseMessage response = await request;
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    static async Task WaitFor(Func<Task<bool>> reached) {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (!await reached() && elapsed.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(20);
    }

    /// <summary>Pins that the running worker alone purges an expired observation with its attachment captures.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ExecuteAsync_ExpiredObservationWithoutRequests_PurgesAttachmentRecords() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using (TeamsRoutingFixture ingress = new(database)) {
            Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
            activity["attachments"] = new object[] { new Dictionary<string, object> {
                ["contentType"] = "application/pdf", ["name"] = "sample.pdf", ["contentUrl"] = "data:application/pdf;base64,AAEC"
            } };
            await Ok(ingress.Host.Post(ingress.Host.Token(), activity));
        }
        Assert.That(await database.Entities.Load<TeamsAttachmentCapture>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ExpiresAt == 1L).ExecuteAsync();

        using TeamsRoutingFixture fixture = WorkerFixture(database);
        await WaitFor(async () => await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>() == 0);

        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await database.Entities.Load<TeamsAttachmentCapture>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>Pins that an unconfirmed file reply stores why its outcome is unknown.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ProcessFileTransferAsync_UnconfirmedFileReply_StoresErrorCategory() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = WorkerFixture(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["conversation"] = new Dictionary<string, object> { ["id"] = "personal-1", ["conversationType"] = "personal" };
        await Ok(fixture.Host.Post(fixture.Host.Token(), activity));
        long message = (await database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
        fixture.Host.Connector.Failure = new IOException("synthetic uncertainty");
        Guid replyId = Guid.NewGuid();
        byte[] bytes = Encoding.UTF8.GetBytes("report");
        TeamsFileDescriptor file = new() {
            Name = "report.pdf", ContentType = "application/pdf", Size = bytes.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
        };
        MultipartFormDataContent form = new() {
            { new StringContent(Json.WriteString(file), Encoding.UTF8, "application/json"), "metadata" },
            { new ByteArrayContent(bytes), "file", "report.pdf" }
        };
        await Ok(fixture.Host.Send(HttpMethod.Put, Rest.Path("api/messages", message, "replies", replyId.ToString("D"), "file"),
            fixture.UserToken(database.RecipientId), form));
        MessageReplyRequest request = new() { ReplyId = replyId.ToString("D"), Format = "file", File = file };
        await Ok(fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "replies"), fixture.UserToken(database.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json")));

        await WaitFor(async () => (await database.Entities.Load<TeamsMessageReply>().ExecuteEntityAsync()).State == TeamsReplyState.Unknown);

        TeamsMessageReply reply = await database.Entities.Load<TeamsMessageReply>().ExecuteEntityAsync();
        Assert.That(reply.State, Is.EqualTo(TeamsReplyState.Unknown));
        Assert.That(reply.ErrorCategory, Is.EqualTo("write-outcome-unknown"));
    }

    /// <summary>Pins that a rejected approval card stores the status Teams answered with.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task DispatchApproval_CardRejected_StoresTeamsStatus() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration manifest = fixture.Manifest();
        await Ok(fixture.Routing.Host.Send(HttpMethod.Post, TeamsApprovalFixture.Root, fixture.Registrar.PlaintextKey,
            new StringContent(Json.WriteString(manifest), Encoding.UTF8, "application/json")));
        fixture.Routing.Host.Connector.Status = HttpStatusCode.Forbidden;
        fixture.Routing.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"Forbidden\"}}";

        using HttpResponseMessage response = await fixture.Routing.Host.Send(HttpMethod.Put,
            Rest.Path(TeamsApprovalFixture.Root, manifest.ApprovalId, "messages", "card"), fixture.Handler.PlaintextKey);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), await response.Content.ReadAsStringAsync());
        TeamsSend send = await fixture.Database.Entities.Load<TeamsSend>().ExecuteEntityAsync();
        Assert.That(send.State, Is.EqualTo(TeamsReplyState.Failed));
        Assert.That(send.TeamsStatus, Is.EqualTo(403));
    }
}
