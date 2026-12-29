using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.Services.ChangeStreams;
using Backend.Services.Transactions;
using Backend.Services.Users;
using Backend.tests.Fixtures;
using NUnit.Framework;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>Tests of the administrator permission queries of <see cref="IUserService"/>.</summary>
[TestFixture, Parallelizable]
public class UserServiceAdminPermissionTests {
    [Test, Parallelizable]
    [TestCase(null, null, true, false)]
    [TestCase("[\"read\",\"write\"]", "[\"read\"]", true, false)]
    [TestCase("[\"admin\"]", null, true, true)]
    [TestCase("[\"read\"]", "[\"admin\"]", true, true)]
    [TestCase(null, "[\"admin\"]", false, false)]
    public async Task HoldsAdminPermission_AccountAndKey_ReadsBoth(string? account, string? key, bool keyEnabled, bool expected) {
        using DatabaseFixture fixture = new();
        IUserService users = new UserService(fixture.EntityManager, new UnitOfWorkRunner(fixture.EntityManager, new ChangeHub(), []));
        long userId = await fixture.EntityManager.Insert<User>().Columns(u => u.Name, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
            .Values("U", true, account, DateTime.UtcNow).ReturnID().ExecuteAsync();
        if (key != null)
            await fixture.EntityManager.Insert<ApiKey>()
                .Columns(k => k.UserId, k => k.KeyId, k => k.KeyHash, k => k.Permissions, k => k.Enabled, k => k.CreatedAt)
                .Values(userId, "key", new byte[32], key, keyEnabled, DateTime.UtcNow).ExecuteAsync();

        Assert.That(await users.HoldsAdminPermission(userId), Is.EqualTo(expected));
    }
}
