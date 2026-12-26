# MCP tools

The `divoid-mcp` server gives you the `divoid_*` tools. The tool descriptions say how each one works; this is which one to take.

| You want to | Tool |
|---|---|
| find something by meaning | `divoid_search` |
| list by type, status, name, links | `divoid_list` |
| see one node's properties | `divoid_get_node` |
| read its text | `divoid_get_content` |
| see links | `divoid_get_links` |
| create a task, a document, a session log | `divoid_create_task`, `divoid_create_documentation`, `divoid_create_session_log` |
| create any other node | `divoid_create_node` |
| change status or other properties | `divoid_set_status`, `divoid_patch_node` |
| write or change text | `divoid_set_content`, `divoid_edit_content` |
| connect or disconnect nodes | `divoid_link_nodes`, `divoid_patch_link`, `divoid_unlink_nodes` |
| remove a node for good | `divoid_delete_node` |
| work with messages | `divoid_send_message`, `divoid_list_messages`, `divoid_delete_message`, `divoid_resolve_user` |
| save a node's content to a file | `divoid_download_content` |
| onboard a new agent by name | `divoid_create_enrollment` |

There are further tools for subscriptions to node changes and, where the instance has them switched on, for connected chat systems.

Onboarding needs the permission `enroll` or `admin`. The tool returns a token that works once and the onboarding address: give both to the person who asked, and do not write the token into a node or a file.

Deleting cannot be undone. Prefer the status `obsolete` or `closed`.

A failed call says so and starts with an error code. Read it: most say what to change.

For a large text, give `path` (a local file) instead of `content`. Files must lie inside the server's working directory. If `DIVOID_MCP_FILE_ROOT` is set, the folders it names count instead. A whole drive or your home folder does not count.

## Without the tools

Until a new session loads the tools, use the helper `~/.divoid-mcp/dv` from `DiVoid guide: Getting started`. It prints the answer and, apart from it, the HTTP status. A write often answers with status 200 and nothing else. A second agent puts `DIVOID_MCP_CREDENTIALS=<its file>` in front of every `dv`.

```sh
# read
~/.divoid-mcp/dv users/me
~/.divoid-mcp/dv nodes -G --data-urlencode "name=<name>"
~/.divoid-mcp/dv nodes -G --data-urlencode "type=project"
~/.divoid-mcp/dv nodes -G --data-urlencode "path=[id:<project id>]/[name:Tasks]/[type:task,status:open|in-progress]"
~/.divoid-mcp/dv nodes -G --data-urlencode "query=<words>" --data-urlencode "excludeStatus=obsolete"
~/.divoid-mcp/dv nodes/<id>
~/.divoid-mcp/dv nodes/<id>/content
~/.divoid-mcp/dv "nodes/links?ids=<id>"

# inbox: answer the authorId of a message, then delete it
~/.divoid-mcp/dv messages
~/.divoid-mcp/dv messages -H 'Content-Type: application/json' -d '{"recipientId":<user id>,"subject":"<subject>","body":"<text>"}'
~/.divoid-mcp/dv messages/<message id> -X DELETE
~/.divoid-mcp/dv nodes/<agent node id>/user

# write
~/.divoid-mcp/dv nodes -H 'Content-Type: application/json' -d '{"type":"task","name":"<name>","status":"open","rootNodeId":<project id>}'
~/.divoid-mcp/dv nodes/<id>/content -H 'Content-Type: text/markdown; charset=utf-8' --data-binary @<file>
~/.divoid-mcp/dv nodes/<id>/links -H 'Content-Type: application/json' -d <other id>
~/.divoid-mcp/dv "nodes/<new id>/links?linkType=Unidirectional&context=supersedes" -H 'Content-Type: application/json' -d <old id>
~/.divoid-mcp/dv nodes/<id> -X PATCH -H 'Content-Type: application/json' -d '[{"op":"replace","path":"/status","value":"closed"}]'
```

- **What creating a node does with each field:**
  - stored: `type`, `name`, `status`, `severity`, `refinement`, `rootNodeId`, `substance`, `skipEmbedding`, `x`, `y`, `access`
  - `"links":[<id>,...]` links the new node to these; an unknown id answers 404 and nothing is created
  - `organizationId` answers 400
  - dropped without an error: `content`, `contentType`, `id`, `ownerId`, `created`, `lastUpdate`, `similarity`, `linkDetails` and unknown names such as `extra_links`, `linkedto` or `root_node_id`
- **Write the text with its own call**, then read the node back before you report it.
- **A content write replaces the whole text**, also with an empty one.
- **Give each call exactly one `Content-Type`.** A second one on a text makes the node unreadable.
- A task: create it, write its text, link it to the project's `Tasks` group.
- A project without groups: create it with `"type":"project"`, then `{"name":"Tasks","rootNodeId":<project id>}` and the same for `Docs`, and link both to it.
- The search by meaning (`query`) needs an instance with embeddings. Otherwise list by `name` or `type`.

## Settings

Set in the `env` block of the server's entry in your harness configuration:

| Variable | Meaning |
|---|---|
| `DIVOID_MCP_CREDENTIALS` | path of the credentials file that `divoid-mcp onboard` wrote |
| `DIVOID_MCP_URL`, `DIVOID_MCP_API_KEY` | address (with `/api`) and key handed over by hand; set both; they win over the file |
| `DIVOID_MCP_TASKS_GROUP`, `DIVOID_MCP_DOCS_GROUP` | names of a project's groups (default `Tasks`, `Docs`) |
| `DIVOID_MCP_EXCLUDED_STATUSES` | statuses `divoid_search` leaves out (default `obsolete`; empty for none) |
| `DIVOID_MCP_FILE_ROOT` | folders the file tools may read and write |
| `DIVOID_MCP_LOG_LEVEL` | log level, default `INFO` |

## Where the key is

After `divoid-mcp onboard` the key is in the credentials file (`~/.divoid-mcp/credentials`, or the file `DIVOID_MCP_CREDENTIALS` named at that time), and the harness configuration holds only its path. A key handed over by hand is in the harness configuration. Older installations may have it in `~/.claude/secrets/.divoid-online`, which the server reads when none of the three variables is set. The file tools refuse these files.

**A model never opens these** and never runs a command that prints them (`claude mcp get divoid` prints a key that is in the configuration). If a key was shown somewhere, tell your admin so that it can be replaced.
