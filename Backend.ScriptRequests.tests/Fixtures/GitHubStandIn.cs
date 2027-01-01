using System.Collections.Concurrent;
using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.ScriptRequests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Pooshit.Json;

namespace Backend.tests.Fixtures;

/// <summary>A GitHub on the loopback address: one app installed on one repository, its tokens and git over HTTP.</summary>
public sealed class GitHubStandIn : IAsyncDisposable {
    /// <summary>The id of the app.</summary>
    public const string AppId = "4711";

    /// <summary>The one repository the app is installed on.</summary>
    public const string Repository = "owner/name";

    readonly RSA key = RSA.Create(2048);
    readonly WebApplication server;

    GitHubStandIn(WebApplication server, string root) {
        this.server = server;
        Root = root;
    }

    /// <summary>The folder holding the repositories as <c>owner/name.git</c>.</summary>
    public string Root { get; }

    /// <summary>The private key of the app.</summary>
    public string PrivateKey => key.ExportPkcs8PrivateKeyPem();

    /// <summary>Where the stand-in is reached.</summary>
    public GitHubAddresses Addresses { get; private set; } = new();

    /// <summary>The tokens which work, each with its repository.</summary>
    public ConcurrentDictionary<string, string> Live { get; } = new();

    /// <summary>The tokens which were ever created.</summary>
    public ConcurrentQueue<string> Issued { get; } = new();

    /// <summary>What was asked for with each token, as JSON.</summary>
    public ConcurrentQueue<string> Grants { get; } = new();

    /// <summary>What the installation may do with workflow files, null for nothing.</summary>
    public string? Workflows { get; set; }

    /// <summary>Whether revoking a token answers with an error.</summary>
    public bool RefusesRevocation { get; set; }

    /// <summary>Runs when a push asks for the branches, before it gets them.</summary>
    public Action? BeforePush { get; set; }

    /// <summary>Runs when a push was taken, before its answer is sent.</summary>
    public Action? AfterPush { get; set; }

    /// <summary>How many of the first taken pushes break the connection instead of answering.</summary>
    public int LostPushAnswers { get; set; }

    /// <summary>How many pushes were taken.</summary>
    public int Pushes { get; private set; }

    /// <summary>Starts a stand-in.</summary>
    /// <returns>The listening stand-in.</returns>
    public static async Task<GitHubStandIn> StartAsync() {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        WebApplication server = builder.Build();
        GitHubStandIn standIn = new(server, TestRunDirectory.DatabasePath("github-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(standIn.Root);

        server.MapGet("/repos/{owner}/{name}/installation", standIn.Installation);
        server.MapPost("/app/installations/7/access_tokens", standIn.CreateTokenAsync);
        server.MapDelete("/installation/token", standIn.Revoke);
        server.Map("/{owner}/{repository}/{**path}", standIn.GitAsync);
        await server.StartAsync();

        string address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        standIn.Addresses = new(address, address);
        return standIn;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() {
        await server.DisposeAsync();
        key.Dispose();
    }

    static string Bearer(HttpRequest request) => request.Headers.Authorization.ToString().Replace("Bearer ", "");

    bool IsApp(HttpRequest request) {
        if (request.Headers.UserAgent.Count == 0)
            return false;

        try {
            new JwtSecurityTokenHandler().ValidateToken(Bearer(request), new TokenValidationParameters {
                ValidIssuer = AppId,
                ValidateAudience = false,
                ClockSkew = TimeSpan.Zero,
                IssuerSigningKey = new RsaSecurityKey(key) { KeyId = "app" }
            }, out SecurityToken validated);
            JwtSecurityToken token = (JwtSecurityToken)validated;
            return token.ValidTo - token.IssuedAt <= TimeSpan.FromMinutes(10);
        } catch (SecurityTokenException) {
            return false;
        }
    }

    IResult Installation(HttpRequest request, string owner, string name) {
        if (!IsApp(request))
            return Results.StatusCode(401);
        string workflows = Workflows == null ? "" : $",\"workflows\":\"{Workflows}\"";
        return $"{owner}/{name}" == Repository
            ? Results.Text($"{{\"id\":7,\"permissions\":{{\"contents\":\"write\"{workflows}}}}}", "application/json")
            : Results.NotFound();
    }

    async Task<IResult> CreateTokenAsync(HttpRequest request) {
        if (!IsApp(request))
            return Results.StatusCode(401);

        using StreamReader reader = new(request.Body);
        string grant = await reader.ReadToEndAsync();
        Grants.Enqueue(grant);
        if (Workflows != "write" && grant.Contains("\"workflows\""))
            return Results.StatusCode(422);

        string token = "ghs_" + Guid.NewGuid().ToString("N");
        Live[token] = Repository;
        Issued.Enqueue(token);
        return Results.Text(Json.WriteString(new Dictionary<string, object> { ["token"] = token }), "application/json", statusCode: 201);
    }

    IResult Revoke(HttpRequest request) {
        if (RefusesRevocation)
            return Results.StatusCode(500);
        return request.Headers.UserAgent.Count > 0 && Live.TryRemove(Bearer(request), out _) ? Results.NoContent() : Results.StatusCode(401);
    }

    bool MayRead(HttpRequest request, string repository) {
        string header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Basic ", StringComparison.Ordinal))
            return false;

        string[] login = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..])).Split(':');
        return login[0] == "x-access-token" && Live.TryGetValue(login[1], out string? granted) && granted + ".git" == repository;
    }

