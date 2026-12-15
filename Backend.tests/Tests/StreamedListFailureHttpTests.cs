using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using Backend.Models.Nodes;
using Backend.Services.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>HTTP guards for failures during streamed list enumeration.</summary>
[TestFixture, Parallelizable]
public class StreamedListFailureHttpTests {
    [Test, Parallelizable]
    [Description("#25909: A first-fetch failure aborts the started response.")]
    public Task FailureBeforeFirstItemAbortsResponse() => AssertAbortedResponse(false, 0);

    [Test, Parallelizable]
    [Description("#25909: A failure after a row aborts the started response.")]
    public Task FailureAfterFirstItemAbortsResponse() => AssertAbortedResponse(true, 1);

    [Test, Parallelizable]
    [Description("#25909: A complete list remains readable through the same HTTP harness.")]
    public async Task CompleteListCompletesNormally() {
        Mock<INodeService> nodes = CreateNodeService(ScriptedLinks(true, false));
        await using WebApplicationFactory<Program> factory = CreateFactory(nodes);
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/api/nodes/links?ids=1", HttpCompletionOption.ResponseHeadersRead);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        string body = await response.Content.ReadAsStringAsync();
        Page<NodeLink> page = Json.Read<Page<NodeLink>>(body);

        Assert.Multiple(() => {
            Assert.That(page.Result.Select(link => (link.SourceId, link.TargetId)), Is.EqualTo(new[] { (1L, 2L) }));
            Assert.That(Json.Read<Dictionary<string, object>>(body).ContainsKey("total"), Is.True);
            Assert.That(page.Total, Is.EqualTo(1));
        });
        nodes.VerifyAll();
    }

    static async Task AssertAbortedResponse(bool yieldItem, int expectedItemCount) {
        bool failureReached = false;
        int yieldedItemCount = 0;
        IAsyncEnumerable<NodeLink> links = ObserveLinks(ScriptedLinks(yieldItem, true, () => failureReached = true), () => yieldedItemCount++);
        Mock<INodeService> nodes = CreateNodeService(links);
        await using WebApplicationFactory<Program> factory = CreateFactory(nodes);
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/api/nodes/links?ids=1", HttpCompletionOption.ResponseHeadersRead);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Exception? error = null;
        try {
            await response.Content.ReadAsStringAsync();
        }
        catch (Exception caught) {
            error = caught;
        }

        Assert.That(failureReached, Is.True);
        Assert.That(yieldedItemCount, Is.EqualTo(expectedItemCount));
        nodes.VerifyAll();
        Assert.That(error, Is.InstanceOf<IOException>().Or.InstanceOf<HttpRequestException>());
    }

    static Mock<INodeService> CreateNodeService(IAsyncEnumerable<NodeLink> links) {
        Mock<INodeService> nodes = new();
        nodes.Setup(service => service.ListLinks(It.Is<long[]>(ids => ids.SequenceEqual(new long[] { 1 })), It.IsAny<ListFilter>(), 0, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AsyncPageResponseWriter<NodeLink>(links, () => Task.FromResult(1L), null));
        return nodes;
    }

    static WebApplicationFactory<Program> CreateFactory(Mock<INodeService> nodes)
        => TestSetup.CreateTestFactory(configureServices: services => {
            services.RemoveAll<INodeService>();
            services.AddSingleton(nodes.Object);
        });

    static async IAsyncEnumerable<NodeLink> ObserveLinks(IAsyncEnumerable<NodeLink> links, Action onItem) {
        await foreach (NodeLink link in links) {
            onItem();
            yield return link;
        }
    }

    static async IAsyncEnumerable<NodeLink> ScriptedLinks(bool yieldItem, bool fail, Action? onFailure = null) {
        await Task.Yield();
        if (yieldItem)
            yield return new NodeLink { SourceId = 1, TargetId = 2 };
        if (fail) {
            onFailure?.Invoke();
            throw new InvalidOperationException("Injected streamed list failure");
        }
    }
}
