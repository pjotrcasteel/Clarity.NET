# Product backlog

## Awaiting owner approval — first experiment

**Proposed version:** `0.1.0-alpha.1`

**User problem:** AI-assisted PRs are difficult to understand quickly.

**Hypothesis:** a short, source-linked change report will help a developer identify review priorities faster than a raw Git diff.

### Proposed scope

- A local .NET tool, targeting .NET 10 and using Git and Roslyn.
- Compare a chosen Git baseline with the current changes; make the comparison scope explicit.
- Report changed C# classes/methods, public contract changes and basic complexity deltas with relevant file/line references.
- Provide concise terminal output and an installable prerelease package. Surface unsupported/incomplete analysis rather than silently guessing.

Illustrative target usage (not an existing command): `clarity review --against main`.

### Acceptance experiment

- Install the candidate without building the source; run it against a representative .NET PR and compare with ordinary Git review.
- Check reported facts against source; note incorrect, missing or noisy findings, and whether it speeds up comprehension.
- Collect time saved, clarity, useful discoveries and whether the owner would voluntarily use it again.
- Decide: accept, revise, remove, or stop. No numerical usefulness threshold substitutes for the owner's decision.

### Non-goals

AI/MCP integration, dashboards, business-flow inference, databases, distributed analysis, public NuGet publication and speculative extension frameworks. Future ideas may be considered only after feedback.

**Status:** proposed only; repository foundation review is the current task. Product implementation requires a new owner authorization.
