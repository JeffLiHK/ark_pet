using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Media;
using Microsoft.Win32;
using static ArkPet.Windows.App;

namespace ArkPet.Windows.Desktop;

internal partial class MainInterfaceWindow
{
    private readonly ObservableCollection<PhotoPet> _photoPets = [];
    private readonly Dictionary<PhotoFormat, Task<string?>> _photoChecks = [];
    private CancellationTokenSource? _photoExportCancellation;
    private bool _photoReady;

    private PhotoFormat SelectedPhotoFormat => PhotoFormatPicker.SelectedIndex switch
    {
        1 => PhotoFormat.Gif,
        2 => PhotoFormat.WebM,
        3 => PhotoFormat.Mp4,
        _ => PhotoFormat.Png
    };

    private void RefreshPhotoPage()
    {
        var pets = _app.Pets.Where(pet => pet.Session.Outfit is not null).ToArray();
        foreach (PhotoPet removed in _photoPets.Where(item => !pets.Contains(item.Pet)).ToArray())
        {
            removed.PropertyChanged -= PhotoPetChanged;
            _photoPets.Remove(removed);
        }
        for (int index = 0; index < pets.Length; index++)
        {
            PetEntry pet = pets[index];
            if (index >= _photoPets.Count || _photoPets[index].Pet != pet)
            {
                var item = new PhotoPet(pet, index);
                item.PropertyChanged += PhotoPetChanged;
                _photoPets.Insert(index, item);
            }
            _photoPets[index].RefreshOutfit();
        }
        RefreshPhotoPreview();
        if (!_photoReady)
        {
            _photoReady = true;
            PhotoFormatChanged(PhotoFormatPicker, null);
        }
    }

