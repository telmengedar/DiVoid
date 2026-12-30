# =============================================================================
# DiVoid Backend — multi-stage Dockerfile
# =============================================================================
#
# BUILD COMMAND
# -------------
#   docker build -t divoid:local .
#
# Qualified Unit tests run in stage 2; failure or an empty selection fails the build.
#
# RUNTIME
# -------
# The service listens on port 80 (HTTP/1+2).  HTTP/3 (QUIC) is configured in
# Backend/Hosting/ServiceHost.cs but is a host/reverse-proxy concern at deploy time.
#
# Database defaults to SQLite at /data/DiVoid.db3 — mount a volume there.
# Override Database__Type at runtime for PostgreSQL:
#   -e Database__Type=PostgreSQL
#   -e Database__Host=<host>
#   -e Database__Port=5432
#   -e Database__Instance=<db>
#   -e Database__User=<user>
#   -e Database__Password=<password>
# =============================================================================

# -----------------------------------------------------------------------------
# Stage 1: build — restore and compile the entire solution
# -----------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build

WORKDIR /src

# Copy solution and project files first so the restore layer is cached
# independently of source changes.
COPY DiVoid.sln ./
COPY Backend/Backend.csproj Backend/
COPY Backend.Embeddings.Local/Backend.Embeddings.Local.csproj Backend.Embeddings.Local/
COPY Backend.Embeddings.PostgresFunction/Backend.Embeddings.PostgresFunction.csproj Backend.Embeddings.PostgresFunction/
COPY Backend.Teams/Backend.Teams.csproj Backend.Teams/
COPY Backend.Slack/Backend.Slack.csproj Backend.Slack/
COPY Backend.GoogleCloudAlerts/Backend.GoogleCloudAlerts.csproj Backend.GoogleCloudAlerts/
COPY Backend.ScriptRequests/Backend.ScriptRequests.csproj Backend.ScriptRequests/
COPY Backend.Host/Backend.Host.csproj Backend.Host/
COPY Backend.tests/Backend.tests.csproj Backend.tests/
COPY Backend.Teams.tests/Backend.Teams.tests.csproj Backend.Teams.tests/
COPY Backend.Embeddings.PostgresFunction.tests/Backend.Embeddings.PostgresFunction.tests.csproj Backend.Embeddings.PostgresFunction.tests/
COPY Backend.Embeddings.Local.tests/Backend.Embeddings.Local.tests.csproj Backend.Embeddings.Local.tests/
COPY Backend.Slack.tests/Backend.Slack.tests.csproj Backend.Slack.tests/
COPY Backend.GoogleCloudAlerts.tests/Backend.GoogleCloudAlerts.tests.csproj Backend.GoogleCloudAlerts.tests/
COPY Backend.ScriptRequests.tests/Backend.ScriptRequests.tests.csproj Backend.ScriptRequests.tests/

# Restore all dependencies from nuget.org (default SDK config)
RUN dotnet restore DiVoid.sln

# Copy full source after restore to maximise layer cache hits
COPY Backend/ Backend/
COPY Backend.Embeddings.Local/ Backend.Embeddings.Local/
COPY Backend.Embeddings.PostgresFunction/ Backend.Embeddings.PostgresFunction/
COPY Backend.Teams/ Backend.Teams/
COPY Backend.Slack/ Backend.Slack/
COPY Backend.GoogleCloudAlerts/ Backend.GoogleCloudAlerts/
COPY Backend.ScriptRequests/ Backend.ScriptRequests/
COPY Backend.Host/ Backend.Host/
COPY Backend.tests/ Backend.tests/
COPY Backend.Teams.tests/ Backend.Teams.tests/
COPY Backend.Embeddings.PostgresFunction.tests/ Backend.Embeddings.PostgresFunction.tests/
COPY Backend.Embeddings.Local.tests/ Backend.Embeddings.Local.tests/
COPY Backend.Slack.tests/ Backend.Slack.tests/
COPY Backend.GoogleCloudAlerts.tests/ Backend.GoogleCloudAlerts.tests/
COPY Backend.ScriptRequests.tests/ Backend.ScriptRequests.tests/
COPY guides/ guides/