    async Task GitAsync(HttpContext context, string owner, string repository, string path) {
        if (!MayRead(context.Request, $"{owner}/{repository}")) {
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"git\"";
            context.Response.StatusCode = 401;
            return;
        }

        if (context.Request.Query["service"] == "git-receive-pack")
            BeforePush?.Invoke();

        using MemoryStream body = new();
        await context.Request.Body.CopyToAsync(body);
        ProcessStartInfo start = new("git", "http-backend") {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment["GIT_PROJECT_ROOT"] = Root;
        start.Environment["GIT_HTTP_EXPORT_ALL"] = "1";
        start.Environment["PATH_INFO"] = $"/{owner}/{repository}/{path}";
        start.Environment["QUERY_STRING"] = context.Request.QueryString.Value?.TrimStart('?') ?? "";
        start.Environment["REQUEST_METHOD"] = context.Request.Method;
        start.Environment["REMOTE_USER"] = "x-access-token";
        start.Environment["CONTENT_TYPE"] = context.Request.ContentType ?? "";
        start.Environment["CONTENT_LENGTH"] = body.Length.ToString();
        start.Environment["HTTP_CONTENT_ENCODING"] = context.Request.Headers.ContentEncoding.ToString();
        start.Environment["GIT_PROTOCOL"] = context.Request.Headers["Git-Protocol"].ToString();

        using Process backend = Process.Start(start)!;
        using MemoryStream answer = new();
        Task read = backend.StandardOutput.BaseStream.CopyToAsync(answer);
        Task<string> error = backend.StandardError.ReadToEndAsync();
        await backend.StandardInput.BaseStream.WriteAsync(body.ToArray());
        backend.StandardInput.Close();
        await Task.WhenAll(read, error, backend.WaitForExitAsync());

        if (path == "git-receive-pack") {
            AfterPush?.Invoke();
            if (++Pushes <= LostPushAnswers) {
                context.Abort();
                return;
            }
        }

        byte[] output = answer.ToArray();
        int end = output.AsSpan().IndexOf("\r\n\r\n"u8);
        foreach (string line in Encoding.ASCII.GetString(output, 0, end).Split("\r\n")) {
            string[] header = line.Split(": ", 2);
            if (header[0] == "Status")
                context.Response.StatusCode = int.Parse(header[1].Split(' ')[0]);
            else
                context.Response.Headers[header[0]] = header[1];
        }

        await context.Response.Body.WriteAsync(output.AsMemory(end + 4));
    }
}
