using NetStar.Core.Sql;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class SqlFeatureTests
{
    [Theory]
    [InlineData("UPDATE users SET active = 0", false, SqlHazardKind.UpdateWithoutWhere)]
    [InlineData("DELETE FROM users;", false, SqlHazardKind.DeleteWithoutWhere)]
    [InlineData("TRUNCATE TABLE logs", false, SqlHazardKind.TruncateTable)]
    [InlineData("DROP TABLE old_items", false, SqlHazardKind.DropTable)]
    [InlineData("UPDATE users SET active = 0 WHERE id = 1;", true, SqlHazardKind.None)]
    [InlineData("DELETE FROM users WHERE id = 5", true, SqlHazardKind.None)]
    [InlineData("SELECT 'DELETE FROM users' AS msg;", true, SqlHazardKind.None)]
    [InlineData("-- DELETE FROM users\nSELECT 1;", true, SqlHazardKind.None)]
    public void SafetyAnalyzer_DetectsDestructiveStatementsAccurately(string sql, bool expectedSafe, SqlHazardKind expectedKind)
    {
        var report = SqlQuerySafetyAnalyzer.Analyze(sql);
        Assert.Equal(expectedSafe, report.IsSafe);
        if (!expectedSafe)
        {
            Assert.Contains(report.Issues, i => i.Kind == expectedKind);
        }
    }

    [Fact]
    public void SafetyAnalyzer_HandlesCteBeforeDeleteWithoutWhere()
    {
        var sql = "WITH old AS (SELECT id FROM logs) DELETE FROM logs;";
        var report = SqlQuerySafetyAnalyzer.Analyze(sql);
        Assert.False(report.IsSafe);
        Assert.Contains(report.Issues, i => i.Kind == SqlHazardKind.DeleteWithoutWhere);
    }

    [Fact]
    public async Task ExportService_ExportsCsvAndJsonCorrectly()
    {
        var result = new SqlQueryResult(
            Columns: [new SqlColumnMeta("id", "INT"), new SqlColumnMeta("name", "TEXT"), new SqlColumnMeta("note", "TEXT")],
            Rows:
            [
                [1, "Alice", "Hello, \"world\""],
                [2, "Bob", null]
            ],
            AffectedRows: 0,
            Duration: TimeSpan.FromMilliseconds(5));

        var tmpDir = Path.Combine(Path.GetTempPath(), $"netstar_sql_{Guid.NewGuid():N}");
        try
        {
            var csvPath = Path.Combine(tmpDir, "out.csv");
            var jsonPath = Path.Combine(tmpDir, "out.json");

            await SqlExportService.ExportCsvAsync(result, csvPath);
            await SqlExportService.ExportJsonAsync(result, jsonPath);

            var csvLines = await File.ReadAllLinesAsync(csvPath);
            Assert.Equal("id,name,note", csvLines[0]);
            Assert.Equal("1,Alice,\"Hello, \"\"world\"\"\"", csvLines[1]);
            Assert.Equal("2,Bob,", csvLines[2]);

            var jsonText = await File.ReadAllTextAsync(jsonPath);
            Assert.Contains("\"name\": \"Alice\"", jsonText);
            Assert.Contains("\"note\": null", jsonText);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void DiffEngine_DetectsSchemaAndDataDifferences()
    {
        var srcTable = new DbTableDefinition(
            new DbObjectRef("db", "public", "users"),
            [new DbColumnDefinition("id", "INT", false, true), new DbColumnDefinition("email", "TEXT", false)],
            [],
            []);
        var tgtTable = new DbTableDefinition(
            new DbObjectRef("db", "public", "users"),
            [new DbColumnDefinition("id", "INT", false, true), new DbColumnDefinition("name", "TEXT", true)],
            [],
            []);

        var schemaDiff = SqlDiffEngine.CompareSchemas([srcTable], [tgtTable], SqlDialectId.PostgreSql);
        Assert.Contains(schemaDiff.Items, i => i.Kind == SqlDiffKind.Added && i.ObjectName == "users.email");
        Assert.Contains(schemaDiff.Items, i => i.Kind == SqlDiffKind.Removed && i.ObjectName == "users.name");
        Assert.NotNull(schemaDiff.GeneratedMigrationScript);

        var cols = new[] { new SqlColumnMeta("id", "INT"), new SqlColumnMeta("name", "TEXT") };
        var srcData = new SqlQueryResult(cols, [[1, "Alice"], [2, "Bob"]], 0, TimeSpan.Zero);
        var tgtData = new SqlQueryResult(cols, [[1, "Alicia"], [3, "Charlie"]], 0, TimeSpan.Zero);

        var dataDiff = SqlDiffEngine.CompareData(srcData, tgtData, ["id"], "users", SqlDialectId.PostgreSql);
        Assert.Contains(dataDiff.Rows, r => r.Kind == SqlDiffKind.Modified && r.KeyDisplay == "1");
        Assert.Contains(dataDiff.Rows, r => r.Kind == SqlDiffKind.Added && r.KeyDisplay == "2");
        Assert.Contains(dataDiff.Rows, r => r.Kind == SqlDiffKind.Removed && r.KeyDisplay == "3");
        Assert.Contains("INSERT INTO", dataDiff.GeneratedSyncScript);
        Assert.Contains("UPDATE", dataDiff.GeneratedSyncScript);
        Assert.Contains("DELETE FROM", dataDiff.GeneratedSyncScript);
    }

    [Fact]
    public void ConnectionService_StripsPlaintextPasswordsButKeepsEnvPlaceholders()
    {
        var raw = "Host=localhost;Username=sa;Password=SuperSecret123;Database=app";
        var stripped = DatabaseConnectionService.StripSensitiveCredentials(raw);
        Assert.DoesNotContain("SuperSecret123", stripped);
        Assert.Contains("Password=;", stripped);

        var envRef = "Host=localhost;Password=${ENV:DB_PASSWORD};Database=app";
        Assert.Equal(envRef, DatabaseConnectionService.StripSensitiveCredentials(envRef));
    }

    [Fact]
    public void ErDiagramExporter_GeneratesValidSvgAndInteractiveHtmlWithFkLines()
    {
        var users = new DbTableDefinition(
            new DbObjectRef("db", "public", "users"),
            [new DbColumnDefinition("id", "INT", false, true), new DbColumnDefinition("name", "TEXT", false)],
            [],
            []);
        var orders = new DbTableDefinition(
            new DbObjectRef("db", "public", "orders"),
            [new DbColumnDefinition("id", "INT", false, true), new DbColumnDefinition("user_id", "INT", false)],
            [new DbForeignKeyDefinition("fk_orders_users", "user_id", "public", "users", "id")],
            []);
        var schema = new DbSchemaNode("public", [users, orders], [], []);
        var palette = new SqlErThemePalette("#09090B", "#0F0F12", "#27272A", "#FAFAFA", "#A1A1AA", "#27272A", "#60A5FA", "#FAFAFA");

        var svg = SqlErDiagramExporter.GenerateSvg(schema, null, palette);
        Assert.Contains("<svg", svg);
        Assert.Contains("data-table=\"users\"", svg);
        Assert.Contains("data-table=\"orders\"", svg);
        Assert.Contains("<line", svg);

        var html = SqlErDiagramExporter.GenerateHtml(schema, new Dictionary<string, (double, double)> { ["users"] = (10, 20) }, palette, "Shop Schema");
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("Shop Schema", html);
        Assert.Contains("<svg", html);
        Assert.Contains("function zoom(", html);
    }

    [Fact]
    public void ConnectionService_NeedsPasswordPromptAndInjectsPassword()
    {
        var missingPwd = new DatabaseConnectionProfile
        {
            Name = "Prod",
            Dialect = SqlDialectId.PostgreSql,
            Mode = DatabaseConnectionMode.Remote,
            ConnectionString = "Host=localhost;Username=app;Password=;"
        };
        Assert.True(DatabaseConnectionService.NeedsPasswordPrompt(missingPwd));

        var injected = DatabaseConnectionService.InjectPassword(missingPwd.ConnectionString!, "mySecret");
        Assert.Contains("Password=mySecret", injected);

        var integrated = missingPwd with { ConnectionString = "Server=.;Database=app;Trusted_Connection=true;" };
        Assert.False(DatabaseConnectionService.NeedsPasswordPrompt(integrated));
    }

    [Fact]
    public void ExecutionPlanExporter_GeneratesHtmlAndJson()
    {
        var child = new SqlExecutionPlanNode(
            Operation: "Table Scan",
            ObjectName: "orders",
            EstimatedCost: 0.42,
            EstimatedRows: 1200,
            Warnings: ["Full table scan"]);
        var root = new SqlExecutionPlanNode(
            Operation: "Nested Loops",
            ObjectName: "users",
            IndexName: "PK_users",
            EstimatedCost: 0.85,
            EstimatedRows: 50,
            ActualRows: 48,
            DurationMs: 12.5,
            Children: [child]);

        var json = SqlExecutionPlanExporter.GenerateJson(root);
        Assert.Contains("\"Operation\": \"Nested Loops\"", json);
        Assert.Contains("\"ObjectName\": \"orders\"", json);
        Assert.Contains("Full table scan", json);

        var html = SqlExecutionPlanExporter.GenerateHtml(root);
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("Nested Loops", html);
        Assert.Contains("Table Scan", html);
        Assert.Contains("1 bottleneck(s)", html);
        Assert.Contains("Full table scan", html);
        Assert.Contains("<details", html);
    }

    [Fact]
    public void ExecutionPlanExporter_SupportsDeepPlansOverDefaultJsonDepth()
    {
        var current = new SqlExecutionPlanNode("Clustered Index Seek", "leaf", EstimatedCost: 0.01);
        for (var i = 0; i < 100; i++)
        {
            current = new SqlExecutionPlanNode("Nested Loops", $"node_{i}", EstimatedCost: 0.01 * (i + 2), Children: [current]);
        }

        var json = SqlExecutionPlanExporter.GenerateJson(current);
        Assert.Contains("\"node_99\"", json);
        Assert.Contains("\"leaf\"", json);
    }

    [Theory]
    [InlineData("a1b2c3d4e5f6", true)]
    [InlineData("prod_db-1.main", true)]
    [InlineData("-T", false)]
    [InlineData("--help", false)]
    [InlineData("", false)]
    [InlineData("bad key", false)]
    [InlineData("key;rm -rf /", false)]
    public void OsSecretStore_ValidatesKeyAllowlist(string key, bool expectedValid)
    {
        Assert.Equal(expectedValid, OsSecretStore.IsValidKey(key));
    }

    [Fact]
    public void OsSecretStore_StripSingleTrailingNewline_PreservesIntentionalNewline()
    {
        Assert.Equal("secret", OsSecretStore.StripSingleTrailingNewline("secret\n"));
        Assert.Equal("secret", OsSecretStore.StripSingleTrailingNewline("secret\r\n"));
        Assert.Equal("secret\n", OsSecretStore.StripSingleTrailingNewline("secret\n\n"));
        Assert.Null(OsSecretStore.StripSingleTrailingNewline(""));
        Assert.Null(OsSecretStore.StripSingleTrailingNewline("\n"));
    }

    [Fact]
    public void OsSecretStore_BuildMacOsAddCommand_AlwaysUsesHexAndRoundTripsArbitrarySecrets()
    {
        var secrets = new[] { "pa\"ss\\word", "line1\nline2\n", "héllo-žluťoučký\r\n" };
        foreach (var secret in secrets)
        {
            var cmd = OsSecretStore.BuildMacOsAddCommand("NetStar.IDE.Sql", "conn1", secret);
            Assert.Contains(" -X ", cmd);
            Assert.DoesNotContain(" -w ", cmd);
            Assert.DoesNotContain(secret, cmd);

            var hexStart = cmd.IndexOf(" -X ", StringComparison.Ordinal) + 4;
            var hex = cmd[hexStart..].TrimEnd('\n');
            var envelope = System.Text.Encoding.UTF8.GetString(Convert.FromHexString(hex));
            Assert.StartsWith("netstar-b64:", envelope);
            Assert.Equal(secret, OsSecretStore.DecodeMacOsSecret(envelope));
        }

        // Legacy plain entries without prefix pass through untouched.
        Assert.Equal("legacy-plain", OsSecretStore.DecodeMacOsSecret("legacy-plain"));
    }

    [Fact]
    public async Task OsSecretStore_RejectsFlagLikeKeysAndEmptySecrets()
    {
        var store = new OsSecretStore();
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetSecretAsync("-a"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetSecretAsync("--flag", "pw"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteSecretAsync("-delete"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetSecretAsync("valid-key", ""));
    }
}
