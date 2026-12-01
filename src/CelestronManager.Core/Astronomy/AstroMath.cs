using System.Globalization;

namespace CelestronManager.Core.Astronomy;

/// <summary>Angle helpers and sexagesimal formatting/parsing.</summary>
public static class AstroMath
{
    public const double DegToRad = Math.PI / 180.0;
    public const double RadToDeg = 180.0 / Math.PI;

    public static double SinD(double deg) => Math.Sin(deg * DegToRad);
    public static double CosD(double deg) => Math.Cos(deg * DegToRad);
    public static double TanD(double deg) => Math.Tan(deg * DegToRad);
    public static double AsinD(double x) => Math.Asin(Math.Clamp(x, -1.0, 1.0)) * RadToDeg;
    public static double AcosD(double x) => Math.Acos(Math.Clamp(x, -1.0, 1.0)) * RadToDeg;
    public static double Atan2D(double y, double x) => Math.Atan2(y, x) * RadToDeg;

    /// <summary>Normalises an angle to [0, 360).</summary>
    public static double Normalize360(double deg)
    {
        double r = deg % 360.0;
        return r < 0 ? r + 360.0 : r;
    }

    /// <summary>Normalises an angle to [-180, 180).</summary>
    public static double Normalize180(double deg)
    {
        double r = Normalize360(deg);
        return r >= 180.0 ? r - 360.0 : r;
    }

    /// <summary>Normalises hours to [0, 24).</summary>
    public static double Normalize24(double hours)
    {
        double r = hours % 24.0;
        return r < 0 ? r + 24.0 : r;
    }

    /// <summary>Great-circle separation between two points given as (lon, lat) degrees.</summary>
    public static double AngularSeparation(double lon1, double lat1, double lon2, double lat2)
    {
        // Vincenty formula: well conditioned for small and large angles.
        double dLon = (lon2 - lon1) * DegToRad;
        double p1 = lat1 * DegToRad, p2 = lat2 * DegToRad;
        double a = Math.Cos(p2) * Math.Sin(dLon);
        double b = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dLon);
        double c = Math.Sin(p1) * Math.Sin(p2) + Math.Cos(p1) * Math.Cos(p2) * Math.Cos(dLon);
        return Math.Atan2(Math.Sqrt(a * a + b * b), c) * RadToDeg;
    }

    /// <summary>Formats hours as "HHh MMm SS.Ss".</summary>
    public static string FormatHours(double hours)
    {
        hours = Normalize24(hours);
        int totalTenths = (int)Math.Round(hours * 36000.0);
        if (totalTenths >= 24 * 36000) totalTenths = 0;
        int h = totalTenths / 36000;
        int m = totalTenths / 600 % 60;
        double s = totalTenths % 600 / 10.0;
        return string.Create(CultureInfo.InvariantCulture, $"{h:00}h {m:00}m {s:00.0}s");
    }

    /// <summary>Formats degrees as "+DD° MM' SS"".</summary>
    public static string FormatDegrees(double deg, bool signed = true)
    {
        char sign = deg < 0 ? '-' : '+';
        int totalSec = (int)Math.Round(Math.Abs(deg) * 3600.0);
        int d = totalSec / 3600;
        int m = totalSec / 60 % 60;
        int s = totalSec % 60;
        string body = string.Create(CultureInfo.InvariantCulture, $"{d:00}° {m:00}' {s:00}\"");
        return signed ? sign + body : (deg < 0 ? "-" : "") + body;
    }

    /// <summary>
    /// Parses "12 34 56.7", "12:34:56.7", "12h34m56.7s", "-5° 23' 10\"" or a decimal number.
    /// </summary>
    public static bool TryParseSexagesimal(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim();
        bool negative = t.StartsWith('-');
        t = t.TrimStart('+', '-');
        var cleaned = new string(t.Select(ch => char.IsDigit(ch) || ch == '.' ? ch : ' ').ToArray());
        var parts = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 3) return false;
        double result = 0, scale = 1;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return false;
            result += v / scale;
            scale *= 60;
        }
        value = negative ? -result : result;
        return true;
    }
}
