using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using D365Assistant.Core.Models.Vault;
using D365Assistant.Core.Services;
using System.Collections.ObjectModel;
using System.Net.Http;

namespace D365Assistant.ViewModels;

public partial class VaultViewModel : ObservableObject
{
    private readonly VaultService _vault;
    private readonly IExternalAuthService _auth;

    // ── Estado geral ──────────────────────────────────────────────────────────
    [ObservableProperty] private bool _isUnlocked = false;
    [ObservableProperty] private string _lockLabel = "🔒  Bloqueado";
    [ObservableProperty] private string _lockColor = "#C0392B";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _hasClients = false;

    // ── Cliente selecionado ───────────────────────────────────────────────────
    [ObservableProperty] private VaultClient? _selectedClient;
    [ObservableProperty] private string _activeTab = "Credentials";

    // ── Coleções ──────────────────────────────────────────────────────────────
    public ObservableCollection<VaultClient> Clients { get; } = [];
    public ObservableCollection<VaultCredential> Credentials { get; } = [];
    public ObservableCollection<VaultLink> Links { get; } = [];
    public ObservableCollection<VaultConnection> Connections { get; } = [];
    public ObservableCollection<VaultSnippet> Snippets { get; } = [];

    /// <summary>Resultado do último "Usar" (id da conexão, mensagem, sucesso).</summary>
    public event Action<int, string, bool>? ConnectionTested;

    // ── Eventos para a View abrir diálogos ───────────────────────────────────
    public event Action<bool>? RequestUnlockDialog;
    public event Action<VaultClient?>? RequestClientDialog;
    public event Action<VaultCredential?, int>? RequestCredentialDialog;
    public event Action<VaultLink?, int>? RequestLinkDialog;
    public event Action<VaultConnection?, int>? RequestConnectionDialog;
    public event Action<VaultSnippet?, int>? RequestSnippetDialog;
    public event Action<string, Action>? RequestConfirmDialog;

    // ── Presets ───────────────────────────────────────────────────────────────
    public static readonly string[] ClientColors =
        ["#1A6CF5", "#7C3AED", "#0D9488", "#D97706", "#DC2626", "#0891B2", "#65A30D"];

    public static readonly string[] EnvPresets = ["PRD", "HML", "DEV", "UAT", "Suporte", "Outro"];
    public static readonly string[] LabelPresets = ["Usuário de Acesso", "Usuário de Serviço", "Administrador", "API Key", "Banco de Dados", "Outro"];

    public VaultViewModel(VaultService vault, IExternalAuthService auth)
    {
        _vault = vault;
        _auth = auth;
        UpdateLockState();
    }

    // ── Lock / Unlock ─────────────────────────────────────────────────────────

    [RelayCommand]
    public void ToggleLock()
    {
        if (_vault.IsUnlocked)
        {
            _vault.Lock();
            UpdateLockState();
            SelectedClient = null;
            Clients.Clear();
            Credentials.Clear();
            Links.Clear();
            Connections.Clear();
            Snippets.Clear();
            _auth.InvalidateAll(); // tira da memória os tokens obtidos com segredos do Cofre
        }
        else
        {
            RequestUnlockDialog?.Invoke(!_vault.HasMaster);
        }
    }

    public void PerformUnlock(string password, bool isSetup)
    {
        try
        {
            if (isSetup)
                _vault.SetupMaster(password);
            else
                _vault.Unlock(password);

            UpdateLockState();
            RefreshClients();
            StatusText = "";
        }
        catch (WrongPasswordException)
        {
            StatusText = "⚠ Senha incorreta.";
        }
        catch (Exception ex)
        {
            StatusText = $"⚠ Erro: {ex.Message}";
        }
    }

    // ── Clientes ──────────────────────────────────────────────────────────────

    [RelayCommand]
    public void AddClient() => RequestClientDialog?.Invoke(null);

    [RelayCommand]
    public void EditClient() => RequestClientDialog?.Invoke(SelectedClient);

    [RelayCommand]
    public void DeleteClient()
    {
        if (SelectedClient is null) return;
        var name = SelectedClient.Name;
        var id = SelectedClient.Id;

        RequestConfirmDialog?.Invoke(
            $"Excluir '{name}' e TODAS as suas credenciais e links?\n\nEssa ação não pode ser desfeita.",
            () =>
            {
                _vault.DeleteClient(id);
                SelectedClient = null;
                Credentials.Clear();
                Links.Clear();
                Connections.Clear();
                Snippets.Clear();
                RefreshClients();
            });
    }

