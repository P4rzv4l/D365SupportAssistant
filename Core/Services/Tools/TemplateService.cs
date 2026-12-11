// =============================================================================
//  TemplateService.cs — Modelos de email (template) e de documento Word/Excel
//  (documenttemplate): lista, pré-visualização e conteúdo do .docx. A cópia
//  entre ambientes usa o ConfigCopyService (mesmo GUID, upsert).
// =============================================================================

using System.Net.Http;
using System.Text.RegularExpressions;
using static D365Assistant.Core.Services.Tools.DataverseReader;

namespace D365Assistant.Core.Services.Tools;

/// <summary>Kind: "Email", "Word" ou "Excel". Table: tabela no Dataverse.</summary>
public sealed record TemplateItem(Guid Id, string Name, string Kind, string Entity, string Detail, string Subject = "", string Body = "")
{
    public string Table => Kind == "Email" ? "template" : "documenttemplate";
}

public sealed partial class TemplateService(HttpClient http, IExternalAuthService auth)
{
    private readonly DataverseReader _reader = new(http, auth, "Templates");

    public async Task<List<TemplateItem>> ListAsync(string environmentUrl, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        var emails = await _reader.GetAllAsync(env,
            $"{api}/templates?$select=title,templatetypecode,ispersonal,languagecode,subject,body,modifiedon&$orderby=title", ct);
        // content (o arquivo em base64) fica de fora: só é lido ao abrir o modelo.
        var docs = await _reader.GetAllAsync(env,
            $"{api}/documenttemplates?$select=name,documenttype,associatedentitytypecode,status,modifiedon&$orderby=name", ct);

        var list = emails.Select(e => new TemplateItem(Guid.Parse(Str(e, "templateid")), Str(e, "title"), "Email",
            Str(e, "templatetypecode"),
            $"{(Bool(e, "ispersonal") ? "Pessoal" : "Organização")} · {Formatted(e, "languagecode")} · {Formatted(e, "modifiedon")}",
            Str(e, "subject"), Str(e, "body"))).ToList();
        list.AddRange(docs.Select(d => new TemplateItem(Guid.Parse(Str(d, "documenttemplateid")), Str(d, "name"),
            Int(d, "documenttype") == 1 ? "Excel" : "Word",
            Str(d, "associatedentitytypecode"),
            $"{(Bool(d, "status") ? "Desativado" : "Ativo")} · {Formatted(d, "modifiedon")}")));
        return list;
    }

    /// <summary>Bytes do arquivo do modelo Word/Excel.</summary>
    public async Task<byte[]> GetDocumentAsync(string environmentUrl, Guid id, CancellationToken ct = default)
    {
        var (env, api) = ParseEnvironment(environmentUrl);
        using var doc = await _reader.GetJsonAsync(env, $"{api}/documenttemplates({id})?$select=content", ct);
        var b64 = Str(doc.RootElement, "content");
        return b64.Length == 0 ? [] : Convert.FromBase64String(b64);
    }

    /// <summary>
    /// Texto exibível de subject/body do template: o Dataverse guarda um XSL com o HTML
    /// em blocos CDATA; os campos dinâmicos (xsl:value-of) viram {campo}.
    /// </summary>
    public static string ToHtml(string xsl)
    {
        if (!xsl.Contains("<xsl:", StringComparison.Ordinal)) return xsl;
        var html = XslField().Replace(xsl, m => "{" + m.Groups[1].Value.Split('/').Last() + "}");
        html = Cdata().Replace(html, m => m.Groups[1].Value);
        return XslTag().Replace(html, "");
    }

    [GeneratedRegex(@"<xsl:value-of\s+select=""([^""]+)""\s*/>")] private static partial Regex XslField();
    [GeneratedRegex(@"<!\[CDATA\[(.*?)\]\]>", RegexOptions.Singleline)] private static partial Regex Cdata();
    [GeneratedRegex(@"</?(xsl:[^>]*|\?xml[^>]*)>")] private static partial Regex XslTag();
}
