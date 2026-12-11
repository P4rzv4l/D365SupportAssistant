// =============================================================================
//  CodeGenService.cs — Lê metadados de tabelas (Web API) e gera classes
//  early-bound em C# (Microsoft.Xrm.Sdk) e tipos TypeScript para web resources.
// =============================================================================

using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record ColumnInfo(string LogicalName, string SchemaName, string Type, string DisplayName,
    bool ReadOnly, IReadOnlyList<OptionInfo> Options);

public sealed record TableMetadata(string LogicalName, string SchemaName, string EntitySetName,
    string PrimaryId, string DisplayName, IReadOnlyList<ColumnInfo> Columns);

public sealed class CodeGenService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "CodeGen");

    public async Task<TableMetadata> GetTableAsync(string environmentUrl, string logicalName, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var name = logicalName.Trim().ToLowerInvariant();
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException($"Nome lógico inválido: \"{logicalName}\".");
        var def = $"{api}/EntityDefinitions(LogicalName='{name}')";

        JsonElement root;
        try
        {
            using var doc = await _reader.GetJsonAsync(env,
                $"{def}?$select=LogicalName,SchemaName,EntitySetName,PrimaryIdAttribute,DisplayName" +
                "&$expand=Attributes($select=LogicalName,SchemaName,AttributeType,AttributeTypeName,DisplayName,AttributeOf,IsValidForCreate,IsValidForUpdate)", ct);
            root = doc.RootElement.Clone();
        }
        catch (HttpRequestException ex) when (ex.Message.Contains(" 404"))
        {
            throw new InvalidOperationException($"Tabela \"{name}\" não encontrada neste ambiente.");
        }

        // Opções de picklist/status/state/multiselect vêm em consultas próprias (por tipo de metadado).
        var options = new Dictionary<string, List<OptionInfo>>();
        foreach (var cast in new[] { "PicklistAttributeMetadata", "StatusAttributeMetadata", "StateAttributeMetadata", "MultiSelectPicklistAttributeMetadata" })
        {
            var list = await _reader.GetAllAsync(env,
                $"{def}/Attributes/Microsoft.Dynamics.CRM.{cast}?$select=LogicalName&$expand=OptionSet($select=Options),GlobalOptionSet($select=Options)", ct);
            foreach (var a in list)
                options[Str(a, "LogicalName")] = ReadOptions(a, "OptionSet") is { Count: > 0 } o ? o : ReadOptions(a, "GlobalOptionSet");
        }

        var columns = new List<ColumnInfo>();
        foreach (var a in root.GetProperty("Attributes").EnumerateArray())
        {
            if (Str(a, "AttributeOf").Length > 0) continue; // colunas auxiliares (yominame, *name de lookup)
            var type = Str(a, "AttributeType");
            if (type == "Virtual")
            {
                if (!(a.TryGetProperty("AttributeTypeName", out var tn) && Str(tn, "Value") == "MultiSelectPicklistType")) continue;
                type = "MultiSelectPicklist";
            }
            var logical = Str(a, "LogicalName");
            columns.Add(new ColumnInfo(logical, Str(a, "SchemaName"), type, Label(a, "DisplayName"),
                !Bool(a, "IsValidForCreate") && !Bool(a, "IsValidForUpdate"),
                options.TryGetValue(logical, out var o) ? o : []));
        }

        return new TableMetadata(Str(root, "LogicalName"), Str(root, "SchemaName"), Str(root, "EntitySetName"),
            Str(root, "PrimaryIdAttribute"), Label(root, "DisplayName"), columns.OrderBy(c => c.LogicalName).ToList());
    }

    private static List<OptionInfo> ReadOptions(JsonElement attr, string prop) =>
        attr.TryGetProperty(prop, out var os) && os.ValueKind == JsonValueKind.Object
        && os.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array
            ? opts.EnumerateArray().Select(o => new OptionInfo(Int(o, "Value") ?? 0, Label(o, "Label"))).ToList()
            : [];

    // ── Geração de código ─────────────────────────────────────────────────────

    private static readonly HashSet<string> EntityMembers =
        ["Id", "Attributes", "LogicalName", "EntityState", "RowVersion", "KeyAttributes", "FormattedValues",
         "RelatedEntities", "ExtensionData", "HasLazyFileAttribute", "LazyFileAttributeKey", "LazyFileAttributeValue",
         "LazyFileSizeAttributeKey", "LazyFileSizeAttributeValue", "EntityLogicalName", "EntitySetName", "Fields"];

    private static bool HasEnum(ColumnInfo c) => c.Type is "Picklist" or "State" or "Status" && c.Options.Count > 0;

    private static string EnumName(TableMetadata t, ColumnInfo c) => $"{t.LogicalName}_{c.LogicalName}";

    public static string CSharp(IEnumerable<TableMetadata> tables, string ns)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated> Gerado pelo Grimório em " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " </auto-generated>");
        sb.AppendLine("using Microsoft.Xrm.Sdk;");
        sb.AppendLine("using Microsoft.Xrm.Sdk.Client;");
        sb.AppendLine();
        sb.AppendLine($"namespace {(string.IsNullOrWhiteSpace(ns) ? "Dataverse.Model" : ns.Trim())};");
        foreach (var t in tables)
        {
            var cls = Code(t.SchemaName);
            sb.AppendLine();
            foreach (var c in t.Columns.Where(HasEnum))
            {
                sb.AppendLine($"public enum {EnumName(t, c)}");
                sb.AppendLine("{");
                foreach (var (name, value) in Members(c.Options)) sb.AppendLine($"    {name} = {value},");
                sb.AppendLine("}");
                sb.AppendLine();
            }

            sb.AppendLine($"/// <summary>{Xml(t.DisplayName)} ({t.LogicalName})</summary>");
            sb.AppendLine($"[EntityLogicalName(\"{t.LogicalName}\")]");
            sb.AppendLine($"public partial class {cls} : Entity");
            sb.AppendLine("{");
            sb.AppendLine($"    public const string EntityLogicalName = \"{t.LogicalName}\";");
            sb.AppendLine($"    public const string EntitySetName = \"{t.EntitySetName}\";");
            sb.AppendLine($"    public {cls}() : base(EntityLogicalName) {{ }}");
            sb.AppendLine($"    public {cls}(Guid id) : base(EntityLogicalName, id) {{ }}");
            sb.AppendLine();
            sb.AppendLine("    public static class Fields");
            sb.AppendLine("    {");
            var used = new HashSet<string>(StringComparer.Ordinal) { cls };
            var props = t.Columns.Select(c => (Col: c, Name: Unique(Code(c.SchemaName), used))).ToList();
            foreach (var (c, name) in props) sb.AppendLine($"        public const string {name} = \"{c.LogicalName}\";");
            sb.AppendLine("    }");

            foreach (var (c, name) in props)
            {
                var l = c.LogicalName;
                sb.AppendLine();
                if (c.DisplayName.Length > 0) sb.AppendLine($"    /// <summary>{Xml(c.DisplayName)}</summary>");
                sb.AppendLine($"    [AttributeLogicalName(\"{l}\")]");
                if (c.LogicalName == t.PrimaryId && c.Type == "Uniqueidentifier")
                {
                    sb.AppendLine($"    public Guid? {name}");
                    sb.AppendLine("    {");
                    sb.AppendLine($"        get => GetAttributeValue<Guid?>(\"{l}\");");
                    sb.AppendLine($"        set {{ SetAttributeValue(\"{l}\", value); base.Id = value ?? Guid.Empty; }}");
                    sb.AppendLine("    }");
                    continue;
                }
                if (HasEnum(c))
                {
                    var en = EnumName(t, c);
                    sb.AppendLine($"    public {en}? {name}");
                    sb.AppendLine("    {");
                    sb.AppendLine($"        get => GetAttributeValue<OptionSetValue>(\"{l}\") is {{ }} o ? ({en})o.Value : null;");
                    if (!c.ReadOnly) sb.AppendLine($"        set => SetAttributeValue(\"{l}\", value is null ? null : new OptionSetValue((int)value));");
                    sb.AppendLine("    }");
                    continue;
                }
                var type = CsType(c.Type);
                sb.AppendLine(c.ReadOnly
                    ? $"    public {type} {name} => GetAttributeValue<{type}>(\"{l}\");"
                    : $"    public {type} {name} {{ get => GetAttributeValue<{type}>(\"{l}\"); set => SetAttributeValue(\"{l}\", value); }}");
            }
            sb.AppendLine("}");
        }
        return sb.ToString();
    }

    public static string TypeScript(IEnumerable<TableMetadata> tables)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// Gerado pelo Grimório em " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ". Nomes da Web API (lookups como _x_value).");
        foreach (var t in tables)
        {
            var name = Code(t.SchemaName);
            sb.AppendLine();
            foreach (var c in t.Columns.Where(HasEnum))
            {
                sb.AppendLine($"export const enum {EnumName(t, c)} {{");
                foreach (var (m, value) in Members(c.Options)) sb.AppendLine($"  {m} = {value},");
                sb.AppendLine("}");
                sb.AppendLine();
            }

            sb.AppendLine($"/** {t.DisplayName} ({t.LogicalName}), entity set \"{t.EntitySetName}\" */");
            sb.AppendLine($"export interface {name} {{");
            foreach (var c in t.Columns)
            {
                var key = c.Type is "Lookup" or "Customer" or "Owner" ? $"_{c.LogicalName}_value" : c.LogicalName;
                var type = HasEnum(c) ? EnumName(t, c) : TsType(c.Type);
                var doc = c.DisplayName.Length > 0 ? $" /** {c.DisplayName} */" : "";
                sb.AppendLine($"  {key}?: {type} | null;{doc}");
            }
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("/** Nomes lógicos para formContext.getAttribute(...) e $select. */");
            sb.AppendLine($"export const {name}Fields = {{");
            foreach (var c in t.Columns) sb.AppendLine($"  {c.LogicalName}: \"{c.LogicalName}\",");
            sb.AppendLine("} as const;");
        }
        return sb.ToString();
    }

    private static string CsType(string attributeType) => attributeType switch
    {
        "String" or "Memo" or "EntityName" => "string",
        "Integer" => "int?",
        "BigInt" => "long?",
        "Decimal" => "decimal?",
        "Double" => "double?",
        "Money" => "Money",
        "Boolean" => "bool?",
        "DateTime" => "DateTime?",
        "Lookup" or "Customer" or "Owner" => "EntityReference",
        "Uniqueidentifier" => "Guid?",
        "Picklist" or "State" or "Status" => "OptionSetValue",
        "MultiSelectPicklist" => "OptionSetValueCollection",
        "PartyList" => "EntityCollection",
        "Image" => "byte[]",
        _ => "object",
    };

    private static string TsType(string attributeType) => attributeType switch
    {
        "Integer" or "BigInt" or "Decimal" or "Double" or "Money" or "Picklist" or "State" or "Status" => "number",
        "Boolean" => "boolean",
        "PartyList" => "unknown[]",
        _ => "string", // texto, datas ISO, GUIDs, multiselect ("1,2,3")
    };

    /// <summary>Membros de enum a partir dos rótulos: identificadores válidos e únicos.</summary>
    private static IEnumerable<(string Name, int Value)> Members(IEnumerable<OptionInfo> options)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in options)
        {
            var id = Identifier(o.Label);
            yield return (Unique(id == "_" ? $"_{o.Value}".Replace('-', 'm') : id, used), o.Value);
        }
    }

    private static string Unique(string name, HashSet<string> used)
    {
        if (EntityMembers.Contains(name)) name += "_1";
        var n = name;
        for (var i = 2; !used.Add(n); i++) n = $"{name}_{i}";
        return n;
    }

    /// <summary>SchemaName já é identificador válido; mantém como está (só corrige se não for).</summary>
    private static string Code(string schema) =>
        schema.Length > 0 && (char.IsAsciiLetter(schema[0]) || schema[0] == '_') && schema.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? schema : Identifier(schema);

    /// <summary>"Não iniciado (2)" → "NaoIniciado2". Começa com letra ou "_".</summary>
    public static string Identifier(string text)
    {
        var sb = new StringBuilder();
        var upper = true;
        foreach (var ch in (text ?? "").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsAsciiLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(upper ? char.ToUpperInvariant(ch) : ch);
                upper = false;
            }
            else upper = true;
        }
        if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }

    private static string Xml(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
