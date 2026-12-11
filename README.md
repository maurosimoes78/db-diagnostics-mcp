# db-diagnostics-mcp

[![CI](https://github.com/maurosimoes78/db-diagnostics-mcp/actions/workflows/ci.yml/badge.svg)](https://github.com/maurosimoes78/db-diagnostics-mcp/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A **read-only** [Model Context Protocol](https://modelcontextprotocol.io) server for database and
application-log diagnostics, written in C# on .NET 8 with the official MCP C# SDK.

I built it to answer the questions that come up every time something gets slow in production —
*what does this table look like, why is this query slow, which index is missing, and what did the
application log at that moment?* — from any MCP client, without ever handing out a connection
that can change data.

- **Schema inspection** — tables, columns, indexes and foreign keys.
- **Query plans** — `EXPLAIN` and `EXPLAIN ANALYZE` for a slow `SELECT`, validated first and executed
  in a read-only transaction with a timeout.
- **Index advice** — finds filtered full table scans in the plan and proposes `CREATE INDEX`
  statements (returned as text, never executed).
- **Bounded sampling** — run a `SELECT` and get at most *N* rows back, with sensitive data masked.
- **Log search** — list, tail and search a log directory by regular expression, time window and level;
  stack traces stay attached to their entry.
- **PostgreSQL** (Npgsql) and **SQLite** (great for demos and for tests without infrastructure),
  behind one provider interface.

## Contents

- [Safety model](#safety-model)
- [Tools](#tools)
- [Installation](#installation)
- [Configuration](#configuration)
- [Connecting an MCP client](#connecting-an-mcp-client)
- [Examples](#examples)
- [Architecture](#architecture)
- [Development](#development)
- [License](#license)

## Safety model

Every guarantee is enforced in more than one place, so a mistake in one layer is caught by the next.

| Layer | What it does |
|---|---|
| **SQL guard** | A SQL lexer that follows the target engine's lexical rules (PostgreSQL and SQLite differ on nested comments, `E'...'` strings, dollar quoting and `[...]` identifiers) strips comments and literals, then a chain of rules accepts only a single `SELECT`/`WITH` statement. It blocks data-modifying keywords anywhere in the text (e.g. `WITH x AS (DELETE …)`, `SELECT … INTO`), transaction control, row-locking clauses (`FOR UPDATE/SHARE`) and functions with side effects or that run SQL passed as a string (`pg_sleep`, `pg_read_file`, `nextval`, `set_config`, `ts_stat`, the `dblink*`, `lo_*`, `pg_advisory*`, `pg_logical_*` and `*_to_xml` families, `load_extension`, …). PostgreSQL `U&"…"` escapes are refused, so a blocked name cannot be spelled in disguise. A deny-list cannot be complete: also `REVOKE EXECUTE` on such functions from the login. |
| **Checked by the engine itself** | A guard that reasons about text can be fooled when its lexer and the database's disagree, so every rule that matters is enforced again on the database's own parse. PostgreSQL: Npgsql's SQL rewriting is turned off, so each command is a single prepared statement and the server refuses `SELECT 1; COMMIT; …`; before a statement is executed (`run_select`, `explain_query analyze=true`), the server's verbose plan of the exact statement is inspected: a denied function, or any VOLATILE function (bar a few harmless ones such as `random()`), rejects the call. Volatile is the default for user-defined functions, so wrappers around side effects are caught without being listed. What neither the plan nor the statement shows — a function reached only through a custom operator, cast or aggregate, one hidden inside an existing view, one wrapped in a function wrongly declared IMMUTABLE or STABLE, or one the planner evaluates while planning — is left to the login's privileges. Statistics functions behind `pg_locks` and `pg_stat_activity` are allowed, and so are those of the `pg_stat_statements` extension when the extension itself owns them. SQLite: an authorizer callback allows only reads (`SELECT`, table reads, a few schema pragmas) and checks every function call against the same deny-list, so a smuggled `COMMIT`, `ATTACH`, `PRAGMA`, write or denied call is refused while SQLite prepares it. |
| **Read-only transaction** | PostgreSQL: `SET TRANSACTION READ ONLY` plus transaction-local `statement_timeout` and `lock_timeout`, always rolled back — `EXPLAIN ANALYZE` cannot persist anything. SQLite: file databases are opened with `Mode=ReadOnly` and without pooling, `PRAGMA query_only = ON`, a progress handler interrupts statements that exceed the timeout, and the size of any value a statement builds is capped at 10 MB. |
| **Size limits** | `run_select` wraps the query in `SELECT * FROM (…) LIMIT n+1`, so the database stops early; at most `Limits:MaxRows` rows (hard ceiling 10,000) come back. Text is read sequentially and cut at `Limits:MaxCellLength` characters per cell, and reading stops once the sample holds `Limits:MaxResultCharacters` (checked after each row, so one row can go over by at most its own size); either way the result says `truncated`. |
| **Redaction** | Result columns whose names look sensitive (`password`, `token`, `api_key`, `ssn`, `card_number`, …) are masked; e-mail addresses, bearer tokens, JWTs, `password=`/`"password_hash":` pairs, credentials in URLs and Luhn-valid card numbers (also when stored in numeric columns) are masked in values, plan text, error messages and log lines. Database error messages lose everything they quote. Masking by column name is best-effort — an alias or an expression hides the name — so keep sensitive columns out of reach of the login (see below). |
| **Log sandbox** | Only the files `list_log_files` shows can be read: files under the configured directory that match the configured patterns. Absolute paths, `..` traversal, symbolic links (on the file or on any directory below the root) and file-system aliases such as Windows short names or alternate data streams are refused. Log entries are redacted *before* a search pattern is applied, so a pattern cannot be used to probe a masked value. Each query has a time budget, and oversized lines are clipped. |
| **Least privilege** | These layers reduce risk; they do not replace permissions. Point the server at a database login that can only read what it should. `samples/postgres/init.sql` shows a `diagnostics` role with `SELECT` grants and `default_transaction_read_only = on`; column-level grants are the reliable way to hide sensitive columns. |

All tools are advertised with `readOnlyHint: true`.

## Tools

| Tool | Purpose | Main arguments |
|---|---|---|
| `list_tables` | Tables and views, with kind and estimated row count (PostgreSQL). | — |
| `describe_table` | Columns, indexes and foreign keys of one table. | `table` (`orders` or `sales.orders`) |
| `explain_query` | Execution plan of a `SELECT`; `analyze=true` executes it to get real timings. | `sql`, `analyze` |
| `suggest_indexes` | Explains the query and proposes indexes for filtered full scans. | `sql`, `analyze` |
| `run_select` | Runs a `SELECT` and returns a bounded, redacted sample. | `sql`, `maxRows` |
| `list_log_files` | Files available in the log directory. | — |
| `tail_log` | Last entries of a file, optionally filtered. | `file`, `lines`, `pattern`, `minLevel` |
| `search_logs` | Search one or all files (in name order) by regex, time window and level. | `pattern`, `file`, `since`, `until`, `minLevel`, `limit` |

Time bounds accept ISO-8601 instants (`2025-03-10T08:00:00Z`) or durations relative to now
(`30s`, `15m`, `2h`, `1d`). Levels are `TRACE`, `DEBUG`, `INFO`, `WARN`, `ERROR`, `FATAL`, and the
usual aliases (`Information`, `WRN`, `Critical`, …) are recognised. Log results carry `truncated`
(more entries matched than were returned) and `timedOut` (the time budget ran out; the entries found
so far are returned).

### How index advice works

The engine-specific part only finds full scans: a `Seq Scan` with a `Filter` in PostgreSQL, or a
`SCAN <table>` without an index in SQLite's `EXPLAIN QUERY PLAN` (where the predicate is recovered
from the query's `WHERE`/`ON` clauses). The shared advisor then takes the columns of that table that
the predicate references, puts equality columns before range columns (up to three), ignores join
conditions (`a.x = b.y`) and arguments of function calls (`lower(email) = …` cannot use a plain
index), and drops the suggestion when an existing index already starts with the leading column.
The advisor reads the plan before redaction; only its output is masked. It is a heuristic meant to point you in the right direction — always check the
plan again after creating an index.

## Installation

Requirements: the [.NET 8 SDK](https://dotnet.microsoft.com/download) (or newer).

```bash
git clone https://github.com/maurosimoes78/db-diagnostics-mcp.git
cd db-diagnostics-mcp
dotnet publish src/DbDiagnostics.Server -c Release -o ./publish
```

This produces `publish/db-diagnostics-mcp(.exe)` and `publish/db-diagnostics-mcp.dll`.
You can also install it as a global .NET tool from the source tree:

```bash
dotnet pack src/DbDiagnostics.Server -c Release -o ./nupkg
dotnet tool install --global DbDiagnostics.Mcp --add-source ./nupkg   # then start it as "db-diagnostics-mcp"
```

### Try it with the demo database

```bash
# SQLite: a small shop with 5,000 orders
sqlite3 demo.db < samples/sqlite/demo.sql

# PostgreSQL: 200,000 orders, a read-only "diagnostics" login, and a volatile function
# ("touch order") that the server refuses to call
docker compose up -d
```

## Configuration

Settings come from (lowest to highest precedence) `appsettings.json` next to the executable, a file
passed with `--config <path>` or `--config=<path>` (or the `DBDIAG_CONFIG` variable), environment variables prefixed with
`DBDIAG_` (use `__` as the section separator), and command-line arguments (`--Section:Key=value`).
No other source is read.

```json
{
  "Database": {
    "Provider": "postgres",
    "ConnectionString": "Host=localhost;Port=55432;Database=shop;Username=diagnostics;Password=..."
  },
  "Limits": { "CommandTimeoutSeconds": 15, "MaxRows": 100, "MaxCellLength": 4096 },
  "Safety": { "MaxSqlLength": 20000, "AdditionalDeniedFunctions": [], "AdditionalForbiddenKeywords": [] },
  "Redaction": { "Enabled": true, "SensitiveColumnPatterns": [], "AdditionalValuePatterns": [] },
  "Logs": { "Directory": "/var/log/myapp", "FilePatterns": [], "MaxResults": 200, "QueryTimeoutSeconds": 30 }
}
```

| Key | Default | Notes |
|---|---|---|
| `Database:Provider` | `sqlite` | `sqlite` or `postgres` (aliases: `sqlite3`, `postgresql`, `pg`, `npgsql`). |
| `Database:ConnectionString` | — | Required for the database tools. Keep it out of source control — prefer `DBDIAG_Database__ConnectionString`. |
| `Limits:CommandTimeoutSeconds` | `15` | Timeout for every statement (`statement_timeout` on PostgreSQL, a progress handler on SQLite). |
| `Limits:MaxRows` | `100` | Upper bound for `run_select` (hard ceiling 10,000). |
| `Limits:MaxCellLength` | `4096` | Characters kept per text cell; longer values end with `…[truncated]`. Arrays come back as JSON arrays (cut to the same size, elements redacted). Values .NET cannot represent (an interval with months, a numeric `NaN`, a numeric array holding `NULL` or with several dimensions) are shown as a placeholder — cast them to text to see them. |
| `Limits:MaxResultCharacters` | `1000000` | Characters one sample may hold in total. |
| `Safety:*` | | Extra keywords/functions to block on top of the built-in lists. |
| `Redaction:Enabled` | `true` | `SensitiveColumnPatterns` and `AdditionalValuePatterns` are regular expressions added to the defaults. |
| `Logs:Directory` | — | Root of the log files; the log tools are disabled while it is empty. |
| `Logs:FilePatterns` | `*.log`, `*.txt`, `*.json`, `*.log.*` | Patterns added here extend the defaults. |
| `Logs:MaxResults` | `200` | Upper bound for `tail_log`/`search_logs`. |
| `Logs:QueryTimeoutSeconds` | `30` | Time budget of one tail or search. |
| `Logs:MaxLinesPerEntry` | `50` | Continuation lines (stack traces) folded into one entry. |
| `Logs:MaxLineLength` | `16384` | Characters kept per physical line. |
| `Logs:TailWindowBytes` | `262144` | How much of the end of a file `tail_log` reads first; the window widens until enough entries are found (line numbers are then omitted). |

The server starts even without a database — the log tools keep working and the database tools
explain what is missing. Log lines go to stderr; stdout is reserved for the protocol.

Log timestamps are read from the start of each line (ISO-8601 with `T` or a space, optional fraction
and offset, optionally in brackets) or from the `@t`/`timestamp`/`time` property of JSON lines.
Timestamps without an offset are treated as UTC.

## Connecting an MCP client

The server speaks MCP over stdio. Most clients accept a definition like this one
(the `mcpServers` format):

```json
{
  "mcpServers": {
    "db-diagnostics": {
      "command": "dotnet",
      "args": [
        "/path/to/publish/db-diagnostics-mcp.dll",
        "--Database:Provider=sqlite",
        "--Database:ConnectionString=Data Source=/path/to/demo.db",
        "--Logs:Directory=/path/to/db-diagnostics-mcp/samples/logs"
      ]
    }
  }
}
```

With PostgreSQL, keep the password in the environment instead of the arguments:

```json
{
  "mcpServers": {
    "db-diagnostics": {
      "command": "db-diagnostics-mcp",
      "args": ["--config", "/etc/db-diagnostics/settings.json"],
      "env": {
        "DBDIAG_Database__Provider": "postgres",
        "DBDIAG_Database__ConnectionString": "Host=db.internal;Database=shop;Username=diagnostics;Password=<from your secret store>"
      }
    }
  }
}
```

Visual Studio Code (`.vscode/mcp.json`):

```json
{
  "servers": {
    "db-diagnostics": {
      "type": "stdio",
      "command": "db-diagnostics-mcp",
      "args": ["--Database:ConnectionString=Data Source=${workspaceFolder}/demo.db", "--Logs:Directory=${workspaceFolder}/logs"]
    }
  }
}
```

To check the server by hand, the [MCP Inspector](https://github.com/modelcontextprotocol/inspector) works well:

```bash
npx @modelcontextprotocol/inspector dotnet publish/db-diagnostics-mcp.dll --Database:ConnectionString="Data Source=demo.db"
```

## Examples

**Why is the "pending orders" page slow?**

`suggest_indexes` with
`SELECT * FROM orders WHERE status = 'pending' AND created_at >= '2025-06-01'` on the PostgreSQL demo:

```json
{
  "suggestions": [
    {
      "table": "public.orders",
      "columns": ["status", "created_at"],
      "reason": "Full scan of public.orders reading ~200,000 rows (Seq Scan with Filter ((orders.created_at >= '2025-06-01 00:00:00-03'::timestamp with time zone) AND (orders.status = 'pending'::text)), 176,674 rows removed by the filter); an index on (status, created_at) lets the predicate use an index lookup.",
      "createStatement": "CREATE INDEX CONCURRENTLY \"ix_orders_status_created_at\" ON \"public\".\"orders\" (\"status\", \"created_at\");"
    }
  ],
  "plan": "[ { \"Plan\": { \"Node Type\": \"Seq Scan\", ... } } ]"
}
```

**What did the application log around the incident?**

`search_logs` with `pattern = "timeout|deadlock"`, `minLevel = "ERROR"`, `since = "2025-03-10T08:00:00Z"`
on `samples/logs`:

```json
{
  "entries": [
    {
      "file": "app.log",
      "lineNumber": 7,
      "timestamp": "2025-03-10T08:30:00.5+00:00",
      "level": "ERROR",
      "message": "2025-03-10 08:30:00.500 ERROR [db] Query failed: canceling statement due to statement timeout\nSystem.TimeoutException: canceling statement due to statement timeout\n   at Shop.Data.OrderRepository.FindPendingAsync(CancellationToken ct) in OrderRepository.cs:line 88\n   at Shop.Api.OrdersController.Get(String status) in OrdersController.cs:line 31"
    },
    { "file": "app.log", "lineNumber": 13, "level": "ERROR", "message": "2025-03-10 09:02:44.250 ERROR [db] Deadlock detected while updating order 1234", "timestamp": "2025-03-10T09:02:44.25+00:00" },
    { "file": "scheduler.log", "lineNumber": 3, "level": "ERROR", "message": "{\"@t\":\"2025-03-10T08:30:01.0000000Z\",\"@l\":\"Error\",\"@m\":\"Order sync failed: timeout talking to db\"}", "timestamp": "2025-03-10T08:30:01+00:00" }
  ],
  "filesScanned": 2,
  "truncated": false,
  "timedOut": false
}
```

**Writes are refused before they reach the database**

`run_select` with `WITH gone AS (DELETE FROM orders RETURNING *) SELECT * FROM gone` returns a tool
error (`isError: true`): `An error occurred invoking 'run_select': Query rejected: keyword 'DELETE' is not allowed.`

## Architecture

```
src/
  DbDiagnostics.Core         domain: abstractions, SQL guard, redaction, index advisor, log search
  DbDiagnostics.Sqlite       SQLite provider (Microsoft.Data.Sqlite)
  DbDiagnostics.PostgreSql   PostgreSQL provider (Npgsql)
  DbDiagnostics.Server       MCP host: composition root and tool adapters
tests/
  DbDiagnostics.Tests        unit, SQLite integration, PostgreSQL integration and end-to-end MCP tests
```

The core knows nothing about a particular engine or about MCP; the providers know nothing about
each other; the server only composes and adapts. Design patterns are named in the code where they
are used:

| Pattern | Where |
|---|---|
| **Abstract Factory** | `IDatabaseProviderFactory` creates a matching family per engine: session, statement auditor, schema inspector, explainer, full-scan detector and SQL dialect. Supporting another database means adding one factory. |
| **Strategy** | `IReadOnlySession`, `IStatementAuditor`, `ISchemaInspector`, `IQueryExplainer`, `IFullScanDetector`, `ISqlDialect` (with its `SqlSyntax`), `ILogLineParser`, `IRedactionRule`. |
| **Chain of Responsibility** | `SqlGuard` runs `ISqlRule`s in order and stops at the first rejection. |
| **Decorator** | `GuardedQueryExplainer`/`GuardedQueryRunner` validate SQL; `RedactingQueryExplainer`/`RedactingQueryRunner` mask the output. |
| **Composite** | `AllOfSpecification` over log filters (Specification). |
| **Template Method** | `AnsiSqlDialect.CreateIndexStatement` with the `CreateIndexKeyword` hook that PostgreSQL overrides for `CREATE INDEX CONCURRENTLY`. |
| **Lazy initialisation** | `DatabaseToolkitProvider` builds the database services on first use, so configuration errors are reported by the tools instead of crashing the process. |
| **Null Object** | `NullTextRedactor` / `NoSensitiveColumns` when redaction is disabled; `NoStatementAudit` for SQLite, whose authorizer already checks while preparing. |
| **Facade** | `LogQueryService` over catalog, reader, filters and redaction; `IndexAdviceService` over explainer, advisor and redaction. |
| **Registry** | `DatabaseProviderRegistry` resolves a factory by name or alias. |

`ServiceCollectionExtensions.AddDbDiagnostics` is the single composition root.

## Development

```bash
dotnet build
dotnet test                     # unit, SQLite and end-to-end MCP tests
```

The end-to-end tests start the real server executable over stdio and drive it with the official
MCP client. The PostgreSQL integration tests run when `DBDIAG_TEST_POSTGRES` holds a connection
string; with the bundled compose file:

```bash
docker compose up -d
export DBDIAG_TEST_POSTGRES="Host=localhost;Port=55432;Database=shop;Username=diagnostics;Password=diagnostics"
dotnet test --filter "FullyQualifiedName~PostgreSql"
```

The credentials in `docker-compose.yml` and `samples/postgres/init.sql` are throwaway defaults for a
local container — never reuse them anywhere else.

CI builds and tests on Linux and Windows, and runs the PostgreSQL suite against a `postgres:16-alpine`
service container.

## License

[MIT](LICENSE) © 2026 Mauro Simoes
