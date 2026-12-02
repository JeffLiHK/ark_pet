using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows.Media;

internal enum FurnitureThemeType
{
    Initial,
    Normal,
    Event,
    Lucky,
    Linkage,
    Standalone
}

internal enum FurnitureCategoryType
{
    Floor = 0,
    Carpet = 1,
    Seating = 2,
    Bedding = 3,
    Table = 4,
    Cabinet = 5,
    Decoration = 6,
    Wallpaper = 7,
    WallDeco = 8,
    WallLamp = 9,
    Ceiling = 10,
    CeilingLamp = 11,
    Function = 12,
    Interact = 13
}

internal enum FurnitureInteractionMode
{
    None,
    React,
    Sit,
    Sleep
}

internal sealed record FurnitureTheme(
    string Id,
    string Name,
    string Description,
    FurnitureThemeType ThemeType,
    int SortId,
    string[] FurnitureIds,
    bool IsStandalone)
{
    internal string ThemeTypeLabel => FurnitureCatalog.ThemeTypeLabel(ThemeType);
}

internal sealed record FurnitureDefinition(
    string Id,
    string IconId,
    string ThemeId,
    string Name,
    string Description,
    FurnitureCategoryType Type,
    int SubType,
    string SubTypeName,
    string Location,
    string Category,
    int GridWidth,
    int GridDepth,
    int GridHeight,
    int Comfort,
    int SortId,
    int CropWidth,
    int CropHeight,
    bool IsFullBleed,
    FurnitureInteractionMode Interaction,
    double RestAnchorRatio)
{
    internal string FilterGroupId => FurnitureCatalog.FilterGroupId(Type);
    internal string FilterGroupLabel => FurnitureCatalog.FilterGroupLabel(FilterGroupId);

    internal string InteractionLabel => Interaction switch
    {
        FurnitureInteractionMode.Sit => "可坐下",
        FurnitureInteractionMode.Sleep => "可睡覺",
        _ => string.Empty
    };

    internal Size ComputeBaseSizeDip(int petSizePercent, int itemScalePercent)
    {
        double petFactor = Math.Clamp(petSizePercent, 25, 300) / 100.0;
        double itemFactor = Math.Clamp(itemScalePercent, 50, 200) / 100.0;
        double cw = Math.Max(1, CropWidth);
        double ch = Math.Max(1, CropHeight);
        double aspect = cw / ch;

        double baseWidth;
        double baseHeight;
        if (IsFullBleed)
        {
            baseWidth = 68.0;
            baseHeight = baseWidth / aspect;
        }
        else
        {
            double span = Math.Sqrt(Math.Max(1.0, GridWidth * GridWidth + GridDepth * GridDepth * 0.6));
            double gridH = Math.Max(1.0, GridHeight);
            double metric = Math.Max(span * 0.85, gridH * 0.72);
            double targetMax = Math.Clamp(30.0 + metric * 7.2, 42.0, 114.0);
            if (cw >= ch)
            {
                baseWidth = targetMax;
                baseHeight = targetMax / aspect;
            }
            else
            {
                baseHeight = targetMax;
                baseWidth = targetMax * aspect;
            }
        }

        double scale = petFactor * itemFactor;
        double width = baseWidth * scale;
        double height = baseHeight * scale;

        if (!double.IsFinite(width) || width <= 0)
        {
            width = 48.0;
        }
        if (!double.IsFinite(height) || height <= 0)
        {
            height = 48.0;
        }

        const double minDip = 20.0;
        const double maxDip = 360.0;
        double longest = Math.Max(width, height);
        if (longest > maxDip)
        {
            double shrink = maxDip / longest;
            width *= shrink;
            height *= shrink;
        }
        double shortest = Math.Min(width, height);
        if (shortest < minDip)
        {
            width = Math.Max(width, minDip);
            height = Math.Max(height, minDip);
        }
        return new Size(Math.Round(width, 1), Math.Round(height, 1));
    }

    internal double? ComputeRestHeightDip(double displayedHeightDip)
    {
        if (Interaction is not (FurnitureInteractionMode.Sit or FurnitureInteractionMode.Sleep))
        {
            return null;
        }
        double ratio = RestAnchorRatio > 0
            ? RestAnchorRatio
            : Interaction == FurnitureInteractionMode.Sleep ? 0.35 : 0.38;
        return Math.Clamp(displayedHeightDip * ratio, 10.0, displayedHeightDip * 0.85);
    }

    internal int SuggestedPlacementPresetIndex()
    {
        // Presets: 0=左下角, 1=下方中央, 2=右下角, 3=螢幕中央, 4=上方中央
        if (Location is "CEILING" or "CEILINGDECAL" ||
            Type is FurnitureCategoryType.Ceiling or FurnitureCategoryType.CeilingLamp)
        {
            return 4;
        }
        if (Location is "WALL" or "POSTER" ||
            Type is FurnitureCategoryType.WallDeco or FurnitureCategoryType.WallLamp or FurnitureCategoryType.Wallpaper)
        {
            return 3;
        }
        return 1;
    }
}

