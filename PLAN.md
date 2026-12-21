# PLAN.md — Integrace SQL Exploreru a Query Editoru (`NetStar.Plugin.Sql`)

Tento plán popisuje návrh a postupnou implementaci **SQL Exploreru** a **Query Editoru** v NetStar IDE jako **samostatného pluginu** (`plugins/NetStar.Plugin.Sql`) při striktním dodržení architektonických pravidel z `AGENTS.md`.

---

## 1. Architektonické hranice a rozdělení odpovědností

| Vrstva | Projekt | Odpovědnost |
|---|---|---|
| **SDK** | `src/NetStar.Sdk` | Pouze minimalistické kontrakty, DTO a rozhraní (`IDatabaseProvider`, `IDatabaseConnection`, `SqlDialectId`, schéma modely, execution plan AST, diff modely, export kontrakty). Bez závislostí na Avalonia ani DB driverech. |
| **Core** | `src/NetStar.Core` | Jazykově nezávislá orchestrace: `DatabaseConnectionService` (registr providerů, správa aktivních spojení, ukládání konfigurací do `.ns/sql-connections.json`), `SqlQuerySafetyAnalyzer` (detekce `UPDATE`/`DELETE` bez `WHERE`), `SqlExportService` (CSV/JSON streaming export), `SqlDiffEngine`, cache metadat schématu v `.ns/cache/netstar.plugin.sql/`. |
| **UI Host** | `src/NetStar.Avalonia` | Shadcn-themed panely a vlastní ovládací prvky s výhradním použitím `{DynamicResource ...}` tokenů: `SqlExplorerPanel`, `SqlConnectionDialog`, `SqlResultsGridControl`, `SqlEntityDesignerControl`, `SqlErDiagramControl`, `SqlExecutionPlanControl`, `SqlDiffControl`, napojení na existující `EditorHostControl` a `DockLayoutService`. |
| **Plugin** | `plugins/NetStar.Plugin.Sql` | Referencuje **výhradně** `NetStar.Sdk`. Obsahuje `manifest.json`, MSBuild copy target do `plugins/NetStar.Plugin.Sql/`, implementace dialektů, drivery, parser/lexer, formátovač, sémantický autocompletion, introspekci schématu a generátory DDL / Execution Planu. |

### Struktura pluginu
```text
plugins/NetStar.Plugin.Sql/
├── manifest.json
├── NetStar.Plugin.Sql.csproj          # Reference pouze na NetStar.Sdk + DB drivery
├── SqlPlugin.cs                       # IPlugin (registrace dialektů, příkazů, jazykových providerů)
├── Dialects/
│   ├── ISqlDialect.cs                 # Definice klíčových slov, quote znaků, limit syntaxe, funkcí
│   ├── PostgreSqlDialect.cs           # PL/pgSQL (JSONB, pole, $tag$ stringy, RETURNING)
│   ├── TSqlDialect.cs                 # T-SQL (TRY/CATCH, @proměnné, TOP, [identifikátory])
│   ├── PlSqlDialect.cs                # Oracle PL/SQL (packages, triggers, ROWNUM, FETCH FIRST)
│   ├── MySqlDialect.cs                # MySQL / MariaDB (`backticks`, LIMIT, procedury)
│   ├── SqliteDialect.cs               # SQLite (dynamické typování, PRAGMA, WAL, lokální soubor)
│   └── Db2Dialect.cs                  # IBM Db2 (LUW / iSeries / z/OS, FETCH FIRST, WITH UR)
├── Drivers/
│   ├── SqliteDatabaseProvider.cs      # Microsoft.Data.Sqlite (lokální soubory + in-memory)
│   ├── PostgreSqlDatabaseProvider.cs  # Npgsql
│   ├── SqlServerDatabaseProvider.cs   # Microsoft.Data.SqlClient (včetně LocalDB / AttachDbFilename)
│   ├── MySqlDatabaseProvider.cs       # MySqlConnector (MySQL & MariaDB)
│   ├── OracleDatabaseProvider.cs      # Oracle.ManagedDataAccess.Core
│   └── Db2DatabaseProvider.cs         # Net.IBM.Data.Db2 (volitelný/platformně podmíněný)
├── Language/
│   ├── SqlLanguageProvider.cs         # ILanguageProvider (.sql, .pgsql, .tsql, .plsql, .sqlite)
│   ├── SqlSyntaxHighlighter.cs        # Vrstva 0: rychlý dialektový lexer
│   ├── SqlSemanticHighlightProvider.cs# Vrstva 1: zvýraznění tabulek, sloupců, aliasů ze schématu
│   ├── SqlCompletionProvider.cs       # Sémantický autocompletion (schéma, tabulky, sloupce, JOIN FK)
│   ├── SqlDiagnosticProvider.cs       # Kontrola syntaxe + varování pro nebezpečné dotazy
│   └── SqlDocumentFormatter.cs        # Dialektové formátování SQL
├── Schema/
│   ├── SchemaIntrospector.cs          # Databáze, schémata, tabulky, views, procedury, indexy, FK
│   └── DdlGenerator.cs                # Generování CREATE/ALTER/DROP DDL pro Entity Designer & Diff
├── ExecutionPlan/
│   └── ExecutionPlanParser.cs         # Převod dialektového EXPLAIN výstupu na jednotný strom uzlů
└── Caching/
    └── SqlSchemaCache.cs              # Serializace lehkého stromu schématu do IPluginCache
```

