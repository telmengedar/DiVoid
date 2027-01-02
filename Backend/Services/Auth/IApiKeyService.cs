using Backend.Errors.Exceptions;
using Backend.Models.Auth;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.AspNetCore.Services.Patches;

namespace Backend.Services.Auth;

/// <summary>
/// service used to manage api keys
/// </summary>
public interface IApiKeyService {

    /// <summary>
    /// creates a new <see cref="ApiKey"/>
    /// </summary>
    /// <param name="apiKey">data for api key to generate</param>
    /// <param name="callerId">id of the user creating the key, null if there is none</param>
    /// <returns>created api key details, including the plaintext key (returned once only)</returns>
    Task<ApiKeyDetails> CreateApiKey(ApiKeyParameters apiKey, long? callerId);

    /// <summary>
    /// generates a new full api key in the format &lt;keyId&gt;.&lt;secret&gt;
    /// </summary>
    /// <returns>generated full key</returns>
    string GenerateFullKey();

    /// <summary>
    /// creates a user and a generated api key for it in one transaction
    /// </summary>
    /// <param name="name">name of the user</param>
    /// <param name="email">optional email address of the user</param>
    /// <param name="permissions">permissions of the key</param>
    /// <returns>created api key details, including the plaintext key (returned once only)</returns>
    Task<ApiKeyDetails> CreateUserWithKey(string name, string email, string[] permissions);

    /// <summary>
    /// creates the named user with the supplied key, or verifies that both already exist unchanged; throws <see cref="ArgumentException"/> on conflicting state
    /// </summary>
    /// <param name="name">name of the user owning the key</param>
    /// <param name="email">email address used only when the user is created</param>
    /// <param name="permissions">exact permission set of the key</param>
    /// <param name="fullKey">full key string in format &lt;keyId&gt;.&lt;secret&gt;</param>
    /// <returns>ids of the created or verified user and key</returns>
    Task<EnsureKeyReceipt> EnsureKey(string name, string email, string[] permissions, string fullKey);

    /// <summary>
    /// creates a disabled key row that waits for the redemption of its one-time token, together with its user if a new name is given
    /// </summary>
    /// <param name="enrollment">new name or existing user, and permissions</param>
    /// <param name="callerId">id of the user creating the enrollment, null if there is none</param>
    /// <param name="isAdmin">whether the caller may enroll existing users and choose every permission except admin</param>
    /// <returns>created enrollment, including the token (returned once only)</returns>
    Task<EnrollmentDetails> CreateEnrollment(EnrollmentParameters enrollment, long? callerId, bool isAdmin);

    /// <summary>
    /// turns the waiting row of a token into the only key of its user; throws the same <see cref="AuthenticationFailedException"/> for every unusable token
    /// </summary>
    /// <param name="redemption">token and the new full key</param>
    /// <returns>enrolled user, without any secret</returns>
    Task<RedemptionDetails> RedeemEnrollment(RedemptionParameters redemption);

    /// <summary>
    /// signs a release which allows one exchange of the key with the given key id and stores nothing
    /// </summary>
    /// <param name="keyId">public key id of the key to be exchanged</param>
    /// <param name="callerId">id of the releasing user, null if there is none</param>
    /// <returns>the release, its expiry and whose key it is</returns>
    Task<ReleaseDetails> CreateRelease(string keyId, long? callerId);

    /// <summary>
    /// puts a new key into the row of the calling one, which keeps its user, permissions and expiry, and closes the streams of the row
    /// </summary>
    /// <param name="apiKeyId">row id of the calling key</param>
    /// <param name="presentedKeyId">key id the caller authenticated with</param>
    /// <param name="exchange">the new full key and the release for the calling key</param>
    /// <returns>user and permissions of the exchanged key, without any secret</returns>
    Task<RedemptionDetails> ExchangeKey(long apiKeyId, string presentedKeyId, ExchangeParameters exchange);

    /// <summary>
    /// looks up an api key by its full plaintext value and validates it
    /// </summary>
    /// <param name="fullKey">full key string in format &lt;keyId&gt;.&lt;secret&gt;</param>
    /// <returns>details of the matching key; throws if not found, disabled, or expired</returns>
    Task<ApiKeyDetails> GetApiKey(string fullKey);

    /// <summary>
    /// get data for an existing api key by its row id
    /// </summary>
    /// <param name="keyId">row id of api key to get</param>
    /// <returns>data of api key</returns>
    Task<ApiKeyDetails> GetApiKeyById(long keyId);

    /// <summary>
    /// lists existing api keys
    /// </summary>
    /// <param name="filter">filter for api keys</param>
    /// <returns>page of api keys</returns>
    AsyncPageResponseWriter<ApiKeyDetails> ListApiKeys(ListFilter filter = null);

    /// <summary>
    /// updates properties of an existing <see cref="ApiKey"/>
    /// </summary>
    /// <param name="keyId">id of key to update</param>
    /// <param name="callerId">id of the user updating the key, null if there is none</param>
    /// <param name="patches">patches to apply</param>
    /// <returns>updated api key details</returns>
    Task<ApiKeyDetails> UpdateApiKey(long keyId, long? callerId, params PatchOperation[] patches);

    /// <summary>
    /// deletes an existing api key
    /// </summary>
    /// <param name="keyId">id of key to delete</param>
    Task DeleteApiKey(long keyId);

    /// <summary>
    /// determines whether any admin api key exists
    /// </summary>
    /// <returns>true if at least one enabled admin api key exists which has not ended</returns>
    Task<bool> AnyAdminKeyExists();
}