internal sealed class FurnitureCatalog
{
    internal const string StandaloneThemeId = "furni_set_standalone";
    internal const string LegacyBoxId = "furni_warehouse_boxes_02";
    internal const string LegacyChairId = "furni_warehouse_chair_01";
    internal const string LegacyToiletId = "furni_prison_toilet_01";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal IReadOnlyList<FurnitureTheme> Themes { get; }
    internal IReadOnlyList<FurnitureDefinition> Items { get; }
    internal IReadOnlyDictionary<string, FurnitureTheme> ThemesById { get; }
    internal IReadOnlyDictionary<string, FurnitureDefinition> ItemsById { get; }

    internal FurnitureCatalog(
        IReadOnlyList<FurnitureTheme> themes,
        IReadOnlyList<FurnitureDefinition> items)
    {
        Themes = themes;
        Items = items;

        var themeMap = new Dictionary<string, FurnitureTheme>(themes.Count, StringComparer.OrdinalIgnoreCase);
        foreach (FurnitureTheme theme in themes)
        {
            themeMap[theme.Id] = theme;
        }
        ThemesById = themeMap;

        var itemMap = new Dictionary<string, FurnitureDefinition>(items.Count, StringComparer.OrdinalIgnoreCase);
        foreach (FurnitureDefinition item in items)
        {
            itemMap[item.Id] = item;
        }
        ItemsById = itemMap;
    }

    internal static FurnitureCatalog LoadEmbedded()
    {
        using Stream? stream = typeof(FurnitureCatalog).Assembly
            .GetManifestResourceStream("ArkPet.FurnitureCatalog.json");
        if (stream is null)
        {
            return CreateFallback();
        }
        return LoadFromStream(stream);
    }

    internal static FurnitureCatalog LoadFromStream(Stream stream)
    {
        RawCatalog? raw = JsonSerializer.Deserialize<RawCatalog>(stream, JsonOptions);
        if (raw is null || raw.Items is null || raw.Themes is null)
        {
            return CreateFallback();
        }

        Dictionary<int, string> subTypes = [];
        if (raw.SubTypes is not null)
        {
            foreach ((string key, string value) in raw.SubTypes)
            {
                if (int.TryParse(key, out int id))
                {
                    subTypes[id] = value;
                }
            }
        }

        var themes = new List<FurnitureTheme>(raw.Themes.Length);
        foreach (RawTheme t in raw.Themes)
        {
            FurnitureThemeType themeType = ParseThemeType(t.Type);
            themes.Add(new FurnitureTheme(
                t.Id,
                t.Name,
                t.Desc ?? string.Empty,
                themeType,
                t.Sort,
                t.Items ?? [],
                themeType == FurnitureThemeType.Standalone));
        }

        var items = new List<FurnitureDefinition>(raw.Items.Length);
        foreach (RawItem f in raw.Items)
        {
            FurnitureCategoryType categoryType = Enum.IsDefined(typeof(FurnitureCategoryType), f.Type)
                ? (FurnitureCategoryType)f.Type
                : FurnitureCategoryType.Decoration;
            string subTypeName = subTypes.TryGetValue(f.SubType, out string? name) ? name : CategoryLabel(categoryType);
            FurnitureInteractionMode interaction = DetermineInteraction(categoryType, f.Loc ?? "FLOOR", f.Cat ?? "FURNITURE");

            items.Add(new FurnitureDefinition(
                f.Id,
                string.IsNullOrEmpty(f.Icon) ? f.Id : f.Icon,
                f.Theme ?? StandaloneThemeId,
                f.Name,
                f.Desc ?? string.Empty,
                categoryType,
                f.SubType,
                subTypeName,
                f.Loc ?? "FLOOR",
                f.Cat ?? "FURNITURE",
                Math.Max(1, f.W),
                Math.Max(1, f.D),
                Math.Max(1, f.H),
                f.Comfort,
                f.Sort,
                f.Cw > 0 ? f.Cw : 226,
                f.Ch > 0 ? f.Ch : 169,
                f.Fb,
                interaction,
                f.Anchor));
        }

        return new FurnitureCatalog(themes, items);
    }

