#nullable enable
using Backend.Models.Auth;
using Backend.Services.Auth;
using Backend.Services.Onboarding;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Pooshit.AspNetCore.Services.Errors.Exceptions;

namespace Backend.tests.Fixtures;

/// <summary>
/// stands in for the services behind the unverified routes and holds every call until released
/// </summary>
public sealed class HeldDatabase(int lookupSlots, int redemptionSlots) {
    readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource overflow = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int lookups;
    int redemptions;

    /// <summary>
    /// key checks and onboarding reads started so far
    /// </summary>
    public int Lookups => Volatile.Read(ref lookups);

    /// <summary>
    /// redemptions started so far
    /// </summary>
    public int Redemptions => Volatile.Read(ref redemptions);

    /// <summary>
    /// calls started so far
    /// </summary>
    public int Entered => Lookups + Redemptions;

    /// <summary>
    /// completes when more calls of one kind started than it has slots
    /// </summary>
    public Task Overflow => overflow.Task;

    /// <summary>
    /// lets every held call and every later one finish
    /// </summary>
    public void Release() => release.SetResult();

    /// <summary>
    /// creates a service with authentication enabled whose unverified routes reach this instance
    /// </summary>
    /// <param name="logs">receives the log of the service</param>
    /// <returns>factory of the service</returns>
    public WebApplicationFactory<Program> CreateFactory(ILoggerProvider? logs = null) {
        Mock<IApiKeyService> apiKeys = new();
        apiKeys.Setup(s => s.GetApiKey(It.IsAny<string>())).Returns(LookUp<ApiKeyDetails>);
        apiKeys.Setup(s => s.RedeemEnrollment(It.IsAny<RedemptionParameters>())).Returns(Redeem);
        Mock<IOnboardingService> onboarding = new();
        onboarding.Setup(s => s.GetPage()).Returns(LookUp<byte[]>);

        return TestSetup.CreateTestFactory(
            configureServices: services => {
                services.AddSingleton(apiKeys.Object);
                services.AddSingleton(onboarding.Object);
                if (logs != null)
                    services.AddSingleton(logs);
            },
            configuration: new Dictionary<string, string?> { ["Auth:Enabled"] = "true", ["DIVOID_KEY_PEPPER"] = new('p', 32) });
    }

    Task<T> LookUp<T>() {
        if (Interlocked.Increment(ref lookups) > lookupSlots)
            overflow.TrySetResult();
        return Hold<T>();
    }

    Task<RedemptionDetails> Redeem() {
        if (Interlocked.Increment(ref redemptions) > redemptionSlots)
            overflow.TrySetResult();
        return Hold<RedemptionDetails>();
    }

    async Task<T> Hold<T>() {
        await release.Task;
        throw new NotFoundException<ApiKey>("none");
    }
}
