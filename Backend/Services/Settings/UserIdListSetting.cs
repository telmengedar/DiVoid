using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backend.Models.Users;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Fields;

namespace Backend.Services.Settings;

/// <summary>
/// setting whose value is a list of user ids
/// </summary>
/// <param name="database">access to the users</param>
public abstract class UserIdListSetting(IEntityManager database) : Setting<long[]> {

    /// <inheritdoc />
    protected sealed override long[] Parse(object value) {
        if (value is not object[] given || !given.All(item => item is long id && id > 0))
            throw new ArgumentException("The value must be a list of user ids.");

        long[] ids = given.Cast<long>().ToArray();
        if (ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("The list names a user more than once.");

        return ids;
    }

    /// <inheritdoc />
    protected sealed override async Task Verify(long[] value) {
        HashSet<long> unknown = [..value];
        await foreach (User user in database.Load<User>(u => u.Id).Where(u => u.Id.In(value)).ExecuteEntitiesAsync())
            unknown.Remove(user.Id);
        if (unknown.Count > 0)
            throw new ArgumentException($"There is no user with id {unknown.First()}.");
    }
}
