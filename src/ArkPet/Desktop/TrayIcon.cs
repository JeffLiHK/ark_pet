using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Desktop;

internal sealed record TrayPet(string Name, PetWindow Window, Action? OpenWardrobe, Action? Remove);

internal sealed class TrayIcon : IDisposable
{
    private readonly Icon _fallbackImage;
    private readonly ContextMenuStrip _menu = new();
    private readonly NotifyIcon _icon;
    private Icon? _characterImage;

    public TrayIcon(PetWindow pet, Action exit, Action openSettings, Action openMain, Action? openWardrobe,
        Action addPet, Func<IEnumerable<TrayPet>> getPets, BitmapSource? appIcon, Action<TreatKind> dropTreat,
        Action<TreatKind> chase, Action stopChase, Func<bool> isChasing, Action openFurniture, Action openPrts)
    {
        RefreshTheme();

        if (appIcon is null)
        {
            var iconUri = new Uri("/ArkPet;component/Media/ArkPet.ico", UriKind.Relative);
            using var imageStream = System.Windows.Application.GetResourceStream(iconUri)!.Stream;
            _fallbackImage = new Icon(imageStream, SystemInformation.SmallIconSize);
        }
        else
        {
            _fallbackImage = CharacterIcon.ToTrayIcon(appIcon);
        }

        var showAllItem = new ToolStripMenuItem("顯示全部小人");
        showAllItem.Click += (_, _) => SetAllVisibility(getPets(), visible: true);
        var hideAllItem = new ToolStripMenuItem("隱藏全部小人");
        hideAllItem.Click += (_, _) => SetAllVisibility(getPets(), visible: false);

        var resetItem = new ToolStripMenuItem("移回主螢幕右下角");
        resetItem.Click += (_, _) =>
        {
            foreach (TrayPet target in getPets().ToArray())
            {
                target.Window.MoveToPrimaryCorner();
            }
        };

        var topmostItem = new ToolStripMenuItem();
        topmostItem.Click += (_, _) => ToggleAllTopmost(getPets());

        var exitItem = new ToolStripMenuItem("結束程式");
        exitItem.Click += (_, _) => exit();
        var addPetItem = new ToolStripMenuItem("新增一隻小人", null, (_, _) => addPet());
        var petsItem = new ToolStripMenuItem("管理小人");

        _menu.Items.Add(new ToolStripMenuItem("開啟主介面", null, (_, _) => openMain()));
        if (openWardrobe is not null)
        {
            var wardrobeItem = new ToolStripMenuItem("衣櫃…");
            wardrobeItem.Click += (_, _) => openWardrobe();
            _menu.Items.Add(wardrobeItem);
        }

        var settingsItem = new ToolStripMenuItem("設定…");
        settingsItem.Click += (_, _) => openSettings();

        var foodItem = new ToolStripMenuItem("丟出小點心");
        foodItem.DropDownItems.Add("源石", null, (_, _) => dropTreat(TreatKind.Originium));
        foodItem.DropDownItems.Add("理智液", null, (_, _) => dropTreat(TreatKind.Sanity));
        foodItem.DropDownItems.Add("點心", null, (_, _) => dropTreat(TreatKind.Snack));
        var chaseItem = new ToolStripMenuItem("逗貓棒追逐");
        chaseItem.DropDownItems.Add("源石", null, (_, _) => chase(TreatKind.Originium));
        chaseItem.DropDownItems.Add("理智液", null, (_, _) => chase(TreatKind.Sanity));
        var stopChaseItem = new ToolStripMenuItem("結束追逐", null, (_, _) => stopChase());
        var furnitureItem = new ToolStripMenuItem("桌面家具…", null, (_, _) => openFurniture());
        var prtsItem = new ToolStripMenuItem("PRTS 終端", null, (_, _) => openPrts());
        _menu.Items.AddRange([settingsItem, prtsItem, new ToolStripSeparator(), showAllItem, hideAllItem, topmostItem, resetItem,
            new ToolStripSeparator(), addPetItem, petsItem, foodItem, chaseItem, stopChaseItem, furnitureItem, new ToolStripSeparator(), exitItem]);
        _menu.Opening += (_, _) =>
        {
            TrayPet[] targets = getPets().ToArray();
            showAllItem.Enabled = targets.Any(target => !target.Window.WantsVisible);
            hideAllItem.Enabled = targets.Any(target => target.Window.WantsVisible);
            resetItem.Enabled = targets.Length > 0;
            addPetItem.Enabled = pet.HasOutfit;
            topmostItem.Enabled = targets.Length > 0;
            topmostItem.Checked = targets.Length > 0 && targets.All(target => target.Window.Topmost);
            topmostItem.Text = topmostItem.Checked ? "取消全部置頂" : "全部置頂";
            chaseItem.Visible = !isChasing();
            stopChaseItem.Visible = isChasing();
            RefreshPetMenu(petsItem, targets);
        };

        _icon = new NotifyIcon { Text = "ArkPet", ContextMenuStrip = _menu };
        SetCharacterIcon(pet.Icon as BitmapSource);
        _icon.Visible = true;
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                openMain();
            }
        };
    }

    private static void SetAllVisibility(IEnumerable<TrayPet> pets, bool visible)
    {
        foreach (TrayPet target in pets.ToArray())
        {
            if (target.Window.WantsVisible != visible)
            {
                target.Window.SetVisibilityPreference(visible);
            }
        }
    }

    private static void ToggleAllTopmost(IEnumerable<TrayPet> pets)
    {
        TrayPet[] targets = pets.ToArray();
        bool topmost = targets.Any(target => !target.Window.Topmost);
        foreach (TrayPet target in targets)
        {
            target.Window.Topmost = topmost;
        }
    }

    private static void RefreshPetMenu(ToolStripMenuItem menu, IEnumerable<TrayPet> pets)
    {
        while (menu.DropDownItems.Count > 0)
        {
            ToolStripItem item = menu.DropDownItems[0];
            menu.DropDownItems.RemoveAt(0);
            item.Dispose();
        }

        foreach (TrayPet pet in pets)
        {
            var entry = new ToolStripMenuItem(pet.Name);
            entry.DropDownItems.Add(pet.Window.WantsVisible ? "隱藏" : "顯示", null, (_, _) =>
                pet.Window.SetVisibilityPreference(!pet.Window.WantsVisible));
            if (pet.OpenWardrobe is { } open)
            {
                entry.DropDownItems.Add("衣櫃…", null, (_, _) => open());
            }

            entry.DropDownItems.Add("轉身", null, (_, _) => pet.Window.TurnAround());
            entry.DropDownItems.Add("移回起始位置", null, (_, _) => pet.Window.ShowPet(resetPosition: true));
            if (pet.Remove is { } remove)
            {
                entry.DropDownItems.Add("移除", null, (_, _) => remove());
            }

            menu.DropDownItems.Add(entry);
        }
    }

    internal void RefreshTheme()
    {
        if (!SystemInformation.HighContrast)
        {
            _menu.Renderer = new TrayMenuRenderer();
        }
    }

    internal void SetCharacterIcon(BitmapSource? artwork)
    {
        Icon? replacement = artwork is null ? null : CharacterIcon.ToTrayIcon(artwork);
        _icon.Icon = replacement ?? _fallbackImage;
        _characterImage?.Dispose();
        _characterImage = replacement;
    }

    internal void ShowSettingsSaveError() =>
        _icon.ShowBalloonTip(3500, "ArkPet", "目前無法保存設定。重開後會恢復上次保存的設定。", ToolTipIcon.Warning);

    internal void ShowSetupStatus(string message) =>
        _icon.ShowBalloonTip(5000, "ArkPet", message, ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Dispose();
        _menu.Dispose();
        _characterImage?.Dispose();
        _fallbackImage.Dispose();
    }

    private sealed class TrayMenuRenderer() : ToolStripProfessionalRenderer(new TrayMenuColors())
    {
        private readonly Color _text = MenuColor("UiText");
        private readonly Color _secondaryText = MenuColor("UiMuted");

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? _text : _secondaryText;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = _secondaryText;
            base.OnRenderArrow(e);
        }
    }

    private sealed class TrayMenuColors : ProfessionalColorTable
    {
        private readonly Color _panel = MenuColor("UiRail");
        private readonly Color _line = MenuColor("UiLine");
        private readonly Color _selection = MenuColor("UiSelection");
        private readonly Color _accent = MenuColor("UiAccent");

        public override Color ToolStripDropDownBackground => _panel;
        public override Color ImageMarginGradientBegin => _panel;
        public override Color ImageMarginGradientMiddle => _panel;
        public override Color ImageMarginGradientEnd => _panel;
        public override Color MenuBorder => _line;
        public override Color MenuItemBorder => _line;
        public override Color MenuItemSelected => _selection;
        public override Color SeparatorDark => _line;
        public override Color SeparatorLight => _panel;
        public override Color CheckBackground => _accent;
        public override Color CheckSelectedBackground => _accent;
        public override Color CheckPressedBackground => _accent;
    }

    private static Color MenuColor(string key)
    {
        var brush = (System.Windows.Media.SolidColorBrush)System.Windows.Application.Current.FindResource(key);
        return Color.FromArgb(brush.Color.R, brush.Color.G, brush.Color.B);
    }
}