> **Poznámka k závislostem a `AssemblyLoadContext`:**
> V `NetStar.Plugin.Sql.csproj` bude zachováno pravidlo, že `NetStar.Sdk.dll` se nesmí duplicitně načítat z adresáře pluginu (`PluginLoadContext.Load` vrací `null`). Nativní knihovny (`SQLitePCLRaw`, případně `IBM.Data.Db2`) se kopírují do podsložky `runtimes/` uvnitř `plugins/NetStar.Plugin.Sql/`.

---

## 2. Podporované SQL dialekty a typy připojení

| Dialekt | Driver / balíček | Připojení | Specifika |
|---|---|---|---|
| **PostgreSQL (PL/pgSQL)** | `Npgsql` | Vzdálené (`host:port/db`, SSL/TLS, connection string) | `JSONB`, pole, dollar-quoted bloky `$$...$$`, `EXPLAIN (FORMAT JSON, ANALYZE)` |
| **T-SQL (SQL Server / Azure SQL)** | `Microsoft.Data.SqlClient` | Vzdálené + lokální soubor (`.mdf` / LocalDB) | `[identifikátory]`, `@vars`, `TRY/CATCH`, `TOP`, `SET SHOWPLAN_XML` / `STATISTICS` |
| **PL/SQL (Oracle)** | `Oracle.ManagedDataAccess.Core` | Vzdálené (TNS / Easy Connect) | Packages, triggers, `ROWNUM`, `EXPLAIN PLAN FOR` + `DBMS_XPLAN` |
| **MySQL / MariaDB** | `MySqlConnector` | Vzdálené (`host:port/db`, SSL) | `` `backticks` ``, `LIMIT`, procedury, `EXPLAIN FORMAT=JSON` |
| **SQLite** | `Microsoft.Data.Sqlite` | Lokální soubor (`.db`, `.sqlite`, `.sqlite3`) i `:memory:` | Dynamické typování, `PRAGMA table_info/foreign_key_list`, `EXPLAIN QUERY PLAN` |
| **IBM Db2** | `Net.IBM.Data.Db2` (abstrakce připravena) | Vzdálené (LUW, iSeries, z/OS) | `FETCH FIRST N ROWS ONLY`, `WITH UR`, `SYSIBM`/`SYSCAT` katalogy, `EXPLAIN` |

---

## 3. Nové kontrakty v `NetStar.Sdk`

Zachovat minimalismus a zpětnou kompatibilitu:

- `SqlDialectId` (enum: `PostgreSql`, `TSql`, `PlSql`, `MySql`, `Sqlite`, `Db2`).
- `DatabaseConnectionProfile` (record: `Id`, `Name`, `Dialect`, `Mode` [`Remote` / `LocalFile`], `ConnectionString`, `FilePath`, `DefaultDatabase`, `AutoCommit`, `SafeModeEnabled`, `ColorTag`, `ReadOnly`).
  - *Bezpečnost*: hesla neukládat do `.ns/sql-connections.json` v plaintextu; volitelný `ISecretStore` nebo session-only zadání hesla / environment variable reference `${ENV:DB_PASSWORD}`.
- `IDatabaseProvider`:
  - `SqlDialectId Dialect { get; }`
  - `Task<IDatabaseConnection> OpenAsync(DatabaseConnectionProfile profile, CancellationToken ct)`
  - `Task<ConnectionTestResult> TestConnectionAsync(DatabaseConnectionProfile profile, CancellationToken ct)`
