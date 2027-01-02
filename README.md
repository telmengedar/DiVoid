# DiVoid

DiVoid is a shared memory graph for humans and agents: typed nodes with content, connected by links, with keyword and semantic search over everything in it except nodes flagged with `skipEmbedding`.

This repository holds the REST API (`Backend/`), the MCP server (`divoid-mcp/`) and the web frontend (`frontend/`).

## Run with Docker Compose

Requires Docker with Compose 2.24 or later.

1. `docker compose up -d --build`
2. `docker compose exec divoid sh -c "cat /run/secrets/admin-key"` shows the admin API key.
3. Open `http://localhost:8080`, press Login and enter that key. MCP servers and agents use `http://localhost:8080/api` with the key as Bearer token.

This starts PostgreSQL with pgvector, the API and the web UI. The key pepper, the database password and the admin key are generated on the first start and kept in the `secrets` volume. The first start takes a while: the backend image runs qualified unit tests while it builds, and the embedding model (about 350 MB) is downloaded before the API answers.

The first start also copies the starter guides from `guides/` into the graph. `http://localhost:8080/api/onboarding` then serves the getting-started guide without a login. An agent gets the markdown; a browser is sent to the start page, which shows it rendered. Point a new agent at that address and give it a one-time enrollment token. This makes one for a new agent called `<name>`. It works once, for 24 hours, and is the `token` field of the last line:

```sh
docker compose exec divoid dotnet Backend.Host.dll enroll --name <name>
```

With `--user-id <id>` instead of `--name`, the token gets an existing user a new key.

Settings go in a `.env` file next to `compose.yaml`; `.env.example` lists them. Any DiVoid setting below can be set there, and a value in `.env` overrides the generated one. Changing a `VITE_*` value needs `docker compose up -d --build`.

`docker compose down` keeps all data. `docker compose down -v` deletes it, including the admin key. Back up the `secrets` volume together with the `db-data` volume: a database without its secrets cannot be used, and the stack then refuses to start.

### Starter guides

The `guides` service imports the guides on every `docker compose up`. A guide which the instance changed or deleted stays as it is; the others are brought to the shipped version. A failed import does not keep the service from starting: `docker compose logs guides` shows why, and `docker compose run --rm guides` repeats it.

Without Compose, run the command once per release, from the directory of the published service and with the same settings as the service:

```sh
dotnet Backend.Host.dll import-guides guides
```

The argument is any directory holding a `manifest.json` in the form of `guides/manifest.json`. The guide marked `onboarding` becomes the onboarding page if none is chosen yet.

## Moving a part of an instance into a new one

Two commands of the service binary, run on the host against the database of the new instance, bring nodes, contents and links of a released package in with their own numbers and dates. The API cannot do that. Run them from the directory of the published service, with the same settings as the service.

Order on a new instance: create the users, prepare the database, then everything else.

```sh
dotnet Backend.Host.dll prepare-import --first-new-id 1000000 --default-owner 1 --owner 7:2
dotnet Backend.Host.dll import-package <folder> --release <sha-256 of release.json> --check
dotnet Backend.Host.dll import-package <folder> --release <sha-256 of release.json>
```

### `prepare-import`

Marks a database which holds no node and no link as an import target. It refuses any other database before the schema is touched.

- `--first-new-id` is the number of the first node created in this instance. Imported nodes are below it.
- `--default-owner` is the user who owns imported nodes whose owner has no mapping.
- `--owner <old id>:<new id>`, any number of times, maps an owner of the source to a user of this instance.

It can be repeated as long as the database has no nodes; the last call wins.

### `import-package`

Runs only on a prepared database. It checks the whole package first and refuses all of it on the first failed rule, then writes nodes and links, and reads every written node and link back. It can be repeated: what was changed in this instance is never overwritten, and nothing is deleted. With `--check` it writes no node, link or memory and prints the report the real run would print.

Links to a node of another part are created once both ends are in the instance. Where two parts list a link with different values, the newest release decides in whatever order they are imported; an older release names such a link in `olderLinks` and changes nothing. After the last part, run the newest release of every part once more.

The report is one JSON object on standard output and holds only ids, numbers and part names. `withoutVector` lists the nodes for `backfill-embeddings --ids` (PostgreSQL only).

| Exit code | Meaning |
|---|---|
| 0 | complete, nothing to look at |
| 1 | failed on the way, may be partly written: run it again |
| 2 | wrong call or refused; no node, link or memory written |
| 3 | complete, but the report names `conflicts`, `deletedHere`, `missingInSource` or `withdrawn` |

### The released package

The package is a folder as `divoid-mcp export` writes it (format version 1), filtered into a new folder, plus `release.json`. It holds exactly `manifest.json`, `nodes.jsonl`, `links.jsonl`, `border.jsonl`, `release.json` and `content/`. The filter recomputes contents, counts and checksums and keeps `created` and `lastUpdate` as they were.

`release.json` is one UTF-8 JSON object with all of these fields:

| Field | Meaning |
|---|---|
| `releaseVersion` | `1` |
| `part` | short name of the part which moves, the same on every later release of it |
| `releasedAt` | UTC time without offset, for example `2030-05-01T08:00:00` |
| `sourceManifestSha256` | SHA-256 of the `manifest.json` of the unfiltered export |
| `manifestSha256` | SHA-256 of the `manifest.json` in this folder |
| `nodesIn` | number of nodes in the unfiltered export |
| `leftOut` | sorted ids of the nodes of the export which were not released |
| `checks` | at least one object of `name`, `expected` and `actual`; every pair has to be equal |

Give the SHA-256 of `release.json` to whoever imports. The mark prevents mistakes such as importing an unfiltered export; it is no signature.

When nothing more is to be moved, delete the row `import.target` of the metadata table. Nothing can be imported afterwards.

## Setup

### API keys that end by themselves

`POST /api/apikeys` (needs `admin`) takes an optional `expiresAt`, the moment the key ends. From then on the key is refused and nothing has to be done to revoke it. Without `expiresAt`, or with `null`, the key is permanent.

