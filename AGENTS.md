# Release policy

When a new version is ready, publish it to GitHub Releases after the relevant checks pass. The user has authorized this; do not leave a working version only in the local installation or on main.

Bump src/OSTROVOK/DesktopIsland.csproj, update RELEASE_NOTES.md, and push the checked changes to main. The release workflow checks both media adapters and the packaged application before publishing the portable ZIP and SHA-256. Verify the public release assets and report any failed or incomplete validation. Never overwrite an existing version: use a new version number for further changes.

Keep the current public release title `OSTROVOK`. When a new release is published, restore the previous release title to `OSTROVOK <version>`. Keep numbered tags, archive names and internal application versions for updater compatibility. Application sources belong in `src/OSTROVOK`; root build/check scripts remain the supported entry points.
