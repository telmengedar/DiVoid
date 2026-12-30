using System.Reflection;
using System.Text.RegularExpressions;

namespace Backend.tests.Tests;

/// <summary>Checks where the production code opens transactions.</summary>
[TestFixture, Parallelizable, Category("Unit")]
public class TransactionSiteTests {
    const string Prefix = "source/";

    static string Source(Assembly assembly, string name) {
        using StreamReader reader = new(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    [Test, Parallelizable]
    [Description("A request reaches a transaction only through the runner; the other sites are the schema start and the two key verbs of the command line")]
    public void Transaction_ProductionSources_OpenedOnlyInKnownPlaces() {
        Assembly tests = typeof(TransactionSiteTests).Assembly;
        string[] sources = tests.GetManifestResourceNames().Where(name => name.StartsWith(Prefix)).ToArray();

        (string File, int Count)[] sites = sources
            .Select(name => (File: name[Prefix.Length..].Replace('\\', '/'), Count: Regex.Matches(Source(tests, name), @"\.Transaction\s*\(\s*\)").Count))
            .Where(site => site.Count > 0)
            .ToArray();

        Assert.That(sources.Select(name => name.Replace('\\', '/')), Has.Some.StartsWith(Prefix + "Backend.Teams/"));
        Assert.That(sites, Is.EquivalentTo(new[] {
            ("Backend/Init/DatabaseModelService.cs", 1),
            ("Backend/Services/Auth/ApiKeyService.cs", 2),
            ("Backend/Services/Transactions/UnitOfWorkRunner.cs", 1)
        }));
    }
}