    private void PhotoPetChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_photoExportCancellation is null)
        {
            PhotoStatus.Text = string.Empty;
        }
        RefreshPhotoPreview();
    }

    private void RefreshPhotoPreview()
    {
        Color? background = SelectedPhotoFormat == PhotoFormat.Mp4 && TryGetPhotoBackground(out Color color)
            ? color
            : null;
        PhotoPreview.Source = new DrawingImage(CapturePhoto().Draw(background: background));
        if (_photoExportCancellation is null)
        {
            if (_photoPets.Count == 0)
            {
                PhotoStatus.Text = "選擇已建置的造型後，即可安排合照。";
            }
            else if (!_photoPets.Any(pet => pet.Included && pet.SelectedPose is not null))
            {
                PhotoStatus.Text = "請至少勾選一隻小人。";
            }
        }
        UpdatePhotoExportState();
    }

    private PhotoComposition CapturePhoto()
    {
        var layers = new List<PhotoLayer>(_photoPets.Count);
        foreach (PhotoPet pet in _photoPets)
        {
            if (pet.Included && pet.SelectedPose is { } pose && pet.Outfit is { } outfit)
            {
                bool sticker = PhotoTrustStickers.IsChecked == true && pet.Pet.Session.Pack is { } pack &&
                    _app.GetCompanionship(pack.Id).HasBadge;
                layers.Add(PhotoLayer.Create(pet.Frame!, pose.Clip, outfit.RestingBounds, outfit.Anchor,
                    pet.X, pet.Y, pet.Flipped, ReferenceEquals(pose.Clip, outfit.Touch), sticker));
            }
        }
        return new PhotoComposition(layers.ToArray());
    }

    private async void PhotoFormatChanged(object sender, SelectionChangedEventArgs? e)
    {
        if (!_photoReady)
        {
            return;
        }

        PhotoFormat format = SelectedPhotoFormat;
        PhotoDurationOptions.Visibility = format == PhotoFormat.Png ? Visibility.Collapsed : Visibility.Visible;
        PhotoBackgroundOptions.Visibility = format == PhotoFormat.Mp4 ? Visibility.Visible : Visibility.Collapsed;
        if (format != PhotoFormat.Png && !_photoChecks.ContainsKey(format))
        {
            _photoChecks[format] = PhotoExport.CheckAvailabilityAsync(format);
        }
        RefreshPhotoPreview();
        if (_photoChecks.TryGetValue(format, out Task<string?>? check))
        {
            await check;
            if (!_closed && SelectedPhotoFormat == format)
            {
                UpdatePhotoExportState();
            }
        }
    }

    private void PhotoBackgroundChanged(object sender, TextChangedEventArgs e)
    {
        if (_photoReady)
        {
            RefreshPhotoPreview();
        }
    }

    private bool TryGetPhotoBackground(out Color color)
    {
        string text = PhotoBackground.Text.Trim();
        if (text.Length == 7 && text[0] == '#' &&
            int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
        {
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        color = Colors.White;
        return false;
    }

    private void UpdatePhotoExportState()
    {
        PhotoFormat format = SelectedPhotoFormat;
        string? reason = null;
        if (format != PhotoFormat.Png)
        {
            reason = _photoChecks.TryGetValue(format, out Task<string?>? check) && check.IsCompletedSuccessfully
                ? check.Result
                : $"正在檢查 {format} 編碼器…";
            if (reason is null && format == PhotoFormat.Mp4 && !TryGetPhotoBackground(out _))
            {
                reason = "請輸入 #RRGGBB 格式的純色背景。";
            }
        }
        PhotoFormatStatus.Text = reason ?? string.Empty;
        PhotoFormatStatus.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;
        ExportPhoto.IsEnabled = reason is null && _photoExportCancellation is null &&
            _photoPets.Any(pet => pet.Included && pet.SelectedPose is not null);
        CancelPhotoExport.Visibility = _photoExportCancellation is null ? Visibility.Collapsed : Visibility.Visible;
        PhotoExportProgress.Visibility = CancelPhotoExport.Visibility;
    }

    private async void ExportPhotoClick(object sender, RoutedEventArgs e)
    {
        if (!ExportPhoto.IsEnabled)
        {
            return;
        }

        PhotoFormat format = SelectedPhotoFormat;
        string extension = PhotoExport.Extension(format);
        PhotoComposition composition = CapturePhoto();
        int seconds = 3 + PhotoDuration.SelectedIndex;
        TryGetPhotoBackground(out Color background);
        var dialog = new SaveFileDialog
        {
            Title = "儲存桌面合照",
            Filter = $"{format} (*.{extension})|*.{extension}",
            DefaultExt = $".{extension}",
            AddExtension = true,
            FileName = $"ArkPet-{DateTime.Today:yyyy-MM-dd}.{extension}"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        void CancelOnClose(object? sender, EventArgs e) => cancellation.Cancel();
        _photoExportCancellation = cancellation;
        Closed += CancelOnClose;
        PhotoExportProgress.Value = 0;
        CancelPhotoExport.IsEnabled = true;
        UpdatePhotoExportState();
        PhotoStatus.Text = "正在儲存合照…";
        var progress = new Progress<int>(percent => PhotoExportProgress.Value = percent);
        try
        {
            await PhotoExport.ExportAsync(dialog.FileName, composition, format, seconds, background, progress,
                cancellation.Token);
            PhotoStatus.Text = $"已儲存 {Path.GetFileName(dialog.FileName)}。";
        }
        catch (OperationCanceledException)
        {
            PhotoStatus.Text = "已取消合照匯出。";
        }
        catch (Exception error) when (PhotoExport.IsExportError(error))
        {
            Trace.TraceWarning("ArkPet photo export: {0}", error);
            PhotoStatus.Text = $"無法儲存 {format} 合照。請確認儲存位置可寫入且有足夠空間後重試。";
        }
        finally
        {
            Closed -= CancelOnClose;
            _photoExportCancellation = null;
            if (!_closed)
            {
                UpdatePhotoExportState();
            }
        }
    }

    private void CancelPhotoExportClick(object sender, RoutedEventArgs e)
    {
        _photoExportCancellation?.Cancel();
        CancelPhotoExport.IsEnabled = false;
        PhotoStatus.Text = "正在取消合照匯出…";
    }

    private sealed class PhotoPet(PetEntry pet, int index) : INotifyPropertyChanged
    {
        private LoadedOutfit? _outfit;
        private bool _included = index < 2;
        private bool _flipped = index % 2 == 1;
        private double _x = index % 2 == 0 ? 35 : 65;
        private double _y = 67;
        private Pose? _selectedPose;

        internal PetEntry Pet { get; } = pet;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Title => $"小人 {Pet.Slot + 1} · {Pet.Session.Pack?.DisplayName} · {_outfit?.Definition.DisplayName}";
        public Pose[] Poses { get; private set; } = [];
        public bool Included { get => _included; set => Set(ref _included, value); }
        public bool Flipped { get => _flipped; set => Set(ref _flipped, value); }
        public double X { get => _x; set => Set(ref _x, value); }
        public double Y { get => _y; set => Set(ref _y, value); }
        internal LoadedOutfit? Outfit => _outfit;
        internal BitmapSource? Frame { get; private set; }
        public Pose? SelectedPose
        {
            get => _selectedPose;
            set
            {
                if (_selectedPose == value)
                {
                    return;
                }
                // Materialize one pose frame without the decoder owned by the loading thread.
                Frame = value is { } pose ? CopyFrame(pose.Clip.Frames[0]) : null;
                Set(ref _selectedPose, value);
            }
        }

        private static BitmapSource CopyFrame(BitmapSource source)
        {
            int stride = (source.PixelWidth * source.Format.BitsPerPixel + 7) / 8;
            byte[] pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);
            BitmapSource copy = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96,
                source.Format, source.Palette, pixels, stride);
            copy.Freeze();
            return copy;
        }

        internal void RefreshOutfit()
        {
            if (_outfit == Pet.Session.Outfit)
            {
                return;
            }
            string? previousPose = SelectedPose?.Name;
            _outfit = Pet.Session.Outfit;
            Poses = GetPoses(_outfit);
            Changed(nameof(Title));
            Changed(nameof(Poses));
            SelectedPose = Poses.FirstOrDefault(pose => pose.Name == previousPose) ?? Poses.FirstOrDefault();
        }

        private void Set<T>(ref T current, T value, [CallerMemberName] string? property = null)
        {
            if (!System.Collections.Generic.EqualityComparer<T>.Default.Equals(current, value))
            {
                current = value;
                Changed(property);
            }
        }

        private void Changed(string? property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
