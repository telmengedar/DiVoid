#nullable enable
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Organizations;
using Backend.Models.Users;
using Backend.Services.Messages;
using Backend.Services.NodeChanges;
using Backend.Services.Organizations;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks which work of the running service falls under the write limit.</summary>
[TestFixture, Parallelizable]
public class WriteLimitHttpTests {
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    sealed class LeavingCaller(IHttpContextAccessor requests, CancellationTokenSource caller) : INodeChangeObserver {
        public async Task ObserveAsync(UnitOfWork work, NodeChange change) {
            HttpContext? request = requests.HttpContext;
            if (request == null)
                return;

            TaskCompletionSource gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration aborted = request.RequestAborted.Register(gone.SetResult);
            caller.Cancel();
            await gone.Task.WaitAsync(Patience);
        }
    }

    static string Url(params string[] path) => Rest.Path(new[] { TestSetup.BaseUrl, "api" }.Concat(path).ToArray());

    static HttpRequestMessage Request(LimitedEnvironment environment, HttpMethod method, string url, string? json = null) {
        HttpRequestMessage request = new(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", environment.Graph.Key.PlaintextKey);
        if (json != null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return request;
    }

    static async Task<(long Nodes, long Links, long Hooks, long Messages)> Rows(LimitedEnvironment environment) => (
        await environment.Graph.Database.Load<Node>(DB.Count()).ExecuteScalarAsync<long>(),
        await environment.Graph.Database.Load<NodeLink>(DB.Count()).ExecuteScalarAsync<long>(),
        await environment.Graph.Database.Load<NodeHook>(DB.Count()).ExecuteScalarAsync<long>(),
        await environment.Graph.Database.Load<Message>(DB.Count()).ExecuteScalarAsync<long>()
    );

    static async Task<(HttpMethod Method, string Url, string? Json)> Route(LimitedEnvironment environment, string route) {
        long owner = environment.Graph.OwnerId;
        long root = environment.Graph.RootId;
        long other = (await environment.Graph.Nodes.CreateNode(new NodeDetails { Name = "other" }, owner)).Id!.Value;
        long linked = (await environment.Graph.Nodes.CreateNode(new NodeDetails { Name = "linked", Links = [root] }, owner)).Id!.Value;
        await environment.Graph.Nodes.RegisterHook(new NodeHook { NodeId = root, UserId = owner, Tag = "kept" }, owner, false);
        long message = (await environment.Graph.Host.Services.GetRequiredService<IMessageService>()
            .Create(owner, new MessageDetails { RecipientId = owner, Subject = "kept", Body = "body" })).Id!.Value;

        return route switch {
            "node create" => (HttpMethod.Post, Url("nodes"), """{"name":"new"}"""),
            "node delete" => (HttpMethod.Delete, Url("nodes", other.ToString()), null),
            "link" => (HttpMethod.Post, Url("nodes", root.ToString(), "links"), other.ToString()),
            "unlink" => (HttpMethod.Delete, Url("nodes", linked.ToString(), "links", root.ToString()), null),
            "hook register" => (HttpMethod.Post, Url("nodehooks"), $$"""{"nodeId":{{other}},"userId":{{owner}},"tag":"new"}"""),
            "hook delete" => (HttpMethod.Delete, Url("nodehooks"), $$"""{"nodeId":{{root}},"userId":{{owner}},"tag":"kept"}"""),
            "message create" => (HttpMethod.Post, Url("messages"), $$"""{"recipientId":{{owner}},"subject":"new","body":"body"}"""),
            _ => (HttpMethod.Delete, Url("messages", message.ToString()), null)
        };
    }

    [TestCase("node create", TestName = "CreateNode_CallerGoneWhileWaiting_NothingWritten")]
    [TestCase("node delete", TestName = "Delete_CallerGoneWhileWaiting_NothingWritten")]
    [TestCase("link", TestName = "LinkNodes_CallerGoneWhileWaiting_NothingWritten")]
    [TestCase("unlink", TestName = "UnlinkNodes_CallerGoneWhileWaiting_NothingWritten")]
    [TestCase("hook register", TestName = "RegisterHook_CallerGoneWhileWaiting_NothingWritten")]
    [TestCase("hook delete", TestName = "DeleteHook_CallerGoneWhileWaiting_NothingWritten")]
    [TestCase("message create", TestName = "Create_CallerGoneWhileWaiting_NothingWritten")]
    [TestCase("message delete", TestName = "DeleteById_CallerGoneWhileWaiting_NothingWritten")]
    [Parallelizable]
    [Description("A caller which leaves while its write waits for a slot ends at once and nothing is written")]
    public async Task CreateNode_CallerGoneWhileWaiting_NothingWritten(string route) {
        using LimitedEnvironment environment = await LimitedEnvironment.CreateAsync();
        (HttpMethod method, string url, string? json) = await Route(environment, route);
        (long, long, long, long) before = await Rows(environment);
        HeldUnits held = environment.TakeAllSlots();
        using HttpClient client = environment.Graph.Host.CreateClient();
        using HttpRequestMessage request = Request(environment, method, url, json);
        using CancellationTokenSource caller = new();
        Task<HttpResponseMessage> sent = client.SendAsync(request, caller.Token);
        await environment.Action.Waiting.WaitAsync(Patience);
        Assert.That(environment.Action.Ended.IsCompleted, Is.False);

        caller.Cancel();
        bool left = await Task.WhenAny(environment.Action.Ended, Task.Delay(Patience)) == environment.Action.Ended;
        await held.ReleaseAsync();

        Assert.That(left, Is.True);
        Assert.CatchAsync<OperationCanceledException>(() => sent);
        Assert.That(await Rows(environment), Is.EqualTo(before));
        using HttpRequestMessage repeated = Request(environment, method, url, json);
        using HttpResponseMessage served = await client.SendAsync(repeated).WaitAsync(Patience);
        Assert.That(served.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the request has to be one which writes");
        Assert.That(await Rows(environment), Is.Not.EqualTo(before));
    }

    [Test, Parallelizable]
    [Description("A write which gets no slot in time answers 503 database_busy and writes nothing")]
    public async Task RunAsync_NoSlotWithinDeadline_AnswersDatabaseBusy() {
        using LimitedEnvironment environment = await LimitedEnvironment.CreateAsync();
        (long, long, long, long) before = await Rows(environment);
        HeldUnits held = environment.TakeAllSlots();
        using HttpClient client = environment.Graph.Host.CreateClient();
        using HttpRequestMessage request = Request(environment, HttpMethod.Post, Url("nodes"), """{"name":"late"}""");

        using HttpResponseMessage response = await client.SendAsync(request).WaitAsync(TimeSpan.FromSeconds(30));
        await held.ReleaseAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync()).Code, Is.EqualTo("database_busy"));
        Assert.That(await Rows(environment), Is.EqualTo(before));
    }

    [Test, Parallelizable]
    [Description("A caller which leaves while its write runs is recorded as gone, not as a failure of the service")]
    public async Task CreateNode_CallerGoneWhileRunning_RecordedAsAbandoned() {
        using CancellationTokenSource caller = new();
        using LogCapture logs = new();
        ActionSignal action = new();
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(configureServices: services => {
            services.AddSingleton<ILoggerProvider>(logs);
            services.AddHttpContextAccessor();
            services.AddSingleton<INodeChangeObserver>(provider => new LeavingCaller(provider.GetRequiredService<IHttpContextAccessor>(), caller));
            services.Configure<MvcOptions>(options => options.Filters.Add(action));
        });
        long before = await graph.Database.Load<Node>(DB.Count()).ExecuteScalarAsync<long>();
        using HttpClient client = graph.Host.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, Url("nodes"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", graph.Key.PlaintextKey);
        request.Content = new StringContent("""{"name":"abandoned"}""", Encoding.UTF8, "application/json");

        Assert.CatchAsync<OperationCanceledException>(() => client.SendAsync(request, caller.Token).WaitAsync(Patience));
        await action.Ended.WaitAsync(Patience);
        bool recorded = SpinWait.SpinUntil(() => logs.Messages.Any(message => message.Contains("event=request.abandoned")), Patience);

        Assert.That(recorded, Is.True);
        Assert.That(logs.Entries.Where(entry => entry.Level >= LogLevel.Error), Is.Empty);
        Assert.That(await graph.Database.Load<Node>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(before));
    }

    [Test, Parallelizable]
    [Description("Sign-in and reads are served while every write slot is taken")]
    public async Task GetNodeById_AllSlotsTaken_IsServed() {
        using LimitedEnvironment environment = await LimitedEnvironment.CreateAsync();
        HeldUnits held = environment.TakeAllSlots();
        using HttpClient client = environment.Graph.Host.CreateClient();
        using HttpRequestMessage request = Request(environment, HttpMethod.Get, Url("nodes", environment.Graph.RootId.ToString()));

        using HttpResponseMessage response = await client.SendAsync(request).WaitAsync(Patience);
        await held.ReleaseAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable]
    [Description("Creating a user waits for a write slot")]
    public async Task CreateUser_AllSlotsTaken_Waits() {
        using LimitedEnvironment environment = await LimitedEnvironment.CreateAsync();
        HeldUnits held = environment.TakeAllSlots();

        Task<UserDetails> call = environment.Graph.Users.CreateUser(new UserParameters { Name = "queued" });
        bool waited = !call.IsCompleted;
        await held.ReleaseAsync();

        Assert.That(waited, Is.True);
        Assert.That((await call.WaitAsync(Patience)).Name, Is.EqualTo("queued"));
    }

    [TestCase("create", TestName = "Create_AllSlotsTaken_Waits")]
    [TestCase("patch", TestName = "Patch_AllSlotsTaken_Waits")]
    [TestCase("delete", TestName = "Delete_AllSlotsTaken_Waits")]
    [Parallelizable]
    [Description("Creating, patching and deleting an organization wait for a write slot")]
    public async Task Create_AllSlotsTaken_Waits(string operation) {
        using LimitedEnvironment environment = await LimitedEnvironment.CreateAsync();
        IOrganizationService organizations = environment.Graph.Host.Services.GetRequiredService<IOrganizationService>();
        long id = (await organizations.Create(new Organization { Name = "present" })).Id;
        HeldUnits held = environment.TakeAllSlots();

        Task call = operation switch {
            "create" => organizations.Create(new Organization { Name = "queued" }),
            "patch" => organizations.Patch(id, [OrganizationTestEnvironment.Patch("/name", "renamed")]),
            _ => organizations.Delete(id)
        };
        bool waited = !call.IsCompleted;
        await held.ReleaseAsync();
        await call.WaitAsync(Patience);

        Assert.That(waited, Is.True);
    }

    [Test, Parallelizable]
    [Description("Every consumer of the service shares one limit")]
    public void ConfigureServices_RunnerResolvedTwice_IsSameInstance() {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        using IServiceScope first = factory.Services.CreateScope();
        using IServiceScope second = factory.Services.CreateScope();

        UnitOfWorkRunner runner = first.ServiceProvider.GetRequiredService<UnitOfWorkRunner>();

        Assert.That(second.ServiceProvider.GetRequiredService<UnitOfWorkRunner>(), Is.SameAs(runner));
    }
}