Send the time with `Z` or an offset; a time without either is read as UTC. On PostgreSQL, DiVoid opens its sessions in UTC, so the time zone the database is set to has no effect on the times it stores; times written earlier through a session in another zone keep their stored value. A moment which is not in the future is refused with a 400 `badparameter` and no key is created. A one-hour admin key, with an existing admin key in `$KEY` (GNU `date`, Linux or Git Bash):

```sh
curl -sS '<API address>/apikeys' -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' -d "{\"userId\":<user id>,\"permissions\":[\"admin\"],\"expiresAt\":\"$(date -u -d '+1 hour' +%FT%TZ)\"}"
```

`plaintextKey` in the answer is the key and is shown only there; `expiresAt` is its end in UTC. `GET <API address>/users/me` answers your own user id.

An ended key stays in the list with `enabled` still `true`. An ended `admin` key no longer stops its user from being enrolled again or a key of that user from being exchanged, and redeeming an enrollment token removes it with the user's other keys. A disabled `admin` key which has not ended still stops both.

An expiry limits forgetting, not misuse: while it is valid, an `admin` key can change its own expiry or create further keys. A temporary `enroll` key can leave permanent access behind too: an enrollment token it creates stays redeemable for its own 24 hours, and the key redeemed with it does not end.

### Requirements

- .NET 9 SDK to build, or the Docker image from the `Dockerfile`.
- A database. SQLite works for trying DiVoid out and for tests, but has no semantic search. For semantic search use PostgreSQL with pgvector 0.7 or later installed on the server.
- For semantic search with the built-in model: about 1.5 GB of free memory and 350 MB of disk for the model files, and access to `huggingface.co` on the first start (or the offline placement below).

### Tests

The image build runs only tests explicitly categorized `Unit`, before publishing the backend.
A failing test or an empty unit selection fails the build. Run the same selection locally with:

```sh
dotnet test Backend.tests/Backend.tests.csproj -c Release --filter TestCategory=Unit -- RunConfiguration.TreatNoTestsAsError=true
dotnet test Backend.Teams.tests/Backend.Teams.tests.csproj -c Release --filter TestCategory=Unit -- RunConfiguration.TreatNoTestsAsError=true
dotnet test Backend.Slack.tests/Backend.Slack.tests.csproj -c Release --filter TestCategory=Unit -- RunConfiguration.TreatNoTestsAsError=true
dotnet test Backend.GoogleCloudAlerts.tests/Backend.GoogleCloudAlerts.tests.csproj -c Release --filter TestCategory=Unit -- RunConfiguration.TreatNoTestsAsError=true
dotnet test Backend.ScriptRequests.tests/Backend.ScriptRequests.tests.csproj -c Release --filter TestCategory=Unit -- RunConfiguration.TreatNoTestsAsError=true
dotnet test Backend.Embeddings.PostgresFunction.tests/Backend.Embeddings.PostgresFunction.tests.csproj -c Release --filter TestCategory=Unit -- RunConfiguration.TreatNoTestsAsError=true
dotnet test Backend.Embeddings.Local.tests/Backend.Embeddings.Local.tests.csproj -c Release --filter TestCategory=Unit -- RunConfiguration.TreatNoTestsAsError=true
```

Run affected integration tests manually before review, including HTTP/Startup and SQLite coverage;
they are excluded from the image build even when fast. For a named affected fixture:

```sh
dotnet test Backend.tests/Backend.tests.csproj -c Release --filter FullyQualifiedName~NodeGetByIdHttpTests
```

Run the explicit real-clock end-to-end cases separately when affected:

```sh
dotnet test Backend.tests/Backend.tests.csproj -c Release --filter TestCategory=ManualE2E
```

### Database

Configure PostgreSQL with the `Database__*` settings:

```
Database__Type=PostgreSQL
Database__Host=<host>
Database__Port=5432
Database__Instance=<database>
Database__User=<user>
Database__Password=<password>
```

On start DiVoid enables the `vector` extension in the database. If the database role is not allowed to, DiVoid refuses to start and says so; someone who may then runs `CREATE EXTENSION vector;` in that database, and DiVoid is restarted.

### Embeddings

