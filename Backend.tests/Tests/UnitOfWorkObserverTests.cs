using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Services.NodeChanges;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>In-transaction node observers registered through dependency injection.</summary>
[TestFixture, Parallelizable]
public class UnitOfWorkObserverTests {
    static void Observe(IServiceCollection services) {
        services.AddSingleton<RecordingNodeChangeObserver>();
        services.AddSingleton<INodeChangeObserver>(provider => provider.GetRequiredService<RecordingNodeChangeObserver>());
    }

    static Task<long> Markers(NodeChangeFeedFixture fixture) =>
        fixture.Database.Load<Message>(DB.Count()).Where(m => m.Subject == RecordingNodeChangeObserver.MarkerSubject).ExecuteScalarAsync<long>();

    static (long? Before, long? After, string LinkChange)[] Shape(IEnumerable<NodeChange> changes) =>
        changes.Select(change => (change.Before?.Id, change.After?.Id, change.LinkChange)).ToArray();

    /// <summary>Checks a registered observer receives every node change of a mutation and its writes commit with it.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task CreateNode_RegisteredObserver_ReceivesEveryChangeAndCommitsItsWrites(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres, configureServices: Observe);
        RecordingNodeChangeObserver observer = fixture.Host.Services.GetRequiredService<RecordingNodeChangeObserver>();
        long first = await fixture.MemberAsync();
        long second = await fixture.MemberAsync();
        int observed = observer.Changes.Length;
        long markers = await Markers(fixture);

        long created = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "linked", Links = [first, second] }, fixture.OwnerId)).Id!.Value;

        Assert.That(Shape(observer.Changes[observed..]), Is.EqualTo(new (long?, long?, string)[] {
            (null, created, null), (first, first, "Link added"), (second, second, "Link added")
        }));
        Assert.That(await Markers(fixture), Is.EqualTo(markers + 3));
    }

    /// <summary>Checks an observer runs inside the mutation transaction: its failure rolls back the mutation and its own earlier write.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task CreateNode_ObserverFails_RollsBackMutationAndObserverWrite(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres, configureServices: Observe);
        RecordingNodeChangeObserver observer = fixture.Host.Services.GetRequiredService<RecordingNodeChangeObserver>();
        long rejecting = (await fixture.Nodes.CreateNode(new NodeDetails { Name = RecordingNodeChangeObserver.RejectedName }, fixture.OwnerId)).Id!.Value;
        int observed = observer.Changes.Length;
        long markers = await Markers(fixture);

        Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Nodes.CreateNode(new NodeDetails { Name = "rolled-back", Links = [rejecting] }, fixture.OwnerId));

        (long? Before, long? After, string LinkChange)[] attempt = Shape(observer.Changes[observed..]);
        Assert.That(attempt, Has.Length.EqualTo(2));
        Assert.That(attempt[0].Before, Is.Null);
        Assert.That(attempt[1], Is.EqualTo(((long?)rejecting, (long?)rejecting, "Link added")));
        long rolledBack = attempt[0].After!.Value;
        Assert.That(await fixture.Database.Load<Node>(DB.Count()).Where(n => n.Id == rolledBack).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await fixture.Database.Load<NodeLink>(DB.Count()).Where(l => l.SourceId == rejecting || l.TargetId == rejecting).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await Markers(fixture), Is.EqualTo(markers));
    }
}
