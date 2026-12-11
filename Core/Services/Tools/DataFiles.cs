// =============================================================================
//  DataFiles.cs — Ferramentas de arquivo (port dos scripts de JSON/Excel/CSV do
//  uteis): abrir/salvar tabelas e as operações Duplicados, Comparar e Resumo.
//  Tudo vira DataTable de texto: a grade da UI e a exportação usam direto.
// =============================================================================

using ClosedXML.Excel;
using Microsoft.VisualBasic.FileIO;
using System.Data;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace D365Assistant.Core.Services.Tools;

public static class TabularFile
{
    public const string OpenFilter = "Dados (*.json;*.xlsx;*.csv)|*.json;*.xlsx;*.csv";
    public const string SaveFilter = "Excel (*.xlsx)|*.xlsx|JSON (*.json)|*.json|CSV (*.csv)|*.csv";

    public static DataTable Load(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" => FromJson(File.ReadAllText(path)),
        ".xlsx" => FromExcel(path),
        ".csv" => FromCsv(path),
        var ext => throw new NotSupportedException($"Formato {ext} não suportado (use .json, .xlsx ou .csv)."),
    };

    public static void Save(DataTable t, string path)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".xlsx":
                SaveWorkbook([t], path);
                break;
            case ".json":
                var arr = new JsonArray();
                foreach (DataRow row in t.Rows)
                {
                    var o = new JsonObject();
                        // shortcut: tudo sai como texto (números, true/false e listas viram string); guardar o JsonNode original se precisar ida e volta fiel.
                foreach (DataColumn c in t.Columns) o[c.ColumnName] = row[c]?.ToString() ?? "";
                    arr.Add(o);
                }
                File.WriteAllText(path, arr.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
                break;
            case ".csv":
                // ';' + BOM: abre certo no Excel em português.
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(";", t.Columns.Cast<DataColumn>().Select(c => Csv(c.ColumnName))));
                foreach (DataRow row in t.Rows)
                    sb.AppendLine(string.Join(";", row.ItemArray.Select(v => Csv(v?.ToString() ?? ""))));
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
                break;
            default:
                throw new NotSupportedException("Salve como .xlsx, .json ou .csv.");
        }
    }

    /// <summary>Uma aba por tabela (nome da aba = TableName).</summary>
    public static void SaveWorkbook(IEnumerable<DataTable> tables, string path)
    {
        using var wb = new XLWorkbook();
        foreach (var t in tables)
        {
            var ws = wb.Worksheets.Add(SheetName(t.TableName));
            for (var c = 0; c < t.Columns.Count; c++) ws.Cell(1, c + 1).Value = t.Columns[c].ColumnName;
            for (var r = 0; r < t.Rows.Count; r++)
                for (var c = 0; c < t.Columns.Count; c++)
                    ws.Cell(r + 2, c + 1).Value = Cell(t.Rows[r][c]?.ToString() ?? "");
            ws.Row(1).Style.Font.Bold = true;
            ws.Columns().AdjustToContents(1, 500, 8, 80); // medir tudo trava em arquivos grandes
        }
        wb.SaveAs(path);
    }

    // ── JSON ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Aceita: lista de objetos; {"value": [...]} (OData); ou objeto de grupos
    /// {"chave": [...]} — nesse caso a chave vira a coluna "_grupo".
    /// Objetos aninhados viram colunas "a.b".
    /// </summary>
    public static DataTable FromJson(string json)
    {
        var root = JsonNode.Parse(json) ?? throw new InvalidDataException("JSON vazio.");
        var t = new DataTable("Dados");
        // Chave JSON → coluna, com comparação exata: "Id" e "id" viram colunas diferentes
        // (DataTable compara nomes sem diferenciar maiúsculas).
        var columns = new Dictionary<string, DataColumn>(StringComparer.Ordinal);
        void Add(JsonNode? item, string? group) => AddRow(t, columns, item, group);
        switch (root)
        {
            case JsonArray arr:
                foreach (var item in arr) Add(item, null);
                break;
            case JsonObject obj when obj["value"] is JsonArray value:
                foreach (var item in value) Add(item, null);
                break;
            case JsonObject obj when obj.Count > 0 && obj.All(p => p.Value is JsonArray):
                foreach (var (group, items) in obj)
                    foreach (var item in (JsonArray)items!) Add(item, group);
                break;
            default:
                Add(root, null);
                break;
        }
        return t;
    }

    private static void AddRow(DataTable t, Dictionary<string, DataColumn> columns, JsonNode? node, string? group)
    {
        var cells = new Dictionary<string, string>(StringComparer.Ordinal);
        if (group is not null) cells["_grupo"] = group;
        if (node is JsonObject o) Flatten(o, "", cells);
        else cells["valor"] = Text(node);

        var row = t.NewRow();
        foreach (var (k, v) in cells)
        {
            if (!columns.TryGetValue(k, out var col))
                columns[k] = col = t.Columns.Add(UniqueName(t, k));
            row[col] = v;
        }
        t.Rows.Add(row);
    }

    private static void Flatten(JsonObject o, string prefix, Dictionary<string, string> cells)
    {
        foreach (var (k, v) in o)
        {
            var name = prefix + k;
            if (v is JsonObject child) Flatten(child, name + ".", cells);
            else cells[name] = Text(v);
        }
    }

    private static readonly JsonSerializerOptions Relaxed = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Text(JsonNode? v) => v switch
    {
        null => "",
        JsonValue val when val.TryGetValue<string>(out var s) => s,
        JsonArray a when a.All(x => x is JsonValue) => string.Join(", ", a.Select(Text)),
        _ => v.ToJsonString(Relaxed),
    };

    // ── Excel / CSV ───────────────────────────────────────────────────────────

    private static DataTable FromExcel(string path)
    {
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        var t = new DataTable(ws.Name);
        var used = ws.RangeUsed();
        if (used is null) return t;
        var header = used.FirstRow().Cells().Select(c => c.GetFormattedString().Trim()).ToList();
        foreach (var h in header) t.Columns.Add(UniqueName(t, h));
        foreach (var r in used.RowsUsed().Skip(1))
            t.Rows.Add(r.Cells(1, header.Count).Select(c => (object)c.GetFormattedString()).ToArray());
        return t;
    }

    private static DataTable FromCsv(string path)
    {
        var encoding = DetectEncoding(path);
        var first = File.ReadLines(path, encoding).FirstOrDefault() ?? "";
        using var parser = new TextFieldParser(path, encoding)
        {
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false, // espaço dentro de aspas é dado
        };
        parser.SetDelimiters(DetectDelimiter(first));
        var t = new DataTable(Path.GetFileNameWithoutExtension(path));
        if (parser.EndOfData) return t;
        foreach (var h in parser.ReadFields()!) t.Columns.Add(UniqueName(t, h.Trim()));
        while (!parser.EndOfData)
        {
            var f = parser.ReadFields()!;
            // Linha com mais campos que o cabeçalho: cria colunas em vez de perder dados.
            while (f.Length > t.Columns.Count) t.Columns.Add(UniqueName(t, ""));
            t.Rows.Add(f.Cast<object>().ToArray());
        }
        return t;
    }

    /// <summary>UTF-8 (com ou sem BOM) se for válido; senão Windows-1252, o "CSV" do Excel em pt-BR.</summary>
    internal static Encoding DetectEncoding(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF))
            return Encoding.Unicode; // TextFieldParser respeita o BOM real
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return Encoding.UTF8;
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1252);
        }
    }

    /// <summary>Delimitador mais frequente fora de aspas; empate favorece ';' (padrão pt-BR).</summary>
    public static string DetectDelimiter(string header)
    {
        int semi = 0, comma = 0, tab = 0;
        var quoted = false;
        foreach (var ch in header)
        {
            if (ch == '"') quoted = !quoted;
            else if (!quoted) { if (ch == ';') semi++; else if (ch == ',') comma++; else if (ch == '\t') tab++; }
        }
        if (tab > semi && tab > comma) return "\t";
        return comma > semi ? "," : ";";
    }

    internal static string UniqueName(DataTable t, string name)
    {
        if (string.IsNullOrEmpty(name)) name = $"Coluna{t.Columns.Count + 1}";
        var n = name;
        for (var i = 2; t.Columns.Contains(n); i++) n = $"{name} ({i})";
        return n;
    }

    // Excel não aceita célula com mais de 32.767 caracteres (ex.: base64 de web resource).
    private static string Cell(string s) => s.Length <= 32_000 ? s : s[..32_000] + " …[cortado: use JSON ou CSV para o valor inteiro]";

    private static string Csv(string s) =>
        s.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static string SheetName(string? name)
    {
        var n = string.Concat((string.IsNullOrWhiteSpace(name) ? "Dados" : name).Where(c => !"[]:*?/\\".Contains(c)));
        return n.Length > 31 ? n[..31] : n;
    }
}

