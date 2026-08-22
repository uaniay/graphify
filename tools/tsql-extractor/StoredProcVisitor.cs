using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace TsqlExtractor;

public class StoredProcVisitor : TSqlConcreteFragmentVisitor
{
    private readonly string _sourceFile;
    private string? _currentProcId;
    private string? _currentProcName;
    private DmlContext _dmlContext = DmlContext.None;
    private readonly HashSet<string> _dmlTargets = new();

    public List<Dictionary<string, object>> Nodes { get; } = new();
    public List<Dictionary<string, object>> Edges { get; } = new();

    public StoredProcVisitor(string sourceFile)
    {
        _sourceFile = sourceFile;
    }

    public override void ExplicitVisit(CreateProcedureStatement node)
    {
        var procName = GetSchemaObjectName(node.ProcedureReference.Name);
        var procId = MakeId(procName);
        var prevProc = _currentProcId;
        var prevName = _currentProcName;
        _currentProcId = procId;
        _currentProcName = procName;

        AddNode(procId, procName + "()", "code", node.StartLine);

        foreach (var param in node.Parameters)
        {
            var paramName = param.VariableName.Value;
            var paramType = FragmentToSql(param.DataType);
            var paramId = MakeId(procName + "." + paramName);
            var label = $"{paramName} ({paramType})";
            if (param.Modifier == ParameterModifier.Output)
                label += " OUTPUT";

            AddNode(paramId, label, "code", param.StartLine);
            AddEdge(procId, paramId, "has_parameter", "EXTRACTED", param.StartLine);
        }

        base.ExplicitVisit(node);

        _currentProcId = prevProc;
        _currentProcName = prevName;
    }

    public override void ExplicitVisit(AlterProcedureStatement node)
    {
        var procName = GetSchemaObjectName(node.ProcedureReference.Name);
        var procId = MakeId(procName);
        var prevProc = _currentProcId;
        var prevName = _currentProcName;
        _currentProcId = procId;
        _currentProcName = procName;

        AddNode(procId, procName + "()", "code", node.StartLine);

        foreach (var param in node.Parameters)
        {
            var paramName = param.VariableName.Value;
            var paramType = FragmentToSql(param.DataType);
            var paramId = MakeId(procName + "." + paramName);
            var label = $"{paramName} ({paramType})";
            if (param.Modifier == ParameterModifier.Output)
                label += " OUTPUT";

            AddNode(paramId, label, "code", param.StartLine);
            AddEdge(procId, paramId, "has_parameter", "EXTRACTED", param.StartLine);
        }

        base.ExplicitVisit(node);

        _currentProcId = prevProc;
        _currentProcName = prevName;
    }

    public override void ExplicitVisit(CreateFunctionStatement node)
    {
        var funcName = GetSchemaObjectName(node.Name);
        var funcId = MakeId(funcName);
        var prevProc = _currentProcId;
        var prevName = _currentProcName;
        _currentProcId = funcId;
        _currentProcName = funcName;

        AddNode(funcId, funcName + "()", "code", node.StartLine);

        foreach (var param in node.Parameters)
        {
            var paramName = param.VariableName.Value;
            var paramType = FragmentToSql(param.DataType);
            var paramId = MakeId(funcName + "." + paramName);

            AddNode(paramId, $"{paramName} ({paramType})", "code", param.StartLine);
            AddEdge(funcId, paramId, "has_parameter", "EXTRACTED", param.StartLine);
        }

        base.ExplicitVisit(node);

        _currentProcId = prevProc;
        _currentProcName = prevName;
    }

    public override void ExplicitVisit(CreateTableStatement node)
    {
        var tableName = GetSchemaObjectName(node.SchemaObjectName);

        if (tableName.StartsWith("#") && _currentProcId != null)
        {
            var tempId = MakeId(_currentProcName + "." + tableName);
            AddNode(tempId, tableName, "code", node.StartLine);
            AddEdge(_currentProcId, tempId, "creates_temp", "EXTRACTED", node.StartLine);
        }
        else
        {
            var tableId = MakeId(tableName);
            AddNode(tableId, tableName, "code", node.StartLine);
        }

        base.ExplicitVisit(node);
    }

    public override void ExplicitVisit(DeclareTableVariableStatement node)
    {
        if (_currentProcId != null)
        {
            var varName = node.Body.VariableName.Value;
            var tempId = MakeId(_currentProcName + "." + varName);

            AddNode(tempId, varName, "code", node.StartLine);
            AddEdge(_currentProcId, tempId, "creates_temp", "EXTRACTED", node.StartLine);
        }

        base.ExplicitVisit(node);
    }

    public override void ExplicitVisit(CreateViewStatement node)
    {
        var viewName = GetSchemaObjectName(node.SchemaObjectName);
        var viewId = MakeId(viewName);

        AddNode(viewId, viewName, "code", node.StartLine);

        var prevProc = _currentProcId;
        var prevName = _currentProcName;
        _currentProcId = viewId;
        _currentProcName = viewName;

        base.ExplicitVisit(node);

        _currentProcId = prevProc;
        _currentProcName = prevName;
    }

