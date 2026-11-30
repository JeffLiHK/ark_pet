using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace ArkPet.Windows;

public partial class App
{
    private readonly CompanionshipStore _companionshipStore = new(Path.Combine(ProjectStorage.DataDirectory, "companionship.json"));
    private Companionship? _companionship;
    private DispatcherTimer? _companionshipTimer;
    private long _companionshipRevision;

    internal bool CompanionshipEnabled => _companionship?.Enabled == true;
    internal bool ShowCompanionshipBadges => _companionship?.ShowBadges == true;
    internal bool PreferTrustVoice => _companionship?.PreferTrustVoice == true;
    internal bool CompanionshipSaveFailed { get; private set; }

    private void StartCompanionship(CompanionshipData data)
    {
        _companionship = new(data);
        _companionshipTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMinutes(1)
        };
        _companionshipTimer.Tick += (_, _) => QueueCompanionshipSave();
        if (data.Enabled)
        {
            _companionshipTimer.Start();
        }
    }

    private void ObserveCompanionship()
    {
        if (_companionship is { Enabled: true } ledger)
        {
            ledger.Observe(CompanionshipTime(), VisibleCompanions());
        }
    }

    private IEnumerable<string> VisibleCompanions() => _sessionLocked
        ? []
        : _pets.Where(pet => pet.Window.IsVisible && pet.Window.HasOutfit)
            .Select(pet => pet.Session.Pack?.Id).OfType<string>();

    private void RecordPetTouch(PetEntry pet)
    {
        if (pet.Session.Pack is { } pack && !_sessionLocked && CompanionshipEnabled)
        {
            _companionship?.Touch(pack.Id);
            _mainInterface?.RefreshCompanionship();
        }
    }

    internal CompanionRecord GetCompanionship(string id)
    {
        ObserveCompanionship();
        return _companionship?.GetRecord(id) ?? new(0, 0);
    }

    internal void SetCompanionshipPreferences(bool enabled, bool showBadges, bool preferTrustVoice)
    {
        if (_companionship is not { } ledger)
        {
            return;
        }

        long now = CompanionshipTime();
        ledger.Observe(now, VisibleCompanions());
        ledger.Enabled = enabled;
        ledger.ShowBadges = showBadges;
        ledger.PreferTrustVoice = preferTrustVoice;
        ledger.Observe(now, VisibleCompanions());
        if (enabled)
        {
            _companionshipTimer?.Start();
        }
        else
        {
            _companionshipTimer?.Stop();
        }
        QueueCompanionshipSave();
    }

    internal void ClearCompanionship()
    {
        ObserveCompanionship();
        _companionship?.Clear();
        QueueCompanionshipSave();
    }

    private async void QueueCompanionshipSave()
    {
        if (_exiting || _companionship is not { } ledger)
        {
            return;
        }
        ObserveCompanionship();
        _mainInterface?.RefreshCompanionship();
        CompanionshipData data = ledger.Snapshot();
        long revision = ++_companionshipRevision;
        bool saved = await Task.Run(() => _companionshipStore.Save(data, revision));
        if (!_exiting && revision == _companionshipRevision)
        {
            CompanionshipSaveFailed = !saved;
            _mainInterface?.RefreshCompanionship();
        }
    }

    private void StopCompanionship()
    {
        _companionshipTimer?.Stop();
        SaveCompanionshipNow();
    }

    private void SaveCompanionshipNow()
    {
        if (_companionship is { } ledger && (ledger.Enabled || _companionshipRevision > 0))
        {
            ObserveCompanionship();
            _companionshipStore.Save(ledger.Snapshot(), ++_companionshipRevision);
        }
    }

    private long CompanionshipTime() => QueryUnbiasedInterruptTime(out ulong ticks)
        ? (long)ticks : _automationClock.Elapsed.Ticks;

    // Windows reports this monotonic time in 100 ns units, excluding sleep and hibernation.
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);
}
