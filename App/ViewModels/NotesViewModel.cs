// =============================================================================
//  NotesViewModel.cs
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


public partial class NotesViewModel : ObservableObject
{
    private readonly StorageService _storage;
    public ObservableCollection<Core.Models.Notes.Note> Notes { get; } = [];

    // Chamados disponíveis para vincular
    private List<IncidentSnapshot> _incidents = [];
    public List<IncidentSnapshot> Incidents => _incidents;

    public NotesViewModel(StorageService storage)
    {
        _storage = storage;
        Load();
    }

    public void Load()
    {
        Notes.Clear();
        foreach (var n in _storage.GetAllNotes())
            Notes.Add(n);
    }

    public void UpdateIncidents(List<IncidentSnapshot> snapshots)
    {
        _incidents = snapshots;
    }

    public Core.Models.Notes.Note CreateNote(string? incidentId = null, string? incidentTitle = null, string? ticketNumber = null)
    {
        var note = new Core.Models.Notes.Note
        {
            Title = incidentId != null ? $"Nota — {ticketNumber}" : "Nova nota",
            Content = "",
            IncidentId = incidentId,
            IncidentTitle = incidentTitle,
            TicketNumber = ticketNumber,
            Color = "#1E2530",
        };
        _storage.SaveNote(note);
        Notes.Insert(0, note);
        return note;
    }

    public void SaveNote(Core.Models.Notes.Note note)
    {
        _storage.SaveNote(note);
        // bubble UpdatedAt change
        var idx = Notes.IndexOf(note);
        if (idx > 0)
        {
            Notes.RemoveAt(idx);
            Notes.Insert(0, note);
        }
    }

    public void DeleteNote(Core.Models.Notes.Note note)
    {
        _storage.DeleteNote(note.Id);
        Notes.Remove(note);
    }
}
