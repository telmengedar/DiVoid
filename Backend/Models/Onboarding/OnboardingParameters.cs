using Pooshit.Reflection;

namespace Backend.Models.Onboarding;

/// <summary>
/// choice of the node whose content is the onboarding page
/// </summary>
[ReflectType]
public class OnboardingParameters {

    /// <summary>
    /// id of the node to serve
    /// </summary>
    public long NodeId { get; set; }
}
