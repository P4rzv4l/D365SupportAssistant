using D365Assistant.Core.Models;
using D365Assistant.Core.Models.Config;
using D365Assistant.Core.Services;
using D365Assistant.Core.Services.Settings;
using D365Assistant.ViewModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using System.IO;
using System.Windows;

namespace D365Assistant;

public partial class App : Application
{
    private IHost? _host;
    public static IServiceProvider Services { get; private set; } = null!;

    // Caminho base de dados — MSIX-safe (LocalAppData)
    public static string DataDir => AppPaths.DataDir;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        D365Assistant.Views.Theme.DarkTitleBar.Register();

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(Path.Combine(DataDir, "logs"));

        // ── 1. Serilog ────────────────────────────────────────────────────────
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            // O HttpClient registra a URL inteira, e o link do fluxo do Teams é um segredo.
            .MinimumLevel.Override("System.Net.Http.HttpClient", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.File(
                Path.Combine(DataDir, "logs", "d365_.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss} | {Level:u3} | {SourceContext} — {Message:lj}{NewLine}{Exception}")
            .WriteTo.Debug()
            .CreateLogger();

        Log.Information("Grimório v2.0 iniciando...");

        // ── 1.1 Handlers globais de exceção — sem isso, crash na inicialização
        //       mata o processo em silêncio (nenhuma janela, nenhum aviso).
        var logsDir = Path.Combine(DataDir, "logs");
        this.DispatcherUnhandledException += (s, args) =>
        {
            Log.Fatal(args.Exception, "Exceção não tratada na UI thread");
            MessageBox.Show(
                $"Erro inesperado:\n\n{args.Exception.Message}\n\nDetalhes em:\n{logsDir}",
                "Grimório — Erro", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            Log.Fatal(ex, "Exceção fatal não tratada (AppDomain)");
            Log.CloseAndFlush();
            MessageBox.Show(
                $"Erro fatal ao iniciar:\n\n{ex?.Message}\n\nDetalhes em:\n{logsDir}",
                "Grimório — Erro Fatal", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, args) =>
        {
            Log.Error(args.Exception, "Exceção não observada em Task");
            args.SetObserved();
        };

        // ── 2. Configuração ───────────────────────────────────────────────────
        //  appsettings.json (instalação) = padrões; appsettings.user.json (LocalAppData) = usuário
        var loadedSettings = SettingsStore.Load(AppContext.BaseDirectory, AppPaths.UserSettingsFile);
        if (SettingsStore.MigrateIfNeeded(loadedSettings, AppPaths.UserSettingsFile))
            Log.Information("Configurações migradas para {Path}", AppPaths.UserSettingsFile);
        MsalTokenCache.DeleteLegacyPlaintextCache();

        _host = Host.CreateDefaultBuilder()
            .UseSerilog()
            .ConfigureServices((ctx, services) =>
            {
                // Settings
                var settings = loadedSettings;
                services.AddSingleton(settings);
                services.AddSingleton(settings.AzureAd);
                services.AddSingleton(settings.Dataverse);
                services.AddSingleton(settings.Monitoring);
                services.AddSingleton(settings.Notifications);
                services.AddSingleton(settings.AI);
                services.AddSingleton(settings.Database);

                // HTTP clients
                services.AddHttpClient<DataverseService>();
                services.AddHttpClient<D365Assistant.Core.Services.Ai.AiClient>();
                services.AddHttpClient<D365Assistant.Core.Services.Teams.TeamsService>();
                services.AddSingleton<D365Assistant.Core.Services.Teams.ITeamsAuth, D365Assistant.Core.Services.Teams.TeamsAuth>();
                services.AddSingleton<IExternalAuthService, ExternalAuthService>();

                // Core services
                services.AddSingleton<IAuthService, AuthService>();
                services.AddSingleton<IDataverseService, DataverseService>();
                services.AddSingleton<StorageService>();
                services.AddSingleton<RulesEngine>();
                services.AddSingleton<NotifierService>();
                services.AddSingleton<AiService>();
                services.AddSingleton<MonitoringOrchestrator>();

                // ✅ Vault — banco próprio, isolado do banco principal
                services.AddSingleton<VaultService>(_ =>
                    new VaultService(Path.Combine(DataDir, "vault.db")));

                // ViewModels
                services.AddSingleton<MainViewModel>();
                services.AddTransient<DashboardViewModel>();
                services.AddTransient<AlertsViewModel>();
                services.AddTransient<TrackerViewModel>();
                services.AddTransient<TrackerHistoryViewModel>();
                services.AddTransient<AIViewModel>();
                services.AddTransient<SettingsViewModel>();
                services.AddTransient<VaultViewModel>();
                services.AddTransient<WebResourcesViewModel>();
                services.AddSingleton<TodoViewModel>();
                services.AddSingleton<NotesViewModel>();
                services.AddSingleton<FlowsViewModel>();
                services.AddTransient<D365Assistant.Core.Services.Tools.DependencySearchService>();
                services.AddSingleton<DependencySearchViewModel>();
                services.AddTransient<D365Assistant.Core.Services.Tools.SlaService>();
                services.AddSingleton<SlaViewModel>();
                services.AddTransient<D365Assistant.Core.Services.Tools.UserAccessService>();
                services.AddSingleton<UserAccessViewModel>();
                services.AddTransient<D365Assistant.Core.Services.Tools.EnvironmentInventoryService>();
                services.AddTransient<D365Assistant.Views.Tools.Sections.InventoryPanelBuilder>();
                services.AddTransient<D365Assistant.Core.Services.Tools.ConsentTopicService>();
                services.AddTransient<D365Assistant.Views.Tools.Sections.ConsentTopicsPanelBuilder>();
                services.AddTransient<D365Assistant.Core.Services.Tools.BulkUpdateService>();
                services.AddTransient<D365Assistant.Views.Tools.Sections.BulkUpdatePanelBuilder>();
                services.AddTransient<D365Assistant.Core.Services.Tools.DiagnosticsService>();
                services.AddTransient<D365Assistant.Views.Tools.Sections.DiagnosticsPanels>();

                services.AddTransient<D365Assistant.Core.Services.Tools.CodeGenService>();
                services.AddSingleton<CodeGenViewModel>();
                services.AddSingleton<AiAssistantViewModel>();

                // Janela principal
                services.AddSingleton<MainWindow>();
            })
            .Build();

        Services = _host.Services;

        var settings = Services.GetRequiredService<AppSettings>();
        if (settings.Monitoring.Enabled && !settings.Dataverse.IsConfigured)
            MessageBox.Show(
                "O monitoramento de chamados está ligado, mas a URL do Dataverse não foi preenchida.\n\n" +
                "Vá em Configurações para preencher ou desligar o monitoramento.",
                "Configuração", MessageBoxButton.OK, MessageBoxImage.Warning);

        // ── 3. Inicializa banco principal ─────────────────────────────────────
        var storage = Services.GetRequiredService<StorageService>();
        storage.Initialize();

        // ── 4. Abre janela ────────────────────────────────────────────────────
        var mainWindow = Services.GetRequiredService<MainWindow>();
        mainWindow.Show();

        await _host.StartAsync();

        // ── 5. Atualização automática (Releases do GitHub) ───────────────────
        _ = AppUpdater.CheckAsync(version => Dispatcher.Invoke(() => MessageBox.Show(mainWindow,
            $"A versão {version} do Grimório já foi baixada.\n\nReiniciar agora para atualizar? Se preferir depois, ela entra quando você fechar o app.",
            "Atualização disponível", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes));
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        // Bloqueia o vault ao fechar
        try { Services.GetRequiredService<VaultService>().Lock(); } catch { }

        if (_host != null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(3));
            _host.Dispose();
        }
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}