# Compile Release
RUN dotnet build DiVoid.sln -c Release --no-restore

# -----------------------------------------------------------------------------
# Stage 2: test — runs against the Release build; any test failure aborts the
#           image build before the final publish step is reached.
#           Runtime inherits from this stage so Docker cannot skip it.
# -----------------------------------------------------------------------------
FROM build AS test

RUN dotnet test Backend.tests/Backend.tests.csproj \
        -c Release \
        --no-build \
        --filter TestCategory=Unit \
        --logger "console;verbosity=normal" \
        --blame-hang \
        --blame-hang-timeout 2min \
        -- RunConfiguration.TreatNoTestsAsError=true

RUN dotnet test Backend.Teams.tests/Backend.Teams.tests.csproj \
        -c Release \
        --no-build \
        --filter TestCategory=Unit \
        --logger "console;verbosity=normal" \
        --blame-hang \
        --blame-hang-timeout 2min \
        -- RunConfiguration.TreatNoTestsAsError=true

RUN dotnet test Backend.Slack.tests/Backend.Slack.tests.csproj \
        -c Release \
        --no-build \
        --filter TestCategory=Unit \
        --logger "console;verbosity=normal" \
        --blame-hang \
        --blame-hang-timeout 2min \
        -- RunConfiguration.TreatNoTestsAsError=true

RUN dotnet test Backend.GoogleCloudAlerts.tests/Backend.GoogleCloudAlerts.tests.csproj \
        -c Release \
        --no-build \
        --filter TestCategory=Unit \
        --logger "console;verbosity=normal" \
        --blame-hang \
        --blame-hang-timeout 2min \
        -- RunConfiguration.TreatNoTestsAsError=true

RUN dotnet test Backend.ScriptRequests.tests/Backend.ScriptRequests.tests.csproj \
        -c Release \
        --no-build \
        --filter TestCategory=Unit \
        --logger "console;verbosity=normal" \
        --blame-hang \
        --blame-hang-timeout 2min \
        -- RunConfiguration.TreatNoTestsAsError=true

RUN dotnet test Backend.Embeddings.PostgresFunction.tests/Backend.Embeddings.PostgresFunction.tests.csproj \
        -c Release \
        --no-build \
        --filter TestCategory=Unit \
        --logger "console;verbosity=normal" \
        --blame-hang \
        --blame-hang-timeout 2min \
        -- RunConfiguration.TreatNoTestsAsError=true

RUN dotnet test Backend.Embeddings.Local.tests/Backend.Embeddings.Local.tests.csproj \
        -c Release \
        --no-build \
        --filter TestCategory=Unit \
        --logger "console;verbosity=normal" \
        --blame-hang \
        --blame-hang-timeout 2min \
        -- RunConfiguration.TreatNoTestsAsError=true

# Publish here so the runtime stage can COPY from a stage it depends on
RUN dotnet publish Backend.Host/Backend.Host.csproj -c Release --no-build -o /app/publish

# -----------------------------------------------------------------------------
# Stage 3: runtime — lean aspnet image; no SDK, no test dependencies
# -----------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime

WORKDIR /app

# Copy published output from the test stage (which inherited from build).
# Because runtime depends on test, Docker must execute the test stage —
# tests are never skipped.
COPY --from=test /app/publish .

# Released scripts which work in a repository need git
RUN apt-get update \
    && apt-get install -y --no-install-recommends git \
    && rm -rf /var/lib/apt/lists/*

# Released scripts run as this user
RUN useradd --no-create-home --uid 47339 divoid-script

# The service binds to port 80 (see Backend/Hosting/ServiceHost.cs Kestrel config)
EXPOSE 80

# Default to SQLite with a volume-mounted data directory.
# Override Database__Type at runtime for PostgreSQL.
ENV ASPNETCORE_ENVIRONMENT=Production
ENV Database__Type=Sqlite
ENV Database__Source=/data/DiVoid.db3
ENV Embedding__ModelPath=/data/models/embeddinggemma-2

# Create the data directory; in production mount a volume at /data
RUN mkdir -p /data

ENTRYPOINT ["dotnet", "Backend.Host.dll"]
