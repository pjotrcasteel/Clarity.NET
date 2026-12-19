# Clarity.NET

Make AI-assisted software easier for humans to understand, review and maintain.

Clarity.NET aims to help developers understand meaningful code changes, challenge unnecessary complexity and eventually help information analysts understand business behaviour through source-linked evidence, not generated documentation volume.

## First experiment

The proposed first installable release, `0.1.0-alpha.1`, will answer one question: **does Clarity help a developer understand a .NET pull request faster than a Git diff alone?**

See [BACKLOG.md](BACKLOG.md) for the proposed scope and acceptance experiment. No executable product exists yet.

## How we work

Small, independently useful increments; local-first analysis; no mandatory AI provider; concise evidence-backed documentation. The product owner tests each candidate and determines what happens next. We prefer simple solutions and will remove features that do not earn their place.

Three roles support this workflow:

- [Orchestrator](agents/orchestrator.md): clarify value, scope and delivery.
- [Builder](agents/builder.md): implement, test and package.
- [Independent reviewer](agents/reviewer.md): challenge changes and verify evidence.

See [AGENTS.md](AGENTS.md) for the shared working agreement and [CHANGELOG.md](CHANGELOG.md) for release history.

MIT licensed. The project is independent of EngineeringOS and any AI provider.
