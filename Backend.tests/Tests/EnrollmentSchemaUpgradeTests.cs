using Backend.Init;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backend.tests.Tests;

/// <summary>Checks the upgrade of a key table which does not know enrollments.</summary>
[TestFixture, Parallelizable]
public class EnrollmentSchemaUpgradeTests {
    [Test, Parallelizable]
    public async Task StartAsync_KeyTableWithoutEnrollmentColumn_KeepsKeysWorking([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        await fixture.Database.DBClient.NonQueryAsync("ALTER TABLE apikey DROP COLUMN enrollmentexpiresat");
        Assert.CatchAsync(() => fixture.Database.Load<ApiKey>(k => k.EnrollmentExpiresAt).ExecuteEntityAsync());

        await new DatabaseModelService(fixture.Database, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build()).StartAsync(CancellationToken.None);

        await fixture.LoggedIn(fixture.Feed.Key.PlaintextKey);
        ApiKey row = await fixture.Database.Load<ApiKey>().Where(k => k.Id == fixture.Feed.Key.Id).ExecuteEntityAsync();
        Assert.That(row.EnrollmentExpiresAt, Is.Null);
    }
}
