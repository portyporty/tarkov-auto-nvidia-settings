using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed class AppConfig
{
    [JsonPropertyName("gameProcess")]
    public string GameProcess { get; set; } = "EscapeFromTarkov";

    [JsonPropertyName("launcherProcess")]
    public string LauncherProcess { get; set; } = "BsgLauncher";

    [JsonPropertyName("launcherPath")]
    public string? LauncherPath { get; set; }

    /// <summary>auto = BSG if found, else Steam; bsg = Battlestate only; steam = Steam only.</summary>
    [JsonPropertyName("launchMode")]
    public string LaunchMode { get; set; } = "auto";

    [JsonPropertyName("steamAppId")]
    public int SteamAppId { get; set; } = 3932890;

    /// <summary>After EFT closes in Steam mode, wait this long for BSG Launcher to appear.</summary>
    [JsonPropertyName("launcherReturnGraceMs")]
    public int LauncherReturnGraceMs { get; set; } = 10000;

    /// <summary>If true, ignore launcher — only toggle colors based on EscapeFromTarkov.</summary>
    [JsonPropertyName("gameOnly")]
    public bool GameOnly { get; set; }

    /// <summary>If true, apply game colors only while the EFT window is foreground.</summary>
    [JsonPropertyName("focusOnly")]
    public bool FocusOnly { get; set; }

    /// <summary>If true, start session and watch modes hidden with a tray icon.</summary>
    [JsonPropertyName("startInTray")]
    public bool StartInTray { get; set; } = true;

    /// <summary>Hides the console without a tray icon when startInTray is false.</summary>
    [JsonPropertyName("hideConsole")]
    public bool HideConsole { get; set; }

    [JsonPropertyName("pollMs")]
    public int PollMs { get; set; } = 3000;

    [JsonPropertyName("brightnessPercent")]
    public int BrightnessPercent { get; set; } = 50;

    [JsonPropertyName("default")]
    public PresetConfig Default { get; set; } = new() { Contrast = 50, Gamma = 1.0, DigitalVibrance = 50 };

    [JsonPropertyName("game")]
    public PresetConfig Game { get; set; } = new() { Contrast = 60, Gamma = 1.5, DigitalVibrance = 70 };

    public ColorPreset DefaultPreset => new(Default.Contrast, Default.Gamma, Default.DigitalVibrance);
    public ColorPreset GamePreset => new(Game.Contrast, Game.Gamma, Game.DigitalVibrance);

    public static string ResolvedPath { get; private set; } = "config.json";

    public static AppConfig Load()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "config.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "config.json"),
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path))
                continue;

            try
            {
                var json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize(json, AppConfigJsonContext.Default.AppConfig);
                if (cfg is null)
                    continue;

                ResolvedPath = path;
                cfg.Normalize();
                return cfg;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to read {path}: {ex.Message}");
                Console.Error.WriteLine("Using built-in defaults.");
                return new AppConfig();
            }
        }

        Console.WriteLine("config.json not found next to the exe — using built-in defaults.");
        Console.WriteLine("Edit/create config.json beside TarkovNvColor.exe to customize presets.\n");
        return new AppConfig();
    }

    private void Normalize()
    {
        if (string.IsNullOrWhiteSpace(GameProcess))
            GameProcess = "EscapeFromTarkov";
        if (string.IsNullOrWhiteSpace(LauncherProcess))
            LauncherProcess = "BsgLauncher";
        if (PollMs < 500)
            PollMs = 500;
        BrightnessPercent = Math.Clamp(BrightnessPercent, 0, 100);
        Default.Clamp("default");
        Game.Clamp("game");
        if (string.IsNullOrWhiteSpace(LauncherPath))
            LauncherPath = null;
        LaunchMode = (LaunchMode ?? "auto").Trim().ToLowerInvariant() switch
        {
            "bsg" or "battlestate" or "launcher" => "bsg",
            "steam" => "steam",
            _ => "auto"
        };
        if (SteamAppId <= 0)
            SteamAppId = 3932890;
        LauncherReturnGraceMs = Math.Clamp(LauncherReturnGraceMs, 1000, 60000);
    }
}

internal sealed class PresetConfig
{
    // Matches a conservative slice of NVIDIA Control Panel desktop gamma (~0.30–3.00).
    public const double GammaMin = 0.30;
    public const double GammaMax = 2.80;

    [JsonPropertyName("contrast")]
    public int Contrast { get; set; } = 50;

    [JsonPropertyName("gamma")]
    public double Gamma { get; set; } = 1.0;

    [JsonPropertyName("digitalVibrance")]
    public int DigitalVibrance { get; set; } = 50;

    public void Clamp(string? label = null)
    {
        Contrast = Math.Clamp(Contrast, 0, 100);
        DigitalVibrance = Math.Clamp(DigitalVibrance, 0, 100);

        var before = Gamma;
        Gamma = Math.Clamp(Gamma, GammaMin, GammaMax);
        if (Math.Abs(before - Gamma) > 0.0001)
        {
            var who = string.IsNullOrWhiteSpace(label) ? "gamma" : $"{label}.gamma";
            Console.WriteLine(
                $"  note: {who} clamped {before:0.00} → {Gamma:0.00} (allowed {GammaMin:0.00}–{GammaMax:0.00})");
        }
    }
}

[JsonSerializable(typeof(AppConfig))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal partial class AppConfigJsonContext : JsonSerializerContext;

internal readonly record struct ColorPreset(int ContrastPercent, double Gamma, int DigitalVibrancePercent);
