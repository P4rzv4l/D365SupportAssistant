using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Models.Incident;
using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Ai;
using D365Assistant.Core.Services.Settings;
using D365Assistant.Core.Services.Teams;
using D365Assistant.ViewModels;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace D365SupportAssistant.Tests;

/// <summary>Responde conforme a função e guarda o que foi enviado.</summary>
internal sealed class ScriptedHandler(Func<HttpRequestMessage, string, (int Status, string Body)> answer) : HttpMessageHandler
{
    public List<(string Method, string Url, string Body, string Headers)> Sent { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
    {
        var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
        Sent.Add((r.Method.Method, r.RequestUri!.ToString(), body, r.Headers.ToString()));
        var (status, text) = answer(r, body);
        return new((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json"), RequestMessage = r };
    }
}

internal sealed class FakeTeamsAuth : ITeamsAuth
{
    public List<bool> Interactive { get; } = [];
    public Task<string> GetTokenAsync(NotifyConfig cfg, bool interactive, CancellationToken ct = default) { Interactive.Add(interactive); return Task.FromResult("tok"); }
    public Task SignOutAsync(NotifyConfig cfg) => Task.CompletedTask;
}

public class AiClientTests
{
    private const string Claude = """{"id":"m","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""";

    [Theory]
    [InlineData(AiProviders.Anthropic, "https://api.anthropic.com/v1/messages", Claude)]
    [InlineData(AiProviders.OpenAi, "https://api.openai.com/v1/responses", """{"output":[{"type":"reasoning","summary":[]},{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}""")]
    [InlineData(AiProviders.Gemini, "https://generativelanguage.googleapis.com/v1beta/models/m1:generateContent", """{"candidates":[{"content":{"parts":[{"text":"pensando","thought":true},{"text":"ok"}]}}]}""")]
    [InlineData(AiProviders.Custom, "https://ia.empresa.com/v1/chat/completions", """{"choices":[{"message":{"content":"ok"}}]}""")]
    public async Task Cada_provedor_usa_o_seu_endereco_e_a_chave_nunca_vai_na_url(string provider, string url, string answer)
    {
        var h = new ScriptedHandler((_, _) => (200, answer));
        var text = await new AiClient(new HttpClient(h)).AskAsync(provider,
            new() { ApiKey = " chave-123 ", Model = "m1", BaseUrl = "https://ia.empresa.com/v1/" }, "sistema", "pergunta");

        var sent = Assert.Single(h.Sent);
        Assert.Equal("ok", text);
        Assert.StartsWith(url, sent.Url);
        Assert.DoesNotContain("chave-123", sent.Url + sent.Body);
        Assert.Contains("chave-123", sent.Headers);
        Assert.Contains("pergunta", sent.Body);
        Assert.Contains("sistema", sent.Body);
    }

    [Theory]
    [InlineData(AiProviders.OpenAi, 401, """{"error":{"message":"Incorrect API key provided: chave-123"}}""", "recusou a chave")]
    [InlineData(AiProviders.Anthropic, 401, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", "recusou a chave")]
    [InlineData(AiProviders.Gemini, 400, """{"error":{"message":"API key not valid.","details":[{"reason":"API_KEY_INVALID"}]}}""", "recusou a chave")]
    [InlineData(AiProviders.OpenAi, 429, """{"error":{"code":"insufficient_quota","message":"x"}}""", "sem crédito")]
    [InlineData(AiProviders.Anthropic, 400, """{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low"}}""", "sem crédito")]
    [InlineData(AiProviders.OpenAi, 429, """{"error":{"message":"Rate limit reached"}}""", "Limite de uso")]
    [InlineData(AiProviders.Anthropic, 404, """{"type":"error","error":{"type":"not_found_error","message":"model: m1"}}""", "não encontrado")]
    [InlineData(AiProviders.Gemini, 503, "", "instável")]
    [InlineData(AiProviders.Custom, 200, "<html>proxy</html>", "não entendeu")]
    public async Task Falhas_viram_mensagem_clara_e_sem_a_chave(string provider, int status, string body, string expected)
    {
        var client = new AiClient(new HttpClient(new ScriptedHandler((_, _) => (status, body))));
        var ex = await Assert.ThrowsAsync<AiException>(() => client.AskAsync(provider, new() { ApiKey = "chave-123", Model = "m1", BaseUrl = "https://ia.empresa.com/v1" }, "s", "p"));
        Assert.Contains(expected, ex.Message);
        Assert.DoesNotContain("chave-123", ex.Message);
    }

    [Theory]
    [InlineData(AiProviders.Anthropic)]
    [InlineData(AiProviders.OpenAi)]
    public async Task Sem_rede_e_tempo_esgotado_tem_mensagens_proprias(string provider)
    {
        var cfg = new AiProviderConfig { ApiKey = "k", Model = "m1" };
        var offline = new AiClient(new HttpClient(new ScriptedHandler((_, _) => throw new HttpRequestException("dns"))));
        Assert.Contains("Sem conexão", (await Assert.ThrowsAsync<AiException>(() => offline.AskAsync(provider, cfg, "s", "p"))).Message);

        var slow = new AiClient(new HttpClient(new SlowHandler())) { Timeout = TimeSpan.FromMilliseconds(50) };
        Assert.Contains("não respondeu", (await Assert.ThrowsAsync<AiException>(() => slow.AskAsync(provider, cfg, "s", "p"))).Message);

        using var cts = new CancellationTokenSource(50);
        var waiting = new AiClient(new HttpClient(new SlowHandler()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.AskAsync(provider, cfg, "s", "p", cts.Token));
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { await Task.Delay(5000, ct); return new(HttpStatusCode.OK); }
    }

    [Fact]
    public async Task Claude_recusa_vira_erro_e_modelo_novo_pede_desvio()
    {
        var h = new ScriptedHandler((_, _) => (200, Claude.Replace("end_turn", "refusal")));
        var ex = await Assert.ThrowsAsync<AiException>(() => new AiClient(new HttpClient(h)).AskAsync(AiProviders.Anthropic, new() { ApiKey = "k", Model = "claude-opus-5-5" }, "s", "p"));
        Assert.Contains("recusou", ex.Message);
        Assert.Contains("\"fallbacks\":\"default\"", h.Sent[0].Body);
        Assert.Contains("server-side-fallback-2026-07-01", h.Sent[0].Headers);
    }

    [Fact]
    public async Task Lista_so_modelos_de_texto_e_aceita_servico_sem_lista()
    {
        async Task<IReadOnlyList<string>> List(string provider, int status, string body) =>
            await new AiClient(new HttpClient(new ScriptedHandler((_, _) => (status, body)))).ListModelsAsync(provider, new() { ApiKey = "k", BaseUrl = "http://localhost:11434/v1" });

        Assert.Equal(["gpt-6.2-sol"], await List(AiProviders.OpenAi, 200, """{"data":[{"id":"gpt-6.2-sol"},{"id":"gpt-image-2"},{"id":"text-embedding-3"},{"id":"gpt-realtime-2"}]}"""));
        Assert.Equal(["gemini-x-flash"], await List(AiProviders.Gemini, 200, """{"models":[{"name":"models/gemini-x-flash","supportedGenerationMethods":["generateContent"]},{"name":"models/embedding","supportedGenerationMethods":["embedContent"]}]}"""));
        Assert.Equal(["claude-opus-5-5"], await List(AiProviders.Anthropic, 200, """{"data":[{"id":"claude-opus-5-5","type":"model","display_name":"x","created_at":"2026-01-01T00:00:00Z"}],"has_more":false,"first_id":null,"last_id":null}"""));
        Assert.Empty(await List(AiProviders.Custom, 404, "{}"));
    }

    [Theory]
    [InlineData("http://localhost:11434/v1/", "http://localhost:11434/v1")]
    [InlineData("https://x.com/v1/chat/completions", "https://x.com/v1")]
    [InlineData("http://servidor.empresa/v1", null)] // a chave viajaria aberta
    [InlineData("https://SEU-RECURSO.openai.azure.com/openai/v1", null)]
    [InlineData("x.com", null)]
    public void Endereco_de_servico_compativel(string text, string? expected)
    {
        if (expected is null) Assert.Throws<AiException>(() => AiProviders.NormalizeBaseUrl(text));
        else Assert.Equal(expected, AiProviders.NormalizeBaseUrl(text));
    }

    [Fact]
    public async Task Chave_com_texto_colado_junto_e_barrada_antes_de_enviar()
    {
        var h = new ScriptedHandler((_, _) => (200, "{}"));
        await Assert.ThrowsAsync<AiException>(() => new AiClient(new HttpClient(h)).AskAsync(AiProviders.OpenAi, new() { ApiKey = "minha chave: ção" }, "s", "p"));
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Analise_le_json_cercado_por_texto_e_nao_guarda_erro_no_cache()
    {
        var replies = new Queue<string>(["não sei", "Aqui está:\n```json\n{\"problem_summary\":\"x\",\"urgency_score\":\"80\",\"next_steps\":[\"a\"]}\n```"]);
        var h = new ScriptedHandler((_, _) => (200, JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = replies.Dequeue() } } } })));
        var cfg = new AiConfig { Provider = AiProviders.Custom, Providers = { [AiProviders.Custom] = new() { BaseUrl = "http://localhost:1/v1", Model = "m" } } };
        var ai = new AiService(cfg, new AiClient(new HttpClient(h)));
        var inc = new Incident { IncidentId = "1", TicketNumber = "CAS-1" };

        Assert.NotNull((await ai.AnalyzeAsync(inc)).Error);
        var ok = await ai.AnalyzeAsync(inc);
        Assert.Equal(("x", 80), (ok.ProblemSummary, ok.UrgencyScore));
        Assert.True((await ai.AnalyzeAsync(inc)).Cached);
    }
}

public class TeamsServiceTests
{
    private static readonly TeamsMessage Msg = new("Título <b>", [("Novo", "CAS-1 & outros")]);
    private static TeamsService Service(ScriptedHandler h, ITeamsAuth? auth = null) => new(new HttpClient(h), auth ?? new FakeTeamsAuth()) { Delay = (_, _) => Task.CompletedTask };

    private static (int, string) GraphOk(HttpRequestMessage r, string _) => r.RequestUri!.AbsolutePath switch
    {
        "/v1.0/me" => (200, """{"id":"eu-id","mail":"eu@empresa.com","userPrincipalName":"eu@empresa.com"}"""),
        "/v1.0/chats" => (201, """{"id":"19:abc@unq.gbl.spaces"}"""),
        _ => (201, """{"id":"1"}"""),
    };

    [Fact]
    public async Task Fluxo_recebe_adaptive_card_no_envelope_do_teams()
    {
        var h = new ScriptedHandler((_, _) => (202, ""));
        await Service(h).SendAsync(new() { TeamsWebhookUrl = " https://x.logic.azure.com/wf?sig=1 " }, Msg);

        using var doc = JsonDocument.Parse(h.Sent.Single().Body);
        var att = doc.RootElement.GetProperty("attachments")[0];
        Assert.Equal("message", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal("application/vnd.microsoft.card.adaptive", att.GetProperty("contentType").GetString());
        Assert.Equal("CAS-1 & outros", att.GetProperty("content").GetProperty("body")[1].GetProperty("facts")[0].GetProperty("value").GetString());
    }

    [Fact]
    public async Task Pessoa_abre_a_conversa_com_os_dois_e_escapa_o_html()
    {
        var h = new ScriptedHandler(GraphOk);
        var to = await Service(h).SendAsync(new() { TeamsTarget = NotifyConfig.ToPerson, TeamsRecipient = "o'neil@empresa.com" }, Msg);

        Assert.Equal("o'neil@empresa.com", to);
        using var chat = JsonDocument.Parse(h.Sent[1].Body);
        var members = chat.RootElement.GetProperty("members");
        Assert.Equal(2, members.GetArrayLength());
        Assert.EndsWith("users('eu-id')", members[0].GetProperty("user@odata.bind").GetString());
        Assert.EndsWith("users('o''neil@empresa.com')", members[1].GetProperty("user@odata.bind").GetString());
        using var sent = JsonDocument.Parse(h.Sent[2].Body);
        var html = sent.RootElement.GetProperty("body").GetProperty("content").GetString()!;
        Assert.Contains("&lt;b&gt;</strong>", html);
        Assert.Contains("CAS-1 &amp; outros", html);
    }

    [Theory]
    [InlineData(NotifyConfig.ToMe, "")]
    [InlineData(NotifyConfig.ToPerson, "EU@empresa.com")] // a própria pessoa: o Graph não abre conversa 1:1 consigo
    public async Task Para_mim_usa_a_conversa_propria(string target, string recipient)
    {
        var h = new ScriptedHandler(GraphOk);
        await Service(h).SendAsync(new() { TeamsTarget = target, TeamsRecipient = recipient }, Msg);
        Assert.Equal(2, h.Sent.Count);
        Assert.Contains("48%3Anotes/messages", h.Sent[1].Url);
    }

    [Theory]
    [InlineData("https://x.webhook.office.com/a", 410, "modelo antigo")]
    [InlineData("https://x.logic.azure.com/a", 404, "não existe mais")]
    [InlineData("https://x.logic.azure.com/a", 401, "recusou")]
    [InlineData("https://x.logic.azure.com/a", 500, "erro 500")]
    public async Task Falha_do_fluxo_explica_o_que_fazer(string url, int status, string expected)
    {
        var ex = await Assert.ThrowsAsync<TeamsException>(() => Service(new((_, _) => (status, ""))).SendAsync(new() { TeamsWebhookUrl = url }, Msg));
        Assert.Contains(expected, ex.Message);
    }

    [Theory]
    [InlineData(NotifyConfig.ToMe, "messages", 403, "conversa com o seu próprio nome")]
    [InlineData(NotifyConfig.ToPerson, "messages", 403, "administrador")]
    [InlineData(NotifyConfig.ToPerson, "/chats", 404, "Confira o e-mail")]
    public async Task Falha_do_graph_explica_o_que_fazer(string target, string failing, int status, string expected)
    {
        var h = new ScriptedHandler((r, b) => r.RequestUri!.AbsolutePath.EndsWith(failing) ? (status, "{}") : GraphOk(r, b));
        var ex = await Assert.ThrowsAsync<TeamsException>(() => Service(h).SendAsync(new() { TeamsTarget = target, TeamsRecipient = "maria@empresa.com" }, Msg));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task Servico_ocupado_tenta_mais_uma_vez()
    {
        var n = 0;
        var h = new ScriptedHandler((_, _) => ++n == 1 ? (429, "") : (202, ""));
        await Service(h).SendAsync(new() { TeamsWebhookUrl = "https://x.logic.azure.com/a" }, Msg);
        Assert.Equal(2, h.Sent.Count);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("http://x.com/a", false)]
    [InlineData("https://teams.microsoft.com/l/channel/19", false)]
    [InlineData("https://make.powerautomate.com/environments/1", false)]
    [InlineData("https://prod-1.westus.logic.azure.com/workflows/1?sig=2", true)]
    public void Reconhece_o_link_do_fluxo(string url, bool ok) => Assert.Equal(ok, TeamsService.WebhookError(url) is null);
}

public class SettingsRulesTests
{
    [Theory]
    [InlineData("org.crm2.dynamics.com", "https://org.crm2.dynamics.com")]
    [InlineData(" https://ORG.crm2.dynamics.com/main.aspx?appid=1&pagetype=x ", "https://org.crm2.dynamics.com")]
    [InlineData("https://org.api.crm2.dynamics.com/api/data/v9.2/", "https://org.crm2.dynamics.com")]
    [InlineData("", "")]
    public void Aproveita_o_endereco_colado_do_navegador(string text, string expected) => Assert.Equal(expected, SettingsRules.NormalizeEnvironment(text));

    [Theory]
    [InlineData("https://org.crm9.dynamics.com", true)]
    [InlineData("https://org.crm.microsoftdynamics.us", true)]
    [InlineData("https://org.crm.dynamics.cn", true)]
    [InlineData("https://make.powerapps.com/environments/1", false)]
    [InlineData("https://crm.empresa.local", false)]
    [InlineData("https://org.dynamics.com.golpe.com", false)]
    [InlineData("isso não é endereço", false)]
    public void Valida_o_ambiente(string url, bool ok) => Assert.Equal(ok, SettingsRules.EnvironmentError(url, true) is null);

    [Fact]
    public void Login_segue_a_nuvem_do_ambiente()
    {
        Assert.Equal("login.microsoftonline.com", new DataverseConfig { Url = "https://o.crm9.dynamics.com" }.LoginHost);
        Assert.Equal("login.microsoftonline.us", new DataverseConfig { Url = "https://o.crm.microsoftdynamics.us" }.LoginHost);
        Assert.Equal("login.partner.microsoftonline.cn", new DataverseConfig { Url = "https://o.crm.dynamics.cn" }.LoginHost);
    }

    [Theory]
    [InlineData("08:00", "18:00", "2026-12-14 18:00:40", true)]  // segunda
    [InlineData("08:00", "18:00", "2026-12-14 18:01:00", false)]
    [InlineData("22:00", "06:00", "2026-12-14 23:00:00", true)]
    [InlineData("22:00", "06:00", "2026-12-19 05:00:00", true)]  // madrugada de sábado: turno de sexta
    [InlineData("22:00", "06:00", "2026-12-14 05:00:00", false)] // madrugada de segunda: turno de domingo
    [InlineData("22:00", "06:00", "2026-12-14 12:00:00", false)]
    public void Horario_aceita_turno_que_vira_a_noite(string start, string end, string when, bool expected) =>
        Assert.Equal(expected, new AlertSchedule { StartTime = start, EndTime = end }.IsAllowed(DateTime.Parse(when)));
}

public class SettingsViewModelTests
{
    private static SettingsViewModel Vm(TestDb db, AppSettings live, ScriptedHandler? h = null)
    {
        var http = new HttpClient(h ?? new((_, _) => (200, "{}")));
        var auth = new FakeTeamsAuth();
        var teams = new TeamsService(new HttpClient(h ?? new((_, _) => (202, ""))), auth);
        return new(live, new AiClient(http), teams, auth, new NotifierService(live, teams), Path.Combine(db.Dir, "user.json"));
    }

    [Fact]
    public void Salvar_grava_e_passa_a_valer_sem_reiniciar()
    {
        using var db = new TestDb();
        var live = new AppSettings();
        var restart = false;
        var vm = Vm(db, live);
        vm.RestartNeeded += () => restart = true;

        vm.AiKey = "chave-gemini";
        vm.AiProvider = AiProviders.Anthropic;
        vm.AiKey = "chave-claude";
        vm.TeamsTarget = NotifyConfig.ToPerson;
        vm.TeamsRecipient = "maria@empresa.com";
        vm.Save();

        Assert.Equal(NoticeKind.Ok, vm.SaveNotice.Kind);
        Assert.False(restart);
        Assert.Equal(("chave-claude", true), (live.AI.Current.ApiKey, live.AI.IsConnected));
        Assert.Equal("chave-gemini", live.AI.Providers[AiProviders.Gemini].ApiKey);
        Assert.Equal((true, NotifyConfig.ToPerson), (live.Notifications.TeamsEnabled, live.Notifications.TeamsTarget));
        var raw = File.ReadAllText(Path.Combine(db.Dir, "user.json"));
        Assert.DoesNotContain("chave-claude", raw);
        Assert.DoesNotContain("chave-gemini", raw);
        Assert.Equal("chave-claude", Vm(db, new AppSettings()).AiKey);
    }

    [Fact]
    public void Campo_errado_impede_de_salvar_e_leva_ate_ele()
    {
        using var db = new TestDb();
        var vm = Vm(db, new AppSettings());
        SettingsSection? shown = null;
        vm.ShowSection += s => shown = s;

        vm.MonitoringEnabled = true;
        vm.DataverseUrl = "https://org.crm2.dynamics.com";
        vm.PollInterval = "dez";
        vm.Save();

        Assert.Equal(SettingsSection.Usage, shown);
        Assert.NotNull(vm.ErrorFor(nameof(vm.PollInterval)));
        Assert.NotNull(vm.ErrorFor(nameof(vm.UserId)));
        Assert.False(File.Exists(Path.Combine(db.Dir, "user.json")));
        vm.PollInterval = "10"; // depois do primeiro erro, corrige na hora
        Assert.Null(vm.ErrorFor(nameof(vm.PollInterval)));
    }

    [Fact]
    public void Trocar_o_ambiente_pede_reinicio_e_nao_mexe_no_que_esta_em_uso()
    {
        using var db = new TestDb();
        var live = new AppSettings();
        var restart = false;
        var vm = Vm(db, live);
        vm.RestartNeeded += () => restart = true;
        vm.DataverseUrl = "org.crm2.dynamics.com/main.aspx";
        vm.Save();

        Assert.True(restart);
        Assert.Equal("", live.Dataverse.Url);
        Assert.Equal("https://org.crm2.dynamics.com", Vm(db, live).DataverseUrl);
    }

    [Fact]
    public void Falha_ao_gravar_avisa_e_mantem_o_que_esta_em_uso()
    {
        using var db = new TestDb();
        var live = new AppSettings();
        var vm = Vm(db, live);
        Directory.CreateDirectory(Path.Combine(db.Dir, "user.json")); // ocupa o nome do arquivo
        vm.AiKey = "k";
        vm.Save();
        Assert.Equal(NoticeKind.Error, vm.SaveNotice.Kind);
        Assert.False(live.AI.IsConnected);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task Conectar_carrega_modelos_testa_e_mostra_falha()
    {
        using var db = new TestDb();
        var status = 200;
        var h = new ScriptedHandler((r, _) => status != 200 ? (status, "{}") : r.Method == HttpMethod.Get
            ? (200, """{"data":[{"id":"gpt-6.2-sol"},{"id":"gpt-6-luna"}]}""")
            : (200, """{"output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}"""));
        var vm = Vm(db, new AppSettings(), h);
        vm.AiProvider = AiProviders.OpenAi;
        vm.AiKey = "k";
        await vm.ConnectAiCommand.ExecuteAsync(null);
        Assert.Equal((NoticeKind.Ok, 2, "gpt-6.2-sol"), (vm.AiNotice.Kind, vm.AiModels.Count, vm.AiModel));

        status = 401;
        await vm.ConnectAiCommand.ExecuteAsync(null);
        Assert.Equal(NoticeKind.Error, vm.AiNotice.Kind);
        Assert.Contains("recusou a chave", vm.AiNotice.Text);
    }
}

public class SettingsMigrationTests
{
    [Fact]
    public void Chave_do_gemini_da_versao_anterior_continua_valendo()
    {
        using var db = new TestDb();
        var file = Path.Combine(db.Dir, "user.json");
        File.WriteAllText(file, """{"AI":{"Enabled":true,"GeminiApiKey":"KEY","GeminiModel":"gemini-flash-lite-latest"}}""".Replace("KEY", SecretProtector.Protect("antiga")));

        var s = SettingsStore.Load(db.Dir, file);
        Assert.Equal(("antiga", "gemini-flash-lite-latest", true), (s.AI.Current.ApiKey, s.AI.Current.Model, s.AI.IsConnected));
        SettingsStore.Save(s, file);
        Assert.Equal("antiga", SettingsStore.Load(db.Dir, file).AI.Current.ApiKey);
    }

    [Fact]
    public void Segredo_ilegivel_e_valor_invalido_nao_derrubam_o_app()
    {
        using var db = new TestDb();
        var file = Path.Combine(db.Dir, "user.json");
        File.WriteAllText(file, """{"AI":{"Providers":{"OpenAI":{"ApiKey":"dpapi:AAAA"}}},"Monitoring":{"PollIntervalMinutes":0}}""");
        var s = SettingsStore.Load(db.Dir, file);
        Assert.True(s.SecretsLost);
        Assert.Equal(1, s.Monitoring.PollIntervalMinutes);

        File.WriteAllText(file, """{"Monitoring":{"PollIntervalMinutes":"dez"}}""");
        Assert.Equal(10, SettingsStore.Load(db.Dir, file).Monitoring.PollIntervalMinutes);
    }
}

public class ReviewFixesTests
{
    private sealed class Gate : HttpMessageHandler
    {
        public TaskCompletionSource Open { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            await Open.Task.WaitAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"gpt-outro"}]}""") };
        }
    }

    private sealed class BrokenAuth : ITeamsAuth
    {
        public Task<string> GetTokenAsync(NotifyConfig cfg, bool interactive, CancellationToken ct = default) => throw new IOException("cache preso");
        public Task SignOutAsync(NotifyConfig cfg) => Task.CompletedTask;
    }

    [Theory]
    [InlineData("AADSTS500011: The resource principal named https://x was not found in the tenant. This can happen if the application has not been installed by the administrator of the tenant or consented to by any user in the tenant.", "Confira a URL")]
    [InlineData("AADSTS700016: Application with identifier 'x' was not found in the directory. This can happen if the application has not been installed by the administrator of the tenant or consented to by any user in the tenant.", "App ID")]
    [InlineData("AADSTS65001: The user or administrator has not consented to use the application", "administrador")]
    [InlineData("AADSTS53003: Access has been blocked by Conditional Access policies.", "Acesso Condicional")]
    public void Erro_de_login_aponta_a_causa_certa(string text, string expected) => Assert.Contains(expected, LoginErrors.Describe(new Exception(text)));

    [Fact]
    public void Conta_de_outra_organizacao_pede_login_mas_rede_fora_nao()
    {
        Assert.True(MsalSession.NeedsOtherAccount(new("invalid_resource", "AADSTS500011", 400)));
        Assert.True(MsalSession.NeedsOtherAccount(new Microsoft.Identity.Client.MsalUiRequiredException("invalid_grant", "x")));
        Assert.False(MsalSession.NeedsOtherAccount(new("x", "x", 503)));
        Assert.False(MsalSession.NeedsOtherAccount(new("x", "x", 429)));
    }

    [Fact]
    public async Task Editar_durante_a_conexao_cancela_e_mantem_o_que_foi_digitado()
    {
        using var db = new TestDb();
        var live = new AppSettings();
        var gate = new Gate();
        var teams = new TeamsService(new HttpClient(gate), new FakeTeamsAuth());
        var vm = new SettingsViewModel(live, new AiClient(new HttpClient(gate)), teams, new FakeTeamsAuth(), new NotifierService(live, teams), Path.Combine(db.Dir, "u.json"));
        vm.AiProvider = AiProviders.OpenAi;
        vm.AiKey = "k";
        var run = vm.ConnectAiCommand.ExecuteAsync(null);
        vm.AiModel = "digitado";
        gate.Open.SetResult();
        await run;

        Assert.Equal("digitado", vm.AiModel);
        Assert.NotEqual(NoticeKind.Ok, vm.AiNotice.Kind);
    }

    [Fact]
    public async Task Falha_inesperada_do_teams_nao_derruba_o_ciclo()
    {
        var cfg = new AppSettings();
        cfg.Notifications = new() { DesktopEnabled = false, TeamsTarget = NotifyConfig.ToMe, Schedule = new() { AllowedDays = "Sun,Mon,Tue,Wed,Thu,Fri,Sat", StartTime = "00:00", EndTime = "23:59" } };
        var notifier = new NotifierService(cfg, new TeamsService(new HttpClient(), new BrokenAuth()));
        await notifier.SendAllAsync([new("id", "CAS-1", "t", null, default, default, "x", 0)]);
        Assert.Contains("cache preso", notifier.LastTeamsError);
    }

    [Fact]
    public void Intervalo_fora_da_faixa_nao_chega_ao_disco_nem_ao_timer()
    {
        using var db = new TestDb();
        var file = Path.Combine(db.Dir, "u.json");
        var live = new AppSettings();
        var teams = new TeamsService(new HttpClient(), new FakeTeamsAuth());
        var vm = new SettingsViewModel(live, new AiClient(new HttpClient()), teams, new FakeTeamsAuth(), new NotifierService(live, teams), file) { PollInterval = "100000" };
        vm.Save();
        Assert.Equal(10, SettingsStore.Load(db.Dir, file).Monitoring.PollIntervalMinutes);

        File.WriteAllText(file, """{"Monitoring":{"PollIntervalMinutes":100000}}""");
        Assert.Equal(1440, SettingsStore.Load(db.Dir, file).Monitoring.PollIntervalMinutes);
    }

    [Fact]
    public void Tenant_da_versao_anterior_era_ignorado_e_so_vale_depois_de_salvar()
    {
        using var db = new TestDb();
        var file = Path.Combine(db.Dir, "u.json");
        File.WriteAllText(file, """{"AzureAd":{"TenantId":"errado"},"AI":{"GeminiModel":"x"}}""");
        var s = SettingsStore.Load(db.Dir, file);
        Assert.Equal("", s.AzureAd.TenantId);
        s.AzureAd.TenantId = "empresa.onmicrosoft.com";
        SettingsStore.Save(s, file);
        Assert.Equal("empresa.onmicrosoft.com", SettingsStore.Load(db.Dir, file).AzureAd.TenantId);
    }
}
