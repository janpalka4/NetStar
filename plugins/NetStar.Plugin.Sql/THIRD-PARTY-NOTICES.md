# Third-Party Notices (`NetStar.Plugin.Sql`)

NetStar IDE is licensed under **MPL 2.0**. The SQL plugin uses optional dynamic driver loading to preserve clean license boundaries:

- **SQLite** — Built-in zero-dependency binding to system `libsqlite3` (Public Domain) or optional `Microsoft.Data.Sqlite` (**MIT**).
- **PostgreSQL** — Optional `Npgsql` (**PostgreSQL License**).
- **Microsoft SQL Server / Azure SQL** — Optional `Microsoft.Data.SqlClient` (**MIT**).
- **MySQL / MariaDB** — Optional `MySqlConnector` (**MIT**). *Do not substitute Oracle `MySql.Data` (GPLv2).*
- **Oracle Database (PL/SQL)** — Optional `Oracle.ManagedDataAccess.Core` (**Oracle Free Use Terms and Conditions — FUTC**). Redistribute unmodified only; include Oracle license notices; target Oracle Database instances require their own valid licenses.
- **IBM Db2** — Distributed strictly as an optional installable plugin package (`.nspkg`) using `Net.IBM.Data.Db2` (**IBM Proprietary License**). Connecting to Db2 for z/OS or IBM i (AS/400) requires valid **Db2 Connect** licensing (`.lic` placed in `clidriver/license/`).
