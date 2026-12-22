using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.NodeChanges;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// pins how semantic search answers on a vector store when no embedding producer is active
/// </summary>
[TestFixture, Parallelizable, Category("Unit")]
public class SemanticSearchWithoutProducerTests {

    static NodeService ServiceOf(DatabaseFixture fixture) {
        return new NodeService(fixture.EntityManager, new EmbeddingCapability(true), new UnitOfWorkRunner(fixture.EntityManager, new NodeChangeFeed(), []));
    }

    static NodeService SqliteServiceOf(DatabaseFixture fixture) {
        return new NodeService(fixture.EntityManager, new EmbeddingCapability(false), new UnitOfWorkRunner(fixture.EntityManager, new NodeChangeFeed(), []));
    }

    static WebApplicationFactory<Program> FactoryWithoutProducer() {
        return TestSetup.CreateTestFactory(configureServices: services => services.AddSingleton<IEmbeddingCapability>(new EmbeddingCapability(true)));
    }


    [Test, Parallelizable]
    [Description("A list request with a query is refused with a message naming the missing producer, and not with the message of a database without vectors.")]
    public void ListPaged_VectorStoreWithoutProducer_ThrowsSemanticSearchUnavailableException() {
        using DatabaseFixture fixture = new();
        SemanticSearchUnavailableException? control = Assert.ThrowsAsync<SemanticSearchUnavailableException>(() => SqliteServiceOf(fixture).ListPaged(new NodeFilter { Query = "anything", Count = 10 }, callerId: 0, isAdmin: true));
        Assert.That(control!.Message, Does.Contain("Postgres"), "the database without vectors must refuse with its own message, otherwise the message below proves nothing");

        SemanticSearchUnavailableException? exception = Assert.ThrowsAsync<SemanticSearchUnavailableException>(() => ServiceOf(fixture).ListPaged(new NodeFilter { Query = "anything", Count = 10 }, callerId: 0, isAdmin: true));

        Assert.That(exception!.Message, Does.Contain("no embedding producer"));
    }


    [Test, Parallelizable]
    [Description("A list request with several queries is refused the same way.")]
    public void ListPaged_VectorStoreWithoutProducerAndQueries_ThrowsSemanticSearchUnavailableException() {
        using DatabaseFixture fixture = new();

        SemanticSearchUnavailableException? exception = Assert.ThrowsAsync<SemanticSearchUnavailableException>(() => ServiceOf(fixture).ListPaged(new NodeFilter { Queries = ["first", "second"], Count = 10 }, callerId: 0, isAdmin: true));

        Assert.That(exception!.Message, Does.Contain("no embedding producer"));
    }


    [Test, Parallelizable]
    [Description("A path request with a query is refused with a message naming the missing producer.")]
    public void ListPagedByPath_VectorStoreWithoutProducer_ThrowsSemanticSearchUnavailableException() {
        using DatabaseFixture fixture = new();
        SemanticSearchUnavailableException? control = Assert.ThrowsAsync<SemanticSearchUnavailableException>(() => SqliteServiceOf(fixture).ListPagedByPath(new NodePathFilter { Path = "[type:task]", Query = "anything", Count = 10 }, callerId: 0, isAdmin: true, CancellationToken.None));
        Assert.That(control!.Message, Does.Contain("Postgres"), "the database without vectors must refuse with its own message, otherwise the message below proves nothing");

        SemanticSearchUnavailableException? exception = Assert.ThrowsAsync<SemanticSearchUnavailableException>(() => ServiceOf(fixture).ListPagedByPath(new NodePathFilter { Path = "[type:task]", Query = "anything", Count = 10 }, callerId: 0, isAdmin: true, CancellationToken.None));

        Assert.That(exception!.Message, Does.Contain("no embedding producer"));
    }


    [Test, Parallelizable]
    [Description("A request without a query is served on a vector store without a producer.")]
    public async Task ListPaged_VectorStoreWithoutProducerAndNoQuery_ServesStructuralListing() {
        using DatabaseFixture fixture = new();
        NodeService service = ServiceOf(fixture);
        NodeDetails created = await service.CreateNode(new NodeDetails { Type = "task", Name = "structural" }, callerId: 0);

        NodeDetails[] listed = await NodeSearch.Ranked(service, new NodeFilter { Count = 10 });

        Assert.That(listed.Select(node => node.Id), Does.Contain(created.Id));
    }


    [Test, Parallelizable]
    [Description("The HTTP surface answers 400 with the code badparameter and a message naming the missing producer, for a list query and for a path query.")]
    [TestCase("query")]
    [TestCase("path")]
    public async Task Get_VectorStoreWithoutProducer_Returns400BadParameter(string scenario) {
        using WebApplicationFactory<Program> factory = FactoryWithoutProducer();
        IHttpService http = TestSetup.HttpServiceFor(factory);
        QueryParameters parameters = new("query", "anything");
        if (scenario == "path")
            parameters.Add("path", "[type:task]");

        HttpResponseMessage response = await http.Get<HttpResponseMessage>(Rest.PathQuery(parameters, TestSetup.BaseUrl, "api", "nodes"));
        ErrorResponse error = Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync());

        Assert.Multiple(() => {
            Assert.That((int) response.StatusCode, Is.EqualTo(400));
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Does.Contain("no embedding producer"));
        });
    }
}