- `IDatabaseConnection : IAsyncDisposable`:
  - `Task<SqlQueryResult> ExecuteQueryAsync(string sql, SqlExecutionOptions options, CancellationToken ct)`
  - `Task<int> ExecuteNonQueryAsync(string sql, CancellationToken ct)`
  - `Task BeginTransactionAsync(CancellationToken ct)` / `CommitAsync` / `RollbackAsync`
  - `Task<IReadOnlyList<DbDatabaseNode>> GetCatalogAsync(CancellationToken ct)`
  - `Task<DbTableDefinition> GetTableDefinitionAsync(DbObjectRef table, CancellationToken ct)`
  - `Task<SqlExecutionPlanNode?> GetExecutionPlanAsync(string sql, bool analyze, CancellationToken ct)`
  - `Task ApplyRowChangesAsync(DbObjectRef table, IReadOnlyList<SqlRowMutation> mutations, CancellationToken ct)`
- Schéma modely (`DbDatabaseNode`, `DbSchemaNode`, `DbTableNode`, `DbViewNode`, `DbProcedureNode`, `DbIndexNode`, `DbColumnDefinition`, `DbForeignKeyDefinition`).
- Execution Plan model (`SqlExecutionPlanNode`: `Operation`, `ObjectName`, `IndexName`, `EstimatedCost`, `EstimatedRows`, `ActualRows`, `DurationMs`, `Warnings` [např. `FullTableScan`], `Children`).
- Diff modely (`DbSchemaDiffResult`, `DbDataDiffResult`).

---

## 4. Fáze implementace

### Fáze 1 — SDK kontrakty a základ pluginu (MVP: SQLite)
1. Definovat kontrakty v `src/NetStar.Sdk/Sql/` (`IDatabaseProvider`, `IDatabaseConnection`, `DatabaseConnectionProfile`, schéma DTO).
2. Implementovat `DatabaseConnectionService` v `src/NetStar.Core/Sql/`:
   - Registrace `IDatabaseProvider`, perzistence profilů v `.ns/sql-connections.json` (bez hesel).
   - Správa životního cyklu připojení a cache schématu přes `IPluginCache` (`.ns/cache/netstar.plugin.sql/`).
3. Založit projekt `plugins/NetStar.Plugin.Sql` s `manifest.json` a MSBuild copy targety do `plugins/NetStar.Plugin.Sql/` (přidat do `NetStar.sln` a `NetStar.Desktop.csproj`).
4. Implementovat první end-to-end provider: **SQLite** (lokální soubor + `:memory:`).
5. Unit testy v `tests/NetStar.Tests/SqlConnectionServiceTests.cs` a `SqliteProviderTests.cs`.

### Fáze 2 — Zbývající dialekty a drivery
1. Implementovat `ISqlDialect` pro všech 6 dialektů (`PostgreSql`, `TSql`, `PlSql`, `MySql`, `Sqlite`, `Db2`).
2. Doplnit DB drivery a introspekci schématu:
   - `PostgreSqlDatabaseProvider` (`Npgsql` + `information_schema` / `pg_catalog`).
   - `SqlServerDatabaseProvider` (`Microsoft.Data.SqlClient` + `sys.*` / `INFORMATION_SCHEMA`, podpora vzdáleného i lokálního `.mdf` / LocalDB).
   - `MySqlDatabaseProvider` (`MySqlConnector` + `information_schema`).
   - `OracleDatabaseProvider` (`Oracle.ManagedDataAccess.Core` + `ALL_TABLES` / `ALL_TAB_COLUMNS` / `ALL_CONSTRAINTS`).
   - `Db2DatabaseProvider` (`Net.IBM.Data.Db2` — oddělená assembly/graceful fallback pokud nativní klient chybí na dané platformě).
3. Jednotné testování připojení (`Test Connection`) a asynchronní načítání s `CancellationToken`.

### Fáze 3 — SQL Query Editor (highlighting, completion, formátování)
1. `SqlLanguageProvider` integrovaný s existujícím vrstveným systémem editoru:
   - **Vrstva 0 (Base)**: rychlý lexer pro všech 6 dialektů (klíčová slova, stringy včetně `$$` a backticků, komentáře `--` / `/* */`, čísla, parametry `@p` / `:p` / `$1`).
   - **Vrstva 1 (Semantic Override)**: rozlišení tabulek, views, sloupců a aliasů oproti aktivnímu spojení (přes `IPluginCache` / in-memory index schématu).
2. **Sémantický autocompletion (`ICompletionProvider`)**:
   - Kontextové návrhy po `FROM` / `JOIN` (tabulky, views, návrhy `ON` podmínek podle cizích klíčů).
   - Po `SELECT` / `WHERE` / `ORDER BY` / `alias.` (sloupce dané tabulky s datovým typem).
   - Dialektově specifické funkce a klíčová slova.
