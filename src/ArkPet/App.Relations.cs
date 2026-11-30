using System;
using System.Collections.Generic;
using System.Linq;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows;

public partial class App
{
    private static readonly TimeSpan PairCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PairBubbleDuration = TimeSpan.FromSeconds(2);
    private readonly HashSet<(PetEntry First, PetEntry Second)> _encounters = [];
    private readonly Dictionary<(PetEntry First, PetEntry Second), TimeSpan> _pairHistory = [];
    private TimeSpan _nextEncounterSample;

    private void UpdatePetEncounters(TimeSpan now)
    {
        if (now < _nextEncounterSample)
        {
            return;
        }

        _nextEncounterSample = now + TimeSpan.FromMilliseconds(200);
        foreach (var pair in _encounters.ToArray())
        {
            if (PairDistance(pair.First, pair.Second) is null)
            {
                _encounters.Remove(pair);
            }
        }
        foreach (var pair in _pairHistory.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToArray())
        {
            _pairHistory.Remove(pair);
        }

        foreach (PetEntry pet in _pets)
        {
            TryPetInteraction(pet, automatic: true);
        }
    }

    private void TryPetInteraction(PetEntry source, bool automatic = false)
    {
        if (_sessionLocked || !source.Window.CanInteractWithPet ||
            (automatic && (!source.Window.WalkEnabled || !source.Window.IsReadyForRoamingEncounter)))
        {
            return;
        }

        TimeSpan now = _automationClock.Elapsed;
        foreach (var candidate in _pets.Where(pet => pet != source && pet.Window.CanInteractWithPet &&
                         (!automatic || pet.Window.IsReadyForRoamingEncounter))
                     .Select(pet => (Pet: pet, Pair: OrderedPair(source, pet), Distance: PairDistance(source, pet)))
                     .Where(candidate => candidate.Distance.HasValue)
                     .OrderBy(candidate => candidate.Distance.GetValueOrDefault()))
        {
            if (automatic && (!_encounters.Add(candidate.Pair) || _pairHistory.GetValueOrDefault(candidate.Pair) > now))
            {
                continue;
            }

            _encounters.Add(candidate.Pair);
            _pairHistory[candidate.Pair] = now + PairCooldown;
            PlayPetEncounter(source, candidate.Pet);
            break;
        }
    }

    private static (PetEntry First, PetEntry Second) OrderedPair(PetEntry first, PetEntry second) =>
        first.Slot < second.Slot ? (first, second) : (second, first);

    private static double? PairDistance(PetEntry first, PetEntry second)
    {
        if (!first.Window.IsVisible || !second.Window.IsVisible ||
            first.Window.DesktopFeet is not { } feet || second.Window.DesktopFeet is not { } otherFeet ||
            !first.Window.CanMeetAtSameLevel(second.Window))
        {
            return null;
        }

        return PetRelationships.Distance(otherFeet.X - feet.X, otherFeet.Y - feet.Y,
            Math.Min(first.Window.DesktopDpiScale, second.Window.DesktopDpiScale));
    }

    private static void PlayPetEncounter(PetEntry first, PetEntry second)
    {
        if (first.Window.DesktopFeet is not { } feet || second.Window.DesktopFeet is not { } otherFeet)
        {
            return;
        }

        bool sparring = first.Window.BattleEasterEggEnabled && second.Window.BattleEasterEggEnabled;
        first.Window.InteractWithPet(otherFeet.X - feet.X, sparring);
        second.Window.InteractWithPet(feet.X - otherFeet.X, sparring);
        string? firstId = first.Session.Pack?.Id;
        string? secondId = second.Session.Pack?.Id;
        if (PetRelationships.Find(firstId, secondId) is not { } rule)
        {
            return;
        }

        first.Window.ShowActivityBubble(rule.Symbol, PairBubbleDuration);
        second.Window.ShowActivityBubble(rule.Symbol, PairBubbleDuration);
        if (rule.VoiceCharacter is { } speakerId && rule.VoiceLine is { } lineId)
        {
            PetEntry speaker = StringComparer.OrdinalIgnoreCase.Equals(firstId, speakerId) ? first : second;
            _ = speaker.Window.PlayRelationshipVoiceAsync(lineId);
        }
    }

    private void ForgetPetEncounters(PetEntry pet)
    {
        _encounters.RemoveWhere(pair => pair.First == pet || pair.Second == pet);
        foreach (var pair in _pairHistory.Keys.Where(pair => pair.First == pet || pair.Second == pet).ToArray())
        {
            _pairHistory.Remove(pair);
        }
    }
}
