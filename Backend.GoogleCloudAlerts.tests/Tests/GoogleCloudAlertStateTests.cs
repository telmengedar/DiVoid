using System.Data;
using System.Net;
using Backend.Models.GoogleCloudAlerts;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.Messages;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;

namespace Backend.tests.Tests;

/// <summary>One message per change of an incident.</summary>
[TestFixture, Parallelizable]
public sealed class GoogleCloudAlertStateTests {
    const long FirstEnd = 1798430520;
    const long SecondEnd = 1798430820;

    static string Open() => AlertFixture.Body(AlertFixture.Incident());

    static string Closed(long ended = FirstEnd) => AlertFixture.Body(AlertFixture.Incident("closed", ended));

    static string Call(string name) => name switch { "open" => Open(), "closed2" => Closed(SecondEnd), _ => Closed() };

    static async Task<string[]> Notices(AlertFixture fixture) => (await fixture.MessagesAsync())
        .Select(message => message.Subject.Split(' ')[4].TrimEnd(':')).ToArray();

    static Mock<IMessageService> Forwarding(Func<IMessageService, long, MessageDetails, UnitOfWork, Task<long>> insert, Func<MessageService> real) {
        Mock<IMessageService> messages = new();
        messages.Setup(service => service.Insert(It.IsAny<long>(), It.IsAny<MessageDetails>(), It.IsAny<UnitOfWork>()))
            .Returns((long author, MessageDetails details, UnitOfWork work) => insert(real(), author, details, work));
        return messages;
    }

    static async Task<AlertFixture> CreateInterceptedAsync(bool postgres, Func<IMessageService, long, MessageDetails, UnitOfWork, Task<long>> insert) {
        IServiceProvider services = null!;
        Mock<IMessageService> messages = Forwarding(insert, () => services.GetRequiredService<MessageService>());
        AlertFixture fixture = await AlertFixture.CreateAsync(postgres, collection => {
            collection.RemoveAll<IMessageService>();
            collection.AddSingleton(messages.Object);
        });
        services = fixture.Services;
        return fixture;
    }

    [TestCase("open", "OPEN", TestName = "ReceiveAsync_NothingKnownThenOpen_DeliversOpen"), Parallelizable]
    [TestCase("closed1", "CLOSED", TestName = "ReceiveAsync_NothingKnownThenClosed_DeliversClosed")]
    [TestCase("open,open", "OPEN", TestName = "ReceiveAsync_OpenThenOpen_DeliversNothingMore")]
    [TestCase("open,closed1", "OPEN,CLOSED", TestName = "ReceiveAsync_OpenThenClosed_DeliversClosed")]
    [TestCase("closed1,closed1", "CLOSED", TestName = "ReceiveAsync_ClosedThenSameClosing_DeliversNothingMore")]
    [TestCase("closed1,closed2", "CLOSED,CLOSED", TestName = "ReceiveAsync_ClosedThenOtherClosing_DeliversClosedAgain")]
    [TestCase("closed1,open", "CLOSED,REOPENED", TestName = "ReceiveAsync_ClosedThenOpen_DeliversReopened")]
    [TestCase("open,closed1,open,open,closed2", "OPEN,CLOSED,REOPENED,CLOSED", TestName = "ReceiveAsync_WholeCourseWithRepeats_DeliversEachChangeOnce")]
    public async Task ReceiveAsync_Sequence_DeliversChanges(string calls, string expected) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        foreach (string call in calls.Split(','))
            Assert.That(await fixture.PostAsync(Call(call)), Is.EqualTo(HttpStatusCode.OK));

        Assert.That(await Notices(fixture), Is.EqualTo(expected.Split(',')));
        Assert.That(await fixture.IncidentsAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task ReceiveAsync_ReminderOfAKnownIncident_LogsThatNoMessageWasDue() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        Dictionary<string, object> reminder = AlertFixture.Incident();
        reminder["renotify"] = true;

        await fixture.PostAsync(Open());
        await fixture.PostAsync(AlertFixture.Body(reminder));

        Assert.That(fixture.Logged("event=alert.google-cloud.received").Select(entry => entry.Fields["Notice"]),
            Is.EqualTo(new object[] { "Open", "none" }));
    }

    [Test, Parallelizable]
    public async Task ReceiveAsync_OtherIncident_DeliversItsOwn() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        await fixture.PostAsync(Open());
        await fixture.PostAsync(AlertFixture.Body(AlertFixture.Incident(id: "incident-2")));