3. **Formátování (`IDocumentFormatter`)**:
   - Dialektově citlivé formátování (`editor.formatDocument` / `Ctrl+K, Ctrl+D`), zarovnání klauzulí `SELECT`, `FROM`, `JOIN`, `WHERE`, `GROUP BY`, `ORDER BY`, zachování literálů a procedurálních bloků.

### Fáze 4 — SQL Explorer (strom objektů) a Connection Dialog
1. `SqlExplorerPanel` (nový dokovatelný panel `sql.explorer` v `DockLayoutService`):
   - Stromová struktura: **Připojení → Databáze → Schémata → Tabulky / Views / Procedury & Funkce / Indexy / Triggery**.
   - Lazyloading uzlů při rozkliknutí + akce *Refresh*, *New Query Console*, *Open Data Grid*, *Open Designer*, *Show ER Diagram*.
   - Vyhledávací filtr v stromu objektů.
2. `SqlConnectionDialog` (shadcn UI):
   - Výběr dialektu (PostgreSQL, T-SQL, PL/SQL, MySQL/MariaDB, SQLite, IBM Db2).
   - Přepínač **Remote Server** vs. **Local File** (s file pickerem pro `.db`, `.sqlite`, `.mdf`, apod.).
   - Volba **Auto-commit** / **Manual commit**, **Safe Mode**, **Read-Only** a tlačítko **Test Connection**.

### Fáze 5 — Interaktivní datová tabulka (CRUD) a Export (CSV, JSON)
1. `SqlResultsGridControl` (virtualizovaný grid s `{DynamicResource ...}` tokeny):
   - Stránkování (server-side `LIMIT`/`OFFSET`/`TOP`/`FETCH FIRST` podle dialektu).
   - Řazení, rychlé filtrování a zobrazení počtu řádků + doby provedení dotazu.
   - Rozklik entity v Exploreru otevře interaktivní tabulku s **inline editací buněk**, přidáním řádku (`+ Row`), označením řádku ke smazání a tlačítkem **Apply Changes** (vygeneruje parametrizované `INSERT` / `UPDATE` / `DELETE` s náhledem SQL před odesláním).
2. **Export dat** (`SqlExportService` v `NetStar.Core`):
   - Streamovaný asynchronní export výsledku dotazu do **CSV** (UTF-8, volitelný oddělovač/quoting) a **JSON** (array of objects / pretty-print).
   - Podpora zrušení přes `CancellationToken` a dialog pro uložení souboru.

### Fáze 6 — Transakce a bezpečný režim (Safe Mode)
1. `SqlQuerySafetyAnalyzer` v `NetStar.Core`:
   - Lexikální/tokenová analýza dotazů před spuštěním (ignoruje komentáře a string literály).
   - Detekce příkazů `UPDATE` nebo `DELETE` bez klauzule `WHERE` (a volitelně `TRUNCATE` / `DROP TABLE`).
   - V **Safe Mode** zobrazí potvrzovací dialog s náhledem dotazu, počtem dotčených tabulek a volbou *Cancel* / *Execute Anyway*.
2. **Správa transakcí** v horní liště Query Editoru:
   - Přepínač **Auto-commit** vs. **Manual commit**.
   - V režimu *Manual commit* tlačítka **Commit** a **Rollback** a indikátor neuložených změn (otevřená transakce).
   - Při zavření tabu s necommitnutou transakcí varovný dialog (*Commit / Rollback / Cancel*).

### Fáze 7 — Entity Designer (návrhář tabulek)
1. `SqlEntityDesignerControl`:
   - Vizualní editace sloupců (název, datový typ dle dialektu, `NULL`/`NOT NULL`, výchozí hodnota, `PK`, `Auto-increment` / `IDENTITY` / `SERIAL`).
   - Záložky pro **Foreign Keys**, **Indexes** a **Constraints**.
   - Živý náhled generovaného **DDL** (`CREATE TABLE` / `ALTER TABLE` podle dialektu přes `DdlGenerator`).
   - Aplikace změn přes transakci (kde dialekt podporuje transakční DDL) s možností otevřít DDL jako nový SQL script.

### Fáze 8 — ER Diagramy (vizualizace vztahů)
1. `SqlErDiagramControl` (vlastní Avalonia `DrawingContext` canvas s `{DynamicResource ...}` tokeny):
   - Automatické načtení tabulek, sloupců (PK/FK ikony) a vztahů (cizí klíče) pro vybrané schéma.
   - Automatický layout (vrstvený / grid + odpuzování překryvů), ruční přesouvání tabulek myší.
   - Zoom (`Ctrl+kolečko`), pan (tažení pozadí), Fit-to-View.
   - Zvýraznění sousedních vazeb při najetí na tabulku a export diagramu do PNG / SVG.

