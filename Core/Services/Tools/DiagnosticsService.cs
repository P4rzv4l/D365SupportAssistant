// =============================================================================
//  DiagnosticsService.cs — Ferramentas de automação e diagnóstico:
//  falhas de fluxos (tabela flowrun), Plugin Trace Log, system jobs
//  (asyncoperation) travados/falhos e auditoria de um registro.
// =============================================================================

using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

public sealed record FlowRunFailure(string RunName, string FlowName, string WorkflowId, DateTime Start,
    string ErrorCode, string ErrorMessage)
{
    public string When => Start.ToString("dd/MM HH:mm");
    public string Summary => DiagnosticsService.Summarize(ErrorMessage, ErrorCode);
}

public sealed record PluginTrace(string TypeName, string Message, string Entity, DateTime CreatedOn,
    int DurationMs, int Depth, string Mode, string Exception, string MessageBlock, string CorrelationId)
{
    public bool HasError => Exception.Length > 0;
    public string Kind => HasError ? "Erro" : "OK";
    public string When => CreatedOn.ToString("dd/MM HH:mm:ss");
    public string Sub => $"{Message} · {(Entity.Length > 0 ? Entity : "sem tabela")} · {Mode} · {DurationMs} ms · prof. {Depth}"
                         + (HasError ? " · " + DiagnosticsService.Summarize(Exception, "") : "");
}

public sealed record SystemJob(Guid Id, string Name, string Operation, int State, string Status,
    DateTime CreatedOn, string Regarding, string Error)
{
    public bool CanCancel => State != 3; // 3 = Concluído
    public bool CanResume => State == 1; // 1 = Suspenso
    public string When => CreatedOn.ToString("dd/MM HH:mm");
    public string Sub => $"{Operation}{(Regarding.Length > 0 ? " · " + Regarding : "")}"
                         + (Error.Length > 0 ? " · " + DiagnosticsService.Summarize(Error, "") : "");
}

public sealed record AuditChange(DateTime CreatedOn, string User, string Action, string Field, string OldValue, string NewValue)
{
    public string When => CreatedOn.ToString("dd/MM/yyyy HH:mm");
    public string Sub => $"Antes: {Show(OldValue)}   →   Depois: {Show(NewValue)}   ·   {User}";
    private static string Show(string v) => v.Length == 0 ? "(vazio)" : v.Replace('\n', ' ');
}

