using Backend.Extensions.Startup;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Configuration;

namespace Backend.tests.Tests;

/// <summary>
/// builds configurations with the secret files source and checks which value each key resolves to
/// </summary>
[TestFixture, Parallelizable]
public class SecretFilesExtensionsTests {

    [Test, Parallelizable]
    public void AddSecretFiles_FileMatchesEarlierKey_FileValueWins() {
        using TemporaryDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "Database__Password"), "from-file");

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Database:Password", "from-appsettings")])
            .AddSecretFiles(directory.Path)
            .Build();

        Assert.That(configuration["Database:Password"], Is.EqualTo("from-file"));
    }

    [Test, Parallelizable]
    public void AddSecretFiles_EnvironmentVariableMatchesFile_EnvironmentValueWins() {
        using TemporaryDirectory directory = new();
        string prefix = $"DIVOID_TEST_{Guid.NewGuid():N}_";
        File.WriteAllText(Path.Combine(directory.Path, "Section__Shared"), "from-file");
        File.WriteAllText(Path.Combine(directory.Path, "Section__FileOnly"), "from-file");
        Environment.SetEnvironmentVariable(prefix + "Section__Shared", "from-environment");
        try {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables(prefix)
                .AddSecretFiles(directory.Path)
                .Build();

            Assert.That(configuration["Section:FileOnly"], Is.EqualTo("from-file"));
            Assert.That(configuration["Section:Shared"], Is.EqualTo("from-environment"));
        } finally {
            Environment.SetEnvironmentVariable(prefix + "Section__Shared", null);
        }
    }

    [Test, Parallelizable]
    public void AddSecretFiles_DirectoryMissing_KeepsEarlierValues() {
        using TemporaryDirectory directory = new(false);

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Database:Password", "from-appsettings")])
            .AddSecretFiles(directory.Path)
            .Build();

        Assert.That(Directory.Exists(directory.Path), Is.False);
        Assert.That(configuration["Database:Password"], Is.EqualTo("from-appsettings"));
    }
}
