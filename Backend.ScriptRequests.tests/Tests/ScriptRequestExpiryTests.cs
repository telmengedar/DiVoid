using System.Net;
using Backend.Models.Messages;
using Backend.Models.ScriptRequests;
using Backend.Models.Users;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.tests.Tests;

/// <summary>A request without a decision ends after 24 hours.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestExpiryTests {
    static async Task WaitForExpiryAsync(ScriptRequestFixture fixture, long id) {
        for (int attempt = 0; attempt < 500 && (await fixture.RowAsync(id)).State != ScriptRequestState.Expired; attempt++)
            await Task.Delay(20);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ExpireAsync_OverdueRequest_ExpiresAndTellsTheRequesterOnce(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        ScriptRequestDetails request = await fixture.RequestAsync();
        IScriptRequestService requests = fixture.Services.GetRequiredService<IScriptRequestService>();
        fixture.Clock.Advance(TimeSpan.FromHours(24));

        await requests.ExpireAsync(default);
        await WaitForExpiryAsync(fixture, request.Id);
        await requests.ExpireAsync(default);

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Expired));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.RecipientId, Is.EqualTo(fixture.AgentId));
        Assert.That(message.Subject, Is.EqualTo($"script request {request.Id}: expired"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ExecuteAsync_TimePasses_ExpiresWithoutAnybodyAsking() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();

        fixture.Clock.Advance(TimeSpan.FromHours(25));
        await WaitForExpiryAsync(fixture, request.Id);

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Expired));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ExpireAsync_BeforeTheDeadline_LeavesTheRequestWaiting() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        fixture.Clock.Advance(TimeSpan.FromHours(23));

        await fixture.Services.GetRequiredService<IScriptRequestService>().ExpireAsync(default);

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ExpireAsync_DisabledRequester_ExpiresWithoutMessage() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        await fixture.Database.Update<User>().Set(u => u.Enabled == false).Where(u => u.Id == 2).ExecuteAsync();
        fixture.Clock.Advance(TimeSpan.FromHours(24));

        await fixture.Services.GetRequiredService<IScriptRequestService>().ExpireAsync(default);
        await WaitForExpiryAsync(fixture, request.Id);

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Expired));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_AfterTheDeadline_Conflicts() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        fixture.Clock.Advance(TimeSpan.FromHours(24));

        (HttpStatusCode status, string body) = await fixture.RefuseAsync(request.Id, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.Not.EqualTo(ScriptRequestState.Refused));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task RefuseAsync_DueButStillStoredAsWaiting_Conflicts(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres, expiryWorker: false);
        ScriptRequestDetails request = await fixture.RequestAsync();
        await fixture.MakeDueAsync(request.Id);

        (HttpStatusCode status, string body) = await fixture.RefuseAsync(request.Id, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }
}
