"""The partial_state answers of a composite create whose node exists and a later step did not."""

from __future__ import annotations

from typing import Any

from ..errors import DATABASE_BUSY, OUTCOME_UNKNOWN, make_error_content


def step_error(node_id: int, step: str, detail: str, failed: str) -> dict[str, Any]:
    """Answer with `failed`, unless `detail` says the step can be repeated or its outcome is open."""
    if detail.startswith(f"{OUTCOME_UNKNOWN}:"):
        failed = (
            f"Node #{node_id} was created, but the outcome of {step} is unknown: {detail} "
            f"Any later step was not attempted. Do not create the node again: read node "
            f"#{node_id} and its links, then do only what is missing."
        )
    elif detail.startswith(f"{DATABASE_BUSY}:"):
        failed = (
            f"Node #{node_id} was created, but {step} was not carried out: {detail} "
            f"Any later step was not attempted. Do not create the node again: repeat only "
            f"{step}, then do what is still missing."
        )
    return {"isError": True, "content": make_error_content("partial_state", failed)}


def content_step_error(node_id: int, code: str, msg: str, failed: str) -> dict[str, Any]:
    """The answer for a content POST which did not succeed."""
    return step_error(node_id, "the content POST", f"{code}: {msg}", failed)


def link_step_error(
    node_id: int, target: int, made: list[int], code: str, msg: str, failed: str
) -> dict[str, Any]:
    """The answer for a link POST which did not succeed."""
    step = f"linking to #{target} (links made so far: {made})"
    return step_error(node_id, step, f"{code}: {msg}", failed)
