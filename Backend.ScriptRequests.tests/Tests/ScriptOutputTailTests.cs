using System.Text;
using Backend.Services.ScriptRequests;

namespace Backend.tests.Tests;

/// <summary>What is kept of the output of a script.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptOutputTailTests {
    [Test, Parallelizable, Category("Unit")]
    public async Task ToString_ControlCharacters_AreReplacedExceptNewLineAndTab() {
        ScriptOutputTail tail = new(100);

        await tail.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes("a\0b\u0007c\rd\ne\tf")));

        Assert.That(tail.ToString(), Is.EqualTo("a?b?c?d\ne\tf"));
    }
}
