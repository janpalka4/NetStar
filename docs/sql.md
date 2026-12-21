# SQL Explorer & Query Editor (`NetStar.Plugin.Sql`)

NetStar IDE provides a modular, multi-dialect SQL Explorer and Query Editor implemented as a standalone plugin (`plugins/NetStar.Plugin.Sql`), strictly referencing only `NetStar.Sdk`.

---

## Architecture

| Layer | Key Types | Responsibility |
|---|---|---|
| `NetStar.Sdk` | `SqlDialectId`, `DatabaseConnectionProfile`, `IDatabaseProvider`, `IDatabaseConnection`, schema DTOs, `SqlExecutionPlanNode`, diff models | Minimal, backward-compatible contracts with zero UI or DB driver dependencies. |
| `NetStar.Core` | `DatabaseConnectionService`, `SqlQuerySafetyAnalyzer`, `SqlExportService`, `SqlDiffEngine`, `SqlCommandIds` | Connection lifecycle, secret-stripped persistence (`.ns/sql-connections.json`), Safe Mode checks, CSV/JSON streaming export, and schema/data diffing. |
| `NetStar.Avalonia` | `SqlExplorerPanel`, `SqlConnectionDialog`, `SqlResultsGridControl`, `SqlEntityDesignerControl`, `SqlErDiagramControl`, `SqlExecutionPlanControl`, `SqlDiffControl`, `SqlSafeModeDialog` | Theme-aware shadcn UI components using `{DynamicResource ...}` semantic tokens exclusively. |
| `NetStar.Plugin.Sql` | `SqlPlugin`, `ISqlDialect` (6 dialects), `SqliteDatabaseProvider`, `OptionalAdoNetDatabaseProvider`, `SqlLanguageProvider`, `DdlGenerator`, `ExecutionPlanParser`, `SqlSchemaCache` | Built-in SQLite native driver, optional dynamic ADO.NET providers, layered highlighting, semantic completion, formatting, and plan parsing. |

---

## Supported Dialects & Licensing (MPL 2.0)

| Dialect | Driver / Package | License | Distribution |
|---|---|---|---|
| **SQLite** | Built-in `libsqlite3` P/Invoke (or `Microsoft.Data.Sqlite`) | Public Domain / MIT | Built-in |
| **PostgreSQL (PL/pgSQL)** | `Npgsql` | PostgreSQL License | Optional dynamic load |
| **T-SQL (SQL Server / Azure SQL)** | `Microsoft.Data.SqlClient` | MIT | Optional dynamic load |
| **MySQL / MariaDB** | `MySqlConnector` | MIT | Optional dynamic load |
| **PL/SQL (Oracle)** | `Oracle.ManagedDataAccess.Core` | Oracle FUTC (proprietary) | Optional dynamic load (keep notices) |
| **IBM Db2 (LUW / iSeries / z/OS)** | `Net.IBM.Data.Db2` | IBM Proprietary | Optional plugin (`NetStar.Plugin.Sql.Db2` `.nspkg`) |

> Do **not** substitute Oracle `MySql.Data` (GPLv2) for `MySqlConnector` (MIT).

---

## Features

- **Object Explorer (`sql.explorer`)**: Connections → Databases → Schemas → Tables / Views / Procedures with live filter and direct actions (**Data**, **Design**, **ER Diagram**, **Diff**).
- **Query Editor**: Two-layer highlighting (dialect lexer + schema-aware semantic override), schema-aware autocompletion (tables, views, columns, FK `ON` join suggestions), diagnostics (including `SQL101` warning for `UPDATE`/`DELETE` without `WHERE`), and dialect-aware formatting.
- **Interactive Results Grid (`sql.results`)**: Pagination, inline cell editing, add/delete rows, batch **Apply Changes**, **Auto-commit / Manual commit** (`Commit`/`Rollback`), and streaming **CSV / JSON** export.
- **Safe Mode**: Token-level `SqlQuerySafetyAnalyzer` ignores comments and string literals and prompts before running `UPDATE`/`DELETE` without `WHERE`, `TRUNCATE`, or `DROP TABLE`.
- **Entity Designer**: Column, primary key, auto-increment, foreign key, and index editor with live dialect DDL preview.
- **ER Diagrams**: `DrawingContext` canvas with automatic FK layout, table dragging, zoom (`Ctrl+wheel`), pan, hover relationship highlighting, live theme updates, and export to standalone **SVG** or interactive self-contained **HTML** (`SqlErDiagramExporter`).
- **Execution Plan (`sql.plan`)**: Unified tree visualizer for PostgreSQL JSON, MySQL JSON, T-SQL `SHOWPLAN_XML`, SQLite `EXPLAIN QUERY PLAN`, Oracle `DBMS_XPLAN`, and Db2 `EXPLAIN` with bottleneck warnings.
- **Schema & Data Diff (`sql.diff`)**: Compares schemas or table datasets by primary key and generates migration DDL or sync DML scripts.

---

## Credentials & Security

Plaintext `Password=` / `Pwd=` values are stripped before saving `.ns/sql-connections.json`. Use `${ENV:VAR_NAME}` placeholders in connection strings to reference secrets from environment variables.

---

## Tests

- `tests/NetStar.Tests/SqlFeatureTests.cs` covers `SqlQuerySafetyAnalyzer`, `SqlExportService`, `SqlDiffEngine`, and `DatabaseConnectionService` credential stripping.
