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

    [TestCase("SELECT CAST(repeat('x', 100000000) AS int)", "xxx"), Category("Unit")]
    [TestCase("SELECT CAST(repeat(chr(128512), 25000000) AS int)", "\U0001F600")]
    [Description("Holding the message of 100 MB would allocate more than the bound.")]
    public async Task ApproveAsync_HugeErrorMessageIsNotLoaded_AndItsStartIsStored(string query, string end) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, query);
        long before = GC.GetTotalAllocatedBytes(true);

        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);
        long allocated = GC.GetTotalAllocatedBytes(true) - before;

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That(row.Output, Does.StartWith("error 22P02: invalid input syntax for type integer: \"").And.EndsWith(end));
        Assert.That(row.Output.Length, Is.InRange(499, 500));
        Assert.That(allocated, Is.LessThan(30_000_000));
    }

    [Test, Category("Unit")]
    [Description("Holding the notice of 100 MB would allocate more than the bound.")]
    public async Task ApproveAsync_HugeNoticeIsNotLoaded_AndTheResultIsStored() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT shout(100000000) AS told");
        long before = GC.GetTotalAllocatedBytes(true);

        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);
        long allocated = GC.GetTotalAllocatedBytes(true) - before;

        Assert.That(row.Output, Is.EqualTo("[\"told\"]\n[1]"));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
        Assert.That(allocated, Is.LessThan(30_000_000));
    }
}
