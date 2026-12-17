// =============================================================================
//  SettingsViewModel.cs — Rascunho das configurações, testes de conexão e salvar.
//  A tela edita o rascunho; só Save grava em disco. IA, avisos e prazos passam a
//  valer na hora; trocar o ambiente ou ligar o monitoramento pede reinício.
// =============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Ai;
using D365Assistant.Core.Services.Settings;
using D365Assistant.Core.Services.Teams;
using Serilog;
using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;

namespace D365Assistant.ViewModels;

public enum NoticeKind { None, Busy, Ok, Warning, Error }

/// <summary>Resultado de um teste ou do salvamento, mostrado ao lado do botão.</summary>
public sealed record Notice(NoticeKind Kind, string Text)
{
    public static readonly Notice Empty = new(NoticeKind.None, "");
}

public enum SettingsSection { Usage, Environment, Ai, Alerts, Accounts }

public partial class SettingsViewModel : ObservableObject
{
    /// <summary>Destino do Teams "Não enviar" na tela; em disco é TeamsEnabled = false.</summary>
    public const string TeamsOff = "Off";

    private readonly AppSettings _live;
    private readonly AiClient _ai;
    private readonly TeamsService _teams;
    private readonly ITeamsAuth _teamsAuth;
    private readonly string _userFile;
    private readonly Dictionary<string, AiProviderConfig> _providers = [];
    private Dictionary<string, string> _errors = [];
    private bool _loading, _showErrors;
    private bool _applying; // o próprio teste está preenchendo campos
    private readonly NotifierService _notifier;

    // ── Uso do app ────────────────────────────────────────────────────────────
    [ObservableProperty] private bool _monitoringEnabled;
    [ObservableProperty] private string _pollInterval = "";
    [ObservableProperty] private string _slaWarning = "";
    [ObservableProperty] private string _staleHours = "";
    // ── Ambiente ──────────────────────────────────────────────────────────────
    [ObservableProperty] private string _dataverseUrl = "";
    [ObservableProperty] private string _userId = "";
    [ObservableProperty] private string _tenantId = "";
    [ObservableProperty] private string _clientId = "";
    [ObservableProperty] private string _apiVersion = "";
    [ObservableProperty] private bool _useDeviceCode;
    // ── IA ────────────────────────────────────────────────────────────────────
    [ObservableProperty] private string _aiProvider = AiProviders.Gemini;
    [ObservableProperty] private string _aiKey = "";
    [ObservableProperty] private string _aiModel = "";
    [ObservableProperty] private string _aiBaseUrl = "";
    [ObservableProperty] private bool _aiAutoAnalyze;
    // ── Avisos ────────────────────────────────────────────────────────────────
    [ObservableProperty] private bool _desktopEnabled;
    [ObservableProperty] private string _teamsTarget = TeamsOff;
    [ObservableProperty] private string _teamsWebhook = "";
    [ObservableProperty] private string _teamsRecipient = "";
    [ObservableProperty] private string _teamsClientId = "";
    [ObservableProperty] private string _teamsTenantId = "";
    [ObservableProperty] private string _scheduleStartTime = "";
    [ObservableProperty] private string _scheduleEndTime = "";
    [ObservableProperty] private bool _schedSun;
    [ObservableProperty] private bool _schedMon;
    [ObservableProperty] private bool _schedTue;
    [ObservableProperty] private bool _schedWed;
    [ObservableProperty] private bool _schedThu;
    [ObservableProperty] private bool _schedFri;
    [ObservableProperty] private bool _schedSat;
    // ── Mensagens ─────────────────────────────────────────────────────────────
    [ObservableProperty] private Notice _environmentNotice = Notice.Empty;
    [ObservableProperty] private Notice _aiNotice = Notice.Empty;
    [ObservableProperty] private Notice _teamsNotice = Notice.Empty;
    [ObservableProperty] private Notice _desktopNotice = Notice.Empty;
    [ObservableProperty] private Notice _accountsNotice = Notice.Empty;
    [ObservableProperty] private Notice _saveNotice = Notice.Empty;
    [ObservableProperty] private bool _isDirty;

