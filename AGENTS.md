# Repository principles

## Build and CI

- Keep projects independently buildable, testable and releasable.
- Select projects by pull request title. Validate affected projects and their dependents.
- Use MSBuild as the source of truth. Keep CI orchestration minimal.
- Skip builds and tests for documentation-only changes.

## Code and documentation

- Code is documentation. Do not create standalone documentation.
- Write concise, accurate C# XML comments that explain behavior beyond the signature.
- Keep comments and tests consistent with the implementation.
- Use English throughout the repository.
