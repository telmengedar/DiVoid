using Backend.Models.Users;
using Backend.Services.ChangeStreams;
using Backend.Services.Transactions;
using Backend.Services.Users;
using Backend.tests.Fixtures;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Ocelot.Clients;

namespace Backend.tests.Tests;

/// <summary>Tests of <see cref="IUserService.IsEnabled"/>.</summary>
[TestFixture, Parallelizable]
public class UserServiceEnabledTests {
    static UserService Service(DatabaseFixture fixture)
        => new(fixture.EntityManager, new UnitOfWorkRunner(fixture.EntityManager, new ChangeHub(), []));

    [Test, Parallelizable]
    public async Task IsEnabled_EnabledUser_ReturnsTrue() {
        using DatabaseFixture fixture = new();
        IUserService users = Service(fixture);
        UserDetails user = await users.CreateUser(new UserParameters { Name = "U" });

        Assert.That(await users.IsEnabled(user.Id!.Value), Is.True);
    }

    [Test, Parallelizable]
    public async Task IsEnabled_DisabledUser_ReturnsFalse() {
        using DatabaseFixture fixture = new();
        IUserService users = Service(fixture);
        UserDetails user = await users.CreateUser(new UserParameters { Name = "U" });
        UserDetails disabled = await users.UpdateUser(user.Id!.Value, new PatchOperation { Op = "replace", Path = "/enabled", Value = false });

        Assert.That(disabled.Enabled, Is.False);
        Assert.That(await users.IsEnabled(user.Id!.Value), Is.False);
    }

    [Test, Parallelizable]
    public async Task IsEnabled_UnknownUser_ReturnsFalse() {
        using DatabaseFixture fixture = new();
        IUserService users = Service(fixture);
        UserDetails user = await users.CreateUser(new UserParameters { Name = "U" });

        Assert.That(await users.IsEnabled(user.Id!.Value), Is.True);
        Assert.That(await users.IsEnabled(user.Id!.Value + 1), Is.False);
    }

    [Test, Parallelizable]
    public async Task IsEnabled_DisabledInsideTransaction_ReadsThroughThatTransaction() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        long userId = await fixture.AddUserAsync();
        using Transaction transaction = fixture.Database.Transaction();
        long changed = await fixture.Database.Update<User>().Set(u => u.Enabled == false).Where(u => u.Id == userId).ExecuteAsync(transaction);

        Assert.That(changed, Is.EqualTo(1));
        Assert.That(await fixture.Users.IsEnabled(userId, transaction).WaitAsync(TimeSpan.FromSeconds(10)), Is.False);
    }
}