    public ObservableCollection<string> AiModels { get; } = [];

    /// <summary>Os campos com erro mudaram.</summary>
    public event Action? ErrorsChanged;
    /// <summary>Salvar encontrou um erro nesta seção: a tela deve mostrá-la.</summary>
    public event Action<SettingsSection>? ShowSection;
    /// <summary>O que foi salvo só vale depois de reiniciar o app.</summary>
    public event Action? RestartNeeded;
    /// <summary>O teste do ambiente precisa que a pessoa digite um código no navegador.</summary>
    public event Action<DeviceCodeEventArgs>? DeviceCodeRequired;

    public SettingsViewModel(AppSettings live, AiClient ai, TeamsService teams, ITeamsAuth teamsAuth, NotifierService notifier,
        string? userFile = null)
    {
        (_live, _ai, _teams, _teamsAuth, _notifier) = (live, ai, teams, teamsAuth, notifier);
        _userFile = userFile ?? AppPaths.UserSettingsFile;

        // Do disco, não da instância em uso: ela guarda os valores antigos enquanto o app não reinicia.
        Load(File.Exists(_userFile) ? SettingsStore.Load(AppContext.BaseDirectory, _userFile) : live);
        if (_live.WasReset)
            SaveNotice = new(NoticeKind.Warning, "O arquivo de configurações estava danificado e o app voltou aos padrões. Uma cópia ficou na pasta de dados.");
        ShowLastTeamsError();
    }

    /// <summary>Traz a falha do último aviso, sem cobrir o resultado de um teste. A tela chama ao ser aberta.</summary>
    public void ShowLastTeamsError()
    {
        if (TeamsNotice.Kind == NoticeKind.None && _notifier.LastTeamsError is { } error)
            TeamsNotice = new(NoticeKind.Error, "O último aviso não foi enviado. " + error);
    }

    private void Load(AppSettings s)
    {
        _loading = true;
        MonitoringEnabled = s.Monitoring.Enabled;
        PollInterval = s.Monitoring.PollIntervalMinutes.ToString();
        SlaWarning = s.Monitoring.SlaWarningHours.ToString();
        StaleHours = s.Monitoring.StaleTicketHours.ToString();

        DataverseUrl = s.Dataverse.Url;
        UserId = s.Dataverse.UserId;
        ApiVersion = s.Dataverse.ApiVersion;
        TenantId = s.AzureAd.TenantId;
        ClientId = s.AzureAd.ClientId;
        UseDeviceCode = s.AzureAd.AuthMode == AzureAdConfig.DeviceFlow;

        foreach (var (id, p) in s.AI.Providers)
            _providers[id] = new() { ApiKey = p.ApiKey, Model = p.Model, BaseUrl = p.BaseUrl };
        AiProvider = s.AI.Provider;
        ShowProvider(AiProvider);
        AiAutoAnalyze = s.AI.Enabled;

        var n = s.Notifications;
        DesktopEnabled = n.DesktopEnabled;
        TeamsWebhook = n.TeamsWebhookUrl;
        TeamsRecipient = n.TeamsRecipient;
        TeamsClientId = n.TeamsClientId;
        TeamsTenantId = n.TeamsTenantId;
        // Ligado sem link era o padrão antigo e nunca enviava nada.
        TeamsTarget = !n.TeamsEnabled || (n.TeamsTarget == NotifyConfig.ToWebhook && n.TeamsWebhookUrl.Length == 0) ? TeamsOff : n.TeamsTarget;
        ScheduleStartTime = n.Schedule.StartTime;
        ScheduleEndTime = n.Schedule.EndTime;
        var days = n.Schedule.AllowedDays.Split(',', StringSplitOptions.TrimEntries).ToHashSet();
        (SchedSun, SchedMon, SchedTue, SchedWed, SchedThu, SchedFri, SchedSat) =
            (days.Contains("Sun"), days.Contains("Mon"), days.Contains("Tue"), days.Contains("Wed"), days.Contains("Thu"), days.Contains("Fri"), days.Contains("Sat"));

        if (s.SecretsLost)
            SaveNotice = new(NoticeKind.Warning, "As chaves e os links guardados são de outro usuário ou computador e não puderam ser lidos. Informe-os de novo.");
        _loading = false;
    }