public sealed class DiagnosticsService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "Diagnostics");
    private const int Top = 500;

    private static string Since(TimeSpan window) =>
        DateTime.UtcNow.Subtract(window).ToString("yyyy-MM-ddTHH:mm:ssZ");

    // ── Fluxos ────────────────────────────────────────────────────────────────

    public async Task<List<FlowRunFailure>> FailedFlowRunsAsync(string environmentUrl, TimeSpan window, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var filter = Uri.EscapeDataString($"status eq 'Failed' and starttime ge {Since(window)}");
        var rows = await _reader.GetAllAsync(env,
            $"{api}/flowruns?$select=name,starttime,errorcode,errormessage,workflowid,_workflow_value&$filter={filter}&$orderby=starttime desc&$top={Top}", ct);
        return rows.Select(r => new FlowRunFailure(
            Str(r, "name"),
            Formatted(r, "_workflow_value") is { Length: > 0 } n ? n : Str(r, "workflowid"),
            Str(r, "workflowid") is { Length: > 0 } w ? w : Str(r, "_workflow_value"),
            Date(r, "starttime"),
            Str(r, "errorcode"),
            Str(r, "errormessage"))).ToList();
    }

    /// <summary>Id do ambiente no Power Platform (para abrir a execução no Power Automate).</summary>
    public async Task<string> EnvironmentIdAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        using var doc = await _reader.GetJsonAsync(env,
            $"{api}/RetrieveCurrentOrganization(AccessType=@p)?@p=Microsoft.Dynamics.CRM.EndpointAccessType'Default'", ct);
        return doc.RootElement.TryGetProperty("Detail", out var d) ? Str(d, "EnvironmentId") : "";
    }

    /// <summary>Reenvia a execução pela API do Power Automate (login próprio, no mesmo tenant).</summary>
    public Task ResubmitAsync(string environmentUrl, FlowRunFailure run, CancellationToken ct = default) =>
        new PowerPlatformAdminService(http, auth).ResubmitAsync(environmentUrl, run.WorkflowId, run.RunName, ct);

    public static string RunUrl(string environmentId, FlowRunFailure run) =>
        $"https://make.powerautomate.com/environments/{environmentId}/flows/{run.WorkflowId}/runs/{run.RunName}";

    // ── Plugin Trace Log ──────────────────────────────────────────────────────

    public async Task<List<PluginTrace>> PluginTracesAsync(string environmentUrl, TimeSpan window, bool onlyErrors, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var f = $"createdon ge {Since(window)}" + (onlyErrors ? " and exceptiondetails ne null" : "");
        var rows = await _reader.GetAllAsync(env,
            $"{api}/plugintracelogs?$select=typename,messagename,primaryentity,createdon,performanceexecutionduration,depth,mode,exceptiondetails,messageblock,correlationid" +
            $"&$filter={Uri.EscapeDataString(f)}&$orderby=createdon desc&$top={Top}", ct);
        return rows.Select(r => new PluginTrace(
            Str(r, "typename"),
            Str(r, "messagename"),
            Str(r, "primaryentity"),
            Date(r, "createdon"),
            Int(r, "performanceexecutionduration") ?? 0,
            Int(r, "depth") ?? 0,
            Formatted(r, "mode") is { Length: > 0 } m ? m : (Int(r, "mode") == 1 ? "Assíncrono" : "Síncrono"),
            Str(r, "exceptiondetails").Trim(),
            Str(r, "messageblock"),
            Str(r, "correlationid"))).ToList();
    }

    // ── System jobs ───────────────────────────────────────────────────────────

    /// <summary>Suspensos, com falha na janela, ou parados (não concluídos) há mais de 1 hora.</summary>
    public async Task<List<SystemJob>> ProblemJobsAsync(string environmentUrl, TimeSpan window, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var stuck = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
        var f = $"statecode eq 1 or (statuscode eq 31 and completedon ge {Since(window)}) or (statecode ne 3 and createdon le {stuck})";
        var rows = await _reader.GetAllAsync(env,
            $"{api}/asyncoperations?$select=name,operationtype,statecode,statuscode,createdon,message,friendlymessage,_regardingobjectid_value" +
            $"&$filter={Uri.EscapeDataString(f)}&$orderby=createdon desc&$top={Top}", ct);
        return rows.Select(r => new SystemJob(
            Guid.TryParse(Str(r, "asyncoperationid"), out var id) ? id : Guid.Empty,
            Str(r, "name") is { Length: > 0 } n ? n : "(sem nome)",
            Formatted(r, "operationtype"),
            Int(r, "statecode") ?? 0,
            Formatted(r, "statuscode") is { Length: > 0 } s ? s : (Int(r, "statuscode") ?? 0).ToString(),
            Date(r, "createdon"),
            Formatted(r, "_regardingobjectid_value"),
            Str(r, "friendlymessage") is { Length: > 0 } fm ? fm : Str(r, "message"))).ToList();
    }

    /// <summary>Cancela (statuscode 32) ou retoma (Pronto/Aguardando recursos) cada job; devolve as falhas.</summary>
    public async Task<List<string>> SetJobsAsync(string environmentUrl, IEnumerable<Guid> ids, bool resume, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var body = resume ? """{"statecode":0,"statuscode":0}""" : """{"statecode":3,"statuscode":32}""";
        var errors = new List<string>();
        foreach (var id in ids)
        {
            var headers = await auth.GetHeadersAsync(env, ct);
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"{api}/asyncoperations({id})")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
            req.Headers.TryAddWithoutValidation("If-Match", "*"); // nunca cria registro
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var text = await resp.Content.ReadAsStringAsync(ct);
                errors.Add($"{id}: {(int)resp.StatusCode} {text[..Math.Min(200, text.Length)]}");
            }
        }
        return errors;
    }

    // ── Auditoria ─────────────────────────────────────────────────────────────

    /// <summary>Acha um GUID no texto (aceita o link do registro copiado do navegador).</summary>
    public static Guid? ParseRecordId(string? text)
    {
        var m = Regex.Match(text ?? "", @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return m.Success ? Guid.Parse(m.Value) : null;
    }

    public async Task<List<AuditChange>> AuditAsync(string environmentUrl, string record, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var id = ParseRecordId(record) ?? throw new ArgumentException("Informe o GUID do registro (ou cole o link dele).");
        var rows = await _reader.GetAllAsync(env,
            $"{api}/audits?$select=createdon,action,operation,changedata,attributemask,_userid_value&$filter=_objectid_value eq {id}&$orderby=createdon desc", ct);
        return rows.SelectMany(r => ParseChanges(
            Date(r, "createdon"),
            Formatted(r, "_userid_value"),
            Formatted(r, "action") is { Length: > 0 } a ? a : Formatted(r, "operation"),
            Str(r, "changedata"))).ToList();
    }

    /// <summary>
    /// changedata vem como JSON {"changedAttributes":[{logicalName,oldValue,newValue}]} nos ambientes
    /// atuais; o formato antigo (texto com "~") vira uma linha só, com o texto cru.
    /// </summary>
    public static IEnumerable<AuditChange> ParseChanges(DateTime when, string user, string action, string changeData)
    {
        if (changeData.TrimStart().StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(changeData);
            if (doc.RootElement.TryGetProperty("changedAttributes", out var attrs) && attrs.ValueKind == JsonValueKind.Array)
            {
                var list = attrs.EnumerateArray().Select(a => new AuditChange(when, user, action,
                    Str(a, "logicalName"), Value(a, "oldValue"), Value(a, "newValue"))).ToList();
                if (list.Count > 0) return list;
            }
        }
        return [new AuditChange(when, user, action, "", "", changeData)];

        static string Value(JsonElement e, string p) =>
            e.TryGetProperty(p, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Null ? "" : v.GetRawText()) : "";
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Primeira linha útil do erro, sem JSON em volta, até 180 caracteres.</summary>
    public static string Summarize(string message, string code)
    {
        var text = message;
        try
        {
            if (text.TrimStart().StartsWith('{'))
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object) root = err;
                if (Str(root, "message") is { Length: > 0 } m) text = m;
            }
        }
        catch (JsonException) { }
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        if (line.Length == 0) line = code.Length > 0 ? code : "(sem mensagem)";
        return line.Length > 180 ? line[..177] + "..." : line;
    }

    private static DateTime Date(JsonElement e, string p) =>
        DateTime.TryParse(Str(e, p), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToLocalTime() : DateTime.MinValue;
}
