# Optional IBM Db2 Plugin (`NetStar.Plugin.Sql.Db2`)

IBM Db2 support is intentionally kept out of the base NetStar distribution to keep the core open-source package small and free of proprietary native `clidriver` binaries.

## Installing IBM Db2 Support

1. Obtain the `Net.IBM.Data.Db2` NuGet package (replacing the legacy `IBM.Data.Db2.Core` package).
2. Package `manifest.json`, `IBM.Data.Db2.dll`, and the platform-specific `clidriver/` folder into `NetStar.Plugin.Sql.Db2.nspkg` (or extract directly into `plugins/NetStar.Plugin.Sql.Db2/`).
3. If connecting to **Db2 for z/OS** or **IBM i (AS/400)**, place your licensed **Db2 Connect** `.lic` file inside `clidriver/license/`.
4. Restart NetStar IDE — the `IBM Db2 (LUW / iSeries / z/OS)` provider inside `NetStar.Plugin.Sql` will detect `IBM.Data.Db2` automatically.
