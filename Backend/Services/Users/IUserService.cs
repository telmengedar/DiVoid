using Backend.Models.Users;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Users;

/// <summary>
/// service used to manage users
/// </summary>
public interface IUserService {

    /// <summary>
    /// creates a new user
    /// </summary>
    /// <param name="parameters">parameters for the user to create</param>
    /// <returns>created user details</returns>
    Task<UserDetails> CreateUser(UserParameters parameters);

    /// <summary>
    /// get a user by id
    /// </summary>
    /// <param name="userId">id of user to get</param>
    /// <returns>user details</returns>
    Task<UserDetails> GetUserById(long userId);

    /// <summary>
    /// determines whether a user exists and is enabled
    /// </summary>
    /// <param name="userId">id of user to check</param>
    /// <param name="transaction">transaction to read in, if any</param>
    /// <returns>true if the user exists and is enabled, false otherwise</returns>
    Task<bool> IsEnabled(long userId, Transaction transaction = null);

    /// <summary>
    /// determines whether a user holds administrator permission through the account or any enabled api key which has not ended
    /// </summary>
    /// <param name="userId">id of user to check</param>
    /// <param name="transaction">transaction to read in, if any</param>
    /// <returns>true if the account or such a key of the user grants administrator permission</returns>
    Task<bool> HoldsAdminPermission(long userId, Transaction transaction = null);

    /// <summary>
    /// lists existing users
    /// </summary>
    /// <param name="filter">filter to apply</param>
    /// <returns>page of users matching filter</returns>
    AsyncPageResponseWriter<UserDetails> ListUsers(ListFilter filter = null);

    /// <summary>
    /// updates properties of an existing user
    /// </summary>
    /// <param name="userId">id of user to update</param>
    /// <param name="patches">patches to apply</param>
    /// <returns>updated user details</returns>
    Task<UserDetails> UpdateUser(long userId, params PatchOperation[] patches);

    /// <summary>updates a user on their own behalf, where the home node has to be a node they own</summary>
    /// <param name="userId">id of user to update</param>
    /// <param name="patches">patches to apply</param>
    /// <returns>updated user details</returns>
    Task<UserDetails> UpdateOwnProfile(long userId, params PatchOperation[] patches);

    /// <summary>
    /// deletes an existing user
    /// </summary>
    /// <param name="userId">id of user to delete</param>
    Task DeleteUser(long userId);

    /// <summary>
    /// determines whether any admin user has an email address set
    /// </summary>
    /// <returns>true if at least one admin user has an email, false otherwise</returns>
    Task<bool> AnyAdminHasEmail();
}
