---
name: prepare-pull-request
description: Inspect a branch, validate its changes, identify unrelated edits, and prepare a structured pull request summary. Use before opening or updating a pull request.
disable-model-invocation: true
allowed-tools:
  - "Bash(git status *)"
  - "Bash(git diff *)"
  - "Bash(git log *)"
  - "Bash(dotnet build *)"
  - "Bash(dotnet test *)"
---

# Pull Request Preparation

Original task: $ARGUMENTS

## Process

1. Inspect the branch against `master`, including uncommitted and untracked files:

   ```bash
   git status --short
   git log master..HEAD
   git diff master...HEAD
   ```

2. Compare the change with the original task. Take the task from the arguments above, then this conversation, then the commit messages. If it's still unclear, ask.
3. Identify unrelated, generated, or accidental modifications, including any audio files (tests must never use real music).
4. Scan the diff for tokens and other secrets. If you find one, warn the user before anything else.
5. Run the required checks and record each result:

   ```bash
   dotnet build MusicQuality.slnx
   dotnet test MusicQuality.Core.Tests/MusicQuality.Core.Tests.csproj
   ```

   If the build reports locked files, MusicQuality is still running. Report that check as not completed.

6. Identify user-visible behavior and compatibility impact. Treat a change as breaking if it changes the CSV columns or M3U format, removes or renames a saved setting, or changes a public `MusicQuality.Core` type.
7. Identify release needs. Raising `<Version>` in `Directory.Build.props` on `master` publishes a GitHub release.
8. Draft a concise title and pull request description. The title follows Conventional Commits, using the types and scopes in the `commit-message` skill.

## Output

Include every section, and write "None" when one doesn't apply.

- Proposed title
- Problem
- Solution
- Important implementation details
- User-visible changes
- Tests and validation
- Migration or release notes
- Risks and follow-up work
- Unrelated changes to remove

## Constraints

- Do not push, commit, or open the pull request without approval.
- Do not claim a check passed unless it was run.
