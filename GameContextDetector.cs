using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MiniTelex;

public enum OperatingMode
{
    /// <summary>
    /// Ngoài màn hình Desktop, trình duyệt (Chrome, Edge, Cốc Cốc), Zalo, Discord... (Khi Alt + Tab ra ngoài)
    /// -> Bật 100% Telex chuẩn như Unikey.
    /// </summary>
    DesktopTelex,

    /// <summary>
    /// Đang trong cửa sổ Game và điều khiển nhân vật (WASD, QWER, bắn súng, di chuyển)
    /// -> Bảo vệ tuyệt đối phím di chuyển/chiêu thức, không bao giờ gây khựng hay liệt nút.
    /// </summary>
    InGameCombat,

    /// <summary>
    /// Đang mở khung Chat trong Game (bằng phím Enter hoặc Click chuột vào ô chat)
    /// -> Bật Telex thông minh trong game.
    /// </summary>
    InGameChat
}

public sealed class AppConfig
{
    public bool Enabled { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool AutoCloseUnikey { get; set; } = true;
    public bool ShowFloatingHud { get; set; } = true;
    public bool EnterTogglesChat { get; set; } = true;
    public bool MouseClickChatEnabled { get; set; } = true;
    public int KeyHoldThresholdMs { get; set; } = 125;
    public int TypingCadenceMaxMs { get; set; } = 480;
    public List<string> CustomGameProcesses { get; set; } = new();
    public List<string> CustomDesktopProcesses { get; set; } = new();
}

public sealed class GameContextDetector
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int CURSOR_SHOWING = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    // Danh sách các ứng dụng Desktop/Chat/Trình duyệt phổ biến (luôn bật Full Telex khi Alt+Tab sang)
    private static readonly HashSet<string> KnownDesktopApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "chrome", "msedge", "firefox", "brave", "coccoc", "opera", "vivaldi",
        "zalo", "zalocall", "discord", "telegram", "messenger", "skype", "slack", "teams",
        "notepad", "wordpad", "winword", "excel", "powerpnt", "onenote", "outlook",
        "code", "devenv", "rider64", "idea64", "sublime_text", "notepad++",
        "cmd", "powershell", "pwsh", "windowsterminal", "taskmgr", "control",
        "spotify", "vlc", "potplayermini64", "obs64", "steamwebhelper", "epicgameslauncher",
        "riotclientux", "leagueclientux", "leagueclient", "minitelex"
    };

    // Danh sách các tựa game phổ biến (LMHT, TFT, Valorant, CS2, Genshin, PUBG, Dota 2, Naraka, GTA V...)
    private static readonly HashSet<string> KnownGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "league of legends",           // Liên Minh Huyền Thoại & Đấu Trường Chân Lý (TFT trong trận)
        "valorant-win64-shipping",     // Valorant
        "valorant",
        "cs2",                         // Counter-Strike 2
        "csgo",
        "genshinimpact",               // Genshin Impact (Quốc tế)
        "yuanshen",                    // Genshin Impact (TQ)
        "starrail",                    // Honkai: Star Rail
        "zenlesszonezero",             // Zenless Zone Zero
        "client-win64-shipping",       // Wuthering Waves / Unreal Games
        "dota2",                       // Dota 2
        "tslgame",                     // PUBG
        "narakabladePoint",            // Naraka: Bladepoint
        "eldenring",                   // Elden Ring
        "b1-win64-shipping",           // Black Myth: Wukong
        "overwatch",                   // Overwatch 2
        "r5apex",                      // Apex Legends
        "robloxplayerbeta",            // Roblox
        "javaw",                       // Minecraft Java
        "minecraft.windows",           // Minecraft Bedrock
        "gta5",                        // GTA V
        "fivem",                       // FiveM
        "deadlock",                    // Deadlock
        "palworld-win64-shipping",     // Palworld
        "oncehuman",                   // Once Human
        "deltaforceclient-win64-shipping", // Delta Force
        "crossfire",                   // Đột Kích
        "fconline",                    // FC Online (FIFA)
        "fc24",
        "fc25",
        "lostark",
        "pathofexile",
        "pathofexile_x64",
        "diablo iv",
        "witcher3",
        "cyberpunk2077",
        "helldivers2",
        "marvelrivals-win64-shipping"
    };

    // Danh sách Class Name cửa sổ đặc trưng của các Game Engine (hoạt động 100% kể cả khi Anti-Cheat chặn OpenProcess)
    private static readonly HashSet<string> KnownGameWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "RiotWindowClass",   // Liên Minh Huyền Thoại & Đấu Trường Chân Lý (TFT)
        "UnrealWindow",      // Valorant, PUBG, Naraka, Wuthering Waves, Black Myth: Wukong, Palworld, Delta Force, Marvel Rivals...
        "SDL_app",           // Counter-Strike 2 (CS2), Dota 2, Deadlock
        "UnityWndClass",     // Genshin Impact, Honkai: Star Rail, Zenless Zone Zero & mọi game build từ Unity
        "grcWindow",         // GTA V, FiveM
        "TankWindowClass",   // Overwatch 2
        "Respawn001",        // Apex Legends
        "GLFW30",            // Minecraft Java
        "LWJGL"              // Minecraft Java (cũ)
    };

    private static readonly string[] KnownGameTitleKeywords =
    {
        "VALORANT",
        "League of Legends",
        "Counter-Strike 2",
        "Genshin Impact",
        "Honkai: Star Rail",
        "Zenless Zone Zero",
        "Wuthering Waves",
        "Dota 2",
        "PUBG",
        "Overwatch",
        "Apex Legends",
        "NARAKA",
        "ELDEN RING",
        "Roblox",
        "Minecraft"
    };

    private readonly AppConfig _config;
    private readonly string _configPath;
    private uint _currentThreadId;

    public string CurrentProcessName { get; private set; } = "unknown";
    public string CurrentWindowTitle { get; private set; } = "";
    public string CurrentWindowClassName { get; private set; } = "";
    public bool IsCurrentWindowGame { get; private set; }
    public IntPtr CurrentWindowHandle { get; private set; }

    public GameContextDetector(AppConfig config, string configPath)
    {
        _config = config;
        _configPath = configPath;
    }

    public static AppConfig LoadConfig(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                    return cfg;
            }
        }
        catch
        {
            // Ignore malformed config and use default
        }
        return new AppConfig();
    }

    public void SaveConfig()
    {
        try
        {
            var opts = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, opts));
        }
        catch
        {
            // Ignore write error
        }
    }

    /// <summary>
    /// Kiểm tra cửa sổ đang active hiện tại (phát hiện tức thì khi người dùng Alt + Tab).
    /// Tối ưu cache theo hwnd để tránh gọi OpenProcess trên mỗi lần bấm phím (tránh Windows timeout gỡ hook).
    /// Trả về true nếu vừa có sự thay đổi cửa sổ hoặc trạng thái Game/Desktop.
    /// </summary>
    public bool RefreshActiveWindow()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return false;

        // Nếu vẫn đang ở cùng 1 cửa sổ hwnd:
        // Chỉ kiểm tra nhanh đối với Unity Editor (chuyển qua lại giữa GameView và Inspector)
        // hoặc nếu cửa sổ hiện tại chưa phải Desktop App đã biết mà con trỏ chuột vừa ẩn đi (vào 3D gameplay)
        if (hwnd == CurrentWindowHandle)
        {
            if (IsUnityEditorWindow(CurrentProcessName, CurrentWindowClassName))
            {
                bool unityInPlay = IsUnityEditorInPlayMode(hwnd, _currentThreadId);
                if (unityInPlay != IsCurrentWindowGame)
                {
                    IsCurrentWindowGame = unityInPlay;
                    return true;
                }
            }
            return false;
        }

        CurrentWindowHandle = hwnd;
        _currentThreadId = GetWindowThreadProcessId(hwnd, out uint pid);
        string procName = GetProcessNameSafe(pid);
        string title = GetWindowTitleSafe(hwnd);
        string className = GetWindowClassNameSafe(hwnd);

        bool isGame = DetermineIfGame(hwnd, _currentThreadId, procName, title, className);

        CurrentProcessName = procName;
        CurrentWindowTitle = title;
        CurrentWindowClassName = className;
        IsCurrentWindowGame = isGame;
        return true;
    }

    private static bool IsUnityEditorWindow(string procName, string className) =>
        string.Equals(procName, "Unity", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(className, "UnityContainerWndClass", StringComparison.OrdinalIgnoreCase);

    private bool DetermineIfGame(IntPtr hwnd, uint threadId, string procName, string title, string className)
    {
        // 1. Ưu tiên danh sách người dùng tự cấu hình
        if (!string.IsNullOrWhiteSpace(procName) && procName != "unknown")
        {
            foreach (string customDesktop in _config.CustomDesktopProcesses)
            {
                if (string.Equals(customDesktop, procName, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            foreach (string customGame in _config.CustomGameProcesses)
            {
                if (string.Equals(customGame, procName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        // 2. Nhận diện Unity Editor riêng biệt (Play Mode vs Edit Mode)
        if (IsUnityEditorWindow(procName, className))
        {
            return IsUnityEditorInPlayMode(hwnd, threadId);
        }

        // 3. Nếu là ứng dụng Desktop/Trình duyệt/Chat quen thuộc (Chrome, Zalo, Discord...) -> Chắc chắn KHÔNG phải game
        if (!string.IsNullOrWhiteSpace(procName) && KnownDesktopApps.Contains(procName))
            return false;

        // 4. Nhận diện theo Class Name của Game Engine (hoạt động 100% kể cả khi Riot Vanguard / Anti-Cheat chặn đọc tên tiến trình!)
        if (!string.IsNullOrWhiteSpace(className) && KnownGameWindowClasses.Contains(className))
            return true;

        // 5. Nhận diện theo tên tiến trình đã biết (LMHT, TFT, Valorant, CS2, Genshin...)
        if (!string.IsNullOrWhiteSpace(procName) && procName != "unknown")
        {
            if (KnownGameProcesses.Contains(procName))
                return true;

            if (procName.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase) ||
                procName.Contains("genshin", StringComparison.OrdinalIgnoreCase) ||
                procName.Contains("valorant", StringComparison.OrdinalIgnoreCase) ||
                procName.Contains("league of legends", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // 6. Nhận diện dự phòng theo tiêu đề cửa sổ (khi tiến trình bị anti-cheat ẩn thành "unknown")
        if (!string.IsNullOrWhiteSpace(title))
        {
            foreach (string kw in KnownGameTitleKeywords)
            {
                if (title.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        // 7. Tự động phát hiện mọi tựa game khác:
        // Cửa sổ Fullscreen/Borderless Fullscreen HOẶC con trỏ chuột đang bị ẩn (game 3D)
        if (IsWindowFullscreenOrBorderless(hwnd) || !IsMouseCursorVisible())
            return true;

        return false;
    }

    private static bool IsUnityEditorInPlayMode(IntPtr hwnd, uint threadId)
    {
        try
        {
            var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            if (GetGUIThreadInfo(threadId, ref gti) && gti.hwndFocus != IntPtr.Zero)
            {
                string focusTitle = GetWindowTitleSafe(gti.hwndFocus);
                if (focusTitle.Contains("GameView", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (!IsMouseCursorVisible())
                return true;

            if (IsWindowFullscreenOrBorderless(hwnd))
                return true;
        }
        catch
        {
            // Ignore
        }
        return false;
    }

    private static bool IsMouseCursorVisible()
    {
        try
        {
            var pci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (GetCursorInfo(ref pci))
                return (pci.flags & CURSOR_SHOWING) != 0;
        }
        catch
        {
            // Ignore
        }
        return true;
    }

    private static string GetWindowClassNameSafe(IntPtr hwnd)
    {
        try
        {
            var sb = new StringBuilder(256);
            if (GetClassName(hwnd, sb, sb.Capacity) > 0)
                return sb.ToString();
        }
        catch
        {
            // Ignore
        }
        return "";
    }

    private static bool IsWindowFullscreenOrBorderless(IntPtr hwnd)
    {
        try
        {
            if (!GetWindowRect(hwnd, out RECT winRect))
                return false;

            IntPtr hMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (hMonitor == IntPtr.Zero)
                return false;

            MONITORINFO mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMonitor, ref mi))
                return false;

            int winW = winRect.Right - winRect.Left;
            int winH = winRect.Bottom - winRect.Top;
            int monW = mi.rcMonitor.Right - mi.rcMonitor.Left;
            int monH = mi.rcMonitor.Bottom - mi.rcMonitor.Top;

            if (monW <= 0 || monH <= 0)
                return false;

            // Kiểm tra cửa sổ có phủ toàn màn hình không
            bool coversMonitor = winW >= monW && winH >= monH &&
                                 Math.Abs(winRect.Left - mi.rcMonitor.Left) <= 2 &&
                                 Math.Abs(winRect.Top - mi.rcMonitor.Top) <= 2;

            if (!coversMonitor)
                return false;

            int style = GetWindowLong(hwnd, GWL_STYLE);
            bool hasStandardFrame = (style & (WS_CAPTION | WS_THICKFRAME)) == (WS_CAPTION | WS_THICKFRAME);
            return !hasStandardFrame;
        }
        catch
        {
            return false;
        }
    }

    private static string GetProcessNameSafe(uint pid)
    {
        if (pid == 0)
            return "unknown";

        // Dùng Win32 OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) + QueryFullProcessImageName:
        // Nhanh hơn Process.GetProcessById() hàng trăm lần và đọc được cả tiến trình chạy quyền Admin!
        IntPtr hProc = IntPtr.Zero;
        try
        {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                var sb = new StringBuilder(512);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0)
                {
                    return Path.GetFileNameWithoutExtension(sb.ToString());
                }
            }
        }
        catch
        {
            // Fallback below
        }
        finally
        {
            if (hProc != IntPtr.Zero)
                CloseHandle(hProc);
        }

        return "unknown";
    }

    private static string GetWindowTitleSafe(IntPtr hwnd)
    {
        try
        {
            var sb = new StringBuilder(256);
            if (GetWindowText(hwnd, sb, sb.Capacity) > 0)
                return sb.ToString();
        }
        catch
        {
            // Ignore
        }
        return "";
    }

    /// <summary>
    /// Tự động đóng Unikey / EVKey đang chạy ngầm để tránh xung đột hai bộ gõ cùng lúc.
    /// </summary>
    public static int CloseConflictingImes()
    {
        int closedCount = 0;
        string[] conflictingNames = { "UniKeyNT", "UniKey", "EVKey64", "EVKey32" };
        foreach (string name in conflictingNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                foreach (var p in procs)
                {
                    try
                    {
                        p.Kill();
                        closedCount++;
                    }
                    catch
                    {
                        // Nếu Unikey đang chạy quyền Admin mà MiniTelex chưa chạy Admin thì bỏ qua
                    }
                }
            }
            catch
            {
                // Ignore
            }
        }
        return closedCount;
    }

    public static bool IsConflictingImeRunning(out string imeName)
    {
        imeName = "";
        string[] conflictingNames = { "UniKeyNT", "UniKey", "EVKey64", "EVKey32" };
        foreach (string name in conflictingNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                if (procs.Length > 0)
                {
                    imeName = name;
                    return true;
                }
            }
            catch
            {
                // Ignore
            }
        }
        return false;
    }

    public static void SetStartupWithWindows(bool enable)
    {
        const string runKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string appName = "MiniTelex";
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKeyPath, writable: true);
            if (key == null) return;

            if (enable)
            {
                string preferredExe = @"D:\App\MiniTelex\MiniTelex.exe";
                if (!File.Exists(preferredExe))
                {
                    preferredExe = Environment.ProcessPath ?? preferredExe;
                }
                key.SetValue(appName, $"\"{preferredExe}\"");
            }
            else
            {
                key.DeleteValue(appName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry errors
        }
    }
}