### Fáze 9 — Execution Plan (vizualizace plánu provádění)
1. `ExecutionPlanParser` pro každý dialekt:
   - PostgreSQL: `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)`
   - T-SQL: `SET SHOWPLAN_XML ON` / actual plan XML
   - PL/SQL: `EXPLAIN PLAN FOR ...` + `DBMS_XPLAN`
   - MySQL/MariaDB: `EXPLAIN FORMAT=JSON`
   - SQLite: `EXPLAIN QUERY PLAN`
   - IBM Db2: `EXPLAIN PLAN` / `db2exfmt` struktura
2. `SqlExecutionPlanControl`:
   - Vizuální strom operací s napojenými šipkami a metrikami (`cost`, `rows`, `duration`, použitý index).
   - Automatické zvýraznění úzkých hrdel (**Full Table Scan / Seq Scan**, chybějící indexy, vysoký rozdíl mezi odhadovanými a skutečnými řádky) pomocí `Token.Diagnostic.Warning` / `Token.Diagnostic.Error`.

### Fáze 10 — Diff nástroj (porovnání struktur a dat)
1. `SqlDiffEngine` v `NetStar.Core`:
   - **Schema Diff**: porovnání dvou databází / schémat (chybějící/přidané tabulky, sloupce, typy, nullability, PK/FK, indexy) s vygenerováním migračního DDL skriptu pro vybraný cílový dialekt.
   - **Data Diff**: porovnání dvou tabulek podle primárního klíče (Added / Removed / Modified řádky s označením rozdílných buněk) s možností vygenerovat synchronizační `INSERT` / `UPDATE` / `DELETE` skript.
2. `SqlDiffControl`:
   - Výběr zdroje (`Source`) a cíle (`Target`), barevně odlišený přehled rozdílů přes sémantické theme tokeny a tlačítko *Generate Migration Script*.

### Fáze 11 — Příkazy, dokumentace a testy
1. Registrace `IIdeCommand` akcí:
   - `sql.newConnection`, `sql.refreshExplorer`, `sql.newQuery`, `sql.executeQuery` (`Ctrl+Enter` / `F5` v SQL kontextu), `sql.explainQuery`, `sql.commit`, `sql.rollback`, `sql.exportCsv`, `sql.exportJson`, `sql.showErDiagram`, `sql.compareSchemas`, `sql.compareData`.
2. Dokumentace v **angličtině** podle `AGENTS.md`:
   - Nový soubor `docs/sql.md` (architektura, podporované dialekty, připojení, safe mode, execution plan, diff, testování) + odkaz v `docs/README.md`.
3. Automatizované testy v `tests/NetStar.Tests/`:
   - `SqlQuerySafetyAnalyzerTests` (různé formy `UPDATE`/`DELETE` s/bez `WHERE`, komentáře, string literály, CTE).
   - `SqlDialectTests` (lexing, quoting, limity, formátování pro všech 6 dialektů).
   - `SqliteDatabaseProviderTests` (reálná in-memory / temp SQLite DB: CRUD, transakce, rollback, schéma introspekce, `EXPLAIN QUERY PLAN`).
   - `SqlExportServiceTests` (CSV escaping, JSON serializace).
   - `SqlDiffEngineTests` (schema diff + data diff).
   - `SqlExecutionPlanParserTests` (ukázkové JSON/XML/text výstupy pro dialekty).

---

## 5. UI / Theme pravidla (shadcn)

Všechny nové UI komponenty (`SqlExplorerPanel`, `SqlConnectionDialog`, `SqlResultsGridControl`, `SqlEntityDesignerControl`, `SqlErDiagramControl`, `SqlExecutionPlanControl`, `SqlDiffControl`, dialogy, toolbary i potvrzovací modaly) **musí být plně v souladu s aktivním motivem (Theme)**:

- **Zákaz hardcoded barev**: Žádné natvrdo zapsané hex barvy ani `Brushes.*` v XAML šablonách, code-behind ani `DrawingContext` renderingu.
- **Výhradně sémantické tokeny**: Používat pouze `{DynamicResource Theme.*}`, `{DynamicResource Editor.*}` a `{DynamicResource Token.*}`, aby přepnutí motivu za běhu okamžitě překreslilo všechny SQL panely bez restartu aplikace.
- **Vlastní rendering a cache**: V `DrawingContext` kontrolách (`SqlErDiagramControl`, `SqlExecutionPlanControl`, případně virtualizované hlavičky/buňky `SqlResultsGridControl`) invalidovat cache `IBrush`/`IPen` při události `ThemeChanged` a vyvolat `InvalidateVisual()`.
- **Žádné neopatřené sub-komponenty**: Nepoužívat odpojené nativní `Popup` okno (preferovat in-tree overlay uvnitř vizuálního stromu kvůli dědění `ShadcnStyles` a `Theme.*`).
- **Nové SQL tokeny v obou bázích**: Případné nové tokeny (`sql.nodeTable`, `sql.nodeView`, `sql.nodeProcedure`, `sql.nodeIndex`, `sql.diffAdded`, `sql.diffRemoved`, `sql.diffModified`, `sql.planWarning`, `sql.planBottleneck`) definovat **v obou** základních motivech (`dark` i `light`) v `BuiltInThemes`.
- **Ověření kontrastu a škálování**: Každý nový panel musí dobře vypadat v tmavém i světlém motivu i při vyšším UI Scale (`125%–150%`) včetně funkčních `ScrollViewerů`.

