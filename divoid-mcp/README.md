# divoid-mcp

MCP server wrapping the [DiVoid](https://divoid.mamgo.io) graph API. Since 2026-05-22 this server is the **canonical interface** for agents interacting with DiVoid — prefer the `divoid_*` tools over raw `curl`. See [DiVoid node #190 § Tooling](https://divoid.mamgo.io/api/nodes/190/content) for the full policy; the short version is: use MCP by default, fall back to REST only when the server isn't available or a tool misbehaves, and file a DiVoid task when you do fall back.

## User install

Ask your admin for the address of your instance and a one-time token, then:

```
python -m venv ~/.divoid-mcp/venv
~/.divoid-mcp/venv/bin/python -m pip install "git+https://github.com/telmengedar/DiVoid.git#subdirectory=divoid-mcp"
~/.divoid-mcp/venv/bin/divoid-mcp onboard https://<your-instance>/api <token>
```

(Windows: `%USERPROFILE%\.divoid-mcp\venv`, `\Scripts\python.exe`, `\Scripts\divoid-mcp.exe`.) The command prints the line that registers the server with your harness. Nobody gets to see a key.

Full step-by-step guide, including the way with an API key you already have: [`docs/install.md`](docs/install.md) / DiVoid node [**#829**](https://divoid.mamgo.io/api/nodes/829/content). Registering the console script by absolute path, rather than `python -m divoid_mcp`, is deliberate — see `docs/install.md` Step 1 for why.

## Onboarding (0.34.0)

```sh
divoid-mcp onboard <address> <token> [--replace]
```

`<address>` is the API address (ending in `/api`) or the address of its onboarding page. The token comes from the tool `divoid_create_enrollment`, `POST /api/apikeys/enrollments` or the server command `enroll`; it works once, for 24 hours. The command:

1. makes a key on this machine and saves it as `<credentials file>.pending`,
2. sends token and key, after which this key is the only key of that identity,
3. writes the credentials file, readable only by this user,
4. creates and sets a home node if the identity has none and may write (node type: `DIVOID_MCP_HOME_NODE_TYPE`, default `agent`),
5. prints who you are and how to register the server. It never prints the key or the token.

The credentials file is `~/.divoid-mcp/credentials`, or the file `DIVOID_MCP_CREDENTIALS` names. An existing one is only replaced with `--replace`; without it the command stops before using the token. A second agent on the same machine therefore sets `DIVOID_MCP_CREDENTIALS` to its own file.

If it fails, run the same command again with the same address: a saved key that already works is used without the token. A saved key is never sent to another address and never overwritten; a run with another address stops and names the saved one. Redirects are not followed. The service must be one that has the enrollment routes.

An existing key is exchanged with `divoid-mcp exchange <release>`, where the release comes from `divoid-mcp release <key id>`, run by somebody of another user with the `enroll` or `admin` permission (0.39.0, see [docs/install.md](docs/install.md)).

## Export (0.41.0)

```sh
divoid-mcp export --root 1000 --exclude-status obsolete --target ./package
divoid-mcp export --path '[id:1000]/[type:task,status:open]' --id 1001 --count-only
```

Writes a part of a DiVoid into a folder, with the rights of the configured key. It sends only `GET` requests.

- **Selection:** the union of `--root` (the node and all nodes which have it as root), `--path` (a path query, its last step counts) and `--id`. At least one is required; each may be repeated. A `--root` or `--id` which does not exist or cannot be read ends the run; a path without a match is a warning.
- **Leaving out**, applied to that union: `--exclude-status` and `--exclude-name` (`%` and `_` are wildcards, as in the node list), `--exclude-type`, `--exclude-id`. Nodes without a status are not left out by status. A value which matches no selected node is a warning. An empty or blank value of any option is a wrong call.
- **`--changed-since <time>`:** only nodes changed at or after this ISO 8601 time (UTC unless it says otherwise).
- **`--target <folder>`** must be new or empty and must not go through a link; **`--count-only`** prints numbers and writes nothing.
- **Exit code:** 0 complete, 2 wrong call, 1 everything else.

**Not in the package:** nodes the key cannot read, and links to them; their number is unknown. `--changed-since` does not find a change which only adds, removes or relabels a link, so run a full export where links matter.

**Package, format version 1** (folder and files readable by the user only):

| File | Content |
|---|---|
| `nodes.jsonl` | one node per line, sorted by id, with `contentLength`, `contentSha256` and `contentFile` (all `null` for a node without content) |
| `content/<id>` | the content bytes as the service delivers them |
| `links.jsonl` | `sourceId`, `targetId`, `linkType`, `context` of the links with both ends in the package |
| `border.jsonl` | the links with one end outside, plus `inside`, the id of the end in the package |
| `manifest.json` | written last: selection, times, user id, counts, roots outside the package, SHA-256 of the three lists |

A folder without `manifest.json` is an aborted run and invalid. Lines end with `\n` only; split on that, because a text may hold other Unicode line separators. The nodes are read again after the contents, and what changed is fetched again; a run which has not settled after three further rounds fails and names the ids. Transport failures and 5xx answers are repeated three times.

## Tools (41)

| Tool | What it does |
|---|---|
| `divoid_search` | Semantic search over the graph — returns nodes ranked by cosine similarity; supports timestamp range filters (created_from/to, updated_from/to); leaves out obsolete nodes by default and says so (`exclude_status`); optional `include_links` / `include_link_details` surface inline adjacency (ids, or enriched `source_id`/`target_id`/`link_type`/`context` rows) |
| `divoid_get_node` | Fetch a single node's metadata (id, type, name, status, access, ownerId, created, lastUpdate) by id; an obsolete node also carries the labelled edges pointing at it (`link_details`) |
| `divoid_get_content` | Fetch the text body of a node — decoded as UTF-8, with the node's status; an obsolete node also carries the labelled edges pointing at it (`link_details`), so a `supersedes` edge names its successor |
| `divoid_list` | List nodes with filtering by type, status, linkedto, name, id, and timestamp ranges (created_from/to, updated_from/to); returns paged results; optional `exclude_status`, without a default; optional `include_links` / `include_link_details` surface inline adjacency (ids, or enriched `source_id`/`target_id`/`link_type`/`context` rows) |
| `divoid_get_links` | Return link adjacency rows incident to a set of node ids, incl. `link_type` and `context` when the backend carries them |
| `divoid_download_content` | Fetch a node's content and write the raw bytes to a local file; path must resolve inside the server's configured workspace root(s) |
| `divoid_link_nodes` | Create a link between two existing nodes (undirected by default); optional `link_type` (Unidirectional/Bidirectional) and `context` (free text) |
| `divoid_unlink_nodes` | Remove an undirected link between two existing nodes; idempotent |
| `divoid_patch_node` | Apply JSON-Patch operations to a node's metadata fields (name, status, x, y, access, owner_id) |
| `divoid_patch_link` | Edit an existing link's `link_type` and/or `context` in place; missing edge is a hard 404 |
| `divoid_set_status` | Set a node's status to any string — no allow-list or lifecycle check |
| `divoid_set_content` | Post content to a node's body — UTF-8 safe, no bash heredoc mangling; `path` must resolve inside the server's configured workspace root(s) |
| `divoid_edit_content` | Apply one or more partial edits to a node's text content in a single atomic request, addressed by 1-based line/char ranges; an optional `expected` per edit states the addressed text and refuses the batch when it differs (0.41.0). `expected` needs a backend that knows the field (DiVoid #13911): an older one refuses the edit, and one built before 2026-12-26 ignores the field and writes unguarded, so deploy the backend first |
| `divoid_delete_node` | Permanently delete a node by id; destructive and irreversible |
| `divoid_create_task` | Atomic create: makes the node, sets its content, links it to the project's Tasks group; accepts optional `access` param |
| `divoid_create_documentation` | Atomic create: makes the node, sets its content, links it to the project's Docs group; accepts optional `access` param |
| `divoid_create_session_log` | Atomic create: makes the node, sets its content, links it to the project's Docs group + any extra links; accepts optional `access` param |
| `divoid_create_node` | Generic atomic create for any node type — meeting, plan, project, group (type=None), event, or any custom type; optional content + extra_links; no content-required check or group auto-resolution |
| `divoid_create_enrollment` | Create a one-time onboarding token for a new identity (`name`) or, admin only, an existing one (`user_id`); needs the `enroll` or `admin` permission; the token is returned once, with the onboarding address (0.35.0) |
| `divoid_resolve_user` | Look up a DiVoid user by name — returns the user id needed for message routing |
| `divoid_send_message` | Send a message to a DiVoid user's inbox |
| `divoid_list_messages` | List messages in a user's inbox, optionally filtered by project |
| `divoid_delete_message` | Delete a message from a user's inbox by message id |
| `divoid_register_node_hook` | Register a tagged node-change subscription with an optional event filter |
| `divoid_list_node_hooks` | List subscriptions visible to the caller |
| `divoid_delete_node_hook` | Remove a caller-visible node subscription |
| `divoid_reply_message` | Send an authorized original-origin response; optional saved `reply_id` selects one independently idempotent logical message |
| `divoid_get_message_reply` | Read the legacy receipt or the logical receipt selected by the same saved `reply_id` |
| `divoid_teams_targets` | List caller-visible observed Teams destinations; observation alone grants no send authority |
| `divoid_teams_people` | List caller-visible supplied Teams people metadata |
| `divoid_teams_send` | Initiate an authorized explicit send under a saved UUIDv4 and exact request |
| `divoid_get_teams_send` | Inspect that caller-owned saved send receipt without sending |
| `divoid_teams_get_activity` | Read the original recipient's retained safe, untrusted activity content and native attachment index |
| `divoid_teams_get_attachment` | Read one original zero-based attachment descriptor and explicit byte availability |
| `divoid_teams_download_attachment` | Stream one completed retained attachment to a contained atomic local destination |
| `divoid_slack_get_activity` | Read the original recipient's retained, untrusted content of one Slack message |
| `divoid_slack_targets` | List, live from Slack, the conversations the app is in |
| `divoid_slack_people` | List, live from Slack, the active people of the workspace |
| `divoid_slack_send` | Initiate an authorized explicit Slack send under a saved UUID and exact request |
| `divoid_slack_download_attachment` | Save one file of a received Slack message to a contained local path |
| `divoid_get_slack_send` | Inspect that caller-owned saved Slack send receipt without sending |

## Left-out statuses (0.32.0)

`divoid_search` leaves out nodes with status `obsolete` by default, and the result names what
was left out in `excluded_statuses`. Nodes without a status are never left out. To trace history,
pass `exclude_status=[]` to see everything or your own list to leave out other statuses; a
`status` filter also switches the default off. `divoid_list` takes the same parameter but has no
default, so its counts stay complete.

`DIVOID_MCP_EXCLUDED_STATUSES` sets the default for `divoid_search` as a comma-separated list, for
instances that mark old nodes differently. Set it to an empty value to leave nothing out.

Since 0.33.0 direct reads say so too. `divoid_get_content` returns the node's `status`, at the cost
of one extra small request. For a node with a left-out status, it and `divoid_get_node` read the
node's edges with one more request and return
`link_details`: the labelled edges pointing at that node, unchanged, so a `supersedes` edge names in
`source_id` the node to read instead. Other nodes carry no edges. If no labelled edge points at the
node, only its status tells that it is old.

This needs a DiVoid service that knows `excludeStatus`. An older service ignores it: obsolete
nodes keep appearing although `excluded_statuses` names them, so update the service first.

## Failed calls (0.31.0)

A failed tool call has the protocol's `isError` flag set. Its data is unchanged: an `isError` /
`content` envelope whose text starts with the error code (for example `node_not_found` or
`partial_state`), plus fields such as `http_status` or `retryAfter` where the tool provides them.
An error raised before the tool produces an envelope (such as an unknown parameter) is plain text.

## Answer size limit (0.26.1)

A client drops the connection when one message from the server passes its line limit (16 MB in
Claude Code). A tool answer whose serialized line would exceed 15,000,000 bytes is therefore not
sent; the call returns a `result_too_large` error that says how to get the same data in pieces
(smaller `count` and paging, leaving out `include_content`, `divoid_download_content`). Most tools
send their data twice (text and structured content), so the limit is reached at less than half
that much data. For a tool that changes something, the error says the call was already processed.

## Recipient inbox events (0.23.0)

```sh
divoid-mcp --inbox-events
```

This separate package mode uses the existing credential configuration and opens one authenticated
`GET /api/v1/messagechanges`. Default MCP operation remains JSON-RPC with the same 41 tools and
resources. The child does not list, process or delete messages, reconnect, or fall back to polling.
It flushes only fixed NDJSON records: a backend-confirmed `ready` with version 1, the backend's coverage,
`replay=false`, `resyncRequired=true`, then `{"event":"invalidate"}` hints. Coverage is
`postgres-database` (writes of every process on the database wake the stream) or, on SQLite,
`this-process` (only writes of the serving process do; accepted since 0.30.0).
No message payloads, identifiers, tags, names or credentials are emitted.

Deploy the compatible backend first. On PostgreSQL each API process holds one persistent dedicated
LISTEN session for all its streams, which a transaction-pooled proxy cannot supply; while it is lost
the backend answers 503 and open streams end. Budget eight streams per API process and two per key.
The stream watches only its actual API-key owner,
regardless of admin permission; tags stay consumer-side routing. Inserts and deletes made by DiVoid itself wake
it, whether ordinary, Teams, Slack, node-hook or CLI writes. Changes made to the tables by other
programs do not, and require a resynchronization.

The consumer keeps reading the stream while it bootstraps and handles work. Clear dirty **before**
loading the complete authoritative inbox; a change during a load remains dirty. Reconnect always
requires a new ready and complete resync. Keep read→handle→delete and original Teams correlation.
There is no cursor, event history or exactly-once processing guarantee. The parent owns bounded
reconnect and known-work retries; a clean idle consumer needs no periodic new-message scan. Its retry policy must distinguish known work from discovery; the package performs
neither.

Exit 2 means permanent configuration/auth/path/provider capability failure; exit 1 means
transport/EOF/malformed continuity; exit 130 means cancellation or a broken parent output pipe.
Stderr reports fixed codes only. Install from the reviewed immutable merged commit before qualifying
an actual watcher switch. A source/package Ready state does not activate an installed notifier.

## Teams sender display metadata (0.22.0)

`divoid_list_messages` requests optional `externalAuthorDisplayName` separately from `body`.
For a native Teams item, first verify the existing server provenance: `authorId=0`, your actual
recipient identity, and `replyTransport=teams`. The display label comes from the received channel
account; it is externally supplied data, not verified directory identity or action authorization.
Use it only as a safely escaped plain label, or omit it. Missing/null means greet without a name.
A person quoted in the body is not thereby the sender. Save any needed label with the original
message correlation before consuming the inbox item; old messages are not backfilled.

Deploy the compatible backend/schema before upgrading this MCP projection: older strict field
mappers reject the new field. Package version alone does not prove backend deployment or active
host adoption. Tool names, arguments, reply destinations and receipt semantics stay unchanged.

## Slack replies (0.26.0)

`divoid_reply_message` also answers Slack messages. It needs a saved `reply_id` for them; a call without one is answered 404. The reply goes into the message's thread in channels and stays flat in direct and group messages outside a thread. Slack takes markdown of at most 12000 characters, without card or file. Only users declared in `mentions` are notified, with their Slack user id as `id` and a matching `<at>Name</at>` tag; other text starting with `<!` or `<@` and `@here`, `@channel`, `@everyone` are refused, also inside code, and `refusedText` names the part to rewrite. An error carries `slackCode` and, after a rate limit, `retryAfter`. The rules for `reply_id` under Teams replies apply unchanged.

## Slack free sends and lists (0.27.0)

`divoid_slack_send` writes to a Slack person (`target={"userId": ...}`) or conversation (`target={"conversationId": ...}`) without a message to answer; Teams targets are written to with `divoid_teams_send` instead. `divoid_slack_people` and `divoid_slack_targets` find the ids; pass `continue` back as `continue_cursor`. The server allows only the senders on the `slack-allowed-senders` list in DiVoid. Save a nonzero UUID `send_id` and the exact request before the first attempt: the same pair returns the stored receipt (`divoid_get_slack_send`), a changed text or target is refused, `send_unavailable` means nothing was sent, and `unknown` is never sent again. Text rules are those of Slack replies.

## Slack Block Kit and answers (0.28.0)

`divoid_reply_message` (for a Slack message, with a saved `reply_id`) and `divoid_slack_send` accept `format="blockKit"` with `card={"blocks": [...], "text": ...}` and no body; `text` is the fallback shown in notifications. Teams takes no `blockKit`, Slack no Adaptive Card. Mentions are declared as for markdown and written as `<at>Name</at>` in the card text or in `mrkdwn`/`markdown` text, or as `<@id>` or a rich text `user` element; inside rich text only text, link, emoji, color, date, channel and declared users are allowed. A click on a button (link buttons and changes of a select or checkbox alone do not count) arrives as an inbox message of kind `submission` with the button and the form values; `divoid_slack_get_activity` reads the whole click. The clicked message's timestamp equals the send's `outboundActivityId`.

## Slack files (0.29.0)

`divoid_reply_message` and `divoid_slack_send` accept `format="file"` with `file_path` (optional `file_name`, `file_content_type`), at most 62586880 bytes; `body` is the optional description and no mentions are taken. The bytes are staged first and become visible only when the send succeeds; a file receipt carries no `outboundActivityId`. Repeating the same call under the same UUID returns the stored receipt. `divoid_slack_download_attachment(message_id, index, path)` saves a received file, with `index` counting the `attachments` of `divoid_slack_get_activity`.

## Teams replies (0.21.0)

The existing two reply tools now accept an optional nullable `reply_id`. Omitting it (or passing null) keeps the singular one-final-reply API unchanged. A supplied nonzero UUID selects the separate plural resource; this requires the compatible backend to be deployed first. A 404 from an older backend is an error: never retry by dropping the UUID or switching tools/modes.

For acknowledgment, answer and delayed expert relay, save the original inbox message ID plus a distinct UUID and **exact text for each new stage** in the same authorized tracking task before its first send. Make only that minimal tracking write before acknowledgment; substantive work/delegation follows the acknowledgment. If tracking persistence fails, retain the inbox item and do not send an unrecorded key. Reuse a stage's saved UUID/text for receipt reconciliation; never generate a new UUID for a retry. Send intended stages sequentially; separate UUIDs have no server ordering guarantee.

```python
# The caller has already saved this UUID and exact text in its tracking task.
divoid_reply_message(message_id=123, body="I am working on your request.",
                     reply_id="a8260b3e-8867-49d0-bd52-dbc9e4158f5e")
divoid_get_message_reply(message_id=123,
                         reply_id="a8260b3e-8867-49d0-bd52-dbc9e4158f5e")
```

Sent confirms Connector acceptance, not Teams client display. Reusing a Sent key with identical text returns its receipt without sending; different text for that UUID conflicts in every state. Sending/Unknown must never be automatically resent. Failed permits only an understood, explicitly authorized same-key/same-text retry. A new UUID is for a genuinely new authorized message, never a replay workaround. Legacy and UUID replies are independent messages: the singular slot is not a fallback or latest/aggregate plural receipt.

Only the original enabled recipient may use the saved origin, including after inbox consumption and graph recipient rebinding. Save correlation before deleting the inbox item. Consumed origins remain eligible for 30 days; sends do not extend expiry. No destination, tenant, recipient, channel, service URL or private origin can be supplied or exported by these tools. No automatic retries, background relay or exactly-once delivery guarantee is provided.

## Retained Teams attachments

Save the original inbox `message_id` before consumption. Use
`divoid_teams_get_activity(message_id)` for the safe untrusted content view and native attachment
indexes, then `divoid_teams_get_attachment(message_id, index)` for availability. These reads and
downloads require the original enabled recipient and current bot, tenant and expiry authority,
including the 30 days after inbox consumption. Admin or graph visibility is not an override.
Private raw activity, provider locators and credentials are not returned; omissions are disclosed.
A MIME label or attachment descriptor is not proof that bytes were captured.

`divoid_teams_download_attachment(message_id, index, path)` streams retained completed bytes,
with a local maximum of **100,000,000 bytes**. It never fetches a caller-supplied provider URL,
unpacks, executes or converts the file, and emits no binary/base64 tool text. A `202` result is
pending/capturing metadata; `409` is unavailable metadata. Neither writes a file or reports download
success. Only HTTP 200 with complete measured length and SHA-256 verification can atomically publish
the destination. Success returns `success`, resolved local `path`, `bytes_written`, `sha256` and
`content_type`; the path is on the MCP server host, not a Teams URL or delivery receipt.

### Local filesystem boundary

The Teams byte adapter uses the same process-frozen `DIVOID_MCP_FILE_ROOT` roots and sensitive-path
gate described below. A file target must be a strict descendant of a configured directory root,
never the root itself, even when another broader root also contains it. Choose a filename beneath
the root. A containment or sensitive-path refusal must not be bypassed by respelling or copying a
refused source. This Teams adapter does not change generic node-content download/upload behavior.

The implementation provides secure no-follow POSIX directory-descriptor operations and native
Windows handles on **local fixed NTFS volumes with persistent ACLs**. It rejects Windows UNC/network
paths, device/extended namespaces, drive-relative paths, unsupported volumes and reparse components,
including junctions. Windows ancestor handles remain held against conflicting write/delete access;
existing incompatible handles can therefore cause a safe refusal. Private Windows temporary files
and newly created parent directories use a verified process-user DACL; an existing parent directory's
ACL is not rewritten. POSIX temporary files use mode `0600`. These are distinct from the ordinary
root/sensitive-path checks and are not a promise of success on every filesystem or sharing state.

Unsupported capability detected before HTTP returns `attachment_download_unsupported_platform`
without a request or file change. Other download failures return an error, preserve an existing
destination before publication and remove only the attempt's unpublished temporary file. Missing
parents are created only when writing a verified HTTP-200 response starts, not for 202/409 metadata.
Do not treat an error, package version or descriptor as local file success.

Registered download and staging were exercised with pinned sources and synthetic HTTP on Windows 11,
Python 3.14.2, 64-bit local NTFS: **25 planned cases, 24 passed, 0 failures, 0 errors, 1 unverified**.
The file-symlink refusal case could not run because symlink creation lacked privilege (WinError 1314);
it is not a pass. The 8.3-alias and competing parent/write/reparse branches did run. This qualifies
the tested local-NTFS scope, not every volume or privileged file-link population. Nothing was installed
or restarted; live Teams/provider behavior remains unverified. These source increments remain Draft
until review and Ready publication; a test result does not activate an installed MCP server.

## Prerequisites

- Python 3.11+
- A one-time token for `divoid-mcp onboard` (see Onboarding above), or a DiVoid API key you already have (see Configuration below)

## Configuration

**Credentials.** The environment decides where they come from, and one source is used whole. In this order: `DIVOID_MCP_URL` with `DIVOID_MCP_API_KEY`; else the file `DIVOID_MCP_CREDENTIALS` names (what `onboard` writes; the configuration then holds a path, not a secret); else the deprecated fallback file. A named file that is missing or incomplete stops the server; it does not fall back.

```
DIVOID_MCP_CREDENTIALS=/home/<you>/.divoid-mcp/credentials
```

With an API key you already have, set the two variables instead:

```
DIVOID_MCP_URL=https://divoid.mamgo.io/api
DIVOID_MCP_API_KEY=<your-key>
```

Set them in the `"env"` block of this server's entry in your MCP client configuration, e.g.:

```
claude mcp add --transport stdio --scope user divoid \
  -e DIVOID_MCP_URL=<url> -e DIVOID_MCP_API_KEY=<key> -- ~/.divoid-mcp/venv/bin/divoid-mcp
```

**Deprecated fallback.** If none of the three variables is set, the server falls back to the legacy secrets file at `~/.claude/secrets/.divoid-online` (same `Url=...` / `ApiKey=...` format). Once either variable is set, both are required and the file is not consulted at all — see `docs/install.md`'s Troubleshooting section if you hit that refusal. Existing installs keep working through the fallback, but startup logs a `WARNING` and the server's MCP instructions carry a deprecation notice — move your credentials into the `env` block above when convenient. See `docs/install.md` for full instructions.

The API key **never** appears in tool parameters, error messages, or logs. The fallback file's path may appear in error messages.

**Log level** is controlled via `DIVOID_MCP_LOG_LEVEL` (default `INFO`). Valid values: `DEBUG`, `INFO`, `WARNING`, `ERROR`. All logs go to **stderr** (stdout carries the JSON-RPC stream).

**Filesystem path containment** (`divoid_download_content`, `divoid_set_content(path=...)` and Teams byte operations) is controlled via `DIVOID_MCP_FILE_ROOT`, an `os.pathsep`-separated list of directories (`;` on Windows, `:` on POSIX). The list is frozen when the MCP server starts. If unset, the default root is the server process's working directory. A caller-supplied `path` that does not resolve inside one of these roots is rejected with `path_outside_root`; if no configured root is usable, path-bearing calls return `file_root_unusable`. `divoid_download_content` and the Teams downloads additionally publish through a private temporary file renamed over the target (an existing file is replaced, never written through a link; the published file is owner-only), refuse a read-only existing file, and need secure POSIX directory descriptors or a local Windows NTFS volume (`file_platform_unsupported` otherwise). See DiVoid **#10473** / **#10472** / **#10479**.

**Never set `DIVOID_MCP_FILE_ROOT` to `~`, `~/.claude`, or a drive root (`C:\`, `/`).** Each of those defeats the containment this variable exists to provide — a home-directory root puts `~/.claude/secrets/.divoid-online` (the exact exfiltration target the finding named) back inside the fence, and a drive root makes "contained" mean "the whole volume." If a legitimate path is rejected, add its specific directory to the list — do not widen to one of these.

**Group names** (`divoid_create_task`, `divoid_create_documentation`, `divoid_create_session_log` with `project_id`): the composites find the project's group by name. `DIVOID_MCP_TASKS_GROUP` (default `Tasks`) and `DIVOID_MCP_DOCS_GROUP` (default `Docs`) override the names for instances that call them something else. A name that matches no group, or several groups, under the project fails with an error naming the configured name and the setting. Both settings are optional and independent of the credentials.

**Credential files** are refused with `path_denied_sensitive` wherever they lie: the file `DIVOID_MCP_CREDENTIALS` names, `~/.divoid-mcp/credentials` and the legacy fallback file, each with its `.pending` and temporary sibling, also when reached through a link. A file that another agent keeps at a path this server was not told about is not recognised.

**In-root sensitive-path denial**: even a path that resolves inside a configured root is refused with `path_denied_sensitive` if any component of its resolved form names a credential-bearing or host-configuration file — `.git/**`, `.env*`, `.npmrc`, `.pypirc`, `.netrc`, `pip.conf`/`pip.ini`, `*.pem`/`*.key`/`*.pfx`/`*.p12`, `id_rsa`/`id_dsa`/`id_ecdsa`/`id_ed25519`, `.mcp.json`, `settings.json`, `settings.local.json`. This applies to both `divoid_download_content` and `divoid_set_content(path=...)` and there is no configuration override — an override would be the exfiltration/overwrite primitive this refusal exists to close. If a refusal ever names a file that is genuinely a legitimate document body, the fix is to **remove that pattern in a PR and re-measure**, never to add a bypass. A pattern must also never name a directory that can appear as an *ancestor* of a configured root (e.g. a hypothetical `.claude` pattern would break every session rooted under `.claude/worktrees/<purpose>`) -- the verdict must depend only on components *below* the matched root. See DiVoid **#10481** / **#10543**.

## Smoke tests

Run the live smoke suite against the real DiVoid instance — each tool is called once and the response shape is validated:

```bash
pip install -e .
python tests/smoke/run_all.py
```

Results print as `PASS` / `FAIL` with details. Requires `DIVOID_MCP_URL` / `DIVOID_MCP_API_KEY` in the environment, or the fallback file at `~/.claude/secrets/.divoid-online`. See `tests/smoke/README.md` for the full assertion table.

**Hermetic unit tests** pin the tool routing logic without network calls:

```bash
pip install -e ".[dev]"
pytest tests/unit/ -v
```

## Architecture

Full architecture document: `docs/architecture/phase-1.md` and DiVoid node **#695**.

Key decisions:
- **stdio transport only** — no listening port, no HTTP server mode
- **No retries** — tools that are non-idempotent (create) must not be retried blindly; the caller decides
- **No caching** — every call goes to DiVoid live; the one exception is the startup drift-canary snapshot of node #8
- **UTF-8 safety** — content is posted as `bytes` via httpx, no shell interpolation
- **Fail-closed auth** — if no usable credential source is found (neither environment variable set and no fallback file), or the environment is only partially set, the server exits non-zero immediately rather than falling back or merging sources

## API drift canary

On startup the server fetches the health endpoint and computes a SHA-256 of node #8's content, comparing it against a constant pinned in `src/divoid_mcp/version.py`. A mismatch logs a `WARNING` but does not block startup. See `docs/drift-policy.md` for the update procedure.


## Personal Teams file sends

`divoid_teams_send(format="file", send_id=<saved UUIDv4>, target=..., file_path=...)`
and `divoid_reply_message(format="file", message_id=..., reply_id=<saved nonzero UUID>, file_path=...)`
stage one contained, non-sensitive local file and then initiate native personal file consent. File input
uses the shared contained-source boundary: POSIX no-follow descriptors or retained, verified local-NTFS
Windows handles. Both passes hash the same stream and verify its fingerprint; uploads also verify the
streamed SHA256 and length before initiating the JSON operation. Unsupported filesystems return
`file-platform-unavailable`. The bounded registered local-NTFS qualification and its file-symlink limit
are described above; installed adoption and live provider acceptance remain separate. Optional
`file_name` and `file_content_type` override the basename and MIME fallback; optional text/body is a plain
purpose. File arguments cannot be combined with cards, mentions or channel thread roots. Singular legacy
replies do not send files. Bytes stream as binary, never as base64 tool text, and are not converted or executed.

REST staging is `PUT /api/teams/messages/{sendId}/file` or
`PUT /api/messages/{messageId}/replies/{replyId}/file`, under ordinary write/sender or original-recipient
authority before body processing. Multipart parts are `metadata` JSON `{name,contentType,size,sha256}`
followed by exactly one binary `file`. Use the same exact descriptor in the existing JSON operation with
`format="file"`. Staging alone performs no native send. The measured size and SHA256 must match at EOF;
name/type/size/hash, purpose and target become immutable under the UUID.

The local single-PUT ceiling is **62,586,880 bytes** (191×320KiB, below the documented60MiB fragment ceiling),
a compatibility limit rather than a platform maximum. Native consent is personal-only. Manifest
`supportsFiles`/personal scope and actual provider display, consent, upload and recipient opening still need
separate live qualification. Current December2026 native SharePoint upload URLs require nonempty tempauth;
uploads carry no bot/Graph/DiVoid bearer credential, follow no redirects and use no Graph upload-session API.

`receipt.file` reports consent, upload and final file-info stages independently. Top-level Sent requires final
Connector file-info acceptance; it does not prove opening/display. Awaiting consent stays Pending. Decline,
expiry, duplicate callbacks and repeated UUID requests never reprompt; ambiguous claimed writes become
Unknown and never automatically replay. Inspect the same saved receipt after interruption. Pending bytes
expire at most30days after staging, earlier for an expiring reply origin; decline/completion discards local
outbound bytes. Cleanup retains logical UUID receipts and never extends inbound attachment retention.
