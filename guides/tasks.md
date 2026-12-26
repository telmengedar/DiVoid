# Tasks

A task is a node of type `task` that says what is to be done. It always lives in the `Tasks` group of a project, also a single small one. If no project fits or none exists, create one first.

## Projects and their groups

The task tool needs a project with a group named `Tasks`, and the documentation tools need a group named `Docs`. A fresh instance has neither. Look before you make one:

```
divoid_list(type=["project"])
```

To create a project with its two groups:

```
divoid_create_node(name="<project name>", type="project", content="<what the project is>")
divoid_create_node(name="Tasks", extra_links=[<project id>], root_node_id=<project id>)
divoid_create_node(name="Docs", extra_links=[<project id>], root_node_id=<project id>)
```

The groups have no type and no content. Each project has exactly one group of each name; a second one makes the tools refuse. If an instance uses other names, the MCP settings `DIVOID_MCP_TASKS_GROUP` and `DIVOID_MCP_DOCS_GROUP` name them.

These are tool calls. Without the tools, do not send their arguments as JSON to the API: its fields differ, and it refuses `content` and unknown names with 400. Use the calls under "Without the tools" in `DiVoid guide: MCP tools`.

## Life of a task

| Status | Meaning |
|---|---|
| `new` | a quick note, to be written out later |
| `open` | described well enough to start |
| `in-progress` | somebody is working on it |
| `closed` | done, or dropped with a reason |

Create one:

```
divoid_create_task(name="...", project_id=<project id>, content="...")
```

It starts as `open`. A body is required unless the status is `new`. Write what is wanted, why, and how one will know it is done. Somebody without your context has to be able to start from it.

## Working on one

1. Find open work: `divoid_list(path="[id:<project id>]/[name:Tasks]/[type:task,status:open|in-progress]")`.
2. Read the task and what it links to (`divoid_get_content`, `divoid_get_links`).
3. Set `divoid_set_status(id, "in-progress")` before you start, so that nobody does it twice.
4. Record findings and decisions on the task as you go. Stopping before it is done? It stays `in-progress`; write what is missing.
5. When done, add the outcome to the body (what was done, where to see it), then `divoid_set_status(id, "closed")`.

Found something else that needs doing? Create a task for it and link it to where you found it.
