using System.Reflection;
using Microsoft.Extensions.DependencyModel;

namespace Backend.tests.Tests;

/// <summary>Checks the core assembly depends on no module.</summary>
[TestFixture, Parallelizable, Category("Unit")]
public class CoreAssemblyReferenceTests {

    /// <summary>Checks neither the compiled references nor the declared dependencies of the core name a module assembly, the Teams SDK, ONNX Runtime or a tokenizer.</summary>
    [Test, Parallelizable]
    public void GetReferencedAssemblies_CoreAssembly_IncludesNoModule() {
        Assembly core = typeof(Startup).Assembly;
        DependencyContext context = DependencyContext.Load(core)!;
        string[] compiled = core.GetReferencedAssemblies().Select(reference => reference.Name!).ToArray();
        string[] declared = context.RuntimeLibraries.Single(library => library.Name == core.GetName().Name).Dependencies.Select(dependency => dependency.Name).ToArray();

        Assert.That(compiled, Does.Contain("Pooshit.Ocelot"), "the core's references must be visible, otherwise the absence below proves nothing");
        Assert.That(declared, Does.Contain("Pooshit.Ocelot"), "the core's declared dependencies must be visible, otherwise the absence below proves nothing");
        Assert.That(compiled.Concat(declared).Where(name => name.StartsWith("Backend.") || name.StartsWith("Microsoft.Teams") || name.StartsWith("Microsoft.ML.OnnxRuntime") || name.StartsWith("Tokenizers.DotNet")), Is.Empty);
    }
}
