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
    [TestCase(null, null, true, null, false)]
    [TestCase("[\"read\",\"write\"]", "[\"read\"]", true, null, false)]
    [TestCase("[\"admin\"]", null, true, null, true)]
    [TestCase("[\"read\"]", "[\"admin\"]", true, null, true)]
    [TestCase(null, "[\"admin\"]", false, null, false)]
    [TestCase(null, "[\"admin\"]", true, -1, false)]
    [TestCase(null, "[\"admin\"]", true, 1, true)]
    public async Task HoldsAdminPermission_AccountAndKey_ReadsBoth(string? account, string? key, bool keyEnabled, int? keyEndsInHours, bool expected) {
        using DatabaseFixture fixture = new();
        IUserService users = new UserService(fixture.EntityManager, new UnitOfWorkRunner(fixture.EntityManager, new ChangeHub(), []));
        long userId = await fixture.EntityManager.Insert<User>().Columns(u => u.Name, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
            .Values("U", true, account, DateTime.UtcNow).ReturnID().ExecuteAsync();
        DateTime? expiresAt = keyEndsInHours.HasValue ? DateTime.UtcNow.AddHours(keyEndsInHours.Value) : null;
        if (key != null)
            await fixture.EntityManager.Insert<ApiKey>()
                .Columns(k => k.UserId, k => k.KeyId, k => k.KeyHash, k => k.Permissions, k => k.Enabled, k => k.CreatedAt, k => k.ExpiresAt)
                .Values(userId, "key", new byte[32], key, keyEnabled, DateTime.UtcNow, expiresAt).ExecuteAsync();

        Assert.That(await users.HoldsAdminPermission(userId), Is.EqualTo(expected));
    }

    [Test, Parallelizable]
    [Description("Only enabled accounts which hold the permission themselves are listed, keys grant nothing here.")]
    public async Task ListAdminAccounts_MixedUsers_ReturnsEnabledAdminAccounts() {
        using DatabaseFixture fixture = new();
        IUserService users = new UserService(fixture.EntityManager, new UnitOfWorkRunner(fixture.EntityManager, new ChangeHub(), []));
        Task<long> Add(bool enabled, string? permissions) => fixture.EntityManager.Insert<User>()
            .Columns(u => u.Name, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
            .Values("U", enabled, permissions, DateTime.UtcNow).ReturnID().ExecuteAsync();
        long administrator = await Add(true, "[\"read\",\"admin\"]");
        await Add(true, "[\"read\",\"write\"]");
        await Add(true, null);
        await Add(false, "[\"admin\"]");
        long keyOnly = await Add(true, "[\"read\"]");
        await fixture.EntityManager.Insert<ApiKey>()
            .Columns(k => k.UserId, k => k.KeyId, k => k.KeyHash, k => k.Permissions, k => k.Enabled, k => k.CreatedAt)
            .Values(keyOnly, "key", new byte[32], "[\"admin\"]", true, DateTime.UtcNow).ExecuteAsync();

        Assert.That(await users.ListAdminAccounts(), Is.EqualTo(new[] { administrator }));
    }
}