public static class DataTools
{
    private static string Key(DataRow r, string column) => (r[column]?.ToString() ?? "").Trim().ToLowerInvariant();

    /// <summary>
    /// Chave de uma ou mais colunas. loose: sem acentos, pontuação e espaços
    /// ("11.111.111/0001-11" = "11111111000111", "São" = "Sao"). Vazia se todas vazias.
    /// </summary>
    private static string Key(DataRow r, IReadOnlyList<string> columns, bool loose)
    {
        var parts = columns.Select(c => loose ? Loose(r[c]?.ToString()) : Key(r, c)).ToList();
        return parts.All(p => p.Length == 0) ? "" : string.Join("\u001f", parts);
    }

    private static string Loose(string? v) => new((v ?? "").Normalize(NormalizationForm.FormD)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Linhas cuja chave aparece mais de uma vez, agrupadas, com a coluna "_qtd".</summary>
    public static DataTable FindDuplicates(DataTable t, string keyColumn) => FindDuplicates(t, [keyColumn], false);

    public static DataTable FindDuplicates(DataTable t, IReadOnlyList<string> keyColumns, bool loose)
    {
        string Key(DataRow r) => DataTools.Key(r, keyColumns, loose);
        var result = t.Clone();
        result.TableName = "Duplicados";
        result.Columns.Add(TabularFile.UniqueName(result, "_qtd")).SetOrdinal(0);
        foreach (var g in t.Rows.Cast<DataRow>()
                     .Where(r => Key(r).Length > 0)
                     .GroupBy(Key)
                     .Where(g => g.Count() > 1)
                     .OrderByDescending(g => g.Count()))
            foreach (var r in g)
                result.Rows.Add(new object[] { g.Count().ToString() }.Concat(r.ItemArray).ToArray());
        return result;
    }

    /// <summary>Quantos valores repetidos há no resultado de FindDuplicates (cada grupo tem _qtd linhas).</summary>
    public static int GroupCount(DataTable duplicates) =>
        (int)Math.Round(duplicates.Rows.Cast<DataRow>().Sum(r => 1.0 / int.Parse(r[0].ToString()!)));

    /// <summary>
    /// Uma linha por chave. Com dateColumn, fica a mais recente; sem, a primeira.
    /// Linhas com chave vazia são mantidas como estão.
    /// </summary>
    public static DataTable RemoveDuplicates(DataTable t, string keyColumn, string? dateColumn) =>
        RemoveDuplicates(t, [keyColumn], false, dateColumn);

    public static DataTable RemoveDuplicates(DataTable t, IReadOnlyList<string> keyColumns, bool loose, string? dateColumn)
    {
        string Key(DataRow r) => DataTools.Key(r, keyColumns, loose);
        var result = t.Clone();
        result.TableName = "Sem duplicados";
        var rows = t.Rows.Cast<DataRow>();
        foreach (var r in rows.Where(r => Key(r).Length == 0))
            result.ImportRow(r);
        foreach (var g in rows.Where(r => Key(r).Length > 0).GroupBy(Key))
        {
            var keep = string.IsNullOrEmpty(dateColumn)
                ? g.First()
                : g.OrderByDescending(r => ParseDate(r[dateColumn]?.ToString())).First();
            result.ImportRow(keep);
        }
        return result;
    }

    /// <summary>Compara A e B pela chave: só em A, só em B, ou campos diferentes.</summary>
    public static DataTable Compare(DataTable a, DataTable b, string keyColumn)
    {
        var result = new DataTable("Comparação");
        result.Columns.Add("Chave");
        result.Columns.Add("Situação");
        result.Columns.Add("Diferenças");

        var mapA = Index(a, keyColumn);
        var mapB = Index(b, keyColumn);
        var common = a.Columns.Cast<DataColumn>().Select(c => c.ColumnName)
            .Where(n => b.Columns.Contains(n) && n != keyColumn).ToList();

        foreach (var (k, ra) in mapA)
        {
            if (!mapB.TryGetValue(k, out var rb))
            {
                result.Rows.Add(ra[keyColumn], "Só em A", "");
                continue;
            }
            var diffs = common
                .Where(c => !string.Equals((ra[c]?.ToString() ?? "").Trim(), (rb[c]?.ToString() ?? "").Trim(), StringComparison.Ordinal))
                .Select(c => $"{c}: \"{ra[c]}\" → \"{rb[c]}\"")
                .ToList();
            if (diffs.Count > 0) result.Rows.Add(ra[keyColumn], "Diferente", string.Join(" | ", diffs));
        }
        foreach (var (k, rb) in mapB)
            if (!mapA.ContainsKey(k)) result.Rows.Add(rb[keyColumn], "Só em B", "");
        // Sem chave não dá para casar A com B: lista à parte em vez de sumir.
        foreach (var (t, side) in new[] { (a, "A"), (b, "B") })
            foreach (DataRow r in t.Rows)
                if (Key(r, keyColumn).Length == 0)
                    result.Rows.Add("", $"Sem chave em {side}", string.Join(" | ", r.ItemArray.Select(v => v?.ToString()).Where(v => !string.IsNullOrEmpty(v))));
        return result;
    }

    /// <summary>Por coluna: preenchidos, vazios e valores distintos (ex-count_value_json).</summary>
    public static DataTable Summary(DataTable t)
    {
        var result = new DataTable("Resumo");
        result.Columns.Add("Coluna");
        result.Columns.Add("Preenchidos");
        result.Columns.Add("Vazios");
        result.Columns.Add("Distintos");
        foreach (DataColumn c in t.Columns)
        {
            var values = t.Rows.Cast<DataRow>().Select(r => (r[c]?.ToString() ?? "").Trim()).ToList();
            var filled = values.Count(v => v.Length > 0);
            result.Rows.Add(c.ColumnName, filled.ToString(), (values.Count - filled).ToString(),
                values.Where(v => v.Length > 0).Distinct().Count().ToString());
        }
        return result;
    }

    // Chave repetida no mesmo arquivo: vale a primeira (as repetições são assunto da ferramenta Duplicados).
    private static Dictionary<string, DataRow> Index(DataTable t, string keyColumn)
    {
        if (!t.Columns.Contains(keyColumn))
            throw new ArgumentException($"A coluna \"{keyColumn}\" não existe em \"{t.TableName}\".");
        var map = new Dictionary<string, DataRow>();
        foreach (DataRow r in t.Rows)
        {
            var k = Key(r, keyColumn);
            if (k.Length > 0) map.TryAdd(k, r);
        }
        return map;
    }

    private static DateTime ParseDate(string? s) =>
        DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out var d) ? d
        : DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d
        : DateTime.MinValue;
}
