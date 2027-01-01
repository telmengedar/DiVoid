using System.Diagnostics;
using Backend.Models.ScriptRequests;
using Backend.tests.Fixtures;

namespace Backend.tests.Tests;

/// <summary>How long a query takes, alone so that no other test slows its run.</summary>
[TestFixture, NonParallelizable]
public sealed class ScriptQueryDurationTests {
    [Test, Category("Unit")]
    [Description("A pause of the network stack per row, as without TCP_NODELAY on the relay, adds up to several seconds.")]
    public async Task ApproveAsync_ResultOfTwoHundredRows_IsNotHeldBackRowByRow() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT generate_series(1, 200) AS n");
        Stopwatch watch = Stopwatch.StartNew();

        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);
        TimeSpan taken = watch.Elapsed;

        Assert.That(row.Output.Split('\n'), Has.Length.EqualTo(201), row.Output);
        Assert.That(taken, Is.LessThan(TimeSpan.FromSeconds(4)));
    }
}