        Assert.That(await Notices(fixture), Is.EqualTo(new[] { "OPEN", "OPEN" }));
        Assert.That(await fixture.IncidentsAsync(), Has.Count.EqualTo(2));
    }

    [Test, Parallelizable]
    public async Task ReceiveAsync_MessageFailsAfterTheState_LeavesNothingAndSucceedsOnRetry() {
        int calls = 0;
        long statesSeen = 0;
        using AlertFixture fixture = await CreateInterceptedAsync(false, (real, author, details, work) =>
            Interlocked.Increment(ref calls) == 1
                ? Task.FromException<long>(new SqliteException("disk gone", 10))
                : real.Insert(author, details, work));

        HttpStatusCode failed = await fixture.PostAsync(Open());
        statesSeen = (await fixture.IncidentsAsync()).Count;
        HttpStatusCode retried = await fixture.PostAsync(Open());

        Assert.That((calls, failed, statesSeen, retried), Is.EqualTo((2, HttpStatusCode.ServiceUnavailable, 0L, HttpStatusCode.OK)));
        Assert.That(await Notices(fixture), Is.EqualTo(new[] { "OPEN" }));
        Assert.That(fixture.Logged("event=alert.google-cloud.failed").Select(entry => entry.Level), Is.EqualTo(new[] { LogLevel.Error }));
    }

    [TestCase(false), Parallelizable]
    [TestCase(true)]
    public async Task ReceiveAsync_RecipientUnavailable_AnswersUnavailableAndKeepsNothing(bool deleted) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        long recipient = fixture.RecipientId;
        if (deleted)
            await fixture.Database.Delete<User>().Where(user => user.Id == recipient).ExecuteAsync();
        else
            await fixture.Database.Update<User>().Set(user => user.Enabled == false).Where(user => user.Id == recipient).ExecuteAsync();

        HttpStatusCode status = await fixture.PostAsync(Open());

        Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(await fixture.IncidentsAsync(), Is.Empty);
        Assert.That(fixture.Logged("event=alert.google-cloud.failed").Select(entry => entry.Level), Is.EqualTo(new[] { LogLevel.Error }));
    }

    [Test, Parallelizable]
    public async Task ReceiveAsync_ConflictWhichDoesNotPass_GivesUpAfterFiveAttempts() {
        int calls = 0;
        using AlertFixture fixture = await CreateInterceptedAsync(false, (_, _, _, _) => {
            calls++;
            return Task.FromException<long>(new DBConcurrencyException());
        });

        HttpStatusCode status = await fixture.PostAsync(Open());

        Assert.That((status, calls), Is.EqualTo((HttpStatusCode.ServiceUnavailable, 5)));
        Assert.That(await fixture.IncidentsAsync(), Is.Empty);
    }

    [TestCase("open", "open", "OPEN", TestName = "ReceiveAsync_TwoFirstCallsOfOneState_DeliverOne"), Parallelizable]
    [TestCase("open", "closed", "OPEN,CLOSED", TestName = "ReceiveAsync_TwoFirstCallsOfTwoStates_DeliverBoth")]
    [Description("The second call meets the uncommitted row of the first and is weighed again against what the first stored.")]
    public async Task ReceiveAsync_SimultaneousFirstCalls_AreWeighedOneAfterTheOther(string first, string second, string expected) {
        await RaceAsync([], first, second, expected);
    }

    [TestCase("closed", "closed", "OPEN,CLOSED", TestName = "ReceiveAsync_TwoClosingsAtOnce_DeliverOne"), Parallelizable]
    public async Task ReceiveAsync_SimultaneousChangesOfAKnownIncident_AreWeighedOneAfterTheOther(string first, string second, string expected) {
        await RaceAsync(["open"], first, second, expected);
    }

    [Test, Parallelizable]
    public async Task ReceiveAsync_TwoOfOneNewClosingAtOnce_DeliverOneMore() {
        await RaceAsync(["closed"], "closed2", "closed2", "CLOSED,CLOSED");
    }

    static async Task RaceAsync(string[] before, string first, string second, string expected) {
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool hold = false;
        using AlertFixture fixture = await CreateInterceptedAsync(true, async (real, author, details, work) => {
            long id = await real.Insert(author, details, work);
            if (hold) {
                hold = false;
                held.SetResult();
                await release.Task;
            }
            return id;
        });
        foreach (string call in before)
            await fixture.PostAsync(Call(call));

        hold = true;
        Task<HttpStatusCode> winner = fixture.PostAsync(Call(first));
        await held.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Task<HttpStatusCode> loser = fixture.PostAsync(Call(second));
        await WaitForBlockedAsync(fixture);
        release.SetResult();

        Assert.That(await Task.WhenAll(winner, loser), Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(await Notices(fixture), Is.EqualTo(expected.Split(',')));
        Assert.That(await fixture.IncidentsAsync(), Has.Count.EqualTo(1));
    }

    static async Task WaitForBlockedAsync(AlertFixture fixture) {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(30));
        while (Convert.ToInt64(await fixture.Database.DBClient.ScalarAsync(
                   "SELECT COUNT(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")) == 0)
            await Task.Delay(20, limit.Token);
    }
}
