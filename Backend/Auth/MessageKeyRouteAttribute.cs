namespace Backend.Auth;

/// <summary>
/// marks a route which a key with the message permission may call, every other route which requires a caller refuses such a key
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MessageKeyRouteAttribute : Attribute;
