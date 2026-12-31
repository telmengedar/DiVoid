using System.Buffers.Binary;
using System.Text;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;

namespace Backend.tests.Tests;

/// <summary>The messages of a database server on their way to the driver.</summary>
[TestFixture, Parallelizable]
public sealed class QueryMessagesTests {
    static byte[] Message(char type, byte[] body) {
        byte[] message = new byte[5 + body.Length];
        message[0] = (byte)type;
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(1), body.Length + 4);
        body.CopyTo(message, 5);
        return message;
    }

    static byte[] Fields(params string[] fields) => Encoding.ASCII.GetBytes(string.Concat(fields.Select(field => field + '\0')) + '\0');

    static Task<byte[]> CopyAsync(params byte[][] messages) => CopyInPiecesAsync(int.MaxValue, messages);

    static async Task<byte[]> CopyInPiecesAsync(int piece, params byte[][] messages) {
        using PiecewiseStream server = new(messages.SelectMany(message => message).ToArray(), piece);
        using MemoryStream driver = new();
        await QueryMessages.CopyAsync(server, driver, CancellationToken.None);
        return driver.ToArray();
    }

    [TestCase('E'), Parallelizable, Category("Unit")]
    [TestCase('N')]
    public async Task CopyAsync_LongErrorOrNotice_IsShortenedAndTheNextMessageFollows(char type) {
        byte[] ready = Message('Z', [(byte)'E']);
        string text = new('x', QueryMessages.Longest * 2);

        byte[] copied = await CopyAsync(Message(type, Fields("C22P02", "M" + text)), ready);

        byte[] kept = Encoding.ASCII.GetBytes("C22P02\0M" + text[..(QueryMessages.Longest - 10)] + "\0\0");
        Assert.That(copied, Is.EqualTo(Message(type, kept).Concat(ready).ToArray()));
    }

    [TestCase(1), Parallelizable, Category("Unit")]
    [TestCase(3)]
    [TestCase(4096)]
    public async Task CopyAsync_MessagesArrivingInPieces_AreCopiedAsWholeOnes(int piece) {
        byte[] columns = Message('T', Enumerable.Range(0, 12_000).Select(i => (byte)(i % 251)).ToArray());
        byte[] row = Message('D', Enumerable.Range(0, QueryMessages.Longest + 100).Select(i => (byte)(i % 251)).ToArray());
        byte[] error = Message('E', Fields("C22P02", "M" + new string('x', QueryMessages.Longest)));
        byte[] ready = Message('Z', [(byte)'E']);

        byte[] copied = await CopyInPiecesAsync(piece, columns, row, error, ready);

        byte[] kept = Encoding.ASCII.GetBytes("C22P02\0M" + new string('x', QueryMessages.Longest - 10) + "\0\0");
        Assert.That(copied, Is.EqualTo(new[] { columns, row, Message('E', kept), ready }.SelectMany(message => message).ToArray()));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CopyAsync_FieldEndingAtTheCut_EndsTheMessageThere() {
        string text = "M" + new string('x', QueryMessages.Longest - 4);

        byte[] copied = await CopyAsync(Message('E', Fields(text, "D" + new string('y', 100))));

        Assert.That(copied, Is.EqualTo(Message('E', Fields(text))));
    }

    [TestCase('D', QueryMessages.Longest * 3), Parallelizable, Category("Unit")]
    [TestCase('D', 3)]
    [TestCase('E', QueryMessages.Longest)]
    [TestCase('T', QueryMessages.Longest)]
    public async Task CopyAsync_RowOrMessageUpToTheLongest_PassesUnchanged(char type, int length) {
        byte[] message = Message(type, Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray());

        byte[] copied = await CopyAsync(message, message);

        Assert.That(copied, Is.EqualTo(message.Concat(message).ToArray()));
    }

    [Test, Parallelizable, Category("Unit")]
    public void CopyAsync_OtherMessageLongerThanTheLongest_IsRefused() {
        byte[] message = Message('S', new byte[QueryMessages.Longest + 1]);

        Assert.That(() => CopyAsync(message), Throws.InstanceOf<InvalidDataException>());
    }

    [TestCase('D'), Parallelizable, Category("Unit")]
    [TestCase('E')]
    public async Task CopyAsync_ServerEndsInsideALongMessage_Returns(char type) {
        byte[] message = Message(type, new byte[QueryMessages.Longest * 2]);

        byte[] copied = await CopyAsync(message[..^10]);

        Assert.That(copied, Has.Length.EqualTo(type == 'D' ? message.Length - 10 : 5 + 2));
    }
}
