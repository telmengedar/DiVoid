namespace Backend.Auth;

/// <summary>
/// marks an endpoint which authenticates its own callers, so the default authentication step does not run for it
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class SelfAuthenticatingAttribute : Attribute;