---

## 6. Licenční kompatibilita (MPL 2.0)

Repozitář **NetStar** je licencován pod **MPL 2.0** (weak, file-level copyleft). MPL 2.0 umožňuje kombinovat projekt s externími balíčky v samostatných souborech/knihovnách, pokud jsou respektovány podmínky těchto balíčků:

| Balíček | Licence | Kompatibilita s MPL 2.0 | Poznámka k distribuci |
|---|---|---|---|
| `Microsoft.Data.Sqlite` | **MIT** | ✅ Plně kompatibilní | Zachovat copyright notice. |
| `Microsoft.Data.SqlClient` | **MIT** | ✅ Plně kompatibilní | Zachovat copyright notice. |
| `Npgsql` | **PostgreSQL License** | ✅ Plně kompatibilní | Permissivní OSI licence (obdoba BSD/MIT). |
| `MySqlConnector` | **MIT** | ✅ Plně kompatibilní | **Nepoužívat** `MySql.Data` od Oracle (GPLv2 + FOSS exception). |
| `Oracle.ManagedDataAccess.Core` | **Oracle FUTC** (proprietární) | ⚠️ Kompatibilní s podmínkami | Bezplatné použití a bundling v aplikaci; zakázána modifikace/dekompilace. Nutné přiložit `THIRD-PARTY-NOTICES` / Oracle licenční text. Cílová Oracle DB podléhá vlastní licenci. |
| `Net.IBM.Data.Db2` *(nahrazuje `IBM.Data.Db2.Core`)* | **IBM proprietární** | ⚠️ Kompatibilní s podmínkami | Lze distribuovat jen jako vloženou součást aplikace (včetně `clidriver`), ne jako samostatný driver. Připojení k **z/OS** a **IBM i** vyžaduje vlastní **Db2 Connect** licenci (`.lic` soubor do `clidriver/license/`). |

**Doporučení pro čistou distribuci:**
- Do výchozího repozitáře/balíčku **NetStar** přibalovat přímo pouze otevřené drivery (**SQLite, PostgreSQL, SQL Server, MySQL/MariaDB**).
- **IBM Db2 (`Net.IBM.Data.Db2`)** řešit jako **volitelný doinstalovatelný plugin (`.nspkg`)** (např. `NetStar.Plugin.Sql.Db2`), aby základní distribuce zůstala lehká a bez nativních `clidriver` binárek.
- **Oracle (`Oracle.ManagedDataAccess.Core`)** řešit buď stejně jako volitelný plugin, nebo s přiloženým `THIRD-PARTY-NOTICES` souborem (bez úprav binárek).

---

## 7. Rizika a technická rozhodnutí

1. **IBM Db2 nativní driver**: `Net.IBM.Data.Db2` vyžaduje nativní `clidriver` závislosti podle OS/architektury. Řešit jako odděleně načítaný/volitelný provider s čitelnou chybovou hláškou, aby nenarušil build ani běh pluginu na strojích bez Db2 knihoven.
2. **Bezpečnost přihlašovacích údajů**: Hesla se nikdy neukládají v čistém textu do `.ns/sql-connections.json` (použít OS keychain / environment proměnnou / prompt při připojení).
3. **Velké výsledky dotazů**: Vždy vynutit stránkování a virtualizaci v `SqlResultsGridControl` i streamování při exportu do CSV/JSON, aby nedošlo k vyčerpání paměti.
4. **Dlouhotrvající dotazy**: Všechny DB operace spouštět mimo UI vlákno s `CancellationToken` a tlačítkem **Cancel Query**.

---

## 8. Implementační checklist (sledování postupu)

