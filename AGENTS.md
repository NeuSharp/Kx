# Repository principles

## Build and CI

- Keep projects independently buildable, testable and releasable.
- Select projects by pull request title. Validate affected projects and their dependents.
- Use MSBuild as the source of truth for projects and dependencies.
- Use NUKE and C# for build automation and Git hooks. Do not add shell scripts.
- Share validation logic between local development and CI.
- Skip builds and tests for documentation-only changes.
- Never bypass or weaken verification.

## Code and documentation

- Code is documentation. Do not create standalone documentation.
- Write concise, accurate C# XML comments that explain behavior beyond the signature.
- Keep comments and tests consistent with the implementation.
- Use English throughout the repository.
