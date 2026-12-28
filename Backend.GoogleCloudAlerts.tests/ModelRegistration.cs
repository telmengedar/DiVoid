using System.Runtime.CompilerServices;
using Backend.Modules;

namespace Backend.tests;

/// <summary>Registers the reflected models of the assemblies under test one after the other, before any test runs.</summary>
[SetUpFixture]
public class ModelRegistration {

    /// <summary>Runs the module constructors.</summary>
    [OneTimeSetUp]
    public void Register() {
        // Pooshit.Reflection 0.1.11-preview: its model registry breaks when two module constructors run concurrently (DiVoid #9424).
        RuntimeHelpers.RunModuleConstructor(typeof(Backend.Startup).Module.ModuleHandle);
        RuntimeHelpers.RunModuleConstructor(typeof(GoogleCloudAlertsModule).Module.ModuleHandle);
    }
}
