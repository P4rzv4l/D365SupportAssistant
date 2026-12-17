// =============================================================================
//  MainViewModel.cs — ViewModel da janela principal
//  Gerencia o loop de monitoramento, navegação e estado global
// =============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services;
using Serilog;
using System.Windows.Threading;

namespace D365Assistant.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly MonitoringOrchestrator _orchestrator;
    private readonly AppSettings _cfg;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _clockTimer;
    private CancellationTokenSource _cts = new();

    // ── Propriedades observáveis (CommunityToolkit gera INotifyPropertyChanged) ──

    [ObservableProperty] private string _statusText = "Iniciando...";
    [ObservableProperty] private string _statusDotColor = "#5F5D57";
    [ObservableProperty] private string _clockText = DateTime.Now.ToString("HH:mm:ss");
    [ObservableProperty] private string _nextCycleText = "";
    [ObservableProperty] private int _alertBadgeCount = 0;
    [ObservableProperty] private bool _alertBadgeVisible = false;
    [ObservableProperty] private string _statusBarText = "Pronto.";
    [ObservableProperty] private int _activeIncidents = 0;

    // Evento para a UI: novos dados de monitoramento disponíveis
    public event EventHandler<CycleCompletedEventArgs>? DataRefreshed;
    public event EventHandler<string>? MonitorError;

    private DateTime _nextCycleAt;

    public MainViewModel(MonitoringOrchestrator orchestrator, AppSettings cfg)
    {
        _orchestrator = orchestrator;
        _cfg = cfg;

        // Conecta eventos do orquestrador
        _orchestrator.CycleCompleted += OnCycleCompleted;
        _orchestrator.CycleError += OnCycleError;

        // Timer de polling
        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(_cfg.Monitoring.PollIntervalMinutes)
        };
        _pollTimer.Tick += async (_, _) => await RunCycleAsync();

        // Timer do relógio e countdown
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += OnClockTick;
        _clockTimer.Start();
    }

    // ── Comandos ──────────────────────────────────────────────────────────────

    /// <summary>Monitoramento de chamados ligado? Desligado = modo toolbox.</summary>
    public bool IsMonitoringEnabled => _cfg.Monitoring.Enabled;

    private bool _cycleRunning;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (!IsMonitoringEnabled)
        {
            ShowToolboxStatus();
            return;
        }
        _orchestrator.AllowLogin(); // pedido da pessoa: pode abrir o login de novo
        await RunCycleAsync();
    }

    public bool LoginFailed => _orchestrator.LoginFailed;

    // ── Ciclo de monitoramento ────────────────────────────────────────────────

    public async Task StartMonitoringAsync()
    {
        if (!IsMonitoringEnabled)
        {
            Log.Information("Modo toolbox: monitoramento de chamados desligado.");
            ShowToolboxStatus();
            return;
        }

        Log.Information("Monitoramento iniciado | intervalo={Min}min",
            _cfg.Monitoring.PollIntervalMinutes);

        // Primeiro ciclo imediato
        await RunCycleAsync();

        _nextCycleAt = DateTime.Now.AddMinutes(_cfg.Monitoring.PollIntervalMinutes);
        _pollTimer.Start();
    }

    private void ShowToolboxStatus()
    {
        StatusText = "Modo toolbox";
        StatusDotColor = "#5F5D57";
        StatusBarText = "Monitoramento de chamados desligado — ative em Configurações se precisar.";
        NextCycleText = "";
    }

    private async Task RunCycleAsync()
    {
        // Não cancela um ciclo em andamento: ele pode estar esperando o login (device code).
        if (_cycleRunning) return;
        _cycleRunning = true;

        StatusText = "Buscando chamados...";
        StatusDotColor = "#D29922";

        try
        {
            await _orchestrator.RunCycleAsync(_cts.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _cycleRunning = false;
        }
    }

    private void OnCycleCompleted(object? sender, CycleCompletedEventArgs e)
    {
        // Roda na UI thread
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            ActiveIncidents = e.Snapshots.Count;
            AlertBadgeCount = e.AlertsFired;
            AlertBadgeVisible = e.AlertsFired > 0;

            StatusText = $"{e.IncidentsFetched} chamados do CRM";
            StatusDotColor = "#3FB950";
            StatusBarText = $"Último ciclo: {e.CompletedAt:HH:mm:ss} — " +
                             $"{e.IncidentsFetched} chamados, {e.AlertsFired} alertas";

            _nextCycleAt = DateTime.Now.AddMinutes(_cfg.Monitoring.PollIntervalMinutes);
            _pollTimer.Interval = TimeSpan.FromMinutes(_cfg.Monitoring.PollIntervalMinutes);

            DataRefreshed?.Invoke(this, e);
        });
    }

    private void OnCycleError(object? sender, string error)
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            StatusText = $"Erro: {error[..Math.Min(error.Length, 60)]}";
            StatusDotColor = "#F85149";
            StatusBarText = $"Erro no ciclo: {error[..Math.Min(error.Length, 100)]}";
            MonitorError?.Invoke(this, error);
        });
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        ClockText = DateTime.Now.ToString("HH:mm:ss");

        if (_nextCycleAt == default) return;

        // Intervalo mudado em Configurações: vale já, sem esperar o ciclo atual.
        var interval = TimeSpan.FromMinutes(_cfg.Monitoring.PollIntervalMinutes);
        if (_pollTimer.IsEnabled && _pollTimer.Interval != interval)
        {
            _pollTimer.Interval = interval;
            _nextCycleAt = DateTime.Now + interval;
        }
        var remaining = _nextCycleAt - DateTime.Now;
        NextCycleText = remaining.TotalSeconds > 0
            ? $"Próximo em {(int)remaining.TotalMinutes}:{remaining.Seconds:D2}"
            : "Atualizando...";
    }

    public void StopMonitoring()
    {
        _cts.Cancel();
        _pollTimer.Stop();
        _clockTimer.Stop();
    }
}