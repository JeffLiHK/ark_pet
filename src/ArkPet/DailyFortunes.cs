using System;

namespace ArkPet.Windows;

internal sealed record DailyFortune(DateOnly Date, string FortuneId, string CharacterId, string CharacterName,
    bool AutomaticallyShown = false);

internal static class DailyFortunes
{
    private static readonly Verse[] Verses =
    [
        new("supply-box", "整理補給箱", "把備用零食吃光"),
        new("operation-map", "出發前看一眼地圖", "把捷徑當成主路"),
        new("tea-break", "泡一杯茶再開工", "用空杯撐過下午"),
        new("handover", "把進度交代清楚", "把待辦留給下一班猜"),
        new("field-notes", "順手記下靈感", "相信自己明天還記得"),
        new("workshop", "先修最鬆的螺絲", "一次拆開所有零件"),
        new("recon", "走一小段路透透氣", "在椅子上完成整天巡邏"),
        new("dorm-window", "替桌邊留一點空位", "讓文件佔領整座宿舍"),
        new("time-off", "準時交班", "臨走前再接一件差事"),
        new("team-call", "問問隊友需不需要幫忙", "沒看清訊息就回覆收到"),
        new("base-power", "替裝置充電", "剩一格電才找插座"),
        new("supply-route", "先處理一件小事暖身", "同時打開五份作業")
    ];

    internal static DailyFortune GetOrDraw(DailyFortune? saved, DateOnly date, string characterId, string characterName)
    {
        if (saved is not null && FindVerse(saved, date) is not null)
        {
            return saved;
        }

        return new DailyFortune(date, Verses[Random.Shared.Next(Verses.Length)].Id, characterId, characterName);
    }

    internal static string? Format(DailyFortune? saved, DateOnly date) =>
        saved is not null && FindVerse(saved, date) is { } verse
            ? $"{saved.CharacterName} · {saved.Date:yyyy-MM-dd}\n宜：{verse.Favorable}\n忌：{verse.Unfavorable}"
            : null;

    private static Verse? FindVerse(DailyFortune saved, DateOnly date) =>
        saved.Date == date && !string.IsNullOrWhiteSpace(saved.CharacterId) && !string.IsNullOrWhiteSpace(saved.CharacterName)
            ? Array.Find(Verses, verse => verse.Id == saved.FortuneId)
            : null;

    private sealed record Verse(string Id, string Favorable, string Unfavorable);
}