    // ── Mudanças na tela ──────────────────────────────────────────────────────

    private static readonly HashSet<string> NotDraft =
    [
        nameof(EnvironmentNotice), nameof(AiNotice), nameof(TeamsNotice), nameof(DesktopNotice), nameof(AccountsNotice), nameof(SaveNotice), nameof(IsDirty),
    ];

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is null || NotDraft.Contains(e.PropertyName)) return;

        IsDirty = true;
        SaveNotice = Notice.Empty;
        // Um teste só vale para os dados testados: editar um deles cancela o que está em andamento e apaga o resultado.
        if (!_applying)
        {
            if (e.PropertyName is nameof(DataverseUrl) or nameof(TenantId) or nameof(ClientId) or nameof(ApiVersion) or nameof(UseDeviceCode))
            {
                TestEnvironmentCancelCommand.Execute(null);
                EnvironmentNotice = Notice.Empty;
            }
            if (e.PropertyName is nameof(AiKey) or nameof(AiModel) or nameof(AiBaseUrl))
            {
                ConnectAiCancelCommand.Execute(null);
                AiNotice = Notice.Empty;
            }
            if (e.PropertyName.StartsWith("Teams"))
            {
                TestTeamsCancelCommand.Execute(null);
                TeamsNotice = Notice.Empty;
            }
        }
        if (_showErrors) Validate();
    }

    partial void OnAiProviderChanging(string? oldValue, string newValue)
    {
        if (_loading || oldValue is null) return;
        ConnectAiCancelCommand.Execute(null); // a resposta do provedor anterior não pode cair neste
        KeepProvider(oldValue);
    }

    partial void OnAiProviderChanged(string value)
    {
        if (!_loading) ShowProvider(value);
    }

    private void KeepProvider(string id) => _providers[id] = CurrentAi();

    private void ShowProvider(string id)
    {
        var p = _providers.GetValueOrDefault(id) ?? new();
        AiModels.Clear();
        AiKey = p.ApiKey;
        AiBaseUrl = p.BaseUrl;
        AiModel = p.Model.Length > 0 ? p.Model : AiProviders.Get(id).DefaultModel;
        AiNotice = Notice.Empty;
    }

    private AiProviderConfig CurrentAi() => new() { ApiKey = AiKey.Trim(), Model = AiModel.Trim(), BaseUrl = AiBaseUrl.Trim() };

    // ── Validação ─────────────────────────────────────────────────────────────

    public string? ErrorFor(string property) => _errors.GetValueOrDefault(property);

    /// <summary>Confere todos os campos que a pessoa vê; devolve a primeira seção com erro.</summary>
    private SettingsSection? Validate()
    {
        var found = new Dictionary<string, string>();
        SettingsSection? first = null;
        void Check(SettingsSection section, string property, string? error)
        {
            if (error is null) return;
            found[property] = error;
            first ??= section;
        }

        if (MonitoringEnabled)
        {
            Check(SettingsSection.Usage, nameof(PollInterval), SettingsRules.NumberError(PollInterval, 1, 1440, "minutos"));
            Check(SettingsSection.Usage, nameof(SlaWarning), SettingsRules.NumberError(SlaWarning, 1, 720, "horas"));
            Check(SettingsSection.Usage, nameof(StaleHours), SettingsRules.NumberError(StaleHours, 1, 8760, "horas"));
        }
        Check(SettingsSection.Environment, nameof(DataverseUrl), SettingsRules.EnvironmentError(DataverseUrl, MonitoringEnabled));
        Check(SettingsSection.Environment, nameof(UserId), SettingsRules.GuidError(UserId, MonitoringEnabled));
        Check(SettingsSection.Environment, nameof(TenantId), SettingsRules.TenantError(TenantId));
        Check(SettingsSection.Environment, nameof(ClientId), SettingsRules.GuidError(ClientId, false));
        Check(SettingsSection.Environment, nameof(ApiVersion), SettingsRules.ApiVersionError(ApiVersion));

        if (AiProvider == AiProviders.Custom && AiBaseUrl.Trim().Length > 0)
        {
            try { AiProviders.NormalizeBaseUrl(AiBaseUrl); }
            catch (AiException ex) { Check(SettingsSection.Ai, nameof(AiBaseUrl), ex.Message); }
            if (AiModel.Trim().Length == 0) Check(SettingsSection.Ai, nameof(AiModel), "Informe o modelo que este serviço deve usar.");
        }
        if (AiAutoAnalyze && MonitoringEnabled && !BuildAi().IsConnected)
            Check(SettingsSection.Ai, AiProvider == AiProviders.Custom ? nameof(AiBaseUrl) : nameof(AiKey), "Conecte uma IA ou desligue a análise automática.");

        if (TeamsTarget == NotifyConfig.ToWebhook) Check(SettingsSection.Alerts, nameof(TeamsWebhook), TeamsService.WebhookError(TeamsWebhook));
        if (TeamsTarget == NotifyConfig.ToPerson) Check(SettingsSection.Alerts, nameof(TeamsRecipient), TeamsService.EmailError(TeamsRecipient));
        if (TeamsTarget is NotifyConfig.ToPerson or NotifyConfig.ToMe)
        {
            Check(SettingsSection.Alerts, nameof(TeamsClientId), SettingsRules.GuidError(TeamsClientId, false));
            Check(SettingsSection.Alerts, nameof(TeamsTenantId), SettingsRules.TenantError(TeamsTenantId));
        }
        Check(SettingsSection.Alerts, nameof(ScheduleStartTime), SettingsRules.TimeError(ScheduleStartTime) ?? SettingsRules.TimeError(ScheduleEndTime));
        if ((DesktopEnabled || TeamsTarget != TeamsOff) && Days().Length == 0)
            Check(SettingsSection.Alerts, nameof(SchedMon), "Escolha ao menos um dia, ou desligue os avisos.");

        _errors = found;
        ErrorsChanged?.Invoke();
        return first;
    }

    private string Days() => string.Join(",", new[]
    {
        (SchedSun, "Sun"), (SchedMon, "Mon"), (SchedTue, "Tue"), (SchedWed, "Wed"), (SchedThu, "Thu"), (SchedFri, "Fri"), (SchedSat, "Sat"),
    }.Where(d => d.Item1).Select(d => d.Item2));

    // ── Rascunho → configuração ───────────────────────────────────────────────

    private AiConfig BuildAi()
    {
        KeepProvider(AiProvider);
        return new()
        {
            Enabled = AiAutoAnalyze,
            Provider = AiProvider,
            Providers = _providers.Where(p => p.Value.ApiKey.Length > 0 || p.Value.BaseUrl.Length > 0)
                .ToDictionary(p => p.Key, p => new AiProviderConfig { ApiKey = p.Value.ApiKey, Model = p.Value.Model, BaseUrl = p.Value.BaseUrl }),
        };
    }

    private NotifyConfig BuildNotify() => new()
    {
        DesktopEnabled = DesktopEnabled,
        TeamsEnabled = TeamsTarget != TeamsOff,
        TeamsTarget = TeamsTarget == TeamsOff ? NotifyConfig.ToWebhook : TeamsTarget,
        TeamsWebhookUrl = TeamsWebhook.Trim(),
        TeamsRecipient = TeamsRecipient.Trim(),
        TeamsClientId = TeamsClientId.Trim(),
        TeamsTenantId = TeamsTenantId.Trim(),
        Schedule = new() { AllowedDays = Days(), StartTime = ScheduleStartTime.Trim(), EndTime = ScheduleEndTime.Trim() },
    };

    private AppSettings Build() => new()
    {
        AzureAd = new() { TenantId = TenantId.Trim(), ClientId = ClientId.Trim(), AuthMode = UseDeviceCode ? AzureAdConfig.DeviceFlow : AzureAdConfig.Interactive },
        Dataverse = new() { Url = SettingsRules.NormalizeEnvironment(DataverseUrl), ApiVersion = ApiVersion.Trim(), UserId = UserId.Trim() },
        Monitoring = new()
        {
            Enabled = MonitoringEnabled,
            // Com o monitoramento desligado os campos ficam escondidos e não são conferidos: o que não é número mantém o valor atual.
            PollIntervalMinutes = SettingsRules.NumberError(PollInterval, 1, 1440, "") is null ? int.Parse(PollInterval) : _live.Monitoring.PollIntervalMinutes,
            SlaWarningHours = Number(SlaWarning, _live.Monitoring.SlaWarningHours),
            StaleTicketHours = Number(StaleHours, _live.Monitoring.StaleTicketHours),
        },
        Notifications = BuildNotify(),
        AI = BuildAi(),
        Database = new() { Path = _live.Database.Path },
    };

    private static int Number(string text, int fallback) => int.TryParse(text.Trim(), out var n) && n is >= 1 and <= 1440 * 365 ? n : fallback;

    // ── Salvar ────────────────────────────────────────────────────────────────

    [RelayCommand]
    public void Save()
    {
        _showErrors = true;
        if (Validate() is { } section)
        {
            SaveNotice = new(NoticeKind.Error, _errors.Count == 1 ? "Corrija um campo. Nada foi salvo." : $"Corrija {_errors.Count} campos. Nada foi salvo.");
            ShowSection?.Invoke(section);
            return;
        }

        var draft = Build();
        try
        {
            SettingsStore.Save(draft, _userFile);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao salvar as configurações");
            SaveNotice = new(NoticeKind.Error, ex switch
            {
                UnauthorizedAccessException => $"O Windows não deixou gravar em {Path.GetDirectoryName(_userFile)}. Confira as permissões da pasta ou o antivírus.",
                IOException => "Não foi possível gravar: o arquivo está em uso ou o disco está cheio. Feche outras janelas do Grimório e tente de novo.",
                System.Security.Cryptography.CryptographicException => "O Windows não conseguiu proteger as chaves neste usuário, por isso nada foi salvo. Saia do Windows, entre de novo e repita.",
                _ => $"Não foi possível salvar: {ex.Message}",
            });
            return;
        }

        _showErrors = false;
        DataverseUrl = draft.Dataverse.Url; // mostra o endereço já limpo
        ApplyNow(draft);
        IsDirty = false;

        var restart = draft.Monitoring.Enabled != _live.Monitoring.Enabled
            || (draft.Dataverse.Url, draft.Dataverse.UserId, draft.Dataverse.ApiVersion) != (_live.Dataverse.Url, _live.Dataverse.UserId, _live.Dataverse.ApiVersion)
            || (draft.AzureAd.TenantId, draft.AzureAd.ClientId, draft.AzureAd.AuthMode) != (_live.AzureAd.TenantId, _live.AzureAd.ClientId, _live.AzureAd.AuthMode);
        SaveNotice = new(NoticeKind.Ok, restart ? "Salvo. Reinicie o app para usar o novo ambiente." : "Salvo. Já está valendo.");
        if (restart) RestartNeeded?.Invoke();
    }

    /// <summary>Os serviços guardam referência às seções em uso, então basta trocar os valores delas.</summary>
    private void ApplyNow(AppSettings d)
    {
        (_live.Monitoring.PollIntervalMinutes, _live.Monitoring.SlaWarningHours, _live.Monitoring.StaleTicketHours) =
            (d.Monitoring.PollIntervalMinutes, d.Monitoring.SlaWarningHours, d.Monitoring.StaleTicketHours);
        (_live.AI.Providers, _live.AI.Provider, _live.AI.Enabled) = (d.AI.Providers, d.AI.Provider, d.AI.Enabled);

        var (n, to) = (d.Notifications, _live.Notifications);
        (to.DesktopEnabled, to.TeamsEnabled, to.TeamsTarget, to.TeamsWebhookUrl, to.TeamsRecipient, to.TeamsClientId, to.TeamsTenantId, to.Schedule) =
            (n.DesktopEnabled, n.TeamsEnabled, n.TeamsTarget, n.TeamsWebhookUrl, n.TeamsRecipient, n.TeamsClientId, n.TeamsTenantId, n.Schedule);
    }

    // ── Testes de conexão ─────────────────────────────────────────────────────

    /// <summary>Entra no ambiente com o mesmo login do monitoramento e preenche o usuário.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task TestEnvironmentAsync(CancellationToken ct)
    {
        var problem = SettingsRules.EnvironmentError(DataverseUrl, required: true) ?? SettingsRules.TenantError(TenantId)
            ?? SettingsRules.GuidError(ClientId, false) ?? SettingsRules.ApiVersionError(ApiVersion);
        if (problem is not null) { EnvironmentNotice = new(NoticeKind.Error, problem); return; }

        DataverseUrl = SettingsRules.NormalizeEnvironment(DataverseUrl);
        var draft = Build();
        EnvironmentNotice = new(NoticeKind.Busy, "Entrando... se o navegador abrir, conclua o login nele.");
        try
        {
            var auth = new AuthService(draft);
            auth.DeviceCodeRequired += (_, e) => DeviceCodeRequired?.Invoke(e);
            var service = new DataverseService(new HttpClient(), auth, draft);
            var me = await service.WhoAmIAsync(ct);
            var name = await service.GetUserFullNameAsync(me.UserId, ct);
            ct.ThrowIfCancellationRequested(); // editou o formulário durante o login: este usuário é do ambiente anterior
            UserId = me.UserId;
            EnvironmentNotice = new(NoticeKind.Ok, $"Conectado como {name ?? me.UserId}. O usuário foi preenchido.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { EnvironmentNotice = new(NoticeKind.Warning, "Teste cancelado."); }
        catch (Exception ex)
        {
            Log.Warning(ex, "Teste do ambiente falhou");
            EnvironmentNotice = new(NoticeKind.Error, DescribeEnvironment(ex));
        }
    }

    public static string DescribeEnvironment(Exception ex) => ex switch
    {
        LoginException => ex.Message,
        OperationCanceledException => "O ambiente não respondeu a tempo. Tente de novo.",
        HttpRequestException h when h.Message.Contains("Dataverse 403") => "A conta entrou, mas não tem acesso a este ambiente. Peça um usuário com função de segurança ao administrador.",
        HttpRequestException h when h.Message.Contains("Unauthorized") => "O ambiente recusou esta conta. Entre com outra conta ou informe o Tenant ID nas opções avançadas.",
        HttpRequestException h when h.Message.Contains("Dataverse 404") => "O ambiente respondeu, mas não tem esta versão da API. Use 9.2 nas opções avançadas.",
        HttpRequestException h when h.Message.StartsWith("Dataverse ") => $"O ambiente está com problema agora. {h.Message[..Math.Min(h.Message.Length, 160)]}",
        HttpRequestException => "Não encontrei este ambiente. Confira o endereço, a internet e a VPN.",
        _ => ex.Message,
    };

    /// <summary>Sai da conta do ambiente; o próximo teste pede login de novo.</summary>
    [RelayCommand]
    private async Task SwitchAccountAsync()
    {
        try
        {
            await new AuthService(Build()).SignOutAsync();
            UserId = "";
            EnvironmentNotice = new(NoticeKind.Ok, "Conta removida. Clique em Entrar e testar para usar outra.");
        }
        catch (Exception ex) { EnvironmentNotice = new(NoticeKind.Error, $"Não foi possível sair da conta: {ex.Message}"); }
    }

    /// <summary>Confere a chave, carrega os modelos e faz uma pergunta curta no modelo escolhido.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ConnectAiAsync(CancellationToken ct)
    {
        var provider = AiProviders.Get(AiProvider);
        var cfg = CurrentAi();
        AiNotice = new(NoticeKind.Busy, $"Conectando a {provider.Name}...");
        try
        {
            var models = await _ai.ListModelsAsync(provider.Id, cfg, ct);
            ct.ThrowIfCancellationRequested();
            var chosen = cfg.Model;
            _applying = true;
            AiModels.Clear(); // limpar a lista pode zerar o texto do campo: devolve abaixo
            foreach (var m in models) AiModels.Add(m);
            if (chosen.Length == 0) chosen = models.FirstOrDefault() ?? "";
            AiModel = cfg.Model = chosen;
            _applying = false;
            if (chosen.Length == 0) { AiNotice = new(NoticeKind.Warning, "O serviço respondeu. Agora digite o nome do modelo e conecte de novo."); return; }

            AiNotice = new(NoticeKind.Busy, $"Chave aceita. Testando o modelo {chosen}...");
            await _ai.AskAsync(provider.Id, cfg, "Responda em uma palavra.", "Responda apenas: ok", ct);
            ct.ThrowIfCancellationRequested();
            AiNotice = new(NoticeKind.Ok, $"{provider.Name} respondeu com o modelo {chosen}.{(IsDirty ? " Salve para começar a usar." : "")}");
        }
        catch (OperationCanceledException)
        {
            if (AiProvider == provider.Id) AiNotice = new(NoticeKind.Warning, "Conexão cancelada.");
        }
        catch (Exception ex)
        {
            Log.Warning("Conexão com a IA {Provider} falhou: {Error}", provider.Id, ex.Message);
            if (AiProvider == provider.Id) AiNotice = new(NoticeKind.Error, ex.Message);
        }
    }

    /// <summary>Envia uma mensagem de teste para o destino escolhido, pedindo login se precisar.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task TestTeamsAsync(CancellationToken ct)
    {
        var cfg = BuildNotify();
        var graph = TeamsTarget is NotifyConfig.ToPerson or NotifyConfig.ToMe;
        var problem = !graph ? TeamsService.WebhookError(cfg.TeamsWebhookUrl)
            : (TeamsTarget == NotifyConfig.ToPerson ? TeamsService.EmailError(cfg.TeamsRecipient) : null)
                ?? SettingsRules.GuidError(cfg.TeamsClientId, false) ?? SettingsRules.TenantError(cfg.TeamsTenantId);
        if (problem is not null) { TeamsNotice = new(NoticeKind.Error, problem); return; }

        TeamsNotice = new(NoticeKind.Busy, graph ? "Enviando... se o navegador abrir, conclua o login nele." : "Enviando a mensagem de teste...");
        try
        {
            var sentTo = await _teams.SendAsync(cfg, new("Teste do Grimório", [("Situação", "A conexão com o Teams está funcionando.")]), interactive: true, ct);
            ct.ThrowIfCancellationRequested();
            TeamsNotice = new(NoticeKind.Ok, graph ? $"Mensagem enviada para {sentTo}." : "O fluxo aceitou a mensagem. Confira se ela apareceu no Teams.");
        }
        catch (OperationCanceledException) { TeamsNotice = new(NoticeKind.Warning, "Teste cancelado."); }
        catch (Exception ex)
        {
            Log.Warning("Teste do Teams falhou: {Error}", ex.Message);
            TeamsNotice = new(NoticeKind.Error, ex is TeamsException ? ex.Message : $"Não foi possível enviar: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SignOutTeamsAsync()
    {
        try
        {
            await _teamsAuth.SignOutAsync(BuildNotify());
            TeamsNotice = new(NoticeKind.Ok, "Conta do Teams removida. O próximo teste pede login.");
        }
        catch (Exception ex) { TeamsNotice = new(NoticeKind.Error, $"Não foi possível sair da conta: {ex.Message}"); }
    }

    [RelayCommand]
    private void TestDesktop()
    {
        try
        {
            NotifierService.ShowToast("Teste do Grimório", "Os avisos do Windows estão funcionando.");
            DesktopNotice = new(NoticeKind.Ok, "Aviso enviado. Se não apareceu, desligue o Não incomodar e confira as notificações do Windows.");
        }
        catch (Exception ex) { DesktopNotice = new(NoticeKind.Error, $"O Windows não mostrou o aviso: {ex.Message}"); }
    }

    [RelayCommand]
    private void SignOutAll()
    {
        try
        {
            MsalTokenCache.DeleteAll();
            AccountsNotice = new(NoticeKind.Ok, "Contas removidas. Reinicie o app; o próximo acesso pede login.");
        }
        catch (Exception ex) { AccountsNotice = new(NoticeKind.Error, $"Não foi possível remover as contas: {ex.Message}"); }
    }
}