    public override void ExplicitVisit(ExecuteStatement node)
    {
        if (_currentProcId != null)
        {
            var spec = node.ExecuteSpecification;
            if (spec?.ExecutableEntity is ExecutableProcedureReference procRef)
            {
                var targetName = GetSchemaObjectName(procRef.ProcedureReference.ProcedureReference.Name);
                if (targetName.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase))
                {
                    AddEdge(_currentProcId, MakeId("dynamic_sql"), "executes", "AMBIGUOUS", node.StartLine);
                }
                else
                {
                    var targetId = MakeId(targetName);
                    AddEdge(_currentProcId, targetId, "executes", "EXTRACTED", node.StartLine);
                }
            }
            else if (spec?.ExecutableEntity is ExecutableStringList)
            {
                AddEdge(_currentProcId, MakeId("dynamic_sql"), "executes", "AMBIGUOUS", node.StartLine);
            }
        }

        base.ExplicitVisit(node);
    }

    public override void ExplicitVisit(SelectStatement node)
    {
        var prev = _dmlContext;
        _dmlContext = DmlContext.Select;
        base.ExplicitVisit(node);
        _dmlContext = prev;
    }

    public override void ExplicitVisit(InsertStatement node)
    {
        if (_currentProcId != null)
        {
            var target = node.InsertSpecification?.Target;
            if (target is NamedTableReference namedTarget)
            {
                var tableName = GetSchemaObjectName(namedTarget.SchemaObject);
                var tableId = MakeId(tableName);
                AddEdge(_currentProcId, tableId, "writes_to", "EXTRACTED", node.StartLine);
                _dmlTargets.Add(tableId);
            }
        }

        var prev = _dmlContext;
        _dmlContext = DmlContext.Insert;
        base.ExplicitVisit(node);
        _dmlContext = prev;
        _dmlTargets.Clear();
    }

    public override void ExplicitVisit(UpdateStatement node)
    {
        if (_currentProcId != null)
        {
            var target = node.UpdateSpecification?.Target;
            if (target is NamedTableReference namedTarget)
            {
                var tableName = GetSchemaObjectName(namedTarget.SchemaObject);
                var tableId = MakeId(tableName);
                AddEdge(_currentProcId, tableId, "writes_to", "EXTRACTED", node.StartLine);
                _dmlTargets.Add(tableId);
            }
        }

        var prev = _dmlContext;
        _dmlContext = DmlContext.Update;
        base.ExplicitVisit(node);
        _dmlContext = prev;
        _dmlTargets.Clear();
    }

    public override void ExplicitVisit(DeleteStatement node)
    {
        if (_currentProcId != null)
        {
            var target = node.DeleteSpecification?.Target;
            if (target is NamedTableReference namedTarget)
            {
                var tableName = GetSchemaObjectName(namedTarget.SchemaObject);
                var tableId = MakeId(tableName);
                AddEdge(_currentProcId, tableId, "deletes_from", "EXTRACTED", node.StartLine);
                _dmlTargets.Add(tableId);
            }
        }

        var prev = _dmlContext;
        _dmlContext = DmlContext.Delete;
        base.ExplicitVisit(node);
        _dmlContext = prev;
        _dmlTargets.Clear();
    }

    public override void ExplicitVisit(MergeStatement node)
    {
        if (_currentProcId != null)
        {
            var target = node.MergeSpecification?.Target;
            if (target is NamedTableReference namedTarget)
            {
                var tableName = GetSchemaObjectName(namedTarget.SchemaObject);
                var tableId = MakeId(tableName);
                AddEdge(_currentProcId, tableId, "writes_to", "EXTRACTED", node.StartLine);
                _dmlTargets.Add(tableId);
            }
        }

        var prev = _dmlContext;
        _dmlContext = DmlContext.Merge;
        base.ExplicitVisit(node);
        _dmlContext = prev;
        _dmlTargets.Clear();
    }

    public override void ExplicitVisit(NamedTableReference node)
    {
        if (_currentProcId != null && _dmlContext != DmlContext.None)
        {
            var tableName = GetSchemaObjectName(node.SchemaObject);
            var tableId = MakeId(tableName);

            if (!_dmlTargets.Contains(tableId))
                AddEdge(_currentProcId, tableId, "reads_from", "EXTRACTED", node.StartLine);
        }

        base.ExplicitVisit(node);
    }

    #region Helpers

    private void AddNode(string id, string label, string fileType, int line)
    {
        if (Nodes.Any(n => (string)n["id"] == id)) return;

        Nodes.Add(new Dictionary<string, object>
        {
            ["id"] = id,
            ["label"] = label,
            ["file_type"] = fileType,
            ["source_file"] = _sourceFile,
            ["source_location"] = $"L{line}"
        });
    }

    private void AddEdge(string source, string target, string relation, string confidence, int line)
    {
        Edges.Add(new Dictionary<string, object>
        {
            ["source"] = source,
            ["target"] = target,
            ["relation"] = relation,
            ["confidence"] = confidence,
            ["source_file"] = _sourceFile,
            ["source_location"] = $"L{line}",
            ["weight"] = 1.0
        });
    }

    private static string MakeId(string name)
    {
        return name.ToLowerInvariant()
            .Replace("[", "")
            .Replace("]", "")
            .Replace(" ", "_")
            .Replace(".", "_");
    }

    private static string GetSchemaObjectName(SchemaObjectName schemaObject)
    {
        var parts = new List<string>();

        if (schemaObject.SchemaIdentifier != null)
            parts.Add(schemaObject.SchemaIdentifier.Value);

        parts.Add(schemaObject.BaseIdentifier.Value);

        return string.Join(".", parts);
    }

    private static string FragmentToSql(TSqlFragment fragment)
    {
        var gen = new Sql160ScriptGenerator();
        gen.GenerateScript(fragment, out string sql);
        return sql.Trim();
    }

    private enum DmlContext
    {
        None,
        Select,
        Insert,
        Update,
        Delete,
        Merge
    }

    #endregion
}
