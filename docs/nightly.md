# Nightly Builds & CI

NetStar uses centralized versioning in **`Directory.Build.props`** and GitHub Actions workflows for continuous integration and automated nightly pre-releases.

## Versioning

`Directory.Build.props` defines the base product metadata and `<VersionPrefix>0.1.0</VersionPrefix>` with `IncludeSourceRevisionInInformationalVersion=true`.

Local builds display `0.1.0` (with optional git revision), while nightly builds pass:

```bash
-p:VersionSuffix=nightly.YYYYMMDD -p:SourceRevisionId=<short-sha>
```

The resolved `AssemblyInformationalVersion` is displayed in the Splash Screen and Main Window title bar.

## Workflows

- **`.github/workflows/ci.yml`** — Runs on every push and pull request to `main`: restores, builds in `Release`, and executes `tests/NetStar.Tests`.
- **`.github/workflows/nightly.yml`** — Runs daily at `03:00 UTC` (and via manual `workflow_dispatch`):
  - Publishes self-contained builds for **`linux-x64`**, **`win-x64`**, and **`osx-arm64`**.
  - Runs a plugin smoke check ensuring all 12 built-in plugins include their `manifest.json` in `plugins/`.
  - Packages archives (`.tar.gz` / `.zip`), generates `SHA256SUMS.txt`, and updates the rolling **`nightly`** GitHub Pre-release.

## Manual Local Publish

```bash
dotnet publish src/NetStar.Desktop/NetStar.Desktop.csproj \
  -c Release \
  -r linux-x64 \
  --self-contained true \
  -p:VersionSuffix=nightly.$(date -u +%Y%m%d) \
  -o publish/linux-x64
```

## Known Nightly Limitations

- **Windows OS keystore**: `OsSecretStore` does not yet integrate with Windows Credential Manager / DPAPI. Passwords are not stored in plaintext; users are prompted when connecting.
- **IBM Db2**: Requires an optional external plugin.
