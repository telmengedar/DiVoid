using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace Backend.Extensions.Startup;

/// <summary>
/// extensions adding key-per-file secrets to a configuration builder
/// </summary>
public static class SecretFilesExtensions {

    /// <summary>
    /// directory the secret files are read from
    /// </summary>
    public const string SecretsDirectory = "/run/secrets";

    /// <summary>
    /// adds every file in <paramref name="directory"/> as a configuration value, ahead of the environment variable sources
    /// </summary>
    /// <param name="builder">configuration builder to add the source to</param>
    /// <param name="directory">directory holding one file per key, <c>__</c> separating sections; a missing directory adds no values</param>
    /// <returns>configuration builder for fluent behavior</returns>
    public static IConfigurationBuilder AddSecretFiles(this IConfigurationBuilder builder, string directory) {
        int position = builder.Sources.TakeWhile(source => source is not EnvironmentVariablesConfigurationSource).Count();
        builder.AddKeyPerFile(directory, true);
        IConfigurationSource secrets = builder.Sources[^1];
        builder.Sources.RemoveAt(builder.Sources.Count - 1);
        builder.Sources.Insert(position, secrets);
        return builder;
    }
}
