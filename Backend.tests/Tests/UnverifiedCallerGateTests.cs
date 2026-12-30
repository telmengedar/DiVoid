#nullable enable
using System.Net.Http.Headers;
using System.Text;
using Backend.Auth;
using Backend.Errors.Exceptions;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace Backend.tests.Tests;

/// <summary>
/// sends more requests without a verified identity than the service lets use the database at once
/// </summary>
[TestFixture, Parallelizable]
public class UnverifiedCallerGateTests {
    const int LookupSlots = 16;
    const int RedemptionSlots = 4;
    const string Lookup = "lookup";
    const string Onboarding = "onboarding";
    const string Redemption = "redemption";
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Test, Parallelizable]
    [Description("A caller which has to wait gets a pending task back, no thread is held")]
    public async Task RunAsync_AllSlotsTaken_ReturnsPendingTaskInsteadOfBlocking() {
        using UnverifiedCallerGate gate = new();
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] holders = Enumerable.Range(0, LookupSlots).Select(_ => gate.RunAsync(() => release.Task, default)).ToArray();

        Task<Task<bool>> call = CallOnOwnThread(() => gate.RunAsync(() => release.Task, default));
        bool returned = await Task.WhenAny(call, Task.Delay(Patience)) == call;
        bool pending = returned && !call.Result.IsCompleted;
        release.SetResult(true);
        await Task.WhenAll(holders);
        await await call;

        Assert.That(returned, Is.True);
        Assert.That(pending, Is.True);
    }

    [Test, Parallelizable]
    [Description("A caller which leaves the queue never runs its work")]
    public async Task RunAsync_CallerGoneWhileWaiting_ThrowsWithoutRunningTheWork() {
        using UnverifiedCallerGate gate = new();
        using CancellationTokenSource caller = new();
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] holders = Enumerable.Range(0, LookupSlots).Select(_ => gate.RunAsync(() => release.Task, default)).ToArray();
        bool ran = false;
        Task<bool> waiting = CallOnOwnThread(() => gate.RunAsync(() => Task.FromResult(ran = true), caller.Token)).Unwrap();

        caller.Cancel();
        bool left = await Task.WhenAny(waiting, Task.Delay(Patience)) == waiting;
        release.SetResult(true);
        await Task.WhenAll(holders);

        Assert.That(left, Is.True);
        Assert.ThrowsAsync<CallerGoneException>(async () => await waiting);
        Assert.That(ran, Is.False);
    }

    [Test, Parallelizable]
    [Description("Key checks and onboarding reads share the lookup slots, redemptions have their own, everybody is served")]
    public async Task RunAsync_MoreUnverifiedRequestsThanSlots_OnlySlotsReachTheDatabaseAndAllAreServed() {
        const int lookups = 30;
        const int redemptions = 10;
        HeldDatabase database = new(LookupSlots, RedemptionSlots);
        using WebApplicationFactory<Program> factory = database.CreateFactory();
        using HttpClient client = factory.CreateClient();

        Task<HttpResponseMessage>[] requests = Enumerable.Range(0, lookups)
                                                         .Select(index => client.SendAsync(Request(index % 2 == 0 ? Lookup : Onboarding)))
                                                         .Concat(Enumerable.Range(0, redemptions).Select(_ => client.SendAsync(Request(Redemption))))
                                                         .ToArray();
        await Task.WhenAny(database.Overflow, Task.Delay(TimeSpan.FromSeconds(2)));
        (int Lookups, int Redemptions) concurrent = (database.Lookups, database.Redemptions);
        database.Release();
        await Task.WhenAll(requests);

        Assert.That(concurrent, Is.EqualTo((LookupSlots, RedemptionSlots)));
        Assert.That((database.Lookups, database.Redemptions), Is.EqualTo((lookups, redemptions)));
    }

    [Test, Parallelizable]
    [Description("Redemptions held up by the database leave the key check of an api key caller free")]
    public async Task RunRedemptionAsync_RedemptionsHeldUp_KeyCheckStillReachesTheDatabase() {
        HeldDatabase database = new(LookupSlots, RedemptionSlots);
        using WebApplicationFactory<Program> factory = database.CreateFactory();
        using HttpClient client = factory.CreateClient();
        Task<HttpResponseMessage>[] redemptions = Enumerable.Range(0, 2 * LookupSlots).Select(_ => client.SendAsync(Request(Redemption))).ToArray();
        bool filled = await Eventually(() => database.Redemptions == RedemptionSlots);

        Task<HttpResponseMessage> lookup = client.SendAsync(Request(Lookup));
        bool checkedKey = await Eventually(() => database.Lookups == 1);
        database.Release();
        await Task.WhenAll(redemptions.Append(lookup));

        Assert.That(filled, Is.True);
        Assert.That(checkedKey, Is.True);
    }

    [TestCase(Lookup, LookupSlots)]
    [TestCase(Onboarding, LookupSlots)]
    [TestCase(Redemption, RedemptionSlots)]
    [Parallelizable]
    [Description("A caller which disconnects while waiting leaves the queue and is logged as neither a failed lookup nor an unhandled error")]
    public async Task RunAsync_RequestAbortedWhileWaiting_LeavesTheQueueAndLogsNoFailure(string route, int slots) {
        HeldDatabase database = new(LookupSlots, RedemptionSlots);
        LogCapture logs = new();
        using WebApplicationFactory<Program> factory = database.CreateFactory(logs);
        using HttpClient client = factory.CreateClient();
        using CancellationTokenSource caller = new();
        Task<HttpResponseMessage>[] holders = Enumerable.Range(0, slots).Select(_ => client.SendAsync(Request(route))).ToArray();
        bool filled = await Eventually(() => database.Entered == slots);
        Task<HttpResponseMessage> abandoned = client.SendAsync(Request(route), caller.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        caller.Cancel();
        bool logged = await Eventually(() => logs.Messages.Any(message => message.StartsWith("event=request.abandoned")));
        string[] messages = logs.Messages;
        database.Release();
        await Task.WhenAll(holders);

        Assert.That(filled, Is.True);
        Assert.That(logged, Is.True);
        Assert.That(messages, Has.None.Contains("lookup_failed").And.None.Contains("Unhandled exception"));
        Assert.That(database.Entered, Is.EqualTo(slots));
        Assert.CatchAsync<OperationCanceledException>(async () => await abandoned);
    }

    static Task<Task<bool>> CallOnOwnThread(Func<Task<bool>> call) => Task.Factory.StartNew(call, TaskCreationOptions.LongRunning);

    static HttpRequestMessage Request(string route) => route switch {
        Lookup => new(HttpMethod.Get, "/api/health") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", "unknown.key") } },
        Onboarding => new(HttpMethod.Get, "/api/onboarding"),
        _ => new(HttpMethod.Post, "/api/apikeys/enrollments/redemptions") { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
    };

    static async Task<bool> Eventually(Func<bool> condition) {
        DateTime deadline = DateTime.UtcNow + Patience;
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        return condition();
    }
}
