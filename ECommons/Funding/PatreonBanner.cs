using System;

namespace ECommons.Funding;

// 台服 fork 不顯示任何贊助元素；成員只為讓既有消費端照常編譯而保留，全部不畫、不開網址。
public static class PatreonBanner
{
    public static Func<bool> IsOfficialPlugin = () => false;
    public static string Text = "";
    public static string DonateLink => "";

    public static void DrawRaw() { }

    public static void DrawButton() { }

    public static void RightTransparentTab(string? text = null) { }

    public static void DrawRight() { }
}
