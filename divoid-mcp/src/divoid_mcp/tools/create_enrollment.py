"""Design DiVoid #45729, section 7.2."""

from __future__ import annotations

import logging
from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import (
    ENROLLMENT,
    backend_error_text,
    make_error_content,
    map_http_error,
    map_unreachable,
    map_unreadable,
)

logger = logging.getLogger(__name__)

_TOOL_DESCRIPTION = """\
Onboard a new agent or person: create a one-time enrollment via \
POST /api/apikeys/enrollments. Pass name for a new identity, or user_id to give \
an existing one a new token (admin only; redeeming it ends that user's old keys). \
permissions defaults to read and write; admin is never granted. \
Needs the enroll or admin permission. \
Returns api_key_id, user_id, name, permissions, expires_at, token and \
onboarding_address. \
The token works once, is shown only here, and lets its holder become that user: \
give it and onboarding_address to the person who asked for it, and do not write \
the token into a node or a file. onboarding_address is the address this server \
uses; if it only works from here, such as localhost, say so to that person. \
Only an admin can withdraw the token before it expires, by deleting api key \
api_key_id through the API; no tool here does that. \
If the call gets no answer, the user may have been created all the same: a \
repeat is then refused, naming its id.\
"""


async def _execute(
    config: DivoidConfig,
    name: str | None = None,
    user_id: int | None = None,
    permissions: list[str] | None = None,
) -> dict[str, Any]:
    context = "create enrollment"
    logger.info("divoid_create_enrollment name=%r user_id=%s", name, user_id)
    body = {
        key: value
        for key, value in (("name", name), ("userId", user_id), ("permissions", permissions))
        if value is not None
    }

    try:
        result = await http_client.post_json("apikeys/enrollments", body)
    except http_client.DiVoidUnreachable as exc:
        code, msg = map_unreachable(exc, config.api_key, context, ENROLLMENT)
        logger.warning("divoid_create_enrollment err=%s", code)
        return {"isError": True, "content": make_error_content(code, msg)}

    if not result.ok:
        if result.status == 403:
            reason = backend_error_text(result.body) or "no reason given"
            code = "enrollment_not_permitted"
            msg = (
                f"{context}: DiVoid refused (403): {reason}. The key this server uses may not "
                "make this enrollment; ask an admin of the instance."
            )
        else:
            code, msg = map_http_error(
                result.status, result.body, config.api_key, context,
                "There is no user with this user_id, or the DiVoid service is too old to "
                "know enrollments.",
                if_unknown=ENROLLMENT,
            )
        logger.info("divoid_create_enrollment err=%s status=%d", code, result.status)
        return {"isError": True, "content": make_error_content(code, msg)}

    try:
        data = result.json()
        logger.info(
            "divoid_create_enrollment user_id=%d api_key_id=%d", data["userId"], data["apiKeyId"]
        )
        return {
            "api_key_id": data["apiKeyId"],
            "user_id": data["userId"],
            "name": data["name"],
            "permissions": data["permissions"],
            "expires_at": data["expiresAt"],
            "token": data["token"],
            "onboarding_address": f"{config.base_url.rstrip('/')}/onboarding",
        }
    except (ValueError, KeyError, TypeError) as exc:
        code, msg = map_unreadable(exc, config.api_key, context, ENROLLMENT)
        return {"isError": True, "content": make_error_content(code, msg)}


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_create_enrollment(
        name: str | None = None,
        user_id: int | None = None,
        permissions: list[str] | None = None,
    ) -> dict[str, Any]:
        return await _execute(config, name=name, user_id=user_id, permissions=permissions)
