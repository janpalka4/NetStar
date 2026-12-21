using NetStar.Plugin.Sql.Dialects;
using NetStar.Plugin.Sql.Drivers;
using NetStar.Plugin.Sql.ExecutionPlan;
using NetStar.Plugin.Sql.Language;
using NetStar.Plugin.Sql.Schema;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class SqlPluginIntegrationTests
{
    [Fact]
    public async Task SqliteProvider_SupportsRealCrudTransactionsSchemaAndExplainPlan()
    {
        var provider = new SqliteDatabaseProvider();
        Assert.True(provider.IsDriverAvailable, "System libsqlite3 should be available.");

        var profile = new DatabaseConnectionProfile
        {
            Name = "In-Memory Test",
            Dialect = SqlDialectId.Sqlite,
            Mode = DatabaseConnectionMode.LocalFile,
            FilePath = ":memory:"
        };

        await using var conn = await provider.OpenAsync(profile);
        await conn.ExecuteNonQueryAsync("""
            CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            CREATE TABLE orders (id INTEGER PRIMARY KEY, user_id INTEGER NOT NULL, amount REAL, FOREIGN KEY (user_id) REFERENCES users(id));
            INSERT INTO users (id, name) VALUES (1, 'Alice');
            INSERT INTO orders (id, user_id, amount) VALUES (10, 1, 99.5);
            """);

        // Schema introspection
        var catalog = await conn.GetCatalogAsync();
        var tables = catalog.SelectMany(d => d.Schemas).SelectMany(s => s.Tables).ToList();
        Assert.Contains(tables, t => t.Ref.Name == "users");
        var ordersTable = Assert.Single(tables, t => t.Ref.Name == "orders");
        Assert.Single(ordersTable.ForeignKeys);
        Assert.Equal("users", ordersTable.ForeignKeys[0].TargetTable);

        // Transaction rollback test
        await conn.BeginTransactionAsync();
        await conn.ExecuteNonQueryAsync("INSERT INTO users (id, name) VALUES (2, 'Temp');");
        await conn.RollbackAsync();

        var afterRollback = await conn.ExecuteQueryAsync("SELECT id, name FROM users ORDER BY id;");
        Assert.Single(afterRollback.Rows);
        Assert.Equal("Alice", afterRollback.Rows[0][1]);

        // Row mutation CRUD
        await conn.ApplyRowChangesAsync(
            new DbObjectRef("main", "main", "users"),
            [new SqlRowMutation(SqlRowMutationKind.Insert, null, new Dictionary<string, object?> { ["id"] = 2, ["name"] = "Bob" })]);
        var afterInsert = await conn.ExecuteQueryAsync("SELECT COUNT(*) FROM users;");
        Assert.Equal(2L, afterInsert.Rows[0][0]);

        // Execution plan parsing
        var plan = await conn.GetExecutionPlanAsync("SELECT * FROM users WHERE name = 'Alice';");
        Assert.NotNull(plan);
        Assert.True(plan!.IsBottleneck); // full table SCAN without index
    }

    [Fact]
    public void Dialects_And_Formatter_And_Ddl_WorkForAllSixDialects()
    {
        Assert.Equal(6, SqlDialectRegistry.All.Count);

        var table = new DbTableDefinition(
            new DbObjectRef("db", "dbo", "items"),
            [new DbColumnDefinition("id", "INT", false, true, true), new DbColumnDefinition("title", "VARCHAR(100)", false)],
            [],
            []);

        Assert.Contains("AUTO_INCREMENT", DdlGenerator.GenerateCreateTable(table, SqlDialectId.MySql));
        Assert.Contains("IDENTITY(1,1)", DdlGenerator.GenerateCreateTable(table, SqlDialectId.TSql));
        Assert.Contains("AUTOINCREMENT", DdlGenerator.GenerateCreateTable(table, SqlDialectId.Sqlite));
        Assert.Contains("GENERATED ALWAYS AS IDENTITY", DdlGenerator.GenerateCreateTable(table, SqlDialectId.Db2));

        var formatted = SqlDocumentFormatter.Format("select id, name from users where id = 1;", SqlDialectRegistry.Get(SqlDialectId.PostgreSql));
        Assert.Contains("SELECT", formatted);
        Assert.Contains("\nFROM", formatted);
        Assert.Contains("\nWHERE", formatted);
    }

    [Fact]
    public void ExecutionPlanParser_ParsesPostgresJsonAndMySqlJsonAndTSqlXml()
    {
        var pgJson = """[{"Plan":{"Node Type":"Seq Scan","Relation Name":"orders","Total Cost":42.5,"Plan Rows":1000,"Actual Rows":1000}}]""";
        var pgPlan = ExecutionPlanParser.Parse(SqlDialectId.PostgreSql, pgJson);
        Assert.NotNull(pgPlan);
        Assert.True(pgPlan!.IsBottleneck);
        Assert.Equal("orders", pgPlan.ObjectName);

        var mySqlJson = """{"query_block":{"cost_info":{"query_cost":"12.40"},"table":{"table_name":"users","access_type":"ALL","rows_examined_per_scan":500}}}""";
        var myPlan = ExecutionPlanParser.Parse(SqlDialectId.MySql, mySqlJson);
        Assert.NotNull(myPlan);
        Assert.True(myPlan!.IsBottleneck);

        var tsqlXml = """<ShowPlanXML><RelOp PhysicalOp="Table Scan" EstimateRows="250" EstimatedTotalSubtreeCost="1.5"><TableScan><Object Table="[dbo].[Logs]" /></TableScan></RelOp></ShowPlanXML>""";
        var tsqlPlan = ExecutionPlanParser.Parse(SqlDialectId.TSql, tsqlXml);
        Assert.NotNull(tsqlPlan);
        Assert.True(tsqlPlan!.IsBottleneck);
    }

    [Fact]
    public void InstalledOpenSourceDrivers_AreDiscoverable()
    {
        var npgsql = new OptionalAdoNetDatabaseProvider(SqlDialectId.PostgreSql, "PostgreSQL", "Npgsql", "Npgsql.NpgsqlConnection", "Npgsql");
        var sqlClient = new OptionalAdoNetDatabaseProvider(SqlDialectId.TSql, "SQL Server", "Microsoft.Data.SqlClient", "Microsoft.Data.SqlClient.SqlConnection", "Microsoft.Data.SqlClient");
        var mySql = new OptionalAdoNetDatabaseProvider(SqlDialectId.MySql, "MySQL", "MySqlConnector", "MySqlConnector.MySqlConnection", "MySqlConnector");
        var db2 = new OptionalAdoNetDatabaseProvider(SqlDialectId.Db2, "IBM Db2", "IBM.Data.Db2", "IBM.Data.Db2.DB2Connection", "NetStar.Plugin.Sql.Db2");

        Assert.True(npgsql.IsDriverAvailable, "Npgsql driver should be available.");
        Assert.True(sqlClient.IsDriverAvailable, "Microsoft.Data.SqlClient driver should be available.");
        Assert.True(mySql.IsDriverAvailable, "MySqlConnector driver should be available.");
        Assert.False(db2.IsDriverAvailable, "IBM Db2 should remain optional / uninstalled.");
    }

    [Fact]
    public async Task CompletionProvider_ResolvesSchemaTableAndAliasColumns()
    {
        var users = new DbTableDefinition(
            new DbObjectRef("app", "dbo", "users"),
            [new DbColumnDefinition("id", "INT", false, true), new DbColumnDefinition("email", "NVARCHAR(255)", false)],
            [],
            []);
        var catalog = new[] { new DbDatabaseNode("app", [new DbSchemaNode("dbo", [users], [], [])]) };
        var provider = new SqlCompletionProvider(() => catalog);

        // schema. -> table
        var doc1 = new NetStar.Core.Editor.TextDocument("SELECT * FROM dbo.", "/tmp/test.tsql");
        var schemaItems = await provider.GetCompletionsAsync(doc1, doc1.Length, CancellationToken.None);
        Assert.Contains(schemaItems, i => i.Label == "users");

        // alias. -> columns
        var doc2 = new NetStar.Core.Editor.TextDocument("SELECT u. FROM dbo.users u", "/tmp/test.tsql");
        var aliasItems = await provider.GetCompletionsAsync(doc2, 9, CancellationToken.None);
        Assert.Contains(aliasItems, i => i.Label == "email");
        Assert.Contains(aliasItems, i => i.Label == "id");
    }
}