    public void ConfirmClientDialog(string name, string crmUrl, string notes, string color, int? existingId)
    {
        if (existingId.HasValue)
            _vault.UpdateClient(existingId.Value, name, crmUrl, notes, color);
        else
            _vault.AddClient(name, crmUrl, notes, color);

        RefreshClients();

        if (existingId.HasValue)
        {
            var updated = _vault.GetClient(existingId.Value);
            if (updated is not null) SelectClient(updated);
        }
    }

    public void SelectClient(VaultClient client)
    {
        SelectedClient = client;
        RefreshCredentials();
        RefreshLinks();
        RefreshConnections();
        RefreshSnippets();
        ActiveTab = "Credentials";
    }

    // ── Credenciais ───────────────────────────────────────────────────────────

    [RelayCommand]
    public void AddCredential()
    {
        if (SelectedClient is null) return;
        RequestCredentialDialog?.Invoke(null, SelectedClient.Id);
    }

    [RelayCommand]
    public void EditCredential(VaultCredential? cred)
    {
        if (cred is null || SelectedClient is null) return;
        RequestCredentialDialog?.Invoke(cred, SelectedClient.Id);
    }

    [RelayCommand]
    public void DeleteCredential(VaultCredential? cred)
    {
        if (cred is null) return;
        RequestConfirmDialog?.Invoke("Excluir esta credencial?", () =>
        {
            _vault.DeleteCredential(cred.Id);
            RefreshCredentials();
        });
    }

    public void ConfirmCredentialDialog(string label, string username, string password,
                                        string extra, string notes, int clientId, int? existingId)
    {
        if (existingId.HasValue)
            _vault.UpdateCredential(existingId.Value, label, username, password, extra, notes);
        else
            _vault.AddCredential(clientId, label, username, password, extra, notes);

        RefreshCredentials();
    }

    // ── Links ─────────────────────────────────────────────────────────────────

    [RelayCommand]
    public void AddLink()
    {
        if (SelectedClient is null) return;
        RequestLinkDialog?.Invoke(null, SelectedClient.Id);
    }

    [RelayCommand]
    public void EditLink(VaultLink? link)
    {
        if (link is null || SelectedClient is null) return;
        RequestLinkDialog?.Invoke(link, SelectedClient.Id);
    }

    [RelayCommand]
    public void DeleteLink(VaultLink? link)
    {
        if (link is null) return;
        RequestConfirmDialog?.Invoke("Excluir este link?", () =>
        {
            _vault.DeleteLink(link.Id);
            RefreshLinks();
        });
    }

    public void ConfirmLinkDialog(string envName, string url, string username,
                                  string password, string notes, int clientId, int? existingId)
    {
        if (existingId.HasValue)
            _vault.UpdateLink(existingId.Value, envName, url, username, password, notes);
        else
            _vault.AddLink(clientId, envName, url, username, password, notes);

        RefreshLinks();
    }

    // ── Snippets e notas ──────────────────────────────────────────────────────

    public void AddSnippet()
    {
        if (SelectedClient is not null) RequestSnippetDialog?.Invoke(null, SelectedClient.Id);
    }

    public void EditSnippet(VaultSnippet s)
    {
        if (SelectedClient is not null) RequestSnippetDialog?.Invoke(s, SelectedClient.Id);
    }

    public void DeleteSnippet(VaultSnippet s) =>
        RequestConfirmDialog?.Invoke($"Excluir o snippet '{s.Title}'?", () => { _vault.DeleteSnippet(s.Id); RefreshSnippets(); });

    public void ConfirmSnippetDialog(VaultSnippet s)
    {
        _vault.SaveSnippet(s);
        RefreshSnippets();
    }

    public void RefreshSnippets()
    {
        Snippets.Clear();
        if (SelectedClient is null || !_vault.IsUnlocked) return;
        foreach (var s in _vault.GetSnippets(SelectedClient.Id))
            Snippets.Add(s);
    }

    // ── Conexões ──────────────────────────────────────────────────────────────

