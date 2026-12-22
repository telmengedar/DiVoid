using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.ReplyChannels;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Backend.tests.Tests;

/// <summary>Checks which reply channel the core asks and reaches for a message.</summary>
[TestFixture, Parallelizable]
public sealed class MessageReplyRoutingTests {
    const string Reply = "3f2b8c54-6a1e-4d9b-9c3f-0a7d5e1b2c4d";

    static async Task<HttpClient> Caller(JwtAuthFixture fixture, Action<long> seen) {
        long userId = await fixture.EntityManager.Insert<User>()
            .Columns(user => user.Name, user => user.Email, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
            .Values("caller", "caller@example.invalid", true, """["write","read"]""", DateTime.UtcNow)
            .ReturnID()
            .ExecuteAsync();
        seen(userId);
        HttpClient client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", fixture.MintToken(userId: userId));
        return client;
    }

    static Task<HttpResponseMessage> Get(HttpClient client, long message) => client.GetAsync($"api/messages/{message}/replies/{Reply}");

    static Task<HttpResponseMessage> Post(HttpClient client, long message) =>
        client.PostAsync($"api/messages/{message}/replies", new StringContent($$"""{"replyId":"{{Reply}}","body":"text"}""", Encoding.UTF8, "application/json"));

    static Task<HttpResponseMessage> Put(HttpClient client, long message, string replyId = Reply) {
        MultipartFormDataContent form = new();
        form.Add(new StringContent("""{"name":"a.txt","contentType":"text/plain","size":5,"sha256":"digest"}""", Encoding.UTF8, "application/json"), "metadata");
        form.Add(new ByteArrayContent("bytes"u8.ToArray()), "file", "a.txt");
        return client.PutAsync($"api/messages/{message}/replies/{replyId}/file", form);
    }

    static Mock<IMessageReplyChannel> Channel(string transport, long claimed, List<string> staged) {
        Mock<IMessageReplyChannel> channel = new(MockBehavior.Strict);
        channel.Setup(value => value.ClaimsAsync(It.IsAny<long>(), It.IsAny<long>())).ReturnsAsync((long _, long message) => message == claimed);
        channel.Setup(value => value.GetReplyAsync(It.IsAny<long>(), claimed, Guid.Parse(Reply)))
            .ReturnsAsync(new MessageReplyDetails { Transport = transport, State = "read" });
        channel.Setup(value => value.SendReplyAsync(It.IsAny<long>(), claimed, Guid.Parse(Reply), It.IsAny<MessageReplyBody>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MessageReplyDetails { Transport = transport, State = "sent" });
        channel.Setup(value => value.StageFileAsync(It.IsAny<long>(), claimed, Guid.Parse(Reply), It.IsAny<MessageFileDescriptor>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async (long _, long _, Guid _, MessageFileDescriptor descriptor, Stream bytes, CancellationToken _) => {
                using StreamReader reader = new(bytes);
                staged.Add($"{transport} {descriptor.Name} {await reader.ReadToEndAsync()}");
                return descriptor;
            });
        return channel;
    }

    /// <summary>Without a claiming channel every reply route answers not found.</summary>
    /// <param name="registered">Whether a channel which declines the message is present.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task PostReply_NoChannelClaimsMessage_Returns404(bool registered) {
        Mock<IMessageReplyChannel> channel = Channel("declining", 1, []);
        using JwtAuthFixture fixture = new(configureServices: services => {
            if (registered)
                services.AddSingleton(channel.Object);
        });
        long caller = 0;
        using HttpClient client = await Caller(fixture, id => caller = id);

        using HttpResponseMessage get = await Get(client, 2);
        using HttpResponseMessage post = await Post(client, 2);
        using HttpResponseMessage put = await Put(client, 2);

        channel.Verify(value => value.ClaimsAsync(caller, 2), Times.Exactly(registered ? 3 : 0));
        channel.VerifyNoOtherCalls();
        Assert.That(new[] { get.StatusCode, post.StatusCode, put.StatusCode }, Is.All.EqualTo(HttpStatusCode.NotFound));
    }

    /// <summary>With two channels each message is answered by the channel which claims it.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task PostReply_TwoChannels_ReachesClaimingChannel() {
        List<string> staged = [];
        Mock<IMessageReplyChannel> first = Channel("first", 1, staged);
        Mock<IMessageReplyChannel> second = Channel("second", 2, staged);
        using JwtAuthFixture fixture = new(configureServices: services => services.AddSingleton(first.Object).AddSingleton(second.Object));
        using HttpClient client = await Caller(fixture, _ => { });

        List<string> answers = [];
        foreach (long message in new long[] { 2, 1 }) {
            foreach (Func<HttpClient, long, Task<HttpResponseMessage>> request in new Func<HttpClient, long, Task<HttpResponseMessage>>[] { Get, Post, (c, m) => Put(c, m) }) {
                using HttpResponseMessage response = await request(client, message);
                answers.Add($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            }
        }

        Assert.Multiple(() => {
            Assert.That(answers[0], Does.StartWith("200 ").And.Contain("\"transport\":\"second\"").And.Contain("\"state\":\"read\""));
            Assert.That(answers[1], Does.StartWith("200 ").And.Contain("\"transport\":\"second\"").And.Contain("\"state\":\"sent\""));
            Assert.That(answers[2], Does.StartWith("200 ").And.Contain("\"name\":\"a.txt\""));
            Assert.That(answers[3], Does.StartWith("200 ").And.Contain("\"transport\":\"first\"").And.Contain("\"state\":\"read\""));
            Assert.That(answers[4], Does.StartWith("200 ").And.Contain("\"transport\":\"first\"").And.Contain("\"state\":\"sent\""));
            Assert.That(answers[5], Does.StartWith("200 ").And.Contain("\"name\":\"a.txt\""));
            Assert.That(staged, Is.EqualTo(new[] { "second a.txt bytes", "first a.txt bytes" }));
        });
    }

    /// <summary>An empty reply id is refused before any channel is asked.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task Stage_EmptyReplyId_Returns400() {
        Mock<IMessageReplyChannel> channel = Channel("first", 1, []);
        using JwtAuthFixture fixture = new(configureServices: services => services.AddSingleton(channel.Object));
        using HttpClient client = await Caller(fixture, _ => { });

        using HttpResponseMessage response = await Put(client, 1, Guid.Empty.ToString("D"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        channel.VerifyNoOtherCalls();
    }
}
