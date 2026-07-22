using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace TsqlExtractor;

public class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: tsql-extractor <file.sql> [file2.sql ...]");
            return 1;
        }

        var allNodes = new List<Dictionary<string, object>>();
        var allEdges = new List<Dictionary<string, object>>();

        foreach (var filePath in args)
        {
            if (!File.Exists(filePath))
            {
                Console.Error.WriteLine($"File not found: {filePath}");
                continue;
            }

            var sql = File.ReadAllText(filePath);
            var parser = new TSql160Parser(initialQuotedIdentifiers: false);

            using var reader = new StringReader(sql);
            var tree = parser.Parse(reader, out IList<ParseError> errors);

            if (errors.Count > 0)
            {
                foreach (var error in errors)
                    Console.Error.WriteLine($"Parse error in {filePath}: L{error.Line} - {error.Message}");
            }

            if (tree == null) continue;

            var visitor = new StoredProcVisitor(filePath);
            tree.Accept(visitor);

            allNodes.AddRange(visitor.Nodes);
            allEdges.AddRange(visitor.Edges);
        }

        var result = new Dictionary<string, object>
        {
            ["nodes"] = allNodes,
            ["edges"] = allEdges
        };

        var options = new JsonSerializerOptions { WriteIndented = true };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return 0;
    }
}
