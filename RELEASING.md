# Releasing the SideMap app

A pushed tag publishes the release. `.github/workflows/release.yml` tests, builds, zips and uploads it. Nothing is built or uploaded by hand.

## Pick the number

`x.y.z`. A fix bumps z (0.1.0 to 0.1.1). Anything new bumps y (0.1.1 to 0.2.0).

## Bump

Every release:

- `<Version>` in `src/SideMapApp/SideMapApp.csproj`. The tag must match it.

Only when the strip's layout changes (a byte added, moved or read differently), up by one:

- `Strip.Version` in `src/SideMapApp/Strip.cs`. The tests read it, so nothing else here changes.
- The addon's `VERSION`, its test and its README (see SideMap's `RELEASING.md`). Release both the same day. Both tag messages say to update both.

## Release

1. `dotnet test`. It includes the refresh test, which the workflow skips because the build machine's display can't pass it. Commit and push.
2. Optional dry run: Actions, Release, Run workflow. It tests, builds and zips but doesn't release. The zip is kept on the run. Download it and run `SideMap.exe` once.
3. Tag with what changed, for players. The message becomes the notes, so no lines starting with `#`, because git drops them. Use `-` lists.
   ```
   git tag -a v0.2.0 -m "What changed"
   git push origin v0.2.0
   ```
   Leave out `-m` and git opens an editor for longer notes.
4. Check the release at github.com/slgoodrich-dev/SideMapApp/releases: notes, footer, `SideMapApp-0.2.0-win-x64.zip`.

The workflow publishes nothing if the tag doesn't match the csproj, the tag has no message, or a test fails.

## When it goes wrong

- **Workflow failed, nothing published:** delete the tag, fix, commit, tag again.
  ```
  git push origin :refs/tags/v0.2.0 && git tag -d v0.2.0
  ```
- **Published, wrong notes:** `gh release edit v0.2.0 --notes-file notes.md`
- **Published, broken:** release the fix as the next z. Only pull a release nobody should keep (`gh release delete v0.2.0 --cleanup-tag --yes`), and don't reuse its number.