    [RelayCommand]
    public void AddConnection()
    {
        if (SelectedClient is null) return;
        RequestConnectionDialog?.Invoke(null, SelectedClient.Id);
    }

    [RelayCommand]
    public void EditConnection(VaultConnection? c)
    {
        if (c is null || SelectedClient is null) return;
        RequestConnectionDialog?.Invoke(c, SelectedClient.Id);
    }

    [RelayCommand]
    public void DeleteConnection(VaultConnection? c)
    {
        if (c is null) return;
        RequestConfirmDialog?.Invoke($"Excluir a conexão '{c.Name}'?", () =>
        {
            _vault.DeleteConnection(c.Id);
            _auth.InvalidateCache(c.Url);
            RefreshConnections();
        });
    }

    public void ConfirmConnectionDialog(VaultConnection c)
    {
        _vault.SaveConnection(c);
        _auth.InvalidateCache(c.Url);
        RefreshConnections();
    }

    /// <summary>
    /// Torna a conexão a usada pelas ferramentas para a URL dela e testa com um WhoAmI.
    /// </summary>
    [RelayCommand]
    public async Task UseConnection(VaultConnection? c)
    {
        if (c is null) return;
        _vault.MarkConnectionUsed(c.Id);
        await CheckConnectionAsync(c, "As ferramentas usam esta conexão para este ambiente.");
    }

    /// <summary>Só valida a conexão (login + WhoAmI), sem torná-la a preferida.</summary>
    [RelayCommand]
    public Task TestConnection(VaultConnection? c)
        => c is null ? Task.CompletedTask : CheckConnectionAsync(c, "Conexão OK.");

    private async Task CheckConnectionAsync(VaultConnection c, string okMsg)
    {
        try
        {
            _auth.InvalidateCache(c.Url); // descarta o token em memória para validar de novo
            var url = c.Url.Trim().TrimEnd('/');
            var headers = await _auth.GetHeadersAsync(c);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{url}/api/data/v9.2/WhoAmI");
            foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
            using var resp = await http.SendAsync(req);
            var userId = resp.IsSuccessStatusCode
                ? System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement.GetProperty("UserId").GetString()
                : null;
            ConnectionTested?.Invoke(c.Id, resp.IsSuccessStatusCode
                ? $"{okMsg} Usuário (systemuserid): {userId}"
                : $"O ambiente respondeu {(int)resp.StatusCode} {resp.ReasonPhrase}.", resp.IsSuccessStatusCode);
        }
        catch (Exception ex)
        {
            ConnectionTested?.Invoke(c.Id, ex.Message, false);
        }
        RefreshConnections();
    }

    // ── Refresh ───────────────────────────────────────────────────────────────

    public void RefreshClients()
    {
        Clients.Clear();
        if (!_vault.IsUnlocked) return;

        var q = SearchText.Trim().ToLower();
        var all = _vault.ListClients();
        var filtered = string.IsNullOrEmpty(q)
            ? all
            : all.Where(c => c.Name.ToLower().Contains(q)).ToList();

        foreach (var c in filtered) Clients.Add(c);
        HasClients = Clients.Count > 0;
    }

    public void RefreshCredentials()
    {
        Credentials.Clear();
        if (SelectedClient is null || !_vault.IsUnlocked) return;
        foreach (var c in _vault.GetCredentials(SelectedClient.Id))
            Credentials.Add(c);
    }

    public void RefreshLinks()
    {
        Links.Clear();
        if (SelectedClient is null || !_vault.IsUnlocked) return;
        foreach (var l in _vault.GetLinks(SelectedClient.Id))
            Links.Add(l);
    }

    public void RefreshConnections()
    {
        Connections.Clear();
        if (SelectedClient is null || !_vault.IsUnlocked) return;
        foreach (var c in _vault.GetConnections(SelectedClient.Id))
            Connections.Add(c);
    }

    partial void OnSearchTextChanged(string _) => RefreshClients();

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void UpdateLockState()
    {
        IsUnlocked = _vault.IsUnlocked;
        LockLabel = _vault.IsUnlocked ? "🔓  Desbloqueado" : "🔒  Bloqueado";
        LockColor = _vault.IsUnlocked ? "#1A8A3E" : "#C0392B";
    }
}