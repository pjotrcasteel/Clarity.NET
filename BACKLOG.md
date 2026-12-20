# Product backlog

## Authorized — first experiment, pending product acceptance

**Candidate version:** `0.1.0-alpha.3`

**User problem:** AI-assisted PRs are difficult to understand quickly.

**Hypothesis:** a short, source-linked change report will help a developer identify review priorities faster than a raw Git diff.

### Approved scope

- A local .NET tool, targeting .NET 10 and using Git and Roslyn.
- Compare a chosen Git baseline with the current changes; make the comparison scope explicit.
- Report changed C# classes/methods, public contract changes and basic complexity deltas with relevant file/line references.
- Provide concise terminal output and an installable prerelease package. Surface unsupported/incomplete analysis rather than silently guessing.
- Feedback from alpha.1: separate likely tests from production, avoid misleading public API counts, prioritize key changes, correlate possible signature changes and keep full evidence behind optional terminal detail or expandable standalone HTML.

Target command: `clarity review --against main`.

- Feedback from alpha.2: make the HTML a human-readable implementation overview grouped by evidence-connected relationships; show concrete changed calls, conditions, source dependencies and likely test references with explicit unknowns and full evidence drilldown.

### Acceptance experiment

- Install the candidate without building the source; run it against a representative .NET PR and compare with ordinary Git review.
- Check reported facts against source; note incorrect, missing or noisy findings, and whether it speeds up comprehension.
- Collect time saved, clarity, useful discoveries and whether the owner would voluntarily use it again.
- Decide: accept, revise, remove, or stop. No numerical usefulness threshold substitutes for the owner's decision.

### Non-goals

AI/MCP integration, dashboards, business-flow inference, databases, distributed analysis, public NuGet publication and speculative extension frameworks. Future ideas may be considered only after feedback.

**Status:** implementation authorized; candidate requires independent review and owner usefulness feedback. No next iteration is authorized.
