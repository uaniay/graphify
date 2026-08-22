# T-SQL Stored Procedure AST Extractor

A .NET CLI tool that uses Microsoft's [SqlScriptDOM](https://github.com/microsoft/SqlScriptDOM) to parse T-SQL stored procedures and output graphify-compatible JSON nodes and edges.

## Prerequisites

- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Build

```bash
dotnet build -c Release
```

## Usage

```bash
# Single file
dotnet run -- path/to/procedure.sql

# Multiple files
dotnet run -- procs/*.sql

# After publishing as a self-contained tool
tsql-extractor path/to/procedure.sql
```

## Output Format

Outputs JSON to stdout, compatible with graphify's node/edge schema:

```json
{
  "nodes": [
    {
      "id": "dbo_usp_getorders",
      "label": "dbo.usp_GetOrders()",
      "file_type": "code",
      "source_file": "procs/GetOrders.sql",
      "source_location": "L1"
    }
  ],
  "edges": [
    {
      "source": "dbo_usp_getorders",
      "target": "dbo_orders",
      "relation": "reads_from",
      "confidence": "EXTRACTED",
      "source_file": "procs/GetOrders.sql",
      "source_location": "L15",
      "weight": 1.0
    }
  ]
}
```

## Extracted Relations

| Relation | Source | Trigger |
|----------|--------|---------|
| `executes` | Procedure | EXEC/EXECUTE another procedure |
| `reads_from` | Procedure | SELECT FROM / JOIN |
| `writes_to` | Procedure | INSERT INTO / UPDATE / MERGE target |
| `deletes_from` | Procedure | DELETE FROM |
| `has_parameter` | Procedure | Parameter declaration |

## Integration with graphify

When `tsql-extractor` is available on PATH, graphify's `extract_sql()` will prefer it over the built-in regex parser for higher accuracy on:

- Nested control flow (IF/ELSE, WHILE, TRY/CATCH)
- Dynamic SQL detection
- MERGE statements
- CTE references
- Schema-qualified multi-part names
