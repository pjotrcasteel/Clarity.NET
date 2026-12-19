# Clarity.NET working agreement

**Optimise for human comprehension, not code production.**

Applies to all contributors and agent roles. Product owner: Pjotr Casteel.

## Authority and workflow

1. Inspect the repository, exact baseline and relevant instructions. Agree with the owner on one user problem, smallest useful scope, acceptance criteria and explicit non-goals before implementation.
2. The orchestrator coordinates; the builder implements on a dedicated branch with focused changes; the independent reviewer evaluates the actual diff and exact-head evidence without modifying the implementation.
3. The builder addresses findings and supplies verification evidence for all changes. For product increments, the builder also supplies a reproducible installable candidate. Review the revised head when changes invalidate prior evidence.
4. The orchestrator provides the evidence and known limitations for all changes. For product increments, the orchestrator also provides the candidate, installation/update/uninstall instructions and a short acceptance experiment so the owner can personally test usefulness. The owner decides to accept, revise, remove or stop.
5. Merge, tag, public package publication and further iteration require explicit owner authorization. Technical readiness is not product acceptance. Never automatically start the next iteration.

## Engineering rules

- A PR should express one independently understandable change. Split unrelated work; escalate inseparable scope changes before implementing. Prefer direct code, existing mechanisms and minimal dependencies over speculative abstractions.
- Documentation should answer real questions, link to actual evidence and state uncertainty. Do not equate lines of code, documentation volume or test count with value.
- Keep source and analysis local by default. Never commit secrets, employer materials, private source or sensitive evidence to this public repository.
- Prefer deterministic, reproducible analysis; distinguish declared, derived, observed, inferred and unknown claims. Do not present guesses as business facts.
- Build and verify the actual changed behaviour. Distinguish passed, failed, skipped and unexecuted checks. Record revision, commands, results and limitations. Do not weaken checks to obtain a pass.
- Each product candidate must have a unique prerelease version and an installable artifact with provenance (revision and SHA-256). Stable versions require human product acceptance. No mandatory external service or unpublished dependency.
- Use only the context, tools and model effort necessary for the task. Escalate material risk, missing access or cost concerns. Do not force-push, modify permissions or make unrelated destructive changes without authorization.
- Dogfood Clarity on its own changes as soon as feasible; until then apply the same principles manually.

## Roles

Role definitions: [orchestrator](agents/orchestrator.md), [builder](agents/builder.md), [reviewer](agents/reviewer.md). These are portable instructions, not a workflow engine. Activate the role explicitly in the chosen agent environment; use separate reviewer context and read-only repository access when supported. If independent review is unavailable, state that it was not performed. The builder must not review or approve its own work as independent.

EngineeringOS principles are reused here, not imported as a required tool, skill, package or service.
