using System.Globalization;

namespace Servera.Core;

/// <summary>Numbers as every Servera app writes them; <c>shared/words.json</c> has the cases.</summary>
public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>A size, in steps of 1024: "512 B", "3.5 MB", "65 MB".</summary>
    public static string Bytes(long n)
    {
        double value = n;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        // 1023.99 MB is a GB when it is written.
        if (Trim(value) == "1024" && unit < Units.Length - 1) { value = 1; unit++; }
        return $"{Trim(value)} {Units[unit]}";
    }

    /// <summary>"1,234".</summary>
    public static string Count(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>One decimal below ten, and none that is a zero.</summary>
    private static string Trim(double value)
    {
        var tenths = Math.Round(value * 10, MidpointRounding.AwayFromZero) / 10;
        return tenths >= 10
            ? Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)
            : tenths.ToString("0.#", CultureInfo.InvariantCulture);
    }
}
