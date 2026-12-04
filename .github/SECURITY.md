# Security policy

## Supported versions

Only the latest release receives fixes.

## Reporting a vulnerability

If you find a security issue in RageForge itself (for example a crash or code execution when
opening a crafted file, or a problem with the update check), please report it privately through
GitHub's "Report a vulnerability" button on this repository, or contact the maintainer through
GitHub. Include steps to reproduce using synthetic files only.

## Out of scope

- Requests for, or reports containing, game encryption keys or ways to decrypt or bypass the
  protection of game files.
- Reports that include game files or extracted content.

## Updates

At startup the GUI asks the GitHub API over HTTPS for this repository's releases and looks for a
newer release of this edition (`v` tags; the Goose port's `goose-v` releases are skipped). When one
exists, the Settings menu and a badge in the top bar offer it; nothing is downloaded until you choose
it. Choosing it downloads the release's `RageForge-gui-win-x64.zip` from GitHub over HTTPS and
unpacks it; a second choice, Apply Update & Restart, copies it over the installation after the
program exits and starts it again. The archive is not signed: HTTPS to GitHub is the integrity check.
Run from a git checkout, the update instead runs `git pull --ff-only` on the checkout's branch and
rebuilds with `dotnet build`.
