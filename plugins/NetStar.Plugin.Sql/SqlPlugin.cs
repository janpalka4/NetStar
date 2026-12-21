using NetStar.Plugin.Sql.Caching;
using NetStar.Plugin.Sql.Drivers;
using NetStar.Plugin.Sql.Language;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql;

/// <summary>
/// Standalone NetStar plugin providing SQL Explorer, Query Editor language services,
/// all 6 SQL dialects (PostgreSQL, T-SQL, PL/SQL, MySQL/MariaDB, SQLite, IBM Db2),
/// DDL generation, and Execution Plan parsing.
/// </summary>
public sealed class SqlPlugin : IPlugin
{
    public string Id => "netstar.plugin.sql";
    public string Name => "SQL Explorer & Query Editor";
    public Version Version => new(0, 1, 0);

    private SqlSchemaCache? _schemaCache;
    private SqlLanguageProvider? _languageProvider;
    private IDatabaseCatalogProvider? _catalogProvider;

    public void Initialize(IPluginContext context)
    {
        _schemaCache = new SqlSchemaCache(context.Cache);
        _catalogProvider = context.DatabaseCatalog;
        _languageProvider = new SqlLanguageProvider(() => _catalogProvider?.GetActiveCatalog() ?? []);
        if (_catalogProvider is not null)
        {
            _catalogProvider.CatalogChanged += OnCatalogChanged;
        }

        context.RegisterLanguageProvider(_languageProvider);

        // Built-in zero-dependency SQLite provider (uses native libsqlite3).
        context.RegisterDatabaseProvider(new SqliteDatabaseProvider());

        // Optional dynamically-loaded ADO.NET providers (no hard NuGet dependency in base distribution).
        context.RegisterDatabaseProvider(new OptionalAdoNetDatabaseProvider(
            SqlDialectId.PostgreSql,
            "PostgreSQL (PL/pgSQL)",
            "Npgsql",
            "Npgsql.NpgsqlConnection",
            "Npgsql"));

        context.RegisterDatabaseProvider(new OptionalAdoNetDatabaseProvider(
            SqlDialectId.TSql,
            "T-SQL (SQL Server / Azure SQL)",
            "Microsoft.Data.SqlClient",
            "Microsoft.Data.SqlClient.SqlConnection",
            "Microsoft.Data.SqlClient",
            supportsLocalFile: true));

        context.RegisterDatabaseProvider(new OptionalAdoNetDatabaseProvider(
            SqlDialectId.MySql,
            "MySQL / MariaDB",
            "MySqlConnector",
            "MySqlConnector.MySqlConnection",
            "MySqlConnector"));

        context.RegisterDatabaseProvider(new OptionalAdoNetDatabaseProvider(
            SqlDialectId.PlSql,
            "PL/SQL (Oracle)",
            "Oracle.ManagedDataAccess",
            "Oracle.ManagedDataAccess.Client.OracleConnection",
            "Oracle.ManagedDataAccess.Core"));

        // IBM Db2 is distributed strictly as an optional installable plugin (.nspkg) using Net.IBM.Data.Db2.
        context.RegisterDatabaseProvider(new OptionalAdoNetDatabaseProvider(
            SqlDialectId.Db2,
            "IBM Db2 (LUW / iSeries / z/OS)",
            "IBM.Data.Db2",
            "IBM.Data.Db2.DB2Connection",
            "NetStar.Plugin.Sql.Db2 (.nspkg / Net.IBM.Data.Db2)"));
    }

    private void OnCatalogChanged(object? sender, EventArgs e) =>
        _languageProvider?.NotifySchemaChanged();

    public void Shutdown()
    {
        if (_catalogProvider is not null)
        {
            _catalogProvider.CatalogChanged -= OnCatalogChanged;
            _catalogProvider = null;
        }

        _schemaCache = null;
        _languageProvider = null;
    }
}