### Fáze 1 — SDK, Core a základ pluginu (MVP: SQLite)
- [x] `NetStar.Sdk`: definovat `SqlDialectId`, `DatabaseConnectionProfile`, `IDatabaseProvider`, `IDatabaseConnection` a DTO pro výsledky/mutace (`src/NetStar.Sdk/SqlContracts.cs`)
- [x] `NetStar.Sdk`: definovat schéma modely (`DbDatabaseNode`, `DbSchemaNode`, `DbTableDefinition`, `DbViewNode`, `DbProcedureNode`, `DbIndexDefinition`, `DbColumnDefinition`, `DbForeignKeyDefinition`)
- [x] `NetStar.Sdk`: definovat `SqlExecutionPlanNode`, `DbSchemaDiffResult`, `DbDataDiffResult`
- [x] `NetStar.Core`: `DatabaseConnectionService` (registr providerů, aktivní spojení, perzistence `.ns/sql-connections.json` bez hesel, podpora `${ENV:...}`)
- [x] `NetStar.Core` / plugin: `SqlSchemaCache` přes `IPluginCache` (`.ns/cache/netstar.plugin.sql/`)
- [x] `plugins/NetStar.Plugin.Sql`: vytvořit projekt, `manifest.json`, `THIRD-PARTY-NOTICES.md`, MSBuild copy targety do `plugins/NetStar.Plugin.Sql/`, přidat do `NetStar.sln` a `NetStar.Desktop.csproj`
- [x] `SqliteDialect` + `SqliteDatabaseProvider` (vestavěný zero-dependency P/Invoke nad `libsqlite3`: lokální soubor + `:memory:`, transakce, CRUD, `PRAGMA` introspekce, `EXPLAIN QUERY PLAN`)
- [x] Testy: `SqlFeatureTests`, `SqlPluginIntegrationTests` (15/15 prošlo)

### Fáze 2 — Zbývající dialekty a drivery
- [x] `ISqlDialect` + dialektové definice pro všech 6 dialektů (`PostgreSql`, `TSql`, `PlSql`, `MySql`, `Sqlite`, `Db2`)
- [x] `OptionalAdoNetDatabaseProvider` s dynamickým načítáním přes reflection pro PostgreSQL (`Npgsql`), SQL Server (`Microsoft.Data.SqlClient`), MySQL/MariaDB (`MySqlConnector`), Oracle (`Oracle.ManagedDataAccess.Core`) a IBM Db2 (`Net.IBM.Data.Db2`)
- [x] Volitelný balíček/scaffold `plugins/NetStar.Plugin.Sql.Db2/` (`manifest.json`, `README.md` s instrukcemi pro `.nspkg` a Db2 Connect `.lic`)
- [x] Podpora `TestConnectionAsync` a `CancellationToken` ve všech providerech
- [ ] Živé integrační ověření proti vzdáleným serverům (vyžaduje doinstalovat volitelné NuGet balíčky `Npgsql` / `Microsoft.Data.SqlClient` / `MySqlConnector` / `Oracle.ManagedDataAccess.Core` / `Net.IBM.Data.Db2` online)

### Fáze 3 — SQL Query Editor (jazykové funkce)
- [x] `SqlLanguageProvider` (`.sql`, `.pgsql`, `.psql`, `.tsql`, `.plsql`, `.pks`, `.pkb`, `.mysql`, `.sqlite`, `.db2`)
- [x] Vrstva 0: `SqlSyntaxHighlighter` (dialektová klíčová slova, `$tag$` stringy, backticks, `[ident]`, komentáře, parametry)
- [x] Vrstva 1: `SqlSemanticHighlightProvider` (zvýraznění tabulek, views a sloupců oproti schématu)
- [x] `SqlCompletionProvider` (tabulky po `FROM`/`JOIN`, návrhy `ON` podle FK, sloupce po `SELECT`/`WHERE`/`table.`, funkce a klíčová slova dialektu)
- [x] `SqlDiagnosticProvider` (neuzavřené stringy/komentáře + varování `SQL101` pro `UPDATE`/`DELETE` bez `WHERE`)
- [x] `SqlDocumentFormatter` (dialektové formátování dotazů přes `IDocumentFormattingProvider`)
- [x] Testy: formátování, dialekty a DDL generátor v `SqlPluginIntegrationTests`

### Fáze 4 — SQL Explorer a správa připojení (UI v souladu s theme)
- [x] Doplnit nové `sql.*` theme tokeny do `dark` i `light` základu v `BuiltInThemes`
- [x] `SqlExplorerPanel` (`sql.explorer` v `DockLayoutService`): strom `Připojení → Databáze → Schémata → Tabulky / Views / Procedury`
- [x] Vyhledávací filtr a akce (*+ Connect*, *Refresh*, *SQL*, *Design*, *ER Diagram*, *Diff*, *Disconnect*)
- [x] `SqlConnectionDialog` (výběr dialektu se stavem dostupnosti driveru, Remote vs. Local File picker, Auto-commit/Manual commit, Safe Mode, Read-Only, *Test Connection*)
- [ ] Vizuální ověření v běžící aplikaci v `dark` i `light` motivu a při UI Scale `140%`

