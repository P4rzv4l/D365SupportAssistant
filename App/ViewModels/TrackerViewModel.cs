// =============================================================================
//  TrackerViewModel.cs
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


public partial class TrackerViewModel : ObservableObject
{
    private readonly StorageService _storage;
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    private int _activeEntryId = -1;
    private int _elapsedSeconds = 0;
    private bool _isPaused;

    [ObservableProperty] private string _timerDisplay = "00:00:00";
    [ObservableProperty] private string _activeTicket = "";
    [ObservableProperty] private string _activeTitle = "";
    [ObservableProperty] private string _activeDescription = "";
    [ObservableProperty] private string _timerColor = "#484F58";
    [ObservableProperty] private string _statusPill = "PARADO";
    [ObservableProperty] private string _statusPillColor = "#F85149";
    [ObservableProperty] private string _dayTotal = "0h 00m";
    [ObservableProperty] private bool _isRunning = false;
    [ObservableProperty] private string _ticketInput = "";
    [ObservableProperty] private string _descriptionInput = "";

    public ObservableCollection<TimeEntry> TodayEntries { get; } = [];
    public ObservableCollection<string> RecentTickets { get; } = [];

    public TrackerViewModel(StorageService storage)
    {
        _storage = storage;

        _timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += OnTick;

        // Restaura sessão ativa
        var active = _storage.GetActiveEntry();
        if (active != null)
        {
            _activeEntryId = active.Id;
            _elapsedSeconds = active.Seconds;
            ActiveTicket = active.TicketId;
            ActiveTitle = active.Title;
            ActiveDescription = active.Description;
            DescriptionInput = active.Description;
            StartUiTimer();
        }

        RefreshDayList();
    }

    // ── Comandos ──────────────────────────────────────────────────────────────

    [RelayCommand]
    public void Start()
    {
        var ticket = TicketInput.Trim();
        if (string.IsNullOrEmpty(ticket)) return;

        StopCurrent();
        _elapsedSeconds = 0;
        var desc = DescriptionInput.Trim();
        _activeEntryId = _storage.StartTimer(ticket, "", desc);
        ActiveTicket = ticket;
        ActiveTitle = "";
        ActiveDescription = desc;
        StartUiTimer();
    }

    [RelayCommand]
    public void Pause()
    {
        if (!IsRunning && !_isPaused) return;

        if (IsRunning)
        {
            _timer.Stop();
            _isPaused = true;
            IsRunning = false;
            StatusPill = "PAUSADO";
            StatusPillColor = "#D29922";
            TimerColor = "#D29922";
        }
        else
        {
            _timer.Start();
            _isPaused = false;
            IsRunning = true;
            StatusPill = "ATIVO";
            StatusPillColor = "#3FB950";
            TimerColor = "#3FB950";
        }
    }

    [RelayCommand]
    public void Stop()
    {
        StopCurrent();
        _elapsedSeconds = 0;
        ActiveTicket = "";
        ActiveTitle = "";
        ActiveDescription = "";
        DescriptionInput = "";
        TimerDisplay = "00:00:00";
        StatusPill = "PARADO";
        StatusPillColor = "#F85149";
        TimerColor = "#484F58";
        RefreshDayList();
    }

    [RelayCommand]
    public void Switch()
    {
        var ticket = TicketInput.Trim();
        if (string.IsNullOrEmpty(ticket)) { Start(); return; }
        StopCurrent();
        _elapsedSeconds = 0;
        var desc = DescriptionInput.Trim();
        _activeEntryId = _storage.StartTimer(ticket, "", desc);
        ActiveTicket = ticket;
        ActiveDescription = desc;
        StartUiTimer();
        RefreshDayList();
    }

    public void UseRecentTicket(string ticket)
    {
        TicketInput = ticket;
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    private void StartUiTimer()
    {
        IsRunning = true;
        _isPaused = false;
        StatusPill = "ATIVO";
        StatusPillColor = "#3FB950";
        TimerColor = "#3FB950";
        _timer.Start();
        UpdateDisplay();
    }

    private void StopCurrent()
    {
        _timer.Stop();
        IsRunning = false;
        _isPaused = false;
        if (_activeEntryId > 0)
        {
            _storage.StopTimer(_activeEntryId, _elapsedSeconds);
            _activeEntryId = -1;
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _elapsedSeconds++;
        if (_activeEntryId > 0)
            _storage.UpdateTimer(_activeEntryId, _elapsedSeconds);
        UpdateDisplay();
    }

    private void UpdateDisplay()
    {
        var t = TimeSpan.FromSeconds(_elapsedSeconds);
        TimerDisplay = $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}";
    }

    public void RefreshDayList()
    {
        TodayEntries.Clear();
        var entries = _storage.GetTodayEntries();
        int totalSec = 0;
        foreach (var e in entries)
        {
            TodayEntries.Add(e);
            totalSec += e.Seconds;

            if (!RecentTickets.Contains(e.TicketId))
                RecentTickets.Insert(0, e.TicketId);
        }
        while (RecentTickets.Count > 8) RecentTickets.RemoveAt(RecentTickets.Count - 1);

        var t = TimeSpan.FromSeconds(totalSec);
        DayTotal = t.Hours > 0 ? $"{t.Hours}h {t.Minutes:D2}m" : $"{t.Minutes}m {t.Seconds:D2}s";
    }
}

