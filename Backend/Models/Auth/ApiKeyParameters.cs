using Backend.Formatters;

namespace Backend.Models.Auth;

/// <summary>
/// parameters used to generate api key
/// </summary>
[AcceptedReadFields(typeof(ApiKeyDetails))]
public class ApiKeyParameters {
	
	/// <summary>
	/// id of user linked to api key
	/// </summary>
	public long? UserId { get; set; }
	
	/// <summary>
	/// permissions of api key
	/// </summary>
	public string[] Permissions { get; set; }

	/// <summary>
	/// moment the key ends, a time without offset is UTC — null means no expiry
	/// </summary>
	public DateTime? ExpiresAt { get; set; }
}