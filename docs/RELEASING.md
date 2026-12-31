# Releasing a new version

1. In `Directory.Build.props`, raise `Version`. Check that `UpdateRepository` is this repository. Installed copies keep asking the address they were built with.
2. Add the changes to `CHANGELOG.md`.
3. Run the tests and build the installer, as described in [BUILDING.md](BUILDING.md).
4. On GitHub, create a release. Its tag must be `v` and the version, for example `v1.0.1`.
5. Attach `ClipThat-Setup-<version>.exe` without renaming it, and publish the release as the latest one, not as a pre-release.

Installed copies find it within about a day. They only install a file with exactly that name, from this repository, whose SHA-256 matches the one GitHub lists.
