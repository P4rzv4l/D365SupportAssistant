// =============================================================================
//  SettingsViewModel.cs
// =============================================================================

using ClosedXML.Excel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Alerts;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Models.Incident;
using D365Assistant.Core.Models.Time;
using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Settings;
using System.Collections.ObjectModel;

namespace D365Assistant.ViewModels;


public partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;

    // AzureAD
    [ObservableProperty] private string _tenantId = "";
    [ObservableProperty] private string _clientId = "";
    [ObservableProperty] private string _authMode = "DeviceFlow";
    // Dataverse
    [ObservableProperty] private string _dataverseUrl = "";
    [ObservableProperty] private string _apiVersion = "9.2";
    [ObservableProperty] private string _userId = "";
    // Monitoring
    [ObservableProperty] private bool _monitoringEnabled = false;
    [ObservableProperty] private int _pollInterval = 10;
    [ObservableProperty] private int _slaWarning = 2;
    [ObservableProperty] private int _staleHours = 48;
    // Notifications
    [ObservableProperty] private string _teamsWebhook = "";
    [ObservableProperty] private bool _teamsEnabled = true;
    [ObservableProperty] private bool _desktopEnabled = true;
    // Schedule de alertas
    [ObservableProperty] private string _scheduleStartTime = "08:00";
    [ObservableProperty] private string _scheduleEndTime = "18:00";
    [ObservableProperty] private bool _schedSun = false;
    [ObservableProperty] private bool _schedMon = true;
    [ObservableProperty] private bool _schedTue = true;
    [ObservableProperty] private bool _schedWed = true;
    [ObservableProperty] private bool _schedThu = true;
    [ObservableProperty] private bool _schedFri = true;
    [ObservableProperty] private bool _schedSat = false;
    // AI
    [ObservableProperty] private bool _aiEnabled = false;
    [ObservableProperty] private string _geminiApiKey = "";
    [ObservableProperty] private string _geminiModel = "gemini-2.0-flash";
    // Status
    [ObservableProperty] private string _saveStatus = "";

    public string[] AuthModeOptions { get; } = ["DeviceFlow"];

    public SettingsViewModel(AppSettings settings)
    {
        _settings = settings;
        Load();
    }

    private void Load()
    {
        TenantId = _settings.AzureAd.TenantId;
        ClientId = _settings.AzureAd.ClientId;
        AuthMode = _settings.AzureAd.AuthMode;
        DataverseUrl = _settings.Dataverse.Url;
        ApiVersion = _settings.Dataverse.ApiVersion;
        UserId = _settings.Dataverse.UserId;
        MonitoringEnabled = _settings.Monitoring.Enabled;
        PollInterval = _settings.Monitoring.PollIntervalMinutes;
        SlaWarning = _settings.Monitoring.SlaWarningHours;
        StaleHours = _settings.Monitoring.StaleTicketHours;
        TeamsWebhook = _settings.Notifications.TeamsWebhookUrl;
        TeamsEnabled = _settings.Notifications.TeamsEnabled;
        DesktopEnabled = _settings.Notifications.DesktopEnabled;
        // Schedule
        var sched = _settings.Notifications.Schedule;
        ScheduleStartTime = sched.StartTime;
        ScheduleEndTime = sched.EndTime;
        var days = sched.AllowedDays.Split(',').Select(d => d.Trim()).ToHashSet();
        SchedSun = days.Contains("Sun");
        SchedMon = days.Contains("Mon");
        SchedTue = days.Contains("Tue");
        SchedWed = days.Contains("Wed");
        SchedThu = days.Contains("Thu");
        SchedFri = days.Contains("Fri");
        SchedSat = days.Contains("Sat");
        AiEnabled = _settings.AI.Enabled;
        GeminiApiKey = _settings.AI.GeminiApiKey;
        GeminiModel = _settings.AI.GeminiModel;
    }

    [RelayCommand]
    public void Save()
    {
        try
        {
            var updated = new AppSettings
            {
                AzureAd = new AzureAdConfig { TenantId = TenantId, ClientId = ClientId, AuthMode = "DeviceFlow" },
                Dataverse = new DataverseConfig { Url = DataverseUrl.Trim(), ApiVersion = ApiVersion, UserId = UserId.Trim() },
                Monitoring = new MonitoringConfig
                {
                    Enabled = MonitoringEnabled,
                    PollIntervalMinutes = Math.Max(1, PollInterval),
                    SlaWarningHours = SlaWarning,
                    StaleTicketHours = StaleHours,
                },
                Notifications = new NotifyConfig
                {
                    TeamsWebhookUrl = TeamsWebhook.Trim(),
                    TeamsEnabled = TeamsEnabled,
                    DesktopEnabled = DesktopEnabled,
                    Schedule = new AlertSchedule
                    {
                        AllowedDays = string.Join(",", new[]
                        {
                            SchedSun ? "Sun" : null,
                            SchedMon ? "Mon" : null,
                            SchedTue ? "Tue" : null,
                            SchedWed ? "Wed" : null,
                            SchedThu ? "Thu" : null,
                            SchedFri ? "Fri" : null,
                            SchedSat ? "Sat" : null,
                        }.OfType<string>()),
                        StartTime = ScheduleStartTime,
                        EndTime = ScheduleEndTime,
                    },
                },
                AI = new AiConfig { Enabled = AiEnabled, GeminiApiKey = GeminiApiKey.Trim(), GeminiModel = GeminiModel },
                Database = new DatabaseConfig { Path = _settings.Database.Path },
            };

            // Grava em %LOCALAPPDATA% (segredos cifrados com DPAPI); nunca no appsettings.json da instalação.
            SettingsStore.Save(updated, AppPaths.UserSettingsFile);
            OnSaveSuccess?.Invoke();
        }
        catch (Exception ex)
        {
            SaveStatus = $"✗ Erro ao salvar: {ex.Message}";
        }
    }

    /// <summary>Chamado pela View após salvar com sucesso para exibir o diálogo de reinício.</summary>
    public Action? OnSaveSuccess { get; set; }

    [RelayCommand]
    public void DeleteTokenCache()
    {
        try
        {
            MsalTokenCache.DeleteAll();
            SaveStatus = "✓ Cache de token removido. Reinicie o app; o próximo acesso pedirá novo login.";
        }
        catch (Exception ex)
        {
            SaveStatus = $"✗ Erro: {ex.Message}";
        }
    }
}

