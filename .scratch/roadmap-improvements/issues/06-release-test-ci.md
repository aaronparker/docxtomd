# Run automated tests in release CI

Status: resolved

## Problem

The release workflow builds, publishes, and smoke-tests x64 and ARM64 outputs but does not run the core test suite.

## Proposed behavior

- Run `dotnet test` on the test project before release assets are packaged.
- Cache restored NuGet dependencies where practical.
- Fail the build on test failures.
- Publish test results for GitHub Actions review.
- Keep x64 and ARM64 packaging behavior unchanged.

## Acceptance

- A test failure prevents release assets from being uploaded or published.
- CI uses the same .NET 10 SDK selection as the local build workflow.
- Test results are visible in Actions, even when other matrix jobs fail.
- The existing unpackaged launch smoke test remains in place.
- A manual release cannot create or update assets when tests fail.
