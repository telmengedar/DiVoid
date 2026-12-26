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
