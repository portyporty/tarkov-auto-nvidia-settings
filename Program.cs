using System.Diagnostics;
using System.Runtime.InteropServices;

/// <summary>
/// Applies NVIDIA desktop color presets when Escape From Tarkov runs, then restores defaults.
/// User knobs live in config.json next to the exe — no rebuild needed to change values.
/// </summary>
internal static class Program
{
    private static AppConfig _cfg = null!;
    private static bool _tarkovActive;
    private static bool? _gamePresetApplied;
    private static volatile bool _exitRequested;
    private const int FocusPollMs = 100;

    private static int Main(string[] args)
    {
        _cfg = AppConfig.Load();

        if (args.Length is 1 && args[0].Equals("--reset", StringComparison.OrdinalIgnoreCase))
            return ResetAndExit();

        if (args.Length >= 1 && args[0].Equals("--session", StringComparison.OrdinalIgnoreCase))
        {
            string? launcherPath = _cfg.LauncherPath;
            string? forceMode = null;
            var gameOnly = _cfg.GameOnly;
            var hideConsole = _cfg.HideConsole;
            var startInTray = _cfg.StartInTray;
            for (var i = 1; i < args.Length; i++)
            {
                if (args[i].Equals("--launcher", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    launcherPath = args[++i];
                else if (args[i].Equals("--steam", StringComparison.OrdinalIgnoreCase))
                    forceMode = "steam";
                else if (args[i].Equals("--bsg", StringComparison.OrdinalIgnoreCase))
                    forceMode = "bsg";
                else if (args[i].Equals("--game-only", StringComparison.OrdinalIgnoreCase))
                    gameOnly = true;
                else if (args[i].Equals("--hidden", StringComparison.OrdinalIgnoreCase))
                {
                    hideConsole = true;
                    startInTray = false;
                }
                else if (args[i].Equals("--show-console", StringComparison.OrdinalIgnoreCase))
                {
                    hideConsole = false;
                    startInTray = false;
                }
                else if (args[i].Equals("--tray", StringComparison.OrdinalIgnoreCase))
                    startInTray = true;
            }

            _exitRequested = false;
            TrayIconController? trayController = null;
            if (startInTray)
            {
                trayController = StartTrayController();
            }
            else if (hideConsole)
            {
                HideConsoleWindow();
            }

            try
            {
                return RunSession(launcherPath, forceMode, startLauncherIfNeeded: !gameOnly,
                    exitWhenBothClosed: true, gameOnly: gameOnly);
            }
            finally
            {
                trayController?.Dispose();
            }
        }

        if (args.Length is 1 && args[0].Equals("--watch", StringComparison.OrdinalIgnoreCase))
        {
            _exitRequested = false;
            TrayIconController? trayController = null;
            if (_cfg.StartInTray)
                trayController = StartTrayController();
            else if (_cfg.HideConsole)
                HideConsoleWindow();

            try
            {
                return RunSession(null, null, startLauncherIfNeeded: false, exitWhenBothClosed: false, gameOnly: true);
            }
            finally
            {
                trayController?.Dispose();
            }
        }

        if (args.Length >= 2 && args[0].Equals("--apply", StringComparison.OrdinalIgnoreCase))
        {
            return args[1].ToLowerInvariant() switch
            {
                "tarkov" or "game" => ApplyAndExit(_cfg.GamePreset, "Game", Parts.All),
                "default" or "defaults" => ApplyAndExit(_cfg.DefaultPreset, "Default", Parts.All),
                "cg-tarkov" or "cg-game" => ApplyAndExit(_cfg.GamePreset, "Game CG only", Parts.ContrastGamma),
                "cg-default" => ApplyAndExit(_cfg.DefaultPreset, "Default CG only", Parts.ContrastGamma),
                "dv-tarkov" or "dv-game" => ApplyAndExit(_cfg.GamePreset, "Game DV only", Parts.DigitalVibrance),
                "dv-default" => ApplyAndExit(_cfg.DefaultPreset, "Default DV only", Parts.DigitalVibrance),
                _ => Usage()
            };
        }

        return Usage();
    }

    private static TrayIconController? StartTrayController()
    {
        var tray = new TrayIconController(() => _exitRequested = true);
        try
        {
            tray.Start();
            Console.WriteLine("Tray icon ready — double-click it to show the console.");
            HideConsoleWindow(detachIfSoleProcess: false);
            return tray;
        }
        catch (Exception ex)
        {
            tray.Dispose();
            Console.Error.WriteLine($"Tray icon could not start: {ex.Message}");
            Console.Error.WriteLine("Continuing with the console visible.");
            return null;
        }
    }

    private static int RunSession(string? launcherPath, string? forceMode, bool startLauncherIfNeeded, bool exitWhenBothClosed, bool gameOnly)
    {
        var game = _cfg.GameProcess;
        var launcher = _cfg.LauncherProcess;
        var g = _cfg.Game;
        var d = _cfg.Default;
        var mode = forceMode ?? _cfg.LaunchMode;
        var steamMode = mode is "steam";

        Console.WriteLine("TarkovNvColor — session mode");
        Console.WriteLine($"  Config: {AppConfig.ResolvedPath}");
        if (gameOnly)
        {
            Console.WriteLine("  Mode: game-only (ignore launcher / Steam — colors follow EscapeFromTarkov only)");
        }
        else
        {
            Console.WriteLine($"  Launch mode: {mode} (Steam AppId {_cfg.SteamAppId})");
        }

        Console.WriteLine($"  Game preset:     C{g.Contrast}%  G{g.Gamma:0.00}  DV{g.DigitalVibrance}%");
        Console.WriteLine($"  Default preset:  C{d.Contrast}%  G{d.Gamma:0.00}  DV{d.DigitalVibrance}%");
        Console.WriteLine($"  Focus-only colors: {(_cfg.FocusOnly ? "on" : "off")} (focusOnly in config.json)");
        if (_cfg.FocusOnly)
            Console.WriteLine($"  Foreground check: every {FocusPollMs}ms while the game runs");
        if (gameOnly)
        {
            Console.WriteLine($"  1) Wait for {game}.exe (launcher ignored)");
            Console.WriteLine("  2) Game running → game colors");
            Console.WriteLine("  3) Game closes → default colors, then exit");
        }
        else
        {
            Console.WriteLine($"  1) Start BSG launcher or Steam Tarkov → we stay alive");
            Console.WriteLine($"  2) Play → {game}.exe → game colors");
            Console.WriteLine($"  3) Game closes → default colors");
            Console.WriteLine($"  4) BSG: exit when launcher+game closed | Steam: wait up to {_cfg.LauncherReturnGraceMs / 1000.0:0.#}s for BSG after EFT closes");
        }

        Console.WriteLine($"  Session poll: every {_cfg.PollMs / 1000.0:0.#}s outside the game-focus loop.\n");

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            _exitRequested = true;
            Log("Exit requested — restoring default colors.");
        };

        if (!gameOnly && startLauncherIfNeeded && !IsProcessRunning(game))
        {
            var started = TryStartSessionHost(mode, launcherPath, launcher, out steamMode);
            if (!started)
                return 1;
        }
        else if (!gameOnly && IsProcessRunning(launcher))
        {
            Console.WriteLine($"{launcher} already running — attaching.");
        }
        else if (IsProcessRunning(game))
        {
            Console.WriteLine($"{game} already running — attaching.");
        }
        else if (gameOnly || !exitWhenBothClosed)
        {
            Console.WriteLine($"Waiting for {game}.exe (launcher ignored).");
        }

        if (!gameOnly)
        {
            for (var i = 0; i < 40 && startLauncherIfNeeded &&
                            !IsProcessRunning(launcher) &&
                            !IsProcessRunning("steam") &&
                            !IsProcessRunning(game); i++)
                Thread.Sleep(250);
        }

        _tarkovActive = IsProcessRunning(game);
        var gameWasObserved = _tarkovActive;
        _gamePresetApplied = null;
        try
        {
            if (_tarkovActive)
            {
                var useGamePreset = !_cfg.FocusOnly || IsGameForeground(game);
                Apply(useGamePreset ? _cfg.GamePreset : _cfg.DefaultPreset, Parts.All);
                _gamePresetApplied = useGamePreset;
                Log(_cfg.FocusOnly
                    ? useGamePreset ? "EFT is foreground → game preset" : "EFT is in background → default preset"
                    : "Game already running → game preset");
            }
            else if (!gameOnly)
            {
                Apply(_cfg.DefaultPreset, Parts.All);
                _gamePresetApplied = false;
                Log("waiting for Play → default");
            }
            else
            {
                Log("game-only: desktop unchanged until game starts");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        var nextPresetApplyAttemptUtc = DateTime.MinValue;
        DateTime? launcherReturnDeadlineUtc = null;
        while (true)
        {
            if (_exitRequested)
            {
                if (_gamePresetApplied != false)
                {
                    try
                    {
                        Apply(_cfg.DefaultPreset, Parts.All);
                        _gamePresetApplied = false;
                    }
                    catch { /* best effort on user-requested exit */ }
                }
                Log("Session stopped; default colors restored.");
                return 0;
            }

            var launcherUp = IsProcessRunning(launcher);
            var steamUp = IsProcessRunning("steam");
            var gameUp = IsProcessRunning(game);
            var gameClosedThisIteration = false;

            if (gameUp && !_tarkovActive)
            {
                _tarkovActive = true;
                gameWasObserved = true;
                launcherReturnDeadlineUtc = null;
                Log("Game process started.");
            }
            else if (!gameUp && _tarkovActive)
            {
                _tarkovActive = false;
                gameClosedThisIteration = true;
                Log("Game process closed.");
                if (_gamePresetApplied == true)
                    nextPresetApplyAttemptUtc = DateTime.MinValue;
            }

            bool? desiredGamePreset = null;
            if (gameUp)
                desiredGamePreset = !_cfg.FocusOnly || IsGameForeground(game);
            else if (_gamePresetApplied.HasValue)
                desiredGamePreset = false;

            if (desiredGamePreset.HasValue && desiredGamePreset != _gamePresetApplied &&
                DateTime.UtcNow >= nextPresetApplyAttemptUtc)
            {
                try
                {
                    var useGamePreset = desiredGamePreset.Value;
                    Apply(useGamePreset ? _cfg.GamePreset : _cfg.DefaultPreset, Parts.All);
                    _gamePresetApplied = useGamePreset;
                    nextPresetApplyAttemptUtc = DateTime.MinValue;

                    if (_cfg.FocusOnly)
                        Log(useGamePreset ? "EFT focused → game preset" : "EFT lost focus → default preset");
                    else
                        Log(useGamePreset ? "Game started → game preset" : "Game closed → default preset");
                }
                catch (Exception ex)
                {
                    nextPresetApplyAttemptUtc = DateTime.UtcNow.AddMilliseconds(Math.Max(_cfg.PollMs, 500));
                    Log(desiredGamePreset.Value
                        ? $"apply failed: {ex.Message}"
                        : $"restore failed: {ex.Message}");
                }
            }

            if (gameClosedThisIteration && exitWhenBothClosed && gameOnly)
            {
                Log("game-only: game closed → exiting.");
                return 0;
            }

            if (exitWhenBothClosed && steamMode && gameWasObserved && !_tarkovActive && !gameUp)
            {
                if (launcherUp)
                {
                    launcherReturnDeadlineUtc = null;
                }
                else
                {
                    if (!launcherReturnDeadlineUtc.HasValue)
                    {
                        launcherReturnDeadlineUtc = DateTime.UtcNow.AddMilliseconds(_cfg.LauncherReturnGraceMs);
                        Log($"No {launcher} detected; waiting up to {_cfg.LauncherReturnGraceMs / 1000.0:0.#}s before ending the Steam session.");
                    }

                    if (DateTime.UtcNow >= launcherReturnDeadlineUtc.Value)
                    {
                        if (IsProcessRunning(launcher) || IsProcessRunning(game))
                        {
                            launcherReturnDeadlineUtc = null;
                        }
                        else
                        {
                            Log($"{launcher} did not return; Steam session ending.");
                            return 0;
                        }
                    }

                    if (launcherReturnDeadlineUtc.HasValue)
                    {
                        Thread.Sleep(Math.Min(_cfg.PollMs, 500));
                        continue;
                    }
                }
            }

            if (gameOnly)
            {
                Thread.Sleep(_cfg.FocusOnly && gameUp ? FocusPollMs : _cfg.PollMs);
                continue;
            }

            if (exitWhenBothClosed && !steamMode && !launcherUp && !gameUp)
            {
                if (_gamePresetApplied != false)
                {
                    try
                    {
                        Apply(_cfg.DefaultPreset, Parts.All);
                        _gamePresetApplied = false;
                    }
                    catch { /* ignore */ }
                }
                Log("launcher + game both closed → session end, exiting.");
                return 0;
            }

            if (exitWhenBothClosed && steamMode && !gameWasObserved &&
                !_tarkovActive && !gameUp && !steamUp && !launcherUp)
            {
                Thread.Sleep(_cfg.PollMs);
                if (!IsProcessRunning("steam") && !IsProcessRunning(game) && !IsProcessRunning(launcher))
                {
                    if (_gamePresetApplied != false)
                    {
                        try
                        {
                            Apply(_cfg.DefaultPreset, Parts.All);
                            _gamePresetApplied = false;
                        }
                        catch { /* ignore */ }
                    }
                    Log("Steam not running and game never started → exiting.");
                    return 0;
                }
            }

            Thread.Sleep(_cfg.FocusOnly && gameUp ? FocusPollMs : _cfg.PollMs);
        }
    }

    /// <summary>Starts BSG and/or Steam Tarkov depending on launchMode.</summary>
    private static bool TryStartSessionHost(string mode, string? launcherPath, string launcherName, out bool steamMode)
    {
        steamMode = false;

        if (mode is "steam")
        {
            steamMode = true;
            return TryLaunchSteamTarkov();
        }

        if (IsProcessRunning(launcherName))
        {
            Console.WriteLine($"{launcherName} already running — attaching.");
            return true;
        }

        if (mode is "bsg")
        {
            launcherPath ??= FindBsgLauncher();
            if (launcherPath is null || !File.Exists(launcherPath))
            {
                Console.Error.WriteLine(
                    $"{launcherName}.exe not found. Set launcherPath in config.json, pass --launcher, or use launchMode \"steam\" / --steam.");
                return false;
            }

            Console.WriteLine($"Starting BSG launcher: {launcherPath}");
            Process.Start(new ProcessStartInfo(launcherPath) { UseShellExecute = true });
            return true;
        }

        // auto: prefer BSG, fall back to Steam
        launcherPath ??= FindBsgLauncher();
        if (launcherPath is not null && File.Exists(launcherPath))
        {
            Console.WriteLine($"Starting BSG launcher: {launcherPath}");
            Process.Start(new ProcessStartInfo(launcherPath) { UseShellExecute = true });
            return true;
        }

        Console.WriteLine("BSG launcher not found — trying Steam Tarkov...");
        steamMode = true;
        if (TryLaunchSteamTarkov())
            return true;

        Console.Error.WriteLine("""
            Could not start BSG launcher or Steam Tarkov.

              BSG: set launcherPath in config.json
                   or: TarkovNvColor.exe --session --launcher "C:\path\BsgLauncher.exe"

              Steam: install Steam + Escape From Tarkov (AppId 3932890)
                     or set "launchMode": "steam" in config.json
                     or: TarkovNvColor.exe --session --steam
            """);
        return false;
    }

    private static bool TryLaunchSteamTarkov()
    {
        var url = $"steam://rungameid/{_cfg.SteamAppId}";
        try
        {
            Console.WriteLine($"Starting Steam Tarkov: {url}");
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Steam launch failed: {ex.Message}");
            var steamExe = FindSteamExe();
            if (steamExe is null)
                return false;

            try
            {
                Console.WriteLine($"Retry via steam.exe -applaunch {_cfg.SteamAppId}");
                Process.Start(new ProcessStartInfo(steamExe, $"-applaunch {_cfg.SteamAppId}")
                {
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex2)
            {
                Console.Error.WriteLine($"steam.exe launch failed: {ex2.Message}");
                return false;
            }
        }
    }

    private static string? FindSteamExe()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var path = key?.GetValue("SteamPath") as string
                       ?? key?.GetValue("SteamExe") as string;
            if (!string.IsNullOrWhiteSpace(path))
            {
                var exe = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? path
                    : Path.Combine(path.Replace('/', '\\'), "steam.exe");
                if (File.Exists(exe))
                    return exe;
            }
        }
        catch
        {
            // ignore
        }

        foreach (var c in new[]
                 {
                     @"C:\Program Files (x86)\Steam\steam.exe",
                     @"C:\Program Files\Steam\steam.exe",
                 })
        {
            if (File.Exists(c))
                return c;
        }

        return null;
    }

    private static bool IsProcessRunning(string name)
    {
        try
        {
            return Process.GetProcessesByName(name).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsGameForeground(string gameProcess)
    {
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero)
            return false;

        _ = GetWindowThreadProcessId(foregroundWindow, out var foregroundProcessId);
        if (foregroundProcessId == 0 || foregroundProcessId > int.MaxValue)
            return false;

        try
        {
            using var process = Process.GetProcessById((int)foregroundProcessId);
            return string.Equals(process.ProcessName, gameProcess, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            // The foreground window can disappear between lookup and process inspection.
            return false;
        }
    }

    private static string? FindBsgLauncher()
    {
        if (!string.IsNullOrWhiteSpace(_cfg.LauncherPath) && File.Exists(_cfg.LauncherPath))
            return _cfg.LauncherPath;

        var candidates = new[]
        {
            @"C:\Battlestate Games\BsgLauncher\BsgLauncher.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Battlestate Games", "BsgLauncher", "BsgLauncher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Battlestate Games", "BsgLauncher", "BsgLauncher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Battlestate Games", "BsgLauncher", "BsgLauncher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Battlestate Games", "BsgLauncher", "BsgLauncher.exe"),
        };

        foreach (var c in candidates)
        {
            if (File.Exists(c))
                return c;
        }

        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                 })
        {
            if (!Directory.Exists(root))
                continue;

            foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                try
                {
                    var fileName = Path.GetFileName(lnk);
                    if (fileName.Contains("Epic", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var interesting =
                        fileName.Contains("Battle", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Contains("Tarkov", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Contains("Bsg", StringComparison.OrdinalIgnoreCase);
                    if (!interesting)
                        continue;

                    var target = ReadShortcutTarget(lnk);
                    if (target is not null &&
                        target.EndsWith("BsgLauncher.exe", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(target))
                        return target;
                }
                catch
                {
                    // ignore bad shortcuts
                }
            }
        }

        return null;
    }

    private static string? ReadShortcutTarget(string lnkPath)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null)
            return null;

        var shell = Activator.CreateInstance(type);
        if (shell is null)
            return null;

        var create = type.GetMethod("CreateShortcut");
        if (create is null)
            return null;

        var shortcut = create.Invoke(shell, [lnkPath]);
        if (shortcut is null)
            return null;

        var targetProp = shortcut.GetType().GetProperty("TargetPath");
        var target = targetProp?.GetValue(shortcut) as string;
        return string.IsNullOrWhiteSpace(target) ? null : target;
    }

    private static int ResetAndExit()
    {
        try
        {
            NvidiaDesktopColor.Apply(brightnessPercent: 50, contrastPercent: 50, gamma: 1.00);
            Console.WriteLine("  OK  contrast/gamma → NVIDIA neutral (50 / 1.00)");
            NvidiaDvc.SetDigitalVibrancePercent(50);
            Console.WriteLine("  OK  digital vibrance → 50%");
            Console.WriteLine();
            Console.WriteLine("Clean baseline. Test with --apply game / --apply default");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Reset failed: {ex.Message}");
            return 1;
        }
    }

    private static int ApplyAndExit(ColorPreset preset, string label, Parts parts)
    {
        try
        {
            Console.WriteLine($"Config: {AppConfig.ResolvedPath}");
            Apply(preset, parts);
            Console.WriteLine($"Applied {label}.");
            if (parts.HasFlag(Parts.ContrastGamma))
                Console.WriteLine($"  contrast {preset.ContrastPercent}%  gamma {preset.Gamma:0.00}");
            if (parts.HasFlag(Parts.DigitalVibrance))
                Console.WriteLine($"  digital vibrance {preset.DigitalVibrancePercent}%");
            else if (parts == Parts.ContrastGamma)
                Console.WriteLine("  (DV not changed — this is CG-only)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Apply failed: {ex.Message}");
            return 1;
        }
    }

    private static void Apply(ColorPreset preset, Parts parts)
    {
        string? cgErr = null, dvErr = null;

        if (parts.HasFlag(Parts.ContrastGamma))
        {
            try
            {
                NvidiaDesktopColor.Apply(_cfg.BrightnessPercent, preset.ContrastPercent, preset.Gamma);
                Console.WriteLine($"  OK  contrast/gamma (NVIDIA formula → C{preset.ContrastPercent} G{preset.Gamma:0.00})");
            }
            catch (Exception ex)
            {
                cgErr = ex.Message;
                Console.WriteLine($"  FAIL contrast/gamma: {ex.Message}");
            }
        }

        if (parts.HasFlag(Parts.DigitalVibrance))
        {
            try
            {
                NvidiaDvc.SetDigitalVibrancePercent(preset.DigitalVibrancePercent);
                Console.WriteLine("  OK  digital vibrance (NVAPI)");
            }
            catch (Exception ex)
            {
                dvErr = ex.Message;
                Console.WriteLine($"  FAIL digital vibrance: {ex.Message}");
            }
        }

        if (cgErr is not null && (parts == Parts.ContrastGamma || dvErr is not null))
            throw new InvalidOperationException(cgErr);
        if (dvErr is not null && parts == Parts.DigitalVibrance)
            throw new InvalidOperationException(dvErr);
        if (cgErr is not null && dvErr is not null)
            throw new InvalidOperationException($"CG: {cgErr} | DV: {dvErr}");
    }

    private static void Log(string msg) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {msg}");

    /// <summary>
    /// Once hidden there is no Ctrl+C: killing the process from Task Manager leaves the game
    /// preset applied, so the user has to run --reset. Only used for long-running modes.
    /// </summary>
    private static void HideConsoleWindow(bool detachIfSoleProcess = true)
    {
        try
        {
            var handle = GetConsoleWindow();
            if (handle != IntPtr.Zero)
            {
                // Windows Terminal draws the window you see. GetConsoleWindow() is only
                // the PseudoConsoleWindow behind it, so hiding that handle leaves Terminal open.
                var parent = GetParent(handle);
                if (parent != IntPtr.Zero)
                    ShowWindow(parent, SwHide);
                ShowWindow(handle, SwHide);
            }

            // Shortcut / double-click: this process owns the console. Detach so Terminal exits.
            // A .bat still has cmd attached; keep that console and only leave the window hidden.
            var ids = new uint[16];
            var attached = GetConsoleProcessList(ids, (uint)ids.Length);
            if (detachIfSoleProcess && attached == 1)
                FreeConsole();
        }
        catch
        {
            // no console to hide (already detached) — keep running
        }
    }

    internal static void HideConsoleFromTray() => HideConsoleWindow(detachIfSoleProcess: false);

    internal static void ShowConsoleFromTray()
    {
        try
        {
            var handle = GetConsoleWindow();
            if (handle == IntPtr.Zero)
                return;

            var parent = GetParent(handle);
            if (parent != IntPtr.Zero)
                ShowWindow(parent, SwRestore);
            ShowWindow(handle, SwShow);
        }
        catch
        {
            // Best effort; console may have been detached by the host.
        }
    }

    private const int SwHide = 0;
    private const int SwShow = 5;
    private const int SwRestore = 9;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private static int Usage()
    {
        var g = _cfg.Game;
        var d = _cfg.Default;
        Console.WriteLine($"""
            TarkovNvColor

              Edit presets in config.json (next to the exe) — no rebuild needed.
              Current game:    C{g.Contrast}%  G{g.Gamma:0.00}  DV{g.DigitalVibrance}%
              Current default: C{d.Contrast}%  G{d.Gamma:0.00}  DV{d.DigitalVibrance}%
              Launch mode:     {_cfg.LaunchMode} (steam AppId {_cfg.SteamAppId})
              Start in tray:   {(_cfg.StartInTray ? "on" : "off")} ("startInTray" in config.json)
              Hide console:    {(_cfg.HideConsole ? "on" : "off")} ("hideConsole" in config.json)
              Focus-only:      {(_cfg.FocusOnly ? "on" : "off")} ("focusOnly" in config.json)

              --session [--steam | --bsg | --game-only] [--hidden | --show-console | --tray]
                        [--launcher "C:\path\BsgLauncher.exe"]
                  Start BSG/Steam or game-only watch; restore colors; exit.

              --session --game-only
                  Ignore launcher. Colors only while EscapeFromTarkov.exe runs.

              Set "focusOnly": true in config.json to use game colors only while EFT is foreground.

              --session --hidden
                  No console window. Stop it from Task Manager, then --reset.

              --session --steam --tray
                  Start with a tray icon. Double-click to show the console; use its menu to exit.

              Set "startInTray": false in config.json, or use --show-console, to start visibly.

              --apply game | default
              --apply cg-game | cg-default | dv-game | dv-default
              --reset
              --watch   (forever; prefer --session)
            """);
        return 1;
    }

    [Flags]
    private enum Parts
    {
        ContrastGamma = 1,
        DigitalVibrance = 2,
        All = ContrastGamma | DigitalVibrance
    }
}
