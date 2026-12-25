using System.Globalization;

namespace Kiosque.Helpers;

public static class Format
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Date relative courte : « il y a 5 min », « hier », « 3 déc. »…</summary>
    public static string Relative(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var now = DateTime.Now;
        var diff = now - local;

        if (diff.TotalMinutes < 1) return "à l'instant";
        if (diff.TotalMinutes < 60) return $"il y a {(int)diff.TotalMinutes} min";
        if (local.Date == now.Date) return $"il y a {(int)diff.TotalHours} h";
        if (local.Date == now.Date.AddDays(-1)) return "hier";
        if (diff.TotalDays < 7) return local.ToString("dddd", Fr);
        return local.ToString(local.Year == now.Year ? "d MMM" : "d MMM yyyy", Fr);
    }

    /// <summary>Date complète : « samedi 6 décembre 2026 à 14:05 ».</summary>
    public static string Full(DateTime utc) =>
        utc.ToLocalTime().ToString("dddd d MMMM yyyy 'à' HH:mm", Fr);

    public static string Plural(int n, string singular, string plural) =>
        n <= 1 ? $"{n} {singular}" : $"{n} {plural}";
}
