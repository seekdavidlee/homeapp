---
title: HomeApp development and contributing
description: Navigate the source, run tests, contribute changes, and publish releases.
---

## Set up local development

Follow the [local .NET quick start](../README.md#run-locally-with-net) to run
HomeApp from the project root, or [run it with Docker](../README.md#run-with-docker).

Local builds show `Version development` in the footer unless you explicitly
set a build version. The same footer appears on the PIN sign-in page.

The build automatically disables SourceLink in SHA-256 Git checkouts because
the SDK's GitHub SourceLink provider rejects 64-character commit IDs.

## Find your way around the C# source

The [app entry point](../src/Program.cs) is at the root of `src`. The other
C# files are grouped by feature:

* [Settings](../src/Settings) loads app configuration; [Authentication](../src/Authentication) handles PIN sign-in.
* [Cameras](../src/Cameras) monitors devices and provides live video.
* [Actions](../src/Actions) contains work triggered by camera events, such as playing a chime or uploading a recording.
* [Recordings](../src/Recordings) handles capture, playback, and recording-specific blob access.
* [Storage](../src/Storage) contains blob helpers shared by recordings and database backups.
* [Calendar](../src/Calendar), [Reminders](../src/Reminders), [Thermostats](../src/Thermostats), and [Weather](../src/Weather) contain dashboard feature logic outside the UI.
* [Data](../src/Data) owns persistence, including saved action settings and bindings. See the [SQLite migration design](./database-migrations.md) for schema changes.

### Work on Blazor components

Keep component markup, bindings, and rendering templates in
[Components](../src/Components). Put parameters, state, event handlers, and
lifecycle methods in the matching `.razor.cs` partial class in the `HomeApp`
namespace instead of using `@code` or `@functions` blocks.

## Run automated tests

Put new external services behind interfaces and inject them into the
code that owns the business rules. Test those rules with fake
implementations. The recording upload tests do not need Azure credentials
or a network connection.

Run the .NET tests from the project root:

```shell
dotnet test tests/HomeApp.Tests.csproj
```

With Node.js, run the JavaScript camera rotation tests:

```shell
node --test tests/CameraRotation.test.cjs
```

GitHub Actions runs the unit tests on every branch push. Release Promotion
runs the same tests against the merged commit and requires them to pass
before tagging the release or building its container image.

## Implement an issue, commit changes, and open a pull request

These skills use PowerShell 7.4+ scripts. Working with issues or pull requests
also requires authenticated GitHub CLI (`gh`).

Run `/create-issue-branch 17 feature dashboard-camera-rotation` to create a
local branch from the selected release tip. Issue branches use
`<type>/<issue-number>-<slug>` with a lowercase hyphenated slug and a
49-character limit for the full name. The allowed types are `feature`, `fix`,
`doc`, and `refactor`. The skill asks you to choose a release base when there
isn't exactly one active release.

Run [`/implement-issue 17`](../.github/skills/implement-issue/SKILL.md) to
implement the issue, update affected docs, and run focused checks before local
review. It uses the issue branch workflow for new work. To resume, keep the
original branch name, release base, and starting commit from branch creation.
Implementation stops before commits, pushes, or PR creation.

In Copilot, run `/commit-and-push` to review selected task files, preview the
commit and destination, and commit and push after approval. Unrelated changes
stay local. For issue work, pass the verified issue number so the commit
includes a `Refs #<number>` line.

Run `/create-pull-request` to preview and open a PR from the published branch,
or reuse its existing PR. Feature work targets the active release branch;
if the base is ambiguous, the skill asks you to choose. Release branches
target `main`. Approval for a new non-draft PR also covers requesting and
waiting for a Balanced GitHub Copilot review. If Copilot leaves comments or
raises findings, the skill assesses them and leaves the PR open. If the
review comes back clean, the skill squash-merges if GitHub's merge
requirements are met. Draft and reused PRs do not enter this workflow.

## Publish a release

In Copilot, run [`/create-release 1.2.3`](../.github/skills/create-release/SKILL.md)
to preview and prepare a release branch, or `/create-release patch` to bump
the latest stable tag. After confirmation, the skill commits the version to
[VERSION.txt](../VERSION.txt) and pushes the branch without opening a pull
request.

Run `/create-pull-request` to open a pull request from a branch in this
repository named `release/MAJOR.MINOR.PATCH`, such as `release/1.2.3`, into `main`. Merging
it runs Release Promotion. The workflow builds the Docker image from the merged
commit and smoke-tests its `/dashboard` page before publishing the image to
GitHub Container Registry as `ghcr.io/<owner>/<repository>:1.2.3` and creating the
GitHub Release `1.2.3`. The image embeds the release tag as its build version,
and the smoke test verifies that the dashboard footer shows it.
The release includes a `deployment-manifest.json` with the exact image digest.

The workflow uses the built-in `GITHUB_TOKEN` to publish the release and
container package. No camera credentials are needed in GitHub Actions.
When running a published image, pass the same runtime variables as for a
[local image](../README.md#run-with-docker).
