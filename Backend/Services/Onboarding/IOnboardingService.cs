namespace Backend.Services.Onboarding;

/// <summary>
/// manages the page a newcomer reads without a login
/// </summary>
public interface IOnboardingService {

    /// <summary>
    /// reads the content of the chosen node, as long as only its owner and admins may write it
    /// </summary>
    /// <returns>text of the page</returns>
    Task<byte[]> GetPage();

    /// <summary>
    /// chooses the node whose content is the page
    /// </summary>
    /// <param name="nodeId">id of a node which neither everybody nor the organization may write</param>
    Task SetPageNode(long nodeId);
}