Semantic search needs an embedding for every node. With PostgreSQL, DiVoid computes them itself with [EmbeddingGemma 2](https://huggingface.co/google/embeddinggemma-2) (Apache-2.0), in the same process, and needs no embedding provider and no setting.

Embedding producers are modules. The Docker image ships two of them, `Local` and `PostgresFunction`, and the `Embedding__Producer` setting below selects one. The core holds the search contract and the vector column, and runs on its own without a producer: a `Backend` build without producer modules serves structural queries only. On PostgreSQL without an active producer, a semantic query (`query`, `queries`) is refused with a 400 `badparameter`, a write which would have embedded a node clears the node's stored vector instead, `backfill-embeddings` exits with 1 and names the cause, and the service logs on start that semantic search is off.

A node created with `"skipEmbedding": true` (or patched with `replace /skipEmbedding`) is never embedded, so writing it does not pay the embedding cost and it never appears in semantic search results. It is still found by path queries and by plain filter listings. Patching the flag to `false` embeds the node within that request.

| Setting | Default | Meaning |
|---|---|---|
| `Embedding__Producer` | `Local` | `Local` computes embeddings with the built-in model. `PostgresFunction` calls the `embedding('gemini-embedding-001', ...)` SQL function of Google's ML integration (AlloyDB, Cloud SQL), which is what the GCP deployment uses. |
| `Embedding__ModelPath` | `models/embeddinggemma-2` (`/data/models/embeddinggemma-2` in the Docker image) | Directory holding the model files. |

The model files are not part of this repository or of the image. On the first start DiVoid downloads them into `Embedding__ModelPath` (about 350 MB) from fixed revisions on Hugging Face and verifies their SHA-256. Later starts only verify the files. A file which does not match is never replaced: DiVoid refuses to start and names the file, and deleting the file makes the next start download it again. In the Docker image, mount a volume at `/data` to keep the files across container replacements.

#### Offline placement

On a host without access to Hugging Face, place the three files side by side in `Embedding__ModelPath` under these names, and no download is attempted:

| File | Source | SHA-256 |
|---|---|---|
| `model_quantized.onnx` | https://huggingface.co/onnx-community/embeddinggemma-2-ONNX/resolve/daa72c51243991dfcaf9f9137d2c573d8f7790c0/onnx/model_quantized.onnx | `d06edd601f851c633a2519304cbeb8dc6170d7ceb61b436625c17fb9b6e74953` |
| `model_quantized.onnx_data` | https://huggingface.co/onnx-community/embeddinggemma-2-ONNX/resolve/daa72c51243991dfcaf9f9137d2c573d8f7790c0/onnx/model_quantized.onnx_data | `278a7ff1248c3618e4bd11a607fc54f7bdc7778854230f3956d3f86bd9db4f3b` |
| `tokenizer.json` | https://huggingface.co/google/embeddinggemma-2/resolve/914f7f89142e33e77833254d9c9b90c3cef7303b/tokenizer.json | `4d777ef5bdc1aa36227abdfb77c3e49e7b9c892d16e1b6bda41c393504828be4` |

#### One model per database

A database holds the vectors of exactly one embedding model. DiVoid records the model in the `metadata` table (`embedding.model`) and refuses to start when the configured producer is another one. A database which has vectors but no record was written by the `PostgresFunction` producer, so it is treated as `gemini-embedding-001`. Vectors inserted by hand or restored from a dump of an unknown producer can not be detected.

To switch a database to another producer:

1. Stop every DiVoid instance which uses the database.
2. Run, in this order:
   ```sql
   SELECT value FROM metadata WHERE name = 'embedding.model';
   SELECT count(*) FROM node WHERE embedding IS NOT NULL;
   UPDATE node SET embedding = NULL;
   DELETE FROM metadata WHERE name = 'embedding.model';
   ```
3. Start DiVoid with the new `Embedding__Producer`.
4. Run `dotnet Backend.Host.dll backfill-embeddings` to embed every node again. Until it is done, search only finds nodes which were embedded already.

`backfill-embeddings` has to run through the image's entry (`Backend.Host.dll`), which carries the producer modules. The core's own entry (`Backend.dll`) carries none, so on PostgreSQL the verb fails there; on SQLite it does nothing and exits with 0.

#### After a period without a producer

While no producer is active, every write clears the vector of the node it changes, so a vector never describes text the node no longer has, and the nodes written in that period have no vector at all. When a producer is active again, run `backfill-embeddings` through the image's entry to embed them.

#### Similarity scores

Similarity scores depend on the model. The score bands described in the `divoid_search` tool of `divoid-mcp` were calibrated against `gemini-embedding-001` and do not describe the scores of the built-in model.

### Optional Teams bot webhook

Teams is an optional module (`Backend.Teams`) which the `Backend.Host` distribution, and therefore the Docker image, composes with the core. The module is active only when `Teams__Enabled=true`. A disabled instance registers no Teams service, route or table, and the core project `Backend` runs without the module.

The incoming activity endpoint is `POST /api/teams/messages`. It is disabled by default and supports a Teams-managed bot using its existing Bot ID and client secret through the shared Bot Framework credential authority. Configure the bot's Microsoft Teams channel and public HTTPS messaging endpoint ending in `/api/teams/messages`. No owner directory tenant GUID or Azure-owned app registration is required for this credential profile.

Provide these settings through the deployment's secret provider or environment. Replace the placeholders; keep the client secret out of source control:

```
Teams__Enabled=true
AzureAd__ClientId=<bot-microsoft-app-guid>
AzureAd__ClientCredentials__0__SourceType=ClientSecret
AzureAd__ClientCredentials__0__ClientSecret=<secret-from-secret-provider>
```

Outbound SDK credentials always use `https://login.microsoftonline.com/botframework.com` and the Connector scope `https://api.botframework.com/.default`. `AzureAd__TenantId` may be omitted; if set, it must be `botframework.com`. `common`, `organizations`, directory GUIDs and custom authority overrides are rejected. This authority is independent of the Teams conversation tenant.

Every incoming activity must carry a valid, nonzero tenant GUID, consistent with its conversation metadata. By default any such tenant may send an otherwise valid Microsoft-authenticated activity for this bot. Set `Teams__AllowedTenantIds__0=<activity-tenant-guid>` and subsequent numbered entries to restrict accepted conversation tenants. An empty or absent list imposes no application tenant restriction; malformed or blank entries fail startup.

Create and install a Teams app manifest with `bots[].botId` set to that Bot ID and the desired conversation scopes. Authenticated delivered content and events require the protected graph binding below; an unavailable or unsafe binding returns 503 without an automatic setup reply. Attachment-only messages and lifecycle/events are privately retained with a safe recipient view and acknowledged without an automatic reply. The exact native file-consent invoke has a bounded personal-file handler; unsupported invokes return 501. Observing an event does not grant reply, command or approval authority.

Microsoft Connector bearer JWTs authenticate this endpoint through Microsoft's signing keys, exact bot audience, issuer and lifetime. Activities must also satisfy the independent tenant policy, Teams channel, endorsed signing key and signed HTTPS service URL. A bot ID, app secret, DiVoid API key or outgoing-webhook HMAC does not authenticate an incoming bot activity. An unauthenticated POST returns 401; there is no GET verification challenge or unauthenticated emulator mode. Graph routing requires `Auth__Enabled=true` so ordinary graph write authority is enforced. Requests are limited to 256 KiB and replies to 15 seconds. Unsafe AzureAd/BotFramework configuration overrides fail startup.

To route ordinary Teams text, an authorized operator uses the existing node create/content tools to create one protected graph node:

- Type exactly `teams-bot-binding`, name the configured Bot ID normalized to lowercase GUID D format.
- Actual owner is the authorized operator; access is `None` or `Read`, never public `Write`.
- UTF-8 JSON content (at most 8 KiB) contains `botId`, positive enabled `userId`, receiving-session `tag`, and `proof`. The tag is one token of at most 128 characters without whitespace, brackets or commas.

Bootstrap the proof locally using the approved active bot client secret in memory. First create the protected node and verify its actual ID, owner and access. Compute HMAC-SHA256 using the exact UTF-8 client secret as key and the UTF-8 canonical string `DiVoid/TeamsGraphBinding/v1\n{normalizedBotId}\n{actualNodeId}\n{actualOwnerId}\n` as message, with LF newlines including the final LF and invariant positive decimal IDs. Store `hmac-sha256-v1:` followed by the 64 lowercase hexadecimal digest characters as `proof`. Only the resulting node-bound proof belongs in graph content; never put the client secret there. Reread and verify the complete record before activation. Full authority and bootstrap contract: DiVoid design #33346.

Owner edits to `userId` and `tag` apply on the next authenticated message without restart or a new proof. A new node, owner transfer or bot-secret rotation requires an authorized proof refresh. Forged clones cannot redirect traffic; multiple valid proofs, disabled owners/targets, unsafe access, missing records or excessive candidate/content bounds fail closed. The legacy `Teams__Target__UserId`, `Teams__Target__Tag` and `Teams__BridgeUserId` fields must be absent or empty; nonempty values fail startup. No bridge user or extra API key is required.

External display names, message prefixes and recipient commands cannot choose the destination. Text arrives as internal author `0`, subject `[<tag>] Teams message`, an explicit untrusted-input prefix and server-owned `replyTransport: "teams"`. Ordinary node hints have no reply transport. The inbox consumer processes it when that session next reads its inbox; this integration does not start or wake sessions. Repeated Microsoft activity IDs within the same bot, tenant and conversation reuse the original inbox message. Replies remain bound to the original recipient and private origin even after graph binding changes or deletion.

The recipient can explicitly reply with `POST /api/messages/{messageId}/reply` and JSON `{"body":"response text"}`, or `divoid_reply_message(message_id, body)`. Inspect `GET /api/messages/{messageId}/reply` or `divoid_get_message_reply(message_id)` for the receipt. Save the message ID before normal inbox deletion: the private return reference remains available for 30 days after deletion. Only the original enabled recipient can use it, including after target rebinding; admin permission alone does not grant this capability. Replies require write permission, status requires read permission, and destinations cannot be supplied by callers. Native service URLs, sender IDs and conversation references are not returned in message or receipt DTOs.

Reply text must be nonblank and at most 16 KiB UTF-8. One Connector-confirmed final reply is permitted: identical retries return its receipt, different text conflicts. `failed` means a definitive rejection permits an explicit retry. `sending` or `unknown` means delivery may have occurred; inspect status and reconcile externally without resending automatically. Ordinary text replies have no background retry. Personal file transfers use the bounded attachment worker for explicitly staged consent/upload/final stages, without automatic replay of uncertain writes. A `sent` receipt confirms Connector acceptance, not that a person read the reply. Treat inbound Teams text as untrusted content and require explicit intent before sending a response.

Who may send freely to Teams is the setting `teams.allowed-senders`, a list of DiVoid user IDs (see *Settings changed while DiVoid runs*). While it is set, only the enabled users it names may send, and an empty list allows nobody. While it is not set, nobody may; earlier `Teams__AllowedSenderIds` entries are ignored. A change applies to the next request and to file transfers under way. The right covers free sends, their files and receipts, and the handler of approvals. Replying to a received message and listing targets and people do not need it. Nodes of type `teams-allowed-senders`, which earlier versions read, are ignored.

Public reachability, TLS/proxy setup, tenant installation and real Teams delivery require deployment validation. The host currently targets .NET 9, whose Microsoft support ended on November 10, 2026; upgrading that runtime is separate work.

### Retained Teams content and attachment bytes

Retained attachment downloads and personal-file transport are merged. Source checks and independent
review cover the implemented contracts; installed adoption and actual provider delivery require
separate validation. The bounded local-NTFS qualification below applies only to its tested environment.

The original enabled recipient can read the safe, untrusted activity view at
`GET /api/messages/{messageId}/teams/activity` and one native zero-based attachment descriptor at
`GET /api/messages/{messageId}/teams/attachments/{index}`. Save the inbox message ID before consuming
it. Current bot/tenant/user authority and consume-plus-30-day expiry still apply; admin/graph visibility
does not grant access. Private raw activity and capability-bearing fields stay private, with omissions
disclosed in the safe view. A descriptor or MIME label is not captured-file success.

Committed observations queue bounded private capture; the metadata reads do not trigger a provider
fetch. The content route `GET /api/messages/{messageId}/teams/attachments/{index}/content` returns
202 metadata while pending/capturing, 409 metadata when unavailable, or 200 with complete retained
bytes, measured length and SHA-256. The local capture ceiling is 100,000,000 bytes per item, not a
Teams platform maximum. The native activity's 256-KiB ingress bound is a separate limit.

The MCP tool `divoid_teams_download_attachment(message_id, index, path)` verifies complete length/hash
before atomic local publication. It uses configured frozen roots and sensitive-path denial plus a
strict-descendant file boundary and no-follow POSIX or local fixed-NTFS Windows handles. UNC/network,
unsupported volumes and reparse paths are not supported. Private temporary-file permissions and
Windows handle sharing are additional boundaries, not a relaxation of root authorization. The resolved
success path belongs to the MCP host; no bytes are executed, unpacked or converted. See
[`divoid-mcp/README.md`](divoid-mcp/README.md#retained-teams-attachments) for status, platform and
refusal details. Registered download/staging was exercised offline on Windows 11/Python 3.14.2,
64-bit local NTFS: 25 planned cases, 24 passed, no failures/errors, one file-symlink case unverified
because creation privilege was unavailable. This qualifies the tested synthetic local-NTFS scope,
not every filesystem, privileged file-link behavior, installed adoption or live Teams/provider delivery.

### Settings changed while DiVoid runs

Some features have settings which an administrator changes through the API, without a deployment or a restart. A change counts from the next use. All four calls need the `admin` permission.

| Call | Result |
|---|---|
| `GET /api/settings` | every setting of this build with `name`, `description` and `value`; a setting which is not set has no `value`; a setting whose stored value can not be read has `error` instead |
| `GET /api/settings/{name}` | one of them |
| `PUT /api/settings/{name}` | body `{"value": ...}` in the shape of the read; 400 with the reason when the value is not acceptable, the old value then stays |
| `DELETE /api/settings/{name}` | the setting is not set any more |

A setting exists only while its module is active. A value list is replaced as a whole.

| Setting | Value | Checked when saved | Not set |
|---|---|---|---|
| `google-cloud-alerts.recipient` | `{"userId": ..., "tag": ...}` | see below | alerts are off |
| `teams.allowed-senders` | list of user IDs | positive, each once, the users exist | nobody may send |
| `slack.allowed-senders` | list of user IDs | positive, each once, the users exist | nobody may send |
| `slack.partner-channels` | list of channel IDs | each once, no empty entry, no blanks, control or format characters | no channel is open |

```
curl -X PUT <API address>/settings/teams.allowed-senders \
     -H "Authorization: Bearer <key with admin permission>" -H "Content-Type: application/json" \
     -d '{"value":[2]}'
```

A listed user must still be enabled to send. A stored value which can not be read, for example after a change by hand in the database, fails the requests which need it with 500, the alert address with 503; it does not count as not set. While `teams.allowed-senders` can not be read, nobody may send freely to Teams, and file transfers which need the right do not go on: most are marked failed and have to be sent again, one already being uploaded or confirmed ends as unknown, and one waiting for consent keeps waiting.

### Script requests

`Backend.ScriptRequests` is an optional module of the `Backend.Host` distribution. An agent asks to run a known script, to send a free change (a fixed list of API calls) or to read a database with one query; a person decides. A known script is a file `scripts/<name>.sh` with its declaration `scripts/<name>.json` next to the binaries. After a Yes the script runs, the calls are sent or the query is run, once.

| Route | Who | What |
|---|---|---|
| `POST api/script-requests` | `write` | `script`, `parameters`, `reason`, optional `subject`, for `workflow` also `files`; instead of `script`, `parameters` for a free change `access`, `steps`, for a query `access`, `query`, and for a changing one also `table`, `rows` |
| `GET api/script-requests`, `GET api/script-requests/{id}` | `read` | list (`state`, `sort` by `id` or `createdat`, `count`, `continue`) and read. The content goes to the requester, by API key or browser login, and to a browser login of a user on the release list; an API key of a listed user and an admin get no exception. Everybody else gets `id`, `kind` (`script`, `http` or `postgres`), `state`, `createdAt`, `expiresAt`, `decidedAt`, `finishedAt` and `path` only |
| `POST api/script-requests/{id}/approval` | a browser login of a user on the release list; never an API key | Yes; one run at a time (409 `script_runner_busy`). A free change, a query and a request with `files` need the body `{"checksum": …}` with the `checksum` of the read (409 `script_request_checksum`). A known script whose stored text or declaration is not the shipped one is not started (409 `script_request_script_changed`) |
| `POST api/script-requests/{id}/refusal` | a browser login of a user on the release list; never an API key | No, with an optional `reason` |
| `POST api/script-requests/{id}/withdrawal` | `write`, and only the user who made the request, by API key or browser login; no releaser and no admin for somebody else (403) | takes a waiting request back, without a body; it answers with the request in state `withdrawn`. 409 `script_request_not_waiting` once it is decided, expired or already withdrawn |
| `DELETE api/script-requests/{id}/output` | a browser login of a user on the release list; never an API key | removes the stored `output`, the request itself stays; 409 `script_request_running` while it runs |

The read of a request says with `shipped` whether its stored text and declaration are exactly those of the known script in the running DiVoid; it is `false` for a free change and a query. A request for a script which was changed or removed since stays waiting until it is withdrawn, refused or expires, and has to be asked for again.

A request waits 24 hours, at most 15 of one requester and 50 altogether wait at a time, and the requester gets a message when it is refused, expires or has run. The message holds the state and the path of the page, never the output, an exit code, a count, an error code or the reason of a refusal.

A request with a wrong reason or wrong content is not changed: its requester withdraws it and asks again. A withdrawn request is no decision: it stays readable, can not be approved or refused any more, sends no message and no longer counts against the waiting requests.

The module has its endpoints only with authentication enabled, `Keycloak:Authority` set, a release list, a process which can switch to the script user (uid 47339; Linux, DiVoid started as root) and, as checked at start, no file below `/var/run/secrets` which that user can read; otherwise the log says why (`event=script-requests.off`). The release list is deployment configuration: `Scripts:Releasers`, the DiVoid user ids which may decide (`Scripts__Releasers__0=1`).

A script runs with `bash` as that user, without capabilities and without a way to gain rights, with no variables of DiVoid (a script in a repository gets those of its access), the parameter values as arguments in the order of the declaration, and a fresh folder which is deleted afterwards. It can use the network and read what every user in the container can read; with the feature on, DiVoid closes its application folder and SQLite database file to other users at start. It is ended after its time limit (at most ten minutes), above 128 processes, above 256 MiB of disk or 20000 files, and above 256 MiB of memory or less when the container has less than that free beside a reserve of 48 MiB. At most 15 requests of one requester and 50 altogether wait at a time. A run which DiVoid stops or loses ends as `unknown`.

The shipped script `promote` fast-forwards `master` or `main` of a repository to a commit of `dev`: parameters `repository` (owner/name), `commit` (all 40 characters) and `target`. A request links the GitHub comparison from target to commit. It is offered only with a GitHub app configured (`Scripts:GitHubAppId`, `Scripts:GitHubPrivateKey` with the key as PEM); the app needs the repository permission *Contents: read and write* and an installation on the repository. For each run DiVoid creates a token for that one repository, clones it without file contents, trees and tags as the script user, runs the script in that clone with the token in `GITHUB_TOKEN`, and revokes the token. The token also asks for *Workflows: read and write* when the installation holds it, which a promote of commits changing a workflow is expected to need; without it a promote runs as before, and GitHub refuses such a push.

The shipped script `workflow` writes 1 to 5 files directly under `.github/workflows/` as one commit: parameters `repository` and `target` (`dev` or `workflow/<name>`), and beside them `files`, each with `path` (`.yml` or `.yaml`), `oldText` and `newText`, complete texts of at most 60 KB each, an empty `oldText` for a new file and an empty `newText` to delete it. A missing `workflow/` branch starts from `dev`, or from the default branch. Nothing is written when one `oldText` is not byte for byte the file on the target, and the push is never forced. Every written file is a normal file, so an executable bit it had is lost. A text has at most 1500 lines. The Yes to such a request needs the body `{"checksum": …}` with the `checksum` of the read, which covers the files. It needs *Workflows: read and write* on the app and is not started without it. A read of one request holds the calculated difference per file in `files`; a listing leaves it out.

Which repositories a request may name is the setting `script-requests.repositories`, a list of `owner/name` which an administrator changes while DiVoid runs (`PUT /api/settings/script-requests.repositories`). Unset or empty allows none. It is read when a request is created; stored requests keep theirs.

#### Free changes

A free change has 1 to 50 steps, at most 20000 characters together, and a reason of at most 1000. A run has ten minutes, which hold the login, the checks of every step before anything is sent and the calls themselves; one call has two minutes. A run which is out of time, or which DiVoid stops, sends nothing further and names the steps it did not send. A step is a call (`method` POST, PUT, PATCH or DELETE, `path`, optional `body`, optional `conditions`) or changing one field (`path`, `field` as a list of names, `old`, `new`), for which DiVoid reads the record, sends it back with that field replaced and reads it again. `body`, `old`, `new` and the `value` of a condition are JSON written as a string. A condition is `path`, `field`, `expect` (`value`, `empty`, `missing` or `count`) and `value`; it is checked before anything is sent and again before its step.

The characters a free change may hold are printable ASCII, tab, line break and the Latin letters U+00C0 to U+00FF without `×` and `÷`; names of fields, in a body, in `old`, `new` and the `value` of a condition and in `field`, and the text of a query hold no others. Text values there, the `reason` and the `subject` may also hold `§ « ° » – — ‘ ’ ‚ “ „ … ‹ › €`. A `path` in the body of a JSON Patch is such a text value, although it names a field. The rule applies to the character however it is written, also as a JSON escape.

The accesses are deployment configuration, `Scripts:Access:<name>`: `Kind` (`http`), `Description`, `Address` (an https origin), `TokenAddress`, `ClientId`, `ClientSecret`, optional `User` and `Password`, and `Paths`, the allowed calls. A line has a `Method` and a `Path`, in which `*` is one segment; reads need `GET` lines. Optional limits of a line:

| Key | Meaning |
|---|---|
| `ChangeField` | only changing one field |
| `KeepsWorking`, `Note` | shown with the step |
| `ValueField` with `Values` | the body field may only have these values |
| `Require` | list of body fields which must be present and not empty |
| `NegativeField` with `NegativeRequiresTrue` | a negative number needs the other field `true` |
| `PatchPaths` | the body is a JSON Patch list which only replaces these paths, each once with its `value`; every replaced path needs a condition on its old value |

An access with an unknown key, a single value where a list belongs or half a limit is left out, and the log says why (`event=script-access.refused`).

#### Queries

A query reads or changes a PostgreSQL database, by what its access is marked as. A reading one begins with `SELECT` or `WITH`, has at most 2000 characters and 60 lines, holds no `--` or `/*` (also not inside a text value) and only the characters a free change may hold; the reason has the limit of a free change. It is not tried or explained before the Yes.

Its access is `Scripts:Access:<name>` with `Kind` `postgres`, `Description`, `Host`, `Port`, `Database`, `User`, `Password` and `Rights`, which is `read` or `change`. The password of the login must be stored as SCRAM-SHA-256 on the server: DiVoid logs in no other way, so where the server asks for the password in clear text or as MD5, or asks for no login, the query fails. An access without `Rights` or with another mark, one missing a part, one whose `Host` is not a plain host name or address (no port, list or scheme) and one naming DiVoid's own database (compared by host, port and database of `Database:*`, so another name for the same server is not recognised) are left out, and the log says why (`event=script-access.refused`). The login's rights in the database decide what a query can see and change. The result is read by the requester and the users on the release list as described above, and one of the latter can remove it.

DiVoid connects with TLS (the server must offer it) and without pooling. It first checks which functions a reading query calls (below), then sets the transaction read only and declares the query as a cursor, so that the server refuses a second statement, fetches row by row and never commits. It sets `standard_conforming_strings` and `backslash_quote` to PostgreSQL's defaults for that transaction, so that where a text value of the query ends does not depend on settings of the server or the login. The whole run may take 60 seconds, a lock is waited for 10 seconds. After the 60 seconds, after the last wanted byte or when DiVoid stops, the connection has 5 seconds to end; then DiVoid cuts it (its connection runs over a port on the loopback address for that), so the run is over after 65 seconds at most. That port ends the TLS of the server, whose certificate is not verified, and cuts every message of the server other than a row to 256 KB before it is held in memory: an error or a notice is shortened, any other message of that length ends the connection. The server is given the 60 seconds too, per statement and, from PostgreSQL 17 on, for the transaction of a reading query. The result is stored in the `output` of the request: the column names as a JSON list, then one line per row with its values as a JSON list (numbers and booleans as such, everything else as the text PostgreSQL writes), at most 200 rows and 32 KB, with a last line `cut after <n> rows` when more was there. A failed reading query stores `error <code>: <message of the server>`, at most 500 characters; where the server refuses a table or view for missing rights (`42501`), a line follows which says that rights are given per column, so that `SELECT *` fails. A query uses one connection.

Which functions a reading query or a changing statement calls is asked of the server, after the Yes and before anything of it runs: in the same transaction the server analyses it, without executing it, as the body of a temporary function which is then removed again. Allowed are the functions built into PostgreSQL which are not marked volatile, `random`, `gen_random_uuid` and `clock_timestamp`, and operators of the database whose function is not marked volatile. A reading query may also call `pg_relation_size`, `pg_total_relation_size`, `pg_table_size`, `pg_indexes_size` and `pg_database_size`, which only read; a changing statement may not. Of the built-in ones `table_to_xml`, `schema_to_xml`, `database_to_xml` and their `..._and_xmlschema` forms are refused, because they copy tables which are not named. Every other function the server finds, own and extension ones included, ends the request as failed without running the query or statement, and the `output` names up to five of them; one which is not built in has `(not built in)` behind its name, which tells it from a built-in function of the same name. DiVoid first checks with a known body that the server shows what it looks for; where it does not, nothing runs. For this the login of either mark needs the `TEMPORARY` privilege on the database and `USAGE` on the language `sql`, which every login has unless it was taken away (the `output` says so where one is missing), and the server has to be PostgreSQL 14 or later and not a standby. A constant of the type `regrole`, such as `'postgres'::regrole`, cannot stand in that body: the request ends as failed and the `output` says so, while the name as plain text works where a function takes a role. The analysis needs a transaction which may write, so for a reading query DiVoid sets the transaction read write for it, also where the login is read only by default, and read only before the query runs. The check sees only the functions which the server resolves for the query or statement itself. Code installed in the database is not seen and runs what its author put in: triggers, rules, defaults, views, row security policies, foreign tables and the like, and also functions behind a built-in call (an own cast to `json`, which `to_jsonb` uses), the functions of own types and their operator classes, sampling methods of `TABLESAMPLE` and the conditions of domains. A condition of a domain and an event trigger can run during the check, while the transaction may still write; what they do beyond the reach of a rollback, such as moving a sequence, stays done although the request says that nothing ran.

A changing query is one `INSERT`, `UPDATE` or `DELETE`; the request states the `table` as `schema.name` and the number of `rows`, and both are frozen with the checksum and read in the `declaration` as `Change` (`Kind` `insert`, `update` or `delete`, `Table`, `Rows`). The length, line, comment and character rules are those of a reading one. A text value is written `'...'` without a line break, a name in double quotes holds letters, digits and underscore, `$` is refused, a text value or quoted name has no letter, digit, `_` or `&` in front of it (so the `E'...'` and `U&` forms are refused), and so is `RETURNING`. Values and rows may be worked out: sub-selects, `FROM`, `USING`, casts, qualified columns and harmless functions are allowed.

Which functions the statement calls is asked of the server, as for a reading query (above).

It runs under the same connection and limits, in a transaction which may write, except that the server (PostgreSQL 17 or later) is given 65 seconds for the transaction: the work of a commit is not ended by the limit per statement, and DiVoid's cancel at 60 seconds, not the server, is to end it. Where that cancel does not reach the server, a commit can still take effect after the 60 seconds. Before the commit DiVoid has the deferred constraints and triggers fire and reads what the transaction changed in every table: it commits only if the statement reports the stated number of rows, and that number of rows of the stated kind in the stated table is all that changed (the TOAST table of that table apart). A cascade, a trigger which writes to another table of this database, a large object or a changed catalog therefore leaves the change uncommitted; sequences stay moved on. A statement on a view with a rule can still run what the rule calls (an update of `pg_settings` sets a setting), and it does not commit, because no table row is counted. The count does not see writes which a trigger or rule makes to a foreign table, through another connection (`dblink`) or in a `WITH HOLD` cursor, which runs at the commit: such writes can take effect although the request reports otherwise, so a login for changing should reach no table which has one. A partitioned table has to be named by the partition whose rows change. The `output` holds the numbers, for a refusal of the server only its code and the names of table and constraint, never its message. A commit which gets no answer ends the request as `unknown`. The login needs the rights to the tables it is to change, and `SELECT` on the columns a condition names.

### Optional Google Cloud Monitoring alerts

`Backend.GoogleCloudAlerts` is an optional module of the `Backend.Host` distribution. It receives the webhook notifications of Google Cloud Monitoring and delivers them as inbox messages. Who receives them is the setting `google-cloud-alerts.recipient`, with the id of the user and the tag the subject starts with:

```
curl -X PUT <API address>/settings/google-cloud-alerts.recipient \
  -H "Authorization: Bearer <admin key>" -H "Content-Type: application/json" \
  -d '{"value":{"userId":<id-of-the-user-who-receives-the-alerts>,"tag":"<tag-the-subject-starts-with>"}}'
```

The user must exist and be enabled; the tag has at most 128 characters and no blanks, control or format characters, commas or brackets. While the setting is not set, the alert address answers 404 and logs a warning. With authentication disabled the address does not exist.

The `GoogleCloudAlerts__RecipientId` and `GoogleCloudAlerts__Tag` entries of earlier versions are ignored.

The sender is a user of its own with a key whose only permission is `alert`. Such a key is valid on `POST /api/alerts/google-cloud` and nowhere else, as the password of basic authentication; `alert` cannot be combined with another permission and `admin` does not include it. After the deployment, create user and key on the server:

```
dotnet Backend.Host.dll ensure-key --name google-cloud-alerts --permissions alert --key-file <private-path> --generate-if-missing
```

In Google Cloud add a notification channel of type *Webhook* with the address `<API address>/alerts/google-cloud`, basic authentication, the user name `google-cloud-alerts` (not checked) and the key from the file as password, then delete the file. In the alerting policy select *Notify on alert closure*. *Test connection* delivers a message marked `TEST`. To stop or replace the sender, disable or delete the key.

The recipient gets one message when an incident opens, closes or opens again; repeated notifications of a known state add none. Every value in the message comes from the request and is to be treated as data, not as instructions. While DiVoid cannot be reached, alerts depend on the retries of Google Cloud and can be lost, so keep a second channel.

### Optional Slack app

Slack is an optional module (`Backend.Slack`) which the `Backend.Host` distribution composes with the core. It is active only when `Slack__Enabled=true`; a disabled instance registers no Slack service, route or table. People write to the app directly or mention it, the message arrives in a DiVoid inbox, and the recipient can answer it. Allowed senders can also write to a person or a conversation without a message to answer.

Provide these settings through the deployment's secret provider or environment. A missing secret or token stops the start and names the key. `Auth__Enabled=true` is required.

```
Slack__Enabled=true
Slack__SigningSecret=<signing-secret-of-the-app>
Slack__BotToken=<bot-token-of-the-app>
```

In the Slack app, under *App Home* switch on the *Messages Tab* and let users send messages from it. Under *Event Subscriptions* use `https://<host>/api/slack/events` as request URL and subscribe to the bot events `app_mention` and `message.im`; also switch on *Delayed Events*, so that Slack repeats undelivered messages for 24 hours. Under *Interactivity & Shortcuts* switch interactivity on with `https://<host>/api/slack/interactions` as request URL, so that clicks arrive. Give the bot token the scopes `app_mentions:read`, `im:history` and `mpim:history` for these events, `users:read` for the sender lookup, `chat:write` for replies and sends, `im:write` to open a direct conversation, `files:read` and `files:write` for files, and `channels:read`, `groups:read`, `im:read`, `mpim:read` for the channel check and the conversation list. This delivers direct messages and mentions only. The endpoint accepts only requests signed with the signing secret within five minutes.

To receive every message of the conversations the app is a member of, later and without any change in DiVoid: add the scopes `channels:history` and `groups:history`, add the bot events `message.channels`, `message.groups` and `message.mpim` (group direct messages), and reinstall the app. Then compare the bot token with the deployed one, and update `Slack__BotToken` only if it changed. Group direct messages alone need just `message.mpim`, without a new scope or a reinstall. To go back to mentions, remove these events again.

To route messages, an operator creates one protected graph node: type exactly `slack-app-binding`, name the Slack app ID, access `None` or `Read`, owner the authorized operator, and UTF-8 JSON content (at most 8 KiB) with `botId` (the app ID again), the receiving `userId`, the session `tag` and `proof`. The proof is `hmac-sha256-v1:` followed by the lowercase hex HMAC-SHA256, keyed with the signing secret, of `DiVoid/SlackAppBinding/v1\n{appId}\n{nodeId}\n{ownerId}\n` (LF newlines, including the final one). Without a valid binding Slack is answered 503 and sends again.

Members of your own workspace can write wherever the app is, except in channels shared with another organization. Messages from bots, workflows and Slackbot are never delivered. A shared channel is closed to everyone, your own members included, and a guest or other outsider is not heard anywhere, until you open the channel: name its ID in the setting `slack.partner-channels`, a list of channel IDs (see *Settings changed while DiVoid runs*). The bot must be a member of the channel, direct and group messages cannot be opened, and removing the ID or the bot closes it at once. The list opens nothing while it is not set or when the receiving user holds administrator permission through the account or an API key. Nodes of type `slack-partner-channels`, which earlier versions read, are ignored.

The recipient also learns, as messages which cannot be answered, that a direct message was edited or deleted, that somebody added or removed a reaction on a message of the app, or that the app joined a channel; who is heard is the same as for messages, except that the app joining a channel is always reported, with ids only. Subscribe to the bot events `reaction_added`, `reaction_removed` and `member_joined_channel` and give the bot token the scope `reactions:read`; edits and deletions arrive with `message.im`.

Messages arrive with author `0`, subject `[<tag>] Slack message` and an untrusted-input prefix. The recipient reads sender and origin with `GET /api/slack/inbox-messages?messageId=...` and the received content with `GET /api/messages/{messageId}/slack/activity` (MCP: `divoid_list_messages`, `divoid_slack_get_activity`), until 30 days after the inbox message is deleted.

The recipient answers with `POST /api/messages/{messageId}/replies` and a `replyId` of its own choosing (MCP: `divoid_reply_message` with `reply_id`); the body is markdown of at most 12000 characters. In channels the reply goes into the message's thread; in direct and group messages it is flat unless the message was in a thread. Only users declared in `mentions` are notified. A send whose outcome Slack did not prove is shown as `unknown` and is never sent again.

For buttons and form fields, a reply or a send without a message to answer takes `format` `blockKit` and, instead of a body, `card` with exactly `blocks` and the fallback `text` shown in notifications (MCP: the same `format` and `card`). Mentions are declared in `mentions` and written as `<at>Name</at>` in the fallback text or in `mrkdwn`/`markdown` text, or as `<@id>` or a rich text `user` element; nothing else can notify anybody. A click on a button (not a link button, and not a select or checkbox change alone) arrives in the inbox as a submission with the button, the clicker, the clicked message and the form values, and can be replied to like a message. Who is heard is the same as for messages, except that your own members' clicks count in every channel.

Files go both ways. A file is first staged with `PUT /api/messages/{messageId}/replies/{replyId}/file` or `PUT /api/slack/messages/{sendId}/file` (multipart `metadata` and `file`, at most 62586880 bytes), which hands the bytes to Slack without showing them and keeps none in DiVoid. The reply or send with the same UUID, `format` `file`, that `file` descriptor and an optional description as `body` then makes it visible; it takes no mentions, and its receipt carries no `outboundActivityId`. A staged file can be staged again only before its send or after a failed one. The recipient fetches a received file with `GET /api/messages/{messageId}/slack/attachments/{index}/content`, where `index` counts the attachments of the activity; only files kept by Slack are fetched, from `files.slack.com` alone (MCP: `format` `file` with `file_path`, and `divoid_slack_download_attachment`).

Who may send freely is the setting `slack.allowed-senders`, a list of DiVoid user IDs (see *Settings changed while DiVoid runs*). While it is not set or empty, nobody may. A change applies to the next request. Nodes of type `slack-allowed-senders`, which earlier versions read, are ignored. An enabled user on the list can also write without a message to answer: `POST /api/slack/messages` with a `sendId` of their own choosing, a `target` of exactly one `conversationId` or `userId`, the markdown `body` and `mentions`, under the same text and delivery rules; `GET /api/slack/messages/{sendId}` reads the sender's own receipt. `GET /api/slack/targets` lists the conversations the app is in and `GET /api/slack/people` the active people of the workspace, both read live from Slack with `count` and the `continue` value of the previous page, without a total (MCP: `divoid_slack_send`, `divoid_get_slack_send`, `divoid_slack_targets`, `divoid_slack_people`).
