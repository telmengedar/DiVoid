using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Auth;
using Backend.Errors.Exceptions;
using Backend.Extensions;
using Backend.Models.Messages;
using Backend.Models.ScriptRequests;
using Backend.Models.Users;
using Backend.Services.Messages;
using Backend.Services.Settings;
using Backend.Services.Transactions;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Expressions;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.ScriptRequests;

/// <inheritdoc />
public sealed class ScriptRequestService(IEntityManager database, ScriptCatalog catalog, ScriptRequestOptions options, IMessageService messages,
    UnitOfWorkRunner units, TimeProvider clock, ISettingStore settings, ScriptRepositoriesSetting repositoriesSetting,
    ILogger<ScriptRequestService> logger, IScriptRunHost runs, IGitHubApp gitHub, ScriptAccessList accesses,
    QueryLimits queryLimits, IScriptCallRunner calls, ScriptCheckQuota quota) : IScriptRequestService {
    const int MaximumWaiting = 10;
    const int MaximumWaitingPerRequester = 5;
    const int MaximumSubjectLength = 200;
    const int MaximumFreeReasonLength = 1000;
    const string CallsKind = "http";
    const string QueryKind = "postgres";
    const string ScriptKind = "script";
    const string ChangeRights = "change";
    const string FreeParameter = "free change";
    static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    static readonly TimeSpan MaximumRunTime = TimeSpan.FromMinutes(10);
    static readonly TimeSpan RunGrace = TimeSpan.FromMinutes(1);

    DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <inheritdoc />
    public async Task<ScriptRequestDetails> CreateAsync(long requesterId, ScriptRequestParameters request) {
        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ArgumentException("A reason is required");
        if (request.Subject?.Length > MaximumSubjectLength)
            throw new ArgumentException($"Subject must not exceed {MaximumSubjectLength} characters");

        bool free = request.Access != null || request.Steps != null || request.Query != null || request.Table != null ||
                    request.Rows != null;
        if (free && (request.Script != null || request.Parameters != null || request.Files != null))
            throw new ArgumentException("A request names a known script or an access with steps or a query, not both");

        DateTime now = Now;
        ScriptRequest row = free ? Free(request) : await KnownAsync(request);
        row.Reason = request.Reason;
        row.RequesterId = requesterId;
        row.Subject = request.Subject;
        row.CreatedAt = now;
        row.ExpiresAt = now + Lifetime;
        row.State = ScriptRequestState.Waiting;

        if (request.Steps != null)
            await RequireFittingStepsAsync(requesterId, request.Access, Json.Read<ScriptStep[]>(row.Text));

        row.Id = await units.RunAsync(async work => {
            long waiting = await database.Load<ScriptRequest>(DB.Count())
                                         .Where(r => r.State == ScriptRequestState.Waiting && r.ExpiresAt > now)
                                         .ExecuteScalarAsync<long>(work.Transaction);
            if (waiting >= MaximumWaiting)
                throw new MessageReplyException(HttpStatusCode.Conflict, "script_requests_waiting",
                    $"{MaximumWaiting} script requests already wait for a decision.");

            long own = await database.Load<ScriptRequest>(DB.Count())
                                     .Where(r => r.State == ScriptRequestState.Waiting && r.ExpiresAt > now && r.RequesterId == requesterId)
                                     .ExecuteScalarAsync<long>(work.Transaction);
            if (own >= MaximumWaitingPerRequester)
                throw new MessageReplyException(HttpStatusCode.Conflict, "script_requests_waiting_requester",
                    $"{MaximumWaitingPerRequester} of your script requests already wait for a decision.");

            return await database.Insert<ScriptRequest>()
                                 .Columns(r => r.Script, r => r.Text, r => r.Declaration, r => r.Parameters, r => r.Files, r => r.Link,
                                     r => r.Reason, r => r.RequesterId, r => r.Subject, r => r.CreatedAt, r => r.ExpiresAt, r => r.State)
                                 .Values(row.Script, row.Text, row.Declaration, row.Parameters, row.Files, row.Link, row.Reason,
                                     row.RequesterId, row.Subject, row.CreatedAt, row.ExpiresAt, row.State)
                                 .ReturnID()
                                 .ExecuteAsync(work.Transaction);
        }, true);

        return await DetailsAsync(row);
    }

    /// <inheritdoc />
    public async Task<ScriptRequestDetails> GetAsync(ClaimsPrincipal caller, long id) =>
        await ShownAsync(caller, await database.Load<ScriptRequest>().Where(r => r.Id == id).ExecuteEntityAsync()
                                 ?? throw new NotFoundException<ScriptRequest>(id));

    /// <inheritdoc />
    public AsyncPageResponseWriter<ScriptRequestDetails> List(ClaimsPrincipal caller, ScriptRequestFilter filter) {
        filter ??= new();
        DateTime now = Now;

        PredicateExpression<ScriptRequest> predicate = null;
        foreach (ScriptRequestState state in filter.State ?? []) {
            ScriptRequestState wanted = state;
            if (wanted == ScriptRequestState.Waiting)
                predicate |= r => r.State == ScriptRequestState.Waiting && r.ExpiresAt > now;
            else if (wanted == ScriptRequestState.Expired)
                predicate |= r => r.State == ScriptRequestState.Expired || r.State == ScriptRequestState.Waiting && r.ExpiresAt <= now;
            else
                predicate |= r => r.State == wanted;
        }

        LoadOperation<ScriptRequest> operation = database.Load<ScriptRequest>();
        operation.ApplyFilter(filter, new ScriptRequestMapper());
        if (string.IsNullOrEmpty(filter.Sort))
            operation.OrderBy(new OrderByCriteria(DB.Property<ScriptRequest>(r => r.Id), false));

        return new(ReadAsync(caller, operation.Where(predicate?.Content)),
            () => database.Load<ScriptRequest>(DB.Count()).Where(predicate?.Content).ExecuteScalarAsync<long>(), filter.Continue);
    }

    /// <inheritdoc />
    public async Task<ScriptRequestDetails> RefuseAsync(ClaimsPrincipal caller, long id, string reason) {
        long deciderId = await RequireReleaserAsync(caller);
        return await units.RunAsync(async work => {
            DateTime now = Now;
            long changed = await database.Update<ScriptRequest>()
                                         .Set(r => r.State == ScriptRequestState.Refused, r => r.Refusal == reason,
                                             r => r.DecidedBy == deciderId, r => r.DecidedAt == now)
                                         .Where(r => r.Id == id && r.State == ScriptRequestState.Waiting && r.ExpiresAt > now)
                                         .ExecuteAsync(work.Transaction);
            ScriptRequest row = await database.Load<ScriptRequest>().Where(r => r.Id == id).ExecuteEntityAsync(work.Transaction)
                                ?? throw new NotFoundException<ScriptRequest>(id);
            if (changed == 0)
                throw NotWaiting();

            await TellAsync(row, deciderId, work);
            return await DetailsAsync(row);
        }, false);
    }

    /// <inheritdoc />
    public async Task<ScriptRequestDetails> ApproveAsync(ClaimsPrincipal caller, long id, string checksum) {
        long deciderId = await RequireReleaserAsync(caller);
        ScriptRequest row = await database.Load<ScriptRequest>().Where(r => r.Id == id).ExecuteEntityAsync()
                            ?? throw new NotFoundException<ScriptRequest>(id);
        ScriptDeclaration declaration = Json.Read<ScriptDeclaration>(row.Declaration);
        if (declaration.Kind == null && !await catalog.OffersAsync(row.Script, row.Text, row.Declaration))
            throw Waits(row)
                ? new MessageReplyException(HttpStatusCode.Conflict, "script_request_script_changed",
                    "The script has changed since the request. It has to be asked for again.")
                : NotWaiting();

        if (declaration.Kind == null && row.Files != null)
            RequireChecksum(row, checksum);

        ScriptRun run = declaration.Kind == null ? KnownRun(row, declaration) : FreeRun(row, declaration, checksum);

        if (!runs.TryReserve())
            throw Waits(row)
                ? new MessageReplyException(HttpStatusCode.Conflict, "script_runner_busy", "No script can be started now.")
                : NotWaiting();

        bool started = false;
        try {
            DateTime now = Now;
            long changed = await database.Update<ScriptRequest>()
                                         .Set(r => r.State == ScriptRequestState.Running, r => r.DecidedBy == deciderId, r => r.DecidedAt == now)
                                         .Where(r => r.Id == id && r.State == ScriptRequestState.Waiting && r.ExpiresAt > now)
                                         .ExecuteAsync();
            if (changed == 0)
                throw NotWaiting();

            runs.Start(id, run);
            started = true;
            row.State = ScriptRequestState.Running;
            row.DecidedBy = deciderId;
            row.DecidedAt = now;
            return await DetailsAsync(row);
        } finally {
            if (!started)
                runs.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ScriptRequestDetails> EmptyOutputAsync(ClaimsPrincipal caller, long id) {
        long releaserId = await RequireReleaserAsync(caller);
        long changed = await database.Update<ScriptRequest>()
                                     .Set(r => r.Output == null)
                                     .Where(r => r.Id == id && r.State != ScriptRequestState.Running)
                                     .ExecuteAsync();
        ScriptRequest row = await database.Load<ScriptRequest>().Where(r => r.Id == id).ExecuteEntityAsync()
                            ?? throw new NotFoundException<ScriptRequest>(id);
        if (changed == 0)
            throw new MessageReplyException(HttpStatusCode.Conflict, "script_request_running",
                "The result of a running request can not be emptied.");

        logger.LogInformation("event=script-request.output.emptied id={Id} releaser={ReleaserId}", id, releaserId);
        return await DetailsAsync(row);
    }

    /// <inheritdoc />
    public async Task<bool> NoteAsync(long id, string progress) =>
        await database.Update<ScriptRequest>()
                      .Set(r => r.Output == progress)
                      .Where(r => r.Id == id && r.State == ScriptRequestState.Running)
                      .ExecuteAsync() > 0;

    /// <inheritdoc />
    public Task FinishAsync(long id, ScriptOutcome outcome) {
        ScriptRequestState state = outcome.Interrupted ? ScriptRequestState.Unknown
            : outcome.Accepted || outcome.ExitCode == 0 ? ScriptRequestState.Succeeded : ScriptRequestState.Failed;
        return EndRunAsync(id, state, outcome.ExitCode, outcome.Output, default);
    }

    /// <inheritdoc />
    public async Task ExpireAsync(CancellationToken ct) {
        DateTime now = Now;
        List<long> due = [];
        await foreach (ScriptRequest row in database.Load<ScriptRequest>()
                                                    .Where(r => r.State == ScriptRequestState.Waiting && r.ExpiresAt <= now)
                                                    .ExecuteEntitiesAsync())
            due.Add(row.Id);

        foreach (long id in due)
            await units.RunAsync(async work => {
                long changed = await database.Update<ScriptRequest>()
                                             .Set(r => r.State == ScriptRequestState.Expired)
                                             .Where(r => r.Id == id && r.State == ScriptRequestState.Waiting)
                                             .ExecuteAsync(work.Transaction);
                if (changed > 0) {
                    ScriptRequest row = await database.Load<ScriptRequest>().Where(r => r.Id == id).ExecuteEntityAsync(work.Transaction);
                    await TellAsync(row, row.RequesterId, work);
                }

                return changed;
            }, false, ct);

        List<ScriptRequest> lost = [];
        await foreach (ScriptRequest row in database.Load<ScriptRequest>()
                                                    .Where(r => r.State == ScriptRequestState.Running)
                                                    .ExecuteEntitiesAsync())
            if (row.DecidedAt + RunTime(Json.Read<ScriptDeclaration>(row.Declaration)) + RunGrace <= now)
                lost.Add(row);

        foreach (ScriptRequest row in lost)
            await EndRunAsync(row.Id, ScriptRequestState.Unknown, null, row.Output, ct);
    }

    Task EndRunAsync(long id, ScriptRequestState state, int? exitCode, string output, CancellationToken ct) =>
        units.RunAsync(async work => {
            DateTime now = Now;
            long changed = await database.Update<ScriptRequest>()
                                         .Set(r => r.State == state, r => r.ExitCode == exitCode, r => r.Output == output, r => r.FinishedAt == now)
                                         .Where(r => r.Id == id && r.State == ScriptRequestState.Running)
                                         .ExecuteAsync(work.Transaction);
            if (changed > 0) {
                ScriptRequest row = await database.Load<ScriptRequest>().Where(r => r.Id == id).ExecuteEntityAsync(work.Transaction);
                await TellAsync(row, row.DecidedBy!.Value, work);
            }

            return changed;
        }, false, ct);

    async Task<ScriptRequest> KnownAsync(ScriptRequestParameters request) {
        KnownScript script = await catalog.FindAsync(request.Script);
        if (script == null || script.Checks.GithubToken && !gitHub.Configured)
            throw new ArgumentException($"Unknown script '{request.Script}'");
        string[] repositories = await settings.Read(repositoriesSetting) ?? [];
        Dictionary<string, string> parameters = Check(script.Checks, request.Parameters ?? [], repositories);
        bool takesFiles = script.Checks.Parameters.Any(parameter => parameter.WorkflowFiles);
        if (takesFiles)
            ScriptFilesCheck.Require(request.Files);
        else if (request.Files != null)
            throw new ArgumentException($"The script '{request.Script}' takes no files");

        return new() {
            Script = request.Script,
            Text = script.Text,
            Declaration = script.Declaration,
            Parameters = Json.WriteString(parameters),
            Files = takesFiles ? Json.WriteString(request.Files) : null,
            Link = Fill(script.Checks.Link, parameters)
        };
    }

    ScriptRequest Free(ScriptRequestParameters request) {
        if (request.Reason.Length > MaximumFreeReasonLength)
            throw new ArgumentException($"The reason of a free change must not exceed {MaximumFreeReasonLength} characters");
        ScriptText.RequireProse(request.Reason, "The reason");
        ScriptText.RequireProse(request.Subject, "The subject");
        ScriptAccess access = accesses.Find(request.Access)
                              ?? throw new ArgumentException($"Unknown access '{request.Access}'");
        bool query = access.Kind == QueryKind;
        if (query ? request.Steps != null : request.Query != null)
            throw new ArgumentException($"The access '{request.Access}' takes {(query ? "a query, no steps" : "steps, no query")}");

        bool changes = query && access.Rights == ChangeRights;
        if (!changes && (request.Table != null || request.Rows != null))
            throw new ArgumentException($"The access '{request.Access}' takes no table and no number of rows");

        ScriptDeclaration declaration = new() {
            Kind = access.Kind,
            Target = ScriptAccessList.Target(request.Access, access),
            Parameters = [new() { Name = FreeParameter }]
        };
        if (query)
            declaration.TimeLimitSeconds = (int)queryLimits.Run.TotalSeconds;
        if (changes)
            declaration.Change = ScriptChangeCheck.Freeze(request.Query, request.Table, request.Rows);
        else if (query) {
            declaration.MaximumRows = queryLimits.Rows;
            declaration.MaximumBytes = queryLimits.Bytes;
        }

        return new() {
            Script = request.Access,
            Text = changes ? request.Query
                : query ? ScriptQueryCheck.Freeze(request.Query) : Json.WriteString(ScriptStepCheck.Freeze(request.Steps, access)),
            Declaration = Json.WriteString(declaration),
            Parameters = Json.WriteString(new Dictionary<string, string>())
        };
    }

    async Task RequireFittingStepsAsync(long requesterId, string access, ScriptStep[] steps) {
        if (steps.All(step => step.Form == "call" && step.Conditions.Length == 0))
            return;
        if (!quota.TryReserve())
            throw Unchecked("Another check of steps is running, nothing was created. Ask again.");

        Guid check = Guid.NewGuid();
        int[] unfit;
        try {
            if (!quota.TryTake(requesterId))
                throw new MessageReplyException(HttpStatusCode.TooManyRequests, "script_request_checks",
                    $"Your {ScriptCheckQuota.Maximum} checks of steps in 24 hours are used up.");

            unfit = await calls.CheckAsync(check, accesses.Find(access), steps);
        } finally {
            quota.Release();
        }

        logger.LogInformation("event=script-request.steps.checked check={Check} requester={RequesterId} access={Access} result={Result}",
            check, requesterId, access, unfit == null ? "unchecked" : unfit.Length == 0 ? "fits" : "unfit");
        if (unfit == null)
            throw Unchecked("The steps could not be checked, nothing was created. Ask again, or split a long request.");
        if (unfit.Length > 0)
            throw new MessageReplyException(HttpStatusCode.Conflict, "script_request_condition",
                $"Steps whose condition or old value does not fit or could not be read: {string.Join(", ", unfit)}. " +
                "All of them have to fit before the first step is sent; nothing was created.");
    }

    static MessageReplyException Unchecked(string text) => new(HttpStatusCode.ServiceUnavailable, "script_request_unchecked", text);

    static ScriptRun KnownRun(ScriptRequest row, ScriptDeclaration declaration) {
        Dictionary<string, string> parameters = Json.Read<Dictionary<string, string>>(row.Parameters);
        string repository = declaration.GithubToken ? parameters[declaration.Parameters.First(parameter => parameter.Repository).Name] : null;
        string[] arguments = declaration.Parameters.Where(parameter => !parameter.WorkflowFiles)
                                        .Select(parameter => parameters[parameter.Name]).ToArray();
        return new(row.Text, arguments, RunTime(declaration), repository, Workflows: declaration.GithubWorkflows, Files: Files(row));
    }

    static ScriptFile[] Files(ScriptRequest row) => row.Files == null ? null : Json.Read<ScriptFile[]>(row.Files);

    ScriptRun FreeRun(ScriptRequest row, ScriptDeclaration declaration, string checksum) {
        if (declaration.Kind is not (CallsKind or QueryKind))
            throw new MessageReplyException(HttpStatusCode.Conflict, "script_request_unknown_kind",
                "This version can not run a request of this kind.");
        RequireChecksum(row, checksum);

        ScriptAccess access = accesses.Find(row.Script);
        if (access == null || access.Kind != declaration.Kind || Json.WriteString(ScriptAccessList.Target(row.Script, access)) != Json.WriteString(declaration.Target))
            throw new MessageReplyException(HttpStatusCode.Conflict, "script_request_target_changed",
                "The access is no longer configured as the request shows it.");

        return declaration.Kind == QueryKind
            ? new(row.Text, [], RunTime(declaration), Query: new(access, row.Text, declaration.Change))
            : new(row.Text, [], RunTime(declaration), Calls: new(access, Json.Read<ScriptStep[]>(row.Text)));
    }

    static string Checksum(ScriptRequest row) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Json.WriteString(new object[] {
        row.Script, row.Text, row.Declaration, row.Parameters, row.Files, row.Link, row.Reason, row.RequesterId, row.Subject
    }))));

    static void RequireChecksum(ScriptRequest row, string checksum) {
        if (checksum != Checksum(row))
            throw new MessageReplyException(HttpStatusCode.Conflict, "script_request_checksum",
                "The Yes does not carry the checksum of this request.");
    }

    bool Waits(ScriptRequest row) => row.State == ScriptRequestState.Waiting && row.ExpiresAt > Now;

    static MessageReplyException NotWaiting() =>
        new(HttpStatusCode.Conflict, "script_request_not_waiting", "The script request no longer waits for a decision.");

    static string PagePath(long id) => $"/script-requests/{id}";

    static TimeSpan RunTime(ScriptDeclaration declaration) =>
        declaration.TimeLimitSeconds > 0 && declaration.TimeLimitSeconds < MaximumRunTime.TotalSeconds
            ? TimeSpan.FromSeconds(declaration.TimeLimitSeconds)
            : MaximumRunTime;

    async Task<long> RequireReleaserAsync(ClaimsPrincipal caller) {
        if (!SignedInByBrowser(caller))
            throw new AuthorizationFailedException("Only a browser login decides script requests or empties results");

        long userId = caller.GetDivoidUserId();
        if (!options.Releasers.Contains(userId))
            throw new AuthorizationFailedException("The user is not on the release list");

        long enabled = await database.Load<User>(DB.Count()).Where(u => u.Id == userId && u.Enabled).ExecuteScalarAsync<long>();
        if (enabled == 0)
            throw new AuthorizationFailedException("The user is disabled");

        return userId;
    }

    static bool SignedInByBrowser(ClaimsPrincipal caller) =>
        caller.Identities.Any(identity => identity.AuthenticationType == DiVoidBearer.ValidatedJwtIdentityType);

    bool ReadsContent(ClaimsPrincipal caller, ScriptRequest row) {
        long userId = caller.GetDivoidUserId();
        return userId == row.RequesterId || SignedInByBrowser(caller) && options.Releasers.Contains(userId);
    }

    async Task TellAsync(ScriptRequest row, long authorId, UnitOfWork work) {
        string state = row.State.ToString().ToLowerInvariant();
        bool released = row.State is not (ScriptRequestState.Refused or ScriptRequestState.Expired);
        string body = $"Script request {row.Id} {(released ? "was released" : "was not run")}.\nState: {state}";
        if (row.State == ScriptRequestState.Unknown)
            body += "\nLook at the target before asking again.";
        body += $"\nPage: {PagePath(row.Id)}";

        try {
            await messages.Insert(authorId, new MessageDetails {
                RecipientId = row.RequesterId,
                Subject = $"{row.Subject} script request {row.Id}: {state}".TrimStart(),
                Body = body
            }, work);
        } catch (NotFoundException<User> exception) {
            logger.LogWarning(exception, "event=script-request.untold id={Id} requester={RequesterId}", row.Id, row.RequesterId);
        }
    }

    static Dictionary<string, string> Check(ScriptDeclaration declaration, Dictionary<string, string> supplied, string[] repositories) {
        ScriptParameterDeclaration[] values = declaration.Parameters.Where(p => !p.WorkflowFiles).ToArray();
        string unknown = supplied.Keys.FirstOrDefault(key => values.All(p => p.Name != key));
        if (unknown != null)
            throw new ArgumentException($"Unknown parameter '{unknown}'");

        foreach (ScriptParameterDeclaration parameter in values) {
            if (!supplied.TryGetValue(parameter.Name, out string value) || value == null)
                throw new ArgumentException($"Parameter '{parameter.Name}' is missing");

            bool allowed = parameter.Repository
                ? repositories.Contains(value)
                : Regex.IsMatch(value, $@"^(?:{parameter.Pattern})\z", RegexOptions.None, TimeSpan.FromSeconds(1));
            if (!allowed)
                throw new ArgumentException($"Value of parameter '{parameter.Name}' is not allowed");
        }

        return supplied;
    }

    static string Fill(string link, Dictionary<string, string> parameters) =>
        link == null
            ? null
            : parameters.Aggregate(link, (filled, parameter) => filled.Replace($"{{{parameter.Key}}}",
                string.Join('/', parameter.Value.Split('/').Select(Uri.EscapeDataString))));

    async IAsyncEnumerable<ScriptRequestDetails> ReadAsync(ClaimsPrincipal caller, LoadOperation<ScriptRequest> operation) {
        await foreach (ScriptRequest row in operation.ExecuteEntitiesAsync())
            yield return await ShownAsync(caller, row, false);
    }

    async Task<ScriptRequestDetails> ShownAsync(ClaimsPrincipal caller, ScriptRequest row, bool differences = true) =>
        ReadsContent(caller, row) ? await DetailsAsync(row, differences) : Summary(row);

    ScriptRequestDetails Summary(ScriptRequest row) => new() {
        Id = row.Id,
        Kind = Json.Read<ScriptDeclaration>(row.Declaration).Kind ?? ScriptKind,
        State = row.State == ScriptRequestState.Waiting && row.ExpiresAt <= Now ? ScriptRequestState.Expired : row.State,
        CreatedAt = row.CreatedAt,
        ExpiresAt = row.ExpiresAt,
        DecidedAt = row.DecidedAt,
        FinishedAt = row.FinishedAt,
        Path = PagePath(row.Id)
    };

    async Task<ScriptRequestDetails> DetailsAsync(ScriptRequest row, bool differences = true) {
        ScriptRequestDetails details = Summary(row);
        details.Script = row.Script;
        details.Text = row.Text;
        details.Declaration = row.Declaration;
        details.Shipped = await catalog.OffersAsync(row.Script, row.Text, row.Declaration);
        details.Checksum = details.Kind == ScriptKind && row.Files == null ? null : Checksum(row);
        details.Parameters = Json.Read<Dictionary<string, string>>(row.Parameters);
        details.Files = differences ? Files(row)?.Select(ScriptDifference.Of).ToArray() : null;
        details.Link = row.Link;
        details.Reason = row.Reason;
        details.RequesterId = row.RequesterId;
        details.Subject = row.Subject;
        details.DecidedBy = row.DecidedBy;
        details.Refusal = row.Refusal;
        details.ExitCode = row.ExitCode;
        details.Output = row.Output;
        return details;
    }
}
