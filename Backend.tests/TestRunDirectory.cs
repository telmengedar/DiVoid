using Microsoft.Data.Sqlite;

namespace Backend.tests;

/// <summary>
/// temporary directory for the database files of a test run, deleted after the last test of the assembly
/// </summary>
[SetUpFixture]
public class TestRunDirectory {
    static readonly string directory = Directory.CreateTempSubdirectory("divoid-test-run-").FullName;

    /// <summary>
    /// path of a database file in the directory
    /// </summary>
    /// <param name="name">file name without extension</param>
    /// <returns>full path of the file, which is not created</returns>
    public static string DatabasePath(string name) => Path.Combine(directory, name + ".db3");

    /// <summary>
    /// deletes the directory with everything in it
    /// </summary>
    [OneTimeTearDown]
    public void Delete() {
        SqliteConnection.ClearAllPools();
        try {
            Directory.Delete(directory, true);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            TestContext.Error.WriteLine($"Test databases were not deleted: {directory} ({exception.Message})");
        }
    }
}
