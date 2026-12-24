---
name: jobscord-architecture-workflow
description: Use when updating or validating JobsCord architecture diagrams. Keep deployment boundaries, approval flows, and SVG edits consistent.
---

# JobsCord architecture workflow

## Branch safety

- Work only on a non-protected task branch such as `feat/*`.
- Never commit directly to `main` or `develop`.
- Do not run `git commit` as part of diagram work; leave commit creation to the user.
- Before editing, confirm the current branch and inspect the working tree.

## v1.5 architecture invariants

- Place first-stage lightweight ML (M5 / Ambient ML) in the central Docker `Ambient Service`.
- Route PC1 original-text and translation patch delivery through `RtcServer`.
- The `RtcServer` path performs DB UPSERT and SignalR broadcast.
- Place the MCP Client only in `MainServer`, where OAuth scopes and approval gates are enforced.
- Model execution as `MainServer (MCP Client) -> Docker MCP Server (OAuth scope injection) -> Google/GitHub`.
- Keep PC2 stateless and proposal-only: it must not call MCP directly.
- Show the `Approval UI -> MainServer` approval-response loop explicitly.

## Diagram editing and validation

- Prefer direct, localized edits over broad text substitution in SVG/HTML source.
- Treat repeated SVG attributes and short type tags as collision-prone. A replacement targeting `rx="6"` or `rx="2"` can modify unrelated nodes; anchor replacements with nearby IDs, labels, or full element context.
- Preserve legend arrow markers and marker definitions when changing connector geometry.
- After automated edits, inspect the affected nodes and legend manually, then run the repository's `self_check.py` and `verify_geometry.py` checks when available.
- If a check fails, fix the source and rerun all relevant checks; do not treat a partial pass as completion.

## Completion checklist

1. Confirm the work is on a task branch and no protected branch was modified.
2. Confirm all five architecture invariants are represented in the diagram.
3. Review generated SVG geometry for accidental global substitutions.
4. Verify legend arrows and connector markers render and remain semantically correct.
5. Run `self_check.py` and `verify_geometry.py` (or document why unavailable).
6. Report only the changed file paths and the validated architectural decisions; do not create a commit.
