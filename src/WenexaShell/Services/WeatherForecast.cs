namespace WenexaShell.Services;

/// <summary>Prevision pour une heure (heure locale du lieu).</summary>
public sealed record HourForecast(DateTime Time, int Code, bool IsDay, double Temp, int RainChance);

/// <summary>Prevision pour un jour (heure locale du lieu).</summary>
public sealed record DayForecast(DateTime Date, int Code, double Min, double Max, int RainChance, double RainMm, DateTime? Sunrise, DateTime? Sunset, double UvMax);

/// <summary>Textes et glyphes meteo en francais (codes WMO d'Open-Meteo).</summary>
public static class WeatherText
{
    // glyphes Material Icons Round absents de Core/Icons.cs
    public const string Drizzle = "\ue3ea", MoonCloud = "\uea46", Moon = "\ue51c", Thunder = "\uebdb", Twilight = "\ue1c6",
        Visibility = "\ue8f4", Navigation = "\ue55d", Pressure = "\ue94d", Location = "\ue0c8", Update = "\ue923", Uv = "\ue1ac",
        Drop = "\ue798", Wind = "\uefd8", Thermo = "\uf076", Umbrella = "\ueb3e", Snow = "\ueb3b", Sun = "\ue430", Cloud = "\ue2bd",
        CloudSun = "\ue42d";
    public const string Dehaze = "\ue3c7";

    /// <summary>Description detaillee d'un code WMO.</summary>
    public static string Text(int code) => code switch
    {
        0 => "Ciel dégagé",
        1 => "Plutôt dégagé",
        2 => "Partiellement nuageux",
        3 => "Couvert",
        45 => "Brouillard",
        48 => "Brouillard givrant",
        51 => "Bruine légère",
        53 => "Bruine",
        55 => "Bruine dense",
        56 or 57 => "Bruine verglaçante",
        61 => "Pluie faible",
        63 => "Pluie",
        65 => "Forte pluie",
        66 or 67 => "Pluie verglaçante",
        71 => "Neige faible",
        73 => "Neige",
        75 => "Forte neige",
        77 => "Grains de neige",
        80 => "Averses faibles",
        81 => "Averses",
        82 => "Violentes averses",
        85 => "Averses de neige",
        86 => "Fortes averses de neige",
        95 => "Orage",
        96 or 99 => "Orage avec grêle",
        _ => "Météo",
    };

    /// <summary>Glyphe pour un code WMO (variante de nuit pour le ciel clair ou peu nuageux).</summary>
    public static string Icon(int code, bool isDay = true) => code switch
    {
        0 => isDay ? Sun : Moon,
        1 or 2 => isDay ? CloudSun : MoonCloud,
        3 => Cloud,
        45 or 48 => Dehaze,
        >= 51 and <= 57 => Drizzle,
        >= 61 and <= 67 => Umbrella,
        >= 71 and <= 77 => Snow,
        >= 80 and <= 82 => Umbrella,
        85 or 86 => Snow,
        >= 95 => Thunder,
        _ => Cloud,
    };

    private static readonly string[] Compass = ["Nord", "Nord-Est", "Est", "Sud-Est", "Sud", "Sud-Ouest", "Ouest", "Nord-Ouest"];
    private static readonly string[] CompassShort = ["N", "NE", "E", "SE", "S", "SO", "O", "NO"];

    /// <summary>Direction d'ou vient le vent (0 = nord).</summary>
    public static string Direction(double deg, bool shortName = false)
    {
        int i = (int)Math.Round(((deg % 360) + 360) % 360 / 45) % 8;
        return shortName ? CompassShort[i] : Compass[i];
    }

    public static string UvLevel(double uv) => uv switch
    {
        < 3 => "Faible",
        < 6 => "Modéré",
        < 8 => "Élevé",
        < 11 => "Très élevé",
        _ => "Extrême",
    };

    public static string VisibilityLevel(double km) => km switch
    {
        >= 20 => "Excellente",
        >= 10 => "Bonne",
        >= 4 => "Moyenne",
        >= 1 => "Faible",
        _ => "Très faible",
    };

    public static string WindLevel(double kmh) => kmh switch
    {
        < 2 => "Calme",
        < 12 => "Brise légère",
        < 29 => "Vent modéré",
        < 50 => "Vent fort",
        < 75 => "Coup de vent",
        _ => "Tempête",
    };
}
