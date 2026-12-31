using Backend.Models.ScriptRequests;
using Backend.tests.Fixtures;

namespace Backend.tests.Tests;

/// <summary>What a query costs DiVoid in memory, alone so that the allocations counted are those of its run.</summary>
[TestFixture, NonParallelizable]
public sealed class ScriptQueryMemoryTests {
    [Test, Category("Unit")]
    [Description("Loading the value of 200 MB would allocate more than the bound.")]
    public async Task ApproveAsync_HugeValueIsNotLoaded_AndTheResultIsCutBeforeIt() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT repeat('x', 200000000) AS big");
        long before = GC.GetTotalAllocatedBytes(true);

        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.Output, Is.EqualTo("[\"big\"]\ncut after 0 rows"));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
        Assert.That(GC.GetTotalAllocatedBytes(true) - before, Is.LessThan(150_000_000));
    }
}
