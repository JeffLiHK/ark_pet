using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;
using ArkPet.Windows.Prts;

namespace ArkPet.Windows;

public partial class App
{
    private readonly ConnectionMemoryStore _prtsMemoryStore = new(Path.Combine(ProjectStorage.DataDirectory, "prts-memory.json"));
    private PrtsTerminalWindow? _prtsWindow;
    private PrtsTerminalEngine? _prtsEngine;
    private DispatcherTimer? _prtsIntrusionTimer;
    private long _prtsMemoryRevision;
    private long _prtsSavedRevision;

    private (PrtsScript Script, ConnectionMemory Memory) LoadPrtsState() =>
        (PrtsScriptLoader.LoadEmbedded(), _prtsMemoryStore.Load());

    private void StartPrts((PrtsScript Script, ConnectionMemory Memory) state)
    {
        _prtsEngine = new PrtsTerminalEngine(
            state.Script,
            state.Memory,
            QueuePrtsMemorySave,
            () => DateTimeOffset.Now);
    }

    internal void OpenPrtsTerminal()
    {
        if (_prtsEngine is not { } engine)
        {
            return;
        }

        PrtsDialogueSession session = engine.OpenManualSession();
        ShowPrtsSession(session);
    }

    private void StartPrtsIntrusionTimer()
    {
        _prtsIntrusionTimer?.Stop();
        _prtsIntrusionTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMinutes(5)
        };
        _prtsIntrusionTimer.Tick += (_, _) => EvaluatePrtsProactiveIntrusion();
        _prtsIntrusionTimer.Start();
    }

    private void EvaluatePrtsProactiveIntrusion()
    {
        if (_exiting || _sessionLocked || !_desktopReady || _prtsWindow is { IsVisible: true } || _prtsEngine is not { } engine)
        {
            return;
        }

        PrtsDialogueSession? session = engine.EvaluateProactiveIntrusion(
            new PrtsAppStateSnapshot(GetActivePrtsCharacterIds(), _settings.PrtsProactiveIntrusion));
        if (session is not null)
        {
            ShowPrtsSession(session);
        }
    }

    internal string AppendPrtsNoticeOverride(string message) =>
        EvaluatePrtsNoticeOverride() is { } overrideNote
            ? $"{message}\n\n{overrideNote}"
            : message;

    private string? EvaluatePrtsNoticeOverride()
    {
        if (_exiting || _sessionLocked || _prtsEngine is not { } engine)
        {
            return null;
        }

        return engine.EvaluateNoticeOverride(
            new PrtsAppStateSnapshot(GetActivePrtsCharacterIds(), _settings.PrtsProactiveIntrusion));
    }

    private string[] GetActivePrtsCharacterIds() =>
        _pets
            .Select(pet => pet.Session.Pack?.Id)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private void ShowPrtsSession(PrtsDialogueSession session)
    {
        if (_prtsWindow is null)
        {
            _prtsWindow = new PrtsTerminalWindow();
            _prtsWindow.ChoiceSelected += OnPrtsChoiceSelected;
            _prtsWindow.Closed += (_, _) => _prtsWindow = null;
        }

        _prtsWindow.ShowSession(session);
    }

    private void OnPrtsChoiceSelected(string nodeId, string choiceId)
    {
        if (_prtsEngine is null || _prtsWindow is null)
        {
            return;
        }

        PrtsDialogueSession? next = _prtsEngine.SelectChoice(nodeId, choiceId);
        if (next is not null)
        {
            _prtsWindow.ShowSession(next);
        }
        else
        {
            _prtsWindow.ShowBranchCompleted();
        }
    }

    private async void QueuePrtsMemorySave(ConnectionMemory memory)
    {
        if (_exiting)
        {
            return;
        }

        long revision = ++_prtsMemoryRevision;
        bool saved = await Task.Run(() =>
        {
            if (revision != Volatile.Read(ref _prtsMemoryRevision))
            {
                return false;
            }

            return _prtsMemoryStore.TrySave(memory);
        });
        if (saved && revision > _prtsSavedRevision)
        {
            _prtsSavedRevision = revision;
        }
    }

    private void SavePrtsMemoryNow()
    {
        if (_prtsEngine is { } engine && _prtsSavedRevision < _prtsMemoryRevision)
        {
            if (_prtsMemoryStore.TrySave(engine.Memory))
            {
                _prtsSavedRevision = _prtsMemoryRevision;
            }
        }
    }

    private void StopPrts()
    {
        _prtsIntrusionTimer?.Stop();
        _prtsWindow?.Close();
        SavePrtsMemoryNow();
    }
}
