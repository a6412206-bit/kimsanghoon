using System.Globalization;

namespace IPhoneManager.Core;

public static class Text
{
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return v.ToString(i == 0 || v >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture) + units[i];
    }

    public static string Length(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{t.Minutes}:{t:ss}";
    }

    public static string Remaining(TimeSpan t) =>
        t.TotalSeconds < 60 ? "1분 이내" : t.TotalMinutes < 60 ? $"약 {Math.Ceiling(t.TotalMinutes)}분" : $"약 {(int)t.TotalHours}시간 {t.Minutes}분";
}