### Fáze 5 — Interaktivní tabulka (CRUD) a Export
- [x] `SqlResultsGridControl` (scrollovatelný grid, stav počtu řádků a času dotazu)
- [x] Inline editace buněk, přidání/smazání řádku a **Apply Changes**
- [x] `SqlExportService` v `NetStar.Core`: streamovaný export do **CSV** (UTF-8, RFC 4180 escaping) a **JSON** s `CancellationToken`
- [x] Testy: `SqlFeatureTests.ExportService_ExportsCsvAndJsonCorrectly`

### Fáze 6 — Transakce a bezpečný režim (Safe Mode)
- [x] `SqlQuerySafetyAnalyzer` v `NetStar.Core` (detekce `UPDATE`/`DELETE` bez `WHERE`, `TRUNCATE`, `DROP TABLE`, CTE, ignoruje komentáře a string literály)
- [x] Přepínač **Auto-commit** a tlačítka **Commit** / **Rollback** v `SqlResultsGridControl`
- [x] Potvrzovací dialog `SqlSafeModeDialog` v `MainWindow` před spuštěním nebezpečných dotazů
- [x] Testy: `SqlFeatureTests.SafetyAnalyzer_*`

### Fáze 7 — Entity Designer (návrhář tabulek)
- [x] `DdlGenerator` pro všech 6 dialektů (`CREATE TABLE` / `CREATE INDEX` / `DROP TABLE`)
- [x] `SqlEntityDesignerControl` (sloupce, datové typy, nullability, PK, AI, záložky Foreign Keys / Indexes / DDL Preview, *Open DDL in Editor*)

### Fáze 8 — ER Diagramy (vizualizace vztahů)
- [x] `SqlErDiagramControl` (`DrawingContext` canvas s `{DynamicResource ...}` tokeny a překreslením při `ThemeChanged`)
- [x] Automatický layout tabulek a FK vazeb, ruční přesouvání tabulek myší
- [x] Zoom (`Ctrl+kolečko`), pan, Fit View a zvýraznění vazeb při najetí na tabulku
- [x] Export ER diagramu do HTML (interaktivní SVG) i samostatného SVG (`SqlErDiagramExporter`)

### Fáze 9 — Execution Plan (vizualizace plánu provádění)
- [x] `ExecutionPlanParser` pro všechny dialekty (`EXPLAIN ANALYZE` JSON, `SHOWPLAN_XML`, `DBMS_XPLAN`, MySQL JSON, SQLite `EXPLAIN QUERY PLAN`, Db2 `EXPLAIN`)
- [x] `SqlExecutionPlanControl` (strom operací, metriky `cost`/`rows`/`duration`/index, zvýraznění Full Table Scan přes `Token.Sql.PlanWarning` / `Token.Sql.PlanBottleneck`)
- [x] Testy: `SqlPluginIntegrationTests.ExecutionPlanParser_*` + živý `EXPLAIN QUERY PLAN` na SQLite

### Fáze 10 — Diff nástroj (struktura a data)
- [x] `SqlDiffEngine` v `NetStar.Core` (Schema Diff + Data Diff podle PK + generování migračního/sync SQL)
- [x] `SqlDiffControl` (`Token.Sql.DiffAdded`, `Token.Sql.DiffRemoved`, `Token.Sql.DiffModified`, tlačítko *Open Migration Script*)
- [x] Testy: `SqlFeatureTests.DiffEngine_DetectsSchemaAndDataDifferences`

### Fáze 11 — Příkazy, dokumentace a finální ověření
- [x] Definovat `SqlCommandIds` a `SqlActionCommand` (`sql.newConnection`, `sql.refreshExplorer`, `sql.newQuery`, `sql.executeQuery`, `sql.explainQuery`, `sql.commit`, `sql.rollback`, `sql.exportCsv`, `sql.exportJson`, `sql.showErDiagram`, `sql.compareSchemas`, `sql.compareData`) + horní menu **SQL** v `MainWindow.axaml`
- [x] Napsat `docs/sql.md` (v angličtině podle `AGENTS.md`) a přidat odkaz do `docs/README.md`
- [x] Kompletní `dotnet build src/NetStar.Desktop/NetStar.Desktop.csproj` (0 chyb, 0 varování) a SQL testy (15/15 prošlo)
