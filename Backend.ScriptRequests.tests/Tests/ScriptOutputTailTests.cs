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

    [Test, Parallelizable, Category("Unit")]
    public async Task ToString_SecretPrintedTwice_IsMaskedBothTimes() {
        ScriptOutputTail tail = new(100, "s3cr3t");

        await tail.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes("a s3cr3t b s3cr3t c")));

        Assert.That(tail.ToString(), Is.EqualTo("a ****** b ****** c"));
    }

    [TestCase(1, 1), Parallelizable, Category("Unit")]
    [TestCase(1, 9)]
    [TestCase(40, 1)]
    [TestCase(40, 9)]
    public async Task ToString_SecretAcrossTheCut_LeavesNoneOfIt(int before, int inside) {
        const string secret = "0123456789";
        ScriptOutputTail tail = new(20, secret);
        string after = new('b', 20 - inside);

        await tail.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(new string('a', before) + secret + after)));

        Assert.That(tail.ToString(), Is.EqualTo("[output cut]\n" + new string('*', inside) + after));
    }
}
