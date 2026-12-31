using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Windows.Media;

namespace ArkPet.Windows;

internal sealed class PetSession : IDisposable
{
    private readonly SemaphoreSlim _decodeGate = new(1);
    private readonly HashSet<(CharacterPack Pack, string OutfitId)> _failedOutfits = [];
    private CancellationTokenSource? _request;
    private IDisposable? _outfitLease;

    internal CharacterPack? Pack { get; private set; }
    internal LoadedOutfit? Outfit { get; private set; }
    internal (CharacterPack Pack, OutfitDefinition Outfit)? PendingSelection { get; private set; }
    internal event EventHandler? Changed;

    // Decoded frames are frozen. Each copy keeps its own selections and pending load.
    internal PetSession Fork()
    {
        var session = new PetSession();
        if (Pack is { } pack && Outfit is { } outfit)
        {
            session.SetDecodedOutfit(pack, outfit);
        }

        return session;
    }

    internal void RestoreDecodedOutfit(CharacterPack pack, LoadedOutfit outfit)
    {
        CancelSelection();
        SetDecodedOutfit(pack, outfit);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal bool HasLoadError(CharacterPack pack, OutfitDefinition outfit) => _failedOutfits.Contains((pack, outfit.Id));

    internal async Task SelectAsync(CharacterPack pack, OutfitDefinition outfit, bool hardwareAcceleration,
        CancellationToken token = default, bool buildMissing = true)
    {
        if (PendingSelection == (pack, outfit))
        {
            return;
        }

        _request?.Cancel();
        bool alreadySelected = Pack == pack && Outfit?.Definition == outfit;
        if (alreadySelected && pack.Models is null)
        {
            _request = null;
            PendingSelection = null;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        using var request = token.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(token)
            : new CancellationTokenSource();
        using IDisposable? pendingLease = AcquireOutfitLease(pack, outfit);
        _request = request;
        PendingSelection = (pack, outfit);
        _failedOutfits.Remove((pack, outfit.Id));
        Changed?.Invoke(this, EventArgs.Empty);

        try
        {
            if (alreadySelected && await pack.IsOutfitReadyAsync(outfit))
            {
                return;
            }
            await _decodeGate.WaitAsync(request.Token);
            try
            {
                LoadedOutfit loaded = await Task.Run(
                    () => pack.LoadOutfitAsync(outfit, hardwareAcceleration, request.Token, buildMissing), request.Token);
                if (_request == request && !request.IsCancellationRequested)
                {
                    SetDecodedOutfit(pack, loaded);
                }
            }
            finally
            {
                _decodeGate.Release();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is OutOfMemoryException || CharacterPack.IsAssetError(error))
        {
            if (_request == request)
            {
                _failedOutfits.Add((pack, outfit.Id));
            }
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                PendingSelection = null;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Dispose()
    {
        CancelSelection();
        _outfitLease?.Dispose();
        _outfitLease = null;
    }

    private void SetDecodedOutfit(CharacterPack pack, LoadedOutfit outfit)
    {
        IDisposable? lease = AcquireOutfitLease(pack, outfit.Definition);
        _outfitLease?.Dispose();
        _outfitLease = lease;
        Pack = pack;
        Outfit = outfit;
    }

    private static IDisposable? AcquireOutfitLease(CharacterPack pack, OutfitDefinition outfit) =>
        pack.Models is { } models ? ResourceUsageLeases.TryUse(models.CachePath(outfit)) : null;

    private void CancelSelection()
    {
        _request?.Cancel();
        _request = null;
        PendingSelection = null;
    }
}