    internal static string FromLegacyKind(FurnitureKind kind) => kind switch
    {
        FurnitureKind.Chair => LegacyChairId,
        FurnitureKind.Toilet => LegacyToiletId,
        _ => LegacyBoxId
    };

    internal static bool TryToLegacyKind(string furnitureId, out FurnitureKind kind)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(furnitureId, LegacyBoxId))
        {
            kind = FurnitureKind.Box;
            return true;
        }
        if (StringComparer.OrdinalIgnoreCase.Equals(furnitureId, LegacyChairId))
        {
            kind = FurnitureKind.Chair;
            return true;
        }
        if (StringComparer.OrdinalIgnoreCase.Equals(furnitureId, LegacyToiletId))
        {
            kind = FurnitureKind.Toilet;
            return true;
        }
        kind = default;
        return false;
    }

    internal static string ThemeTypeLabel(FurnitureThemeType type) => type switch
    {
        FurnitureThemeType.Initial => "初始套組",
        FurnitureThemeType.Normal => "常駐主題",
        FurnitureThemeType.Event => "活動主題",
        FurnitureThemeType.Lucky => "幸運掉落",
        FurnitureThemeType.Linkage => "聯動特別",
        _ => "散件與紀念"
    };

    internal static string CategoryLabel(FurnitureCategoryType type) => type switch
    {
        FurnitureCategoryType.Floor => "地板",
        FurnitureCategoryType.Carpet => "地毯",
        FurnitureCategoryType.Seating => "坐類",
        FurnitureCategoryType.Bedding => "臥類",
        FurnitureCategoryType.Table => "桌類",
        FurnitureCategoryType.Cabinet => "櫃類",
        FurnitureCategoryType.Decoration => "裝飾",
        FurnitureCategoryType.Wallpaper => "壁紙",
        FurnitureCategoryType.WallDeco => "牆飾",
        FurnitureCategoryType.WallLamp => "壁燈",
        FurnitureCategoryType.Ceiling => "吊頂",
        FurnitureCategoryType.CeilingLamp => "吊燈",
        FurnitureCategoryType.Function => "功能",
        FurnitureCategoryType.Interact => "可互動",
        _ => "裝飾"
    };

    internal static string FilterGroupId(FurnitureCategoryType type) => type switch
    {
        FurnitureCategoryType.Seating => "sit",
        FurnitureCategoryType.Bedding => "sleep",
        FurnitureCategoryType.Table => "table",
        FurnitureCategoryType.Cabinet => "cabinet",
        FurnitureCategoryType.WallDeco => "wall",
        FurnitureCategoryType.WallLamp or FurnitureCategoryType.CeilingLamp => "lamp",
        FurnitureCategoryType.Carpet => "carpet",
        FurnitureCategoryType.Ceiling => "ceiling",
        FurnitureCategoryType.Wallpaper or FurnitureCategoryType.Floor => "surface",
        _ => "deco"
    };

    internal static string FilterGroupLabel(string groupId) => groupId switch
    {
        "sit" => "可坐下",
        "sleep" => "可睡覺",
        "table" => "桌類",
        "cabinet" => "櫃類",
        "deco" => "裝飾",
        "wall" => "牆飾",
        "lamp" => "燈具",
        "carpet" => "地毯",
        "ceiling" => "吊頂",
        "surface" => "壁紙與地板",
        _ => "全部"
    };

    private static FurnitureThemeType ParseThemeType(string? value) => value?.ToUpperInvariant() switch
    {
        "INITIAL" => FurnitureThemeType.Initial,
        "NORMAL" => FurnitureThemeType.Normal,
        "EVENT" => FurnitureThemeType.Event,
        "LUCKY" => FurnitureThemeType.Lucky,
        "LINKAGE" => FurnitureThemeType.Linkage,
        _ => FurnitureThemeType.Standalone
    };

    private static FurnitureInteractionMode DetermineInteraction(
        FurnitureCategoryType type,
        string location,
        string category)
    {
        if (type == FurnitureCategoryType.Seating)
        {
            return FurnitureInteractionMode.Sit;
        }
        if (type == FurnitureCategoryType.Bedding)
        {
            return FurnitureInteractionMode.Sleep;
        }
        if (category is "WALL" or "FLOOR" ||
            type is FurnitureCategoryType.WallDeco or FurnitureCategoryType.WallLamp or
                FurnitureCategoryType.Ceiling or FurnitureCategoryType.CeilingLamp or
                FurnitureCategoryType.Wallpaper or FurnitureCategoryType.Floor ||
            location is "WALL" or "POSTER" or "CEILING" or "CEILINGDECAL")
        {
            return FurnitureInteractionMode.None;
        }
        return FurnitureInteractionMode.React;
    }

    private static FurnitureCatalog CreateFallback()
    {
        FurnitureDefinition[] items =
        [
            new(LegacyBoxId, LegacyBoxId, "furni_set_warehouse", "一個紙箱", "裝著雜物的普通紙箱。",
                FurnitureCategoryType.Decoration, 27, "裝飾", "FLOOR", "FURNITURE", 3, 3, 3, 20, 1, 101, 131, false,
                FurnitureInteractionMode.React, 0),
            new(LegacyChairId, LegacyChairId, "furni_set_warehouse", "紙箱小凳", "用紙箱改製的凳子，坐上去就會吱呀作響。",
                FurnitureCategoryType.Seating, 4, "凳子", "FLOOR", "FURNITURE", 3, 2, 3, 20, 2, 170, 90, false,
                FurnitureInteractionMode.Sit, 0.38),
            new(LegacyToiletId, LegacyToiletId, "furni_set_prison", "單人坐便器", "簡約實用的單人坐便器。",
                FurnitureCategoryType.Seating, 6, "坐類", "FLOOR", "FURNITURE", 2, 2, 4, 25, 3, 62, 131, false,
                FurnitureInteractionMode.Sit, 0.48)
        ];
        FurnitureTheme[] themes =
        [
            new("furni_set_warehouse", "貨運倉庫", "各物流公司倉庫的基礎佈置。", FurnitureThemeType.Initial, 1,
                [LegacyBoxId, LegacyChairId], false),
            new("furni_set_prison", "曼斯菲爾德囚室", "監獄設施基礎家具。", FurnitureThemeType.Event, 2,
                [LegacyToiletId], false)
        ];
        return new FurnitureCatalog(themes, items);
    }

    private sealed class RawCatalog
    {
        public int Version { get; set; }
        public Dictionary<string, string>? SubTypes { get; set; }
        public RawTheme[]? Themes { get; set; }
        public RawItem[]? Items { get; set; }
    }

    private sealed class RawTheme
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Desc { get; set; }
        public string? Type { get; set; }
        public int Sort { get; set; }
        public string[]? Items { get; set; }
    }

    private sealed class RawItem
    {
        public string Id { get; set; } = string.Empty;
        public string? Icon { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Desc { get; set; }
        public string? Theme { get; set; }
        public int Type { get; set; }
        public int SubType { get; set; }
        public string? Loc { get; set; }
        public string? Cat { get; set; }
        public int W { get; set; }
        public int D { get; set; }
        public int H { get; set; }
        public int Comfort { get; set; }
        public int Sort { get; set; }
        public int Cw { get; set; }
        public int Ch { get; set; }
        public bool Fb { get; set; }
        public double Anchor { get; set; }
    }
}
