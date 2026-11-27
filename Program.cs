using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TerrariaFpsUnlock
{
    internal static class Program
    {
        const double TickTime = 0.01666666753590107;   // Main.TARGET_FRAME_TIME (1/60 s)
        const float TeleportDistance = 200f;           // local player: jumps larger than this in one tick are not interpolated
        const int MaxDrawsWithoutTick = 12;            // more draws than this without a tick (paused game): counters are left alone

        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint uPeriod);
        [DllImport("kernel32.dll")] static extern bool AllocConsole();
        [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);
        [DllImport("user32.dll")] static extern bool DeleteMenu(IntPtr hMenu, uint uPosition, uint uFlags);
        [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        // Settings chosen in the launcher window
        static readonly LauncherSettings cfg = new LauncherSettings();
        static bool wantVSync = true;
        static int targetFps;
        static long nextFrameTicks;
        static bool vsyncApplyPending = true;

        static StreamWriter logWriter;
        static Type mainType;
        static FieldInfo skipField;
        static MethodInfo doUpdateMethod, doDrawMethod;
        static Assembly terrariaAsm;
        static bool patched;
        static readonly Dictionary<string, Assembly> cache = new Dictionary<string, Assembly>();

        // Shared interpolation state
        static FieldInfo fPlayers, fMyPlayer, fGameMenu, fNetMode, fCount, fAcc, fPos, fX, fY;
        static bool interpOk;
        static bool haveCount, ticked;
        static uint lastCountShared;
        static float alpha;

        // Local player
        static float prevX, prevY, lastX, lastY, realX, realY;
        static bool haveLast, applied, reportedError;
        static object appliedPlayer;

        // Other entities
        static readonly List<EntityGroup> groups = new List<EntityGroup>();
        static bool reportedEntityError;

        // Mouse at draw rate
        static FieldInfo fPiMouseX, fPiMouseY, fPiOrigX, fPiOrigY, fPiRaw, fRawX, fRawY;
        static FieldInfo fMainMouseX, fMainMouseY, fMainLastX, fMainLastY, fMainInstance;
        static PropertyInfo pUsingGamepad, pCursorMode, pIsActive, pStateX, pStateY;
        static MethodInfo mGetState;
        static bool mouseOk, mouseApplied, reportedMouseError;
        static int sPiX, sPiY, sOrigX, sOrigY, sMainX, sMainY, sLastX, sLastY;

        // Counters that advance once per drawn frame
        static readonly MethodInfo MarkTickMethod = typeof(Program).GetMethod("MarkTick", BindingFlags.NonPublic | BindingFlags.Static);
        static readonly MethodInfo GetVSyncMethod = typeof(Program).GetMethod("GetVSync", BindingFlags.NonPublic | BindingFlags.Static);
        static readonly MethodInfo VSyncCheckMethod = typeof(Program).GetMethod("VSyncCheck", BindingFlags.NonPublic | BindingFlags.Static);
        static uint tickSerial, lastTickSerial;
        static int markerCount, drawsSinceTick;
        static FieldInfo[] counterFields;
        static object[] counterSnap;
        static bool counterOk, counterRestore, reportedCounterError;

        static void EnableDpiAwareness()
        {
            try
            {
                if (Environment.OSVersion.Version.Major >= 6)
                {
                    try
                    {
                        SetProcessDpiAwareness(2); // PROCESS_PER_MONITOR_DPI_AWARE
                        return;
                    }
                    catch { }
                    SetProcessDPIAware();
                }
            }
            catch { }
        }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                bool hasSaved = LoadSettings();
                if (string.IsNullOrEmpty(cfg.Lang)) cfg.Lang = Loc.DetectDefault();
                Loc.Lang = cfg.Lang;

                string detected = ResolveTerrariaDir(cfg.GameDir);
                if (detected != null) cfg.GameDir = detected;

                // Separate our own flags from the arguments passed to the game
                bool forceUi = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
                List<string> gameArgs = new List<string>();
                foreach (string a in args)
                {
                    if (string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase)) forceUi = true;
                    else gameArgs.Add(a);
                }

                bool showUi = !hasSaved || !cfg.SkipWindow || forceUi || detected == null;
                if (showUi)
                {
                    using (LauncherForm form = new LauncherForm(cfg))
                    {
                        Application.Run(form);
                        if (!form.Launch) return 0;
                    }
                }

                SaveSettings();
                ApplyConsolePreference(cfg.ShowConsole);

                wantVSync = cfg.Mode != 2;
                targetFps = cfg.Mode == 2 ? cfg.FpsLimit : 0;
                Log("Terraria FPS Unlock " + LauncherForm.Version);
                Log("Mode: " + Describe());
                if (targetFps > 0) timeBeginPeriod(1);   // more precise Windows timer for the frame limiter

                string exe = Path.Combine(cfg.GameDir, "Terraria.exe");
                if (!File.Exists(exe))
                {
                    Fail("Terraria.exe not found in: " + cfg.GameDir);
                    return 1;
                }

                EnsureContentLink(cfg.GameDir);
                Environment.CurrentDirectory = cfg.GameDir;
                AppDomain.CurrentDomain.AssemblyResolve += ResolveDependency;

                Assembly asm = Assembly.LoadFrom(exe);
                terrariaAsm = asm;
                Type main = asm.GetType("Terraria.Main", true);
                mainType = main;

                // 1) Set SavePath before Main is initialized
                string saveDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Terraria");
                if (!gameArgs.Contains("-savedirectory"))
                {
                    gameArgs.Add("-savedirectory");
                    gameArgs.Add(saveDir);
                }
                Type programType = asm.GetType("Terraria.Program", true);
                FieldInfo savePathField = programType.GetField("SavePath", BindingFlags.Public | BindingFlags.Static);
                savePathField.SetValue(null, saveDir);
                Log("Save folder: " + saveDir);

                if (cfg.Mode != 3)
                {
                    // 2) Locate what we need (reflection only, nothing from the game is executed yet)
                    skipField = main.GetField("improvedSubtleFrameSkip", BindingFlags.Public | BindingFlags.Static);
                    doUpdateMethod = AccessTools.Method(main, "DoUpdate");
                    doDrawMethod = AccessTools.Method(main, "DoDraw");
                    if (skipField == null || doUpdateMethod == null)
                    {
                        Fail("Could not find improvedSubtleFrameSkip or DoUpdate. This launcher targets Terraria 1.4.6.1; the game may have been updated.");
                        return 1;
                    }

                    SetupInterpolation(asm, main);
                    SetupEntities(main);
                    SetupMouse(asm, main);
                    SetupCounters(main);

                    // 3) Patches are applied once the game is already running
                    EventInfo preload = main.GetEvent("OnEnginePreload", BindingFlags.Public | BindingFlags.Static);
                    if (preload == null)
                    {
                        Fail("Could not find the Main.OnEnginePreload event.");
                        return 1;
                    }
                    preload.AddEventHandler(null, (Action)ApplyPatches);
                    Log("Patches scheduled for when the game starts.");
                }
                else
                {
                    Log("Original mode: no patches applied.");
                }

                Log("Starting Terraria...");
                MethodInfo entry = asm.EntryPoint;
                object[] callArgs = entry.GetParameters().Length == 0 ? null : new object[] { gameArgs.ToArray() };
                entry.Invoke(null, callArgs);
                return 0;
            }
            catch (Exception ex)
            {
                Exception real = (ex as TargetInvocationException)?.InnerException ?? ex;
                Fail(real.ToString());
                return 1;
            }
        }

        // ---------- Logging and console ----------

        static void Log(string msg)
        {
            try { Console.WriteLine(msg); } catch { }
            try
            {
                if (logWriter == null)
                {
                    logWriter = new StreamWriter(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher.log"), false);
                    logWriter.AutoFlush = true;
                }
                lock (logWriter) logWriter.WriteLine(msg);
            }
            catch { }
        }

        static void Fail(string message)
        {
            Log("ERROR: " + message);
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log"),
                    DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
            }
            catch { }
            try { MessageBox.Show(message, "Terraria FPS Unlock", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
        }

        // Shows or hides the log console. With "Windows Application" output type there is no console by default.
        static void ApplyConsolePreference(bool show)
        {
            try
            {
                IntPtr h = GetConsoleWindow();
                if (h != IntPtr.Zero)
                {
                    ShowWindow(h, show ? 5 : 0);        // console app: show / hide the existing console
                }
                else if (show && AllocConsole())
                {
                    StreamWriter w = new StreamWriter(Console.OpenStandardOutput());
                    w.AutoFlush = true;
                    Console.SetOut(w);
                    Console.SetError(w);
                    Console.Title = "Terraria FPS Unlock - log";
                    h = GetConsoleWindow();
                }
                if (show && h != IntPtr.Zero)
                {
                    IntPtr menu = GetSystemMenu(h, false);
                    if (menu != IntPtr.Zero) DeleteMenu(menu, 0xF060, 0);   // remove the close button: closing it would kill the game
                }
            }
            catch { }
        }

        // ---------- Terraria detection and Content link ----------

        static bool IsTerrariaDir(string dir)
        {
            try { return !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "Terraria.exe")); }
            catch { return false; }
        }

        static string ResolveTerrariaDir(string current)
        {
            if (IsTerrariaDir(current)) return current;

            string steam = FindTerrariaInSteam();
            if (steam != null) return steam;

            string[] candidates =
            {
                @"C:\Program Files (x86)\Steam\steamapps\common\Terraria",
                @"C:\Program Files\Steam\steamapps\common\Terraria",
                @"D:\SteamLibrary\steamapps\common\Terraria",
                @"E:\SteamLibrary\steamapps\common\Terraria",
                @"F:\SteamLibrary\steamapps\common\Terraria"
            };
            foreach (string path in candidates)
                if (IsTerrariaDir(path)) return path;

            return null;
        }

        // Looks for Terraria in every Steam library folder (registry + libraryfolders.vdf)
        static string FindTerrariaInSteam()
        {
            try
            {
                List<string> roots = new List<string>();
                string v1 = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                string v2 = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string;
                string v3 = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
                if (!string.IsNullOrEmpty(v1)) roots.Add(v1.Replace('/', '\\'));
                if (!string.IsNullOrEmpty(v2)) roots.Add(v2.Replace('/', '\\'));
                if (!string.IsNullOrEmpty(v3)) roots.Add(v3.Replace('/', '\\'));

                foreach (string root in roots)
                {
                    List<string> libs = new List<string> { root };
                    string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                    if (File.Exists(vdf))
                    {
                        foreach (string line in File.ReadAllLines(vdf))
                        {
                            string t = line.Trim();
                            if (!t.StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase)) continue;
                            int last = t.LastIndexOf('"');
                            int prev = last > 0 ? t.LastIndexOf('"', last - 1) : -1;
                            if (prev < 0 || last <= prev) continue;
                            libs.Add(t.Substring(prev + 1, last - prev - 1).Replace("\\\\", "\\"));
                        }
                    }

                    foreach (string lib in libs)
                    {
                        string candidate = Path.Combine(lib, "steamapps", "common", "Terraria");
                        if (IsTerrariaDir(candidate)) return candidate;
                    }
                }
            }
            catch { }
            return null;
        }

        // Creates a junction "Content" next to the launcher pointing to Terraria's Content folder
        static void EnsureContentLink(string gameDir)
        {
            string linkPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content");
            string targetPath = Path.Combine(gameDir, "Content");

            if (!Directory.Exists(targetPath))
            {
                Log("WARNING: Content folder not found at: " + targetPath);
                return;
            }
            if (Directory.Exists(linkPath)) return;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + linkPath + "\" \"" + targetPath + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit();
                }
                if (Directory.Exists(linkPath)) Log("Content link created automatically.");
                else Log("WARNING: could not create the Content link.");
            }
            catch (Exception ex)
            {
                Log("WARNING: could not create the Content link: " + ex.Message);
            }
        }

        // ---------- Settings ----------

        static string SettingsPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
        }

        static bool LoadSettings()
        {
            try
            {
                string p = SettingsPath();
                if (!File.Exists(p)) return false;
                bool found = false;
                foreach (string line in File.ReadAllLines(p))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string key = line.Substring(0, idx).Trim().ToLowerInvariant();
                    string val = line.Substring(idx + 1).Trim();
                    int n;
                    switch (key)
                    {
                        case "mode":
                        case "modo":
                            if (int.TryParse(val, out n)) { cfg.Mode = n; found = true; }
                            break;
                        case "fps":
                            if (int.TryParse(val, out n)) { cfg.FpsLimit = n; found = true; }
                            break;
                        case "gamedir":
                            if (val.Length > 0) cfg.GameDir = val.Trim('"');
                            break;
                        case "lang":
                            cfg.Lang = val.ToLowerInvariant() == "es" ? "es" : "en";
                            break;
                        case "showconsole":
                            cfg.ShowConsole = val == "1" || val.ToLowerInvariant() == "true";
                            break;
                        case "skipwindow":
                            cfg.SkipWindow = val == "1" || val.ToLowerInvariant() == "true";
                            break;
                    }
                }
                if (cfg.Mode < 1 || cfg.Mode > 3) cfg.Mode = 1;
                if (cfg.FpsLimit < 0) cfg.FpsLimit = 0;
                if (cfg.FpsLimit > 1000) cfg.FpsLimit = 1000;
                return found;
            }
            catch
            {
                return false;
            }
        }

        static void SaveSettings()
        {
            try
            {
                File.WriteAllText(SettingsPath(),
                    "mode=" + cfg.Mode + Environment.NewLine +
                    "fps=" + cfg.FpsLimit + Environment.NewLine +
                    "gameDir=" + cfg.GameDir + Environment.NewLine +
                    "lang=" + cfg.Lang + Environment.NewLine +
                    "showConsole=" + (cfg.ShowConsole ? "1" : "0") + Environment.NewLine +
                    "skipWindow=" + (cfg.SkipWindow ? "1" : "0") + Environment.NewLine);
            }
            catch (Exception ex)
            {
                Log("Could not save settings: " + ex.Message);
            }
        }

        static string Describe()
        {
            if (cfg.Mode == 1) return "VSync (follows the monitor refresh rate)";
            if (cfg.Mode == 2) return "VSync off, " + (cfg.FpsLimit > 0 ? cfg.FpsLimit + " FPS limit" : "unlimited");
            return "Original (60 FPS, no patches)";
        }

        // ---------- Reflection helpers ----------

        static FieldInfo Need(Type t, string name, BindingFlags flags)
        {
            FieldInfo fi = t.GetField(name, flags);
            if (fi == null) Log("WARNING: field not found: " + t.Name + "." + name);
            return fi;
        }

        static PropertyInfo NeedProp(Type t, string name, BindingFlags flags)
        {
            PropertyInfo pi = t.GetProperty(name, flags);
            if (pi == null) Log("WARNING: property not found: " + t.Name + "." + name);
            return pi;
        }

        static Type FindType(Assembly asm, string fullName, string simpleName)
        {
            Type t = asm.GetType(fullName, false);
            if (t != null) return t;
            try
            {
                foreach (Type x in asm.GetTypes())
                    if (x.Name == simpleName) return x;
            }
            catch (ReflectionTypeLoadException) { }
            return null;
        }

        static void SetupInterpolation(Assembly asm, Type main)
        {
            BindingFlags pubStatic = BindingFlags.Public | BindingFlags.Static;
            Type playerType = asm.GetType("Terraria.Player", false);

            fPlayers = Need(main, "player", pubStatic);
            fMyPlayer = Need(main, "myPlayer", pubStatic);
            fGameMenu = Need(main, "gameMenu", pubStatic);
            fNetMode = Need(main, "netMode", pubStatic);
            fAcc = Need(main, "UpdateTimeAccumulator", pubStatic);
            fCount = Need(main, "_gameUpdateCount", BindingFlags.NonPublic | BindingFlags.Static);

            if (playerType != null)
            {
                fPos = Need(playerType, "position", BindingFlags.Public | BindingFlags.Instance);
                if (fPos != null)
                {
                    fX = Need(fPos.FieldType, "X", BindingFlags.Public | BindingFlags.Instance);
                    fY = Need(fPos.FieldType, "Y", BindingFlags.Public | BindingFlags.Instance);
                }
            }

            interpOk = fPlayers != null && fMyPlayer != null && fGameMenu != null
                && fNetMode != null && fAcc != null && fCount != null && fPos != null && fX != null && fY != null;
            if (!interpOk) Log("WARNING: camera/player interpolation disabled (a field is missing).");
        }

        static void SetupEntities(Type main)
        {
            groups.Add(new EntityGroup(main, "npc", 160f, false));
            groups.Add(new EntityGroup(main, "projectile", 160f, false));
            groups.Add(new EntityGroup(main, "item", 160f, false));
            groups.Add(new EntityGroup(main, "player", 200f, true));   // other players (the local one is handled separately)
            groups.RemoveAll(g => !g.Ok);
        }

        static void SetupMouse(Assembly asm, Type main)
        {
            BindingFlags pubStatic = BindingFlags.Public | BindingFlags.Static;
            BindingFlags privStatic = BindingFlags.NonPublic | BindingFlags.Static;
            BindingFlags pubInst = BindingFlags.Public | BindingFlags.Instance;

            Type pi = FindType(asm, "Terraria.GameInput.PlayerInput", "PlayerInput");
            if (pi == null)
            {
                Log("WARNING: PlayerInput not found. The mouse will not be interpolated.");
                return;
            }

            fPiMouseX = Need(pi, "MouseX", pubStatic);
            fPiMouseY = Need(pi, "MouseY", pubStatic);
            fPiOrigX = Need(pi, "_originalMouseX", privStatic);
            fPiOrigY = Need(pi, "_originalMouseY", privStatic);
            fPiRaw = Need(pi, "RawMouseScale", pubStatic);
            FieldInfo fMouseInfo = Need(pi, "MouseInfo", pubStatic);

            fMainMouseX = Need(main, "mouseX", pubStatic);
            fMainMouseY = Need(main, "mouseY", pubStatic);
            fMainLastX = Need(main, "lastMouseX", pubStatic);
            fMainLastY = Need(main, "lastMouseY", pubStatic);
            fMainInstance = Need(main, "instance", pubStatic);

            pUsingGamepad = NeedProp(pi, "UsingGamepad", pubStatic);
            Type ui = pi.GetNestedType("SettingsForUI", BindingFlags.Public | BindingFlags.NonPublic);
            if (ui != null) pCursorMode = NeedProp(ui, "CurrentCursorMode", pubStatic);
            else Log("WARNING: PlayerInput.SettingsForUI not found");
            pIsActive = NeedProp(main, "IsActive", pubInst);

            if (fPiRaw != null)
            {
                fRawX = Need(fPiRaw.FieldType, "X", pubInst);
                fRawY = Need(fPiRaw.FieldType, "Y", pubInst);
            }

            if (fMouseInfo != null)
            {
                Type mouse = fMouseInfo.FieldType.Assembly.GetType("Microsoft.Xna.Framework.Input.Mouse", false);
                if (mouse != null) mGetState = mouse.GetMethod("GetState", Type.EmptyTypes);
                if (mGetState != null)
                {
                    pStateX = mGetState.ReturnType.GetProperty("X");
                    pStateY = mGetState.ReturnType.GetProperty("Y");
                }
                else Log("WARNING: Mouse.GetState not found");
            }

            mouseOk = fPiMouseX != null && fPiMouseY != null && fPiOrigX != null && fPiOrigY != null
                && fPiRaw != null && fRawX != null && fRawY != null
                && fMainMouseX != null && fMainMouseY != null && fMainLastX != null && fMainLastY != null
                && fMainInstance != null && pUsingGamepad != null && pCursorMode != null && pIsActive != null
                && mGetState != null && pStateX != null && pStateY != null;
            if (!mouseOk) Log("WARNING: high-rate mouse disabled (something is missing).");
        }

        // Fields of Main that advance once per DRAWN frame (looked up by name)
        static void SetupCounters(Type main)
        {
            string[] names =
            {
                "stackSplit", "stackCounter", "stackDelay", "superFastStack", "timesTriedToFastStack",
                "mapTime", "sunCircle", "cloudAlpha", "magmaBGFrameCounter", "magmaBGFrame",
                "essScale", "essDir", "cameraX", "cameraY", "BlackFadeIn",
                "_rainbowBoulderMusicFramesCounter"
            };
            List<FieldInfo> found = new List<FieldInfo>();
            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            foreach (string n in names)
            {
                FieldInfo fi = main.GetField(n, flags);
                if (fi == null) Log("WARNING: counter Main." + n + " not found (skipped).");
                else found.Add(fi);
            }
            counterFields = found.ToArray();
            counterSnap = new object[counterFields.Length];
        }

        // Runs during the game's first Update, right before the first DoUpdate
        static void ApplyPatches()
        {
            if (patched) return;
            patched = true;
            try
            {
                Harmony harmony = new Harmony("local.terraria.fpsunlock");

                harmony.Patch(doUpdateMethod,
                    prefix: new HarmonyMethod(typeof(Program), nameof(DoUpdatePrefix)),
                    transpiler: new HarmonyMethod(typeof(Program), nameof(DoUpdateTranspiler)));
                Log("FPS unlock applied.");

                counterOk = markerCount > 0 && counterFields != null && counterFields.Length > 0;
                if (!counterOk) Log("WARNING: per-frame counter fix disabled (tick marker could not be inserted).");

                if (!wantVSync) PrepareVSyncOff(harmony);

                if (doDrawMethod != null && (interpOk || mouseOk || counterOk))
                {
                    harmony.Patch(doDrawMethod,
                        prefix: new HarmonyMethod(typeof(Program), nameof(DoDrawPrefix)),
                        finalizer: new HarmonyMethod(typeof(Program), nameof(DoDrawFinalizer)));
                    if (interpOk) Log("Camera and player interpolation enabled.");
                    if (interpOk && groups.Count > 0)
                    {
                        List<string> names = new List<string>();
                        foreach (EntityGroup g in groups) names.Add(g.Name);
                        Log("Entity interpolation enabled: " + string.Join(", ", names.ToArray()));
                    }
                    if (mouseOk) Log("Draw-rate mouse enabled.");
                    if (counterOk) Log("Per-frame counters fixed: " + counterFields.Length + " fields.");
                }
            }
            catch (Exception ex)
            {
                Log("ERROR applying patches: " + ex);
            }
        }

        // "VSync off" mode: patches SetDisplayMode so the game applies the VSync change ONE time
        static void PrepareVSyncOff(Harmony harmony)
        {
            try
            {
                int sdm = 0;
                foreach (MethodInfo mi in mainType.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (mi.Name != "SetDisplayMode") continue;
                    harmony.Patch(mi, transpiler: new HarmonyMethod(typeof(Program), nameof(SetDisplayModeTranspiler)));
                    sdm++;
                }
                Log("SetDisplayMode patched: " + sdm);
                if (sdm == 0) Log("WARNING: SetDisplayMode not found; VSync cannot be disabled.");
            }
            catch (Exception ex)
            {
                Log("ERROR preparing VSync-off mode: " + ex);
            }
        }

        // ---------- FPS unlock ----------

        // Runs at the start of every iteration of the game loop
        static void DoUpdatePrefix()
        {
            skipField.SetValue(null, false);          // disables Terraria's own 60 FPS limiter (busy wait in EndDraw)
            if (!wantVSync && targetFps > 0) LimitFrame();
        }

        // Our own frame limiter (VSync-off mode only)
        static void LimitFrame()
        {
            long freq = Stopwatch.Frequency;
            long interval = freq / targetFps;
            long now = Stopwatch.GetTimestamp();
            if (nextFrameTicks == 0 || now - nextFrameTicks > interval * 4) nextFrameTicks = now;   // reset after a long stall

            long wait = nextFrameTicks - now;
            if (wait > 0)
            {
                long coarse = wait - (freq / 1000) * 2;        // leave ~2 ms for a busy wait
                if (coarse > 0) Thread.Sleep((int)(coarse * 1000 / freq));
                while (Stopwatch.GetTimestamp() < nextFrameTicks) Thread.SpinWait(30);
            }
            nextFrameTicks += interval;
        }

        // Called once per logic tick (inserted into DoUpdate)
        static void MarkTick()
        {
            tickSerial++;
        }

        static bool GetVSync()
        {
            return wantVSync;
        }

        // Replaces "graphics.SynchronizeWithVerticalRetrace" inside SetDisplayMode.
        // First call says "VSync is off" (the game applies the change once); afterwards says "all good".
        static bool VSyncCheck(object graphics)
        {
            if (vsyncApplyPending)
            {
                vsyncApplyPending = false;
                Log("Applying the VSync change (one time)...");
                return false;
            }
            return true;
        }

        // Turns "SynchronizeWithVerticalRetrace = true" into "= GetVSync()" in an instruction list
        static int ReplaceVSync(List<CodeInstruction> list)
        {
            int n = 0;
            for (int i = 1; i < list.Count; i++)
            {
                MethodInfo m = list[i].operand as MethodInfo;
                if ((list[i].opcode == OpCodes.Callvirt || list[i].opcode == OpCodes.Call) && m != null
                    && m.Name == "set_SynchronizeWithVerticalRetrace" && list[i - 1].opcode == OpCodes.Ldc_I4_1)
                {
                    list[i - 1].opcode = OpCodes.Call;
                    list[i - 1].operand = GetVSyncMethod;
                    n++;
                }
            }
            return n;
        }

        // Removes SuppressDraw calls, inserts a tick marker before DebugVisualizer.PreUpdate()
        // and (in VSync-off mode) replaces the game's "VSync = true"
        static IEnumerable<CodeInstruction> DoUpdateTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> list = new List<CodeInstruction>();
            int suppressed = 0;
            foreach (CodeInstruction ins in instructions)
            {
                MethodInfo m = ins.operand as MethodInfo;
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && m != null)
                {
                    if (m.Name == "SuppressDraw")
                    {
                        ins.opcode = OpCodes.Pop;   // discard the instance that was going to receive SuppressDraw
                        ins.operand = null;
                        suppressed++;
                    }
                    else if (m.Name == "PreUpdate" && m.DeclaringType != null && m.DeclaringType.Name == "DebugVisualizer"
                        && MarkTickMethod != null)
                    {
                        CodeInstruction marker = new CodeInstruction(OpCodes.Call, MarkTickMethod);
                        marker.labels.AddRange(ins.labels);
                        ins.labels.Clear();
                        marker.blocks.AddRange(ins.blocks);
                        ins.blocks.Clear();
                        markerCount++;
                        list.Add(marker);
                    }
                }
                list.Add(ins);
            }

            int vs = 0;
            if (!wantVSync) vs = ReplaceVSync(list);

            Log("SuppressDraw calls removed: " + suppressed);
            Log("Tick markers inserted: " + markerCount);
            if (!wantVSync) Log("VSync assignments replaced in DoUpdate: " + vs);
            return list;
        }

        // SetDisplayMode is called EVERY frame by the game. Its final block
        //   if (!graphics.SynchronizeWithVerticalRetrace) { graphics.SynchronizeWithVerticalRetrace = true; graphics.ApplyChanges(); }
        // is adjusted so it runs only once and with our VSync value.
        static IEnumerable<CodeInstruction> SetDisplayModeTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> list = new List<CodeInstruction>(instructions);
            int sets = ReplaceVSync(list);
            int gets = 0;
            foreach (CodeInstruction ins in list)
            {
                MethodInfo m = ins.operand as MethodInfo;
                if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && m != null
                    && m.Name == "get_SynchronizeWithVerticalRetrace" && VSyncCheckMethod != null)
                {
                    ins.opcode = OpCodes.Call;
                    ins.operand = VSyncCheckMethod;
                    gets++;
                }
            }
            Log("SetDisplayMode: " + sets + " assignments and " + gets + " VSync checks adjusted.");
            return list;
        }

        // ---------- DoDraw patch ----------

        static void DoDrawPrefix()
        {
            ComputeTick();
            CountersPrefix();
            MousePrefix();
            PlayerPrefix();
            EntitiesPrefix();
        }

        static Exception DoDrawFinalizer(Exception __exception)
        {
            EntitiesRestore();
            PlayerRestore();
            MouseRestore();
            CountersRestore();
            return __exception;
        }

        // Computed once per frame: has a tick happened since the last draw, and where are we between ticks
        static void ComputeTick()
        {
            ticked = false;
            alpha = 0f;
            if (!interpOk) return;
            try
            {
                uint count = (uint)fCount.GetValue(null);
                ticked = haveCount && count != lastCountShared;
                lastCountShared = count;
                haveCount = true;

                double acc = (double)fAcc.GetValue(null);
                float a = (float)(acc / TickTime);
                if (a < 0f) a = 0f; else if (a > 1f) a = 1f;
                alpha = a;
            }
            catch (Exception ex)
            {
                if (!reportedError)
                {
                    reportedError = true;
                    Log("Error computing the tick (shown once): " + ex);
                }
            }
        }

        // ---------- Per-frame counters ----------

        // On draws that don't correspond to a tick, saves the counters so they can be restored afterwards
        static void CountersPrefix()
        {
            counterRestore = false;
            if (!counterOk) return;
            try
            {
                uint s = tickSerial;
                bool tickDraw = s != lastTickSerial;
                lastTickSerial = s;
                if (tickDraw) { drawsSinceTick = 0; return; }     // draw with a tick: counters advance normally

                drawsSinceTick++;
                if (drawsSinceTick > MaxDrawsWithoutTick) return; // no ticks for a while (paused): leave alone

                for (int i = 0; i < counterFields.Length; i++)
                    counterSnap[i] = counterFields[i].GetValue(null);
                counterRestore = true;
            }
            catch (Exception ex)
            {
                counterRestore = false;
                if (!reportedCounterError)
                {
                    reportedCounterError = true;
                    Log("Error in the counters (shown once): " + ex);
                }
            }
        }

        static void CountersRestore()
        {
            if (!counterRestore) return;
            counterRestore = false;
            try
            {
                for (int i = 0; i < counterFields.Length; i++)
                    counterFields[i].SetValue(null, counterSnap[i]);
            }
            catch { }
        }

        // ---------- Mouse ----------

        // Before drawing: use the real mouse position right now (for this frame only)
        static void MousePrefix()
        {
            mouseApplied = false;
            if (!mouseOk) return;
            try
            {
                object inst = fMainInstance.GetValue(null);
                if (inst == null || !(bool)pIsActive.GetValue(inst, null)) return;      // window not focused
                if ((bool)pUsingGamepad.GetValue(null, null)) return;                  // gamepad
                if (pCursorMode.GetValue(null, null).ToString() != "Mouse") return;    // cursor driven by gamepad

                object st = mGetState.Invoke(null, null);
                int rx = (int)pStateX.GetValue(st, null);
                int ry = (int)pStateY.GetValue(st, null);
                object raw = fPiRaw.GetValue(null);
                float sx = (float)fRawX.GetValue(raw);
                float sy = (float)fRawY.GetValue(raw);
                int nx = (int)((float)rx * sx);
                int ny = (int)((float)ry * sy);

                sPiX = (int)fPiMouseX.GetValue(null);
                sPiY = (int)fPiMouseY.GetValue(null);
                if (nx == sPiX && ny == sPiY) return;                                  // hasn't moved: nothing to do

                sOrigX = (int)fPiOrigX.GetValue(null);
                sOrigY = (int)fPiOrigY.GetValue(null);
                sMainX = (int)fMainMouseX.GetValue(null);
                sMainY = (int)fMainMouseY.GetValue(null);
                sLastX = (int)fMainLastX.GetValue(null);
                sLastY = (int)fMainLastY.GetValue(null);

                fPiMouseX.SetValue(null, nx);
                fPiMouseY.SetValue(null, ny);
                fPiOrigX.SetValue(null, nx);
                fPiOrigY.SetValue(null, ny);
                fMainMouseX.SetValue(null, nx);
                fMainMouseY.SetValue(null, ny);
                mouseApplied = true;
            }
            catch (Exception ex)
            {
                mouseApplied = false;
                if (!reportedMouseError)
                {
                    reportedMouseError = true;
                    Log("Mouse error (shown once): " + ex);
                }
            }
        }

        // After drawing: leave everything exactly as the tick left it
        static void MouseRestore()
        {
            if (!mouseApplied) return;
            mouseApplied = false;
            try
            {
                fPiMouseX.SetValue(null, sPiX);
                fPiMouseY.SetValue(null, sPiY);
                fPiOrigX.SetValue(null, sOrigX);
                fPiOrigY.SetValue(null, sOrigY);
                fMainMouseX.SetValue(null, sMainX);
                fMainMouseY.SetValue(null, sMainY);
                fMainLastX.SetValue(null, sLastX);
                fMainLastY.SetValue(null, sLastY);
            }
            catch { }
        }

        // ---------- Camera and local player ----------

        // Before drawing: place the local player between its previous-tick and current position
        static void PlayerPrefix()
        {
            applied = false;
            if (!interpOk) return;
            try
            {
                if ((bool)fGameMenu.GetValue(null) || (int)fNetMode.GetValue(null) == 2)
                {
                    haveLast = false;
                    return;
                }

                Array players = (Array)fPlayers.GetValue(null);
                int me = (int)fMyPlayer.GetValue(null);
                if (players == null || me < 0 || me >= players.Length) return;
                object pl = players.GetValue(me);
                if (pl == null) return;

                object pos = fPos.GetValue(pl);                 // copy (boxed Vector2)
                float cx = (float)fX.GetValue(pos);
                float cy = (float)fY.GetValue(pos);

                if (!haveLast)
                {
                    prevX = cx; prevY = cy; haveLast = true;
                }
                else if (ticked)
                {
                    // A tick happened since the last draw: the position we saw before becomes the "previous" one
                    prevX = lastX; prevY = lastY;
                }
                lastX = cx; lastY = cy;

                float dx = cx - prevX, dy = cy - prevY;
                if (dx * dx + dy * dy > TeleportDistance * TeleportDistance)
                {
                    prevX = cx; prevY = cy;                     // teleport or big jump: no interpolation
                    return;
                }
                if (dx == 0f && dy == 0f) return;

                realX = cx; realY = cy;
                fX.SetValue(pos, prevX + dx * alpha);
                fY.SetValue(pos, prevY + dy * alpha);
                fPos.SetValue(pl, pos);
                appliedPlayer = pl;
                applied = true;
            }
            catch (Exception ex)
            {
                applied = false;
                if (!reportedError)
                {
                    reportedError = true;
                    Log("Interpolation error (shown once): " + ex);
                }
            }
        }

        // After drawing (even on exception): put the real position back
        static void PlayerRestore()
        {
            if (!applied) return;
            applied = false;
            try
            {
                object pos = fPos.GetValue(appliedPlayer);
                fX.SetValue(pos, realX);
                fY.SetValue(pos, realY);
                fPos.SetValue(appliedPlayer, pos);
            }
            catch { }
            appliedPlayer = null;
        }

        // ---------- NPCs, projectiles, items and other players ----------

        static void EntitiesPrefix()
        {
            if (!interpOk || groups.Count == 0) return;
            try
            {
                bool menu = (bool)fGameMenu.GetValue(null) || (int)fNetMode.GetValue(null) == 2;
                if (menu)
                {
                    foreach (EntityGroup g in groups) g.Reset();
                    return;
                }
                int me = (int)fMyPlayer.GetValue(null);
                foreach (EntityGroup g in groups) g.Interpolate(ticked, alpha, g.SkipLocalPlayer ? me : -1);
            }
            catch (Exception ex)
            {
                foreach (EntityGroup g in groups) g.Restore();
                if (!reportedEntityError)
                {
                    reportedEntityError = true;
                    Log("Entity interpolation error (shown once): " + ex);
                }
            }
        }

        static void EntitiesRestore()
        {
            foreach (EntityGroup g in groups)
            {
                try { g.Restore(); } catch { }
            }
        }

        // Interpolates every active entity of one of Main's arrays (npc, projectile, item, player)
        sealed class EntityGroup
        {
            public readonly string Name;
            public readonly bool SkipLocalPlayer;
            public bool Ok;

            readonly FieldInfo arrayField;
            readonly float teleport2;
            Func<object, bool> getActive;
            Func<object, float> getX, getY;
            Action<object, float> setX, setY;

            float[] prevX, prevY, lastX, lastY, realX, realY;
            bool[] wasActive, applied;
            object[] touched;
            bool anyApplied;

            public EntityGroup(Type main, string fieldName, float teleportDistance, bool skipLocalPlayer)
            {
                Name = fieldName;
                SkipLocalPlayer = skipLocalPlayer;
                teleport2 = teleportDistance * teleportDistance;
                try
                {
                    arrayField = main.GetField(fieldName, BindingFlags.Public | BindingFlags.Static);
                    if (arrayField == null || !arrayField.FieldType.IsArray)
                    {
                        Log("WARNING: array Main." + fieldName + " not found; skipped.");
                        return;
                    }
                    Type elem = arrayField.FieldType.GetElementType();
                    FieldInfo pos = elem.GetField("position", BindingFlags.Public | BindingFlags.Instance);
                    FieldInfo act = elem.GetField("active", BindingFlags.Public | BindingFlags.Instance);
                    if (pos == null || act == null)
                    {
                        Log("WARNING: " + elem.Name + " has no position/active fields; skipping " + fieldName + ".");
                        return;
                    }
                    FieldInfo fx = pos.FieldType.GetField("X");
                    FieldInfo fy = pos.FieldType.GetField("Y");
                    if (fx == null || fy == null) return;

                    ParameterExpression o = Expression.Parameter(typeof(object), "o");
                    ParameterExpression v = Expression.Parameter(typeof(float), "v");
                    Expression e = Expression.Convert(o, elem);
                    MemberExpression p = Expression.Field(e, pos);

                    getActive = Expression.Lambda<Func<object, bool>>(Expression.Field(e, act), o).Compile();
                    getX = Expression.Lambda<Func<object, float>>(Expression.Field(p, fx), o).Compile();
                    getY = Expression.Lambda<Func<object, float>>(Expression.Field(p, fy), o).Compile();
                    setX = Expression.Lambda<Action<object, float>>(Expression.Assign(Expression.Field(p, fx), v), o, v).Compile();
                    setY = Expression.Lambda<Action<object, float>>(Expression.Assign(Expression.Field(p, fy), v), o, v).Compile();
                    Ok = true;
                }
                catch (Exception ex)
                {
                    Ok = false;
                    Log("WARNING: could not prepare " + fieldName + ": " + ex.Message);
                }
            }

            void Allocate(int n)
            {
                prevX = new float[n]; prevY = new float[n];
                lastX = new float[n]; lastY = new float[n];
                realX = new float[n]; realY = new float[n];
                wasActive = new bool[n]; applied = new bool[n];
                touched = new object[n];
            }

            public void Reset()
            {
                if (wasActive != null) Array.Clear(wasActive, 0, wasActive.Length);
            }

            public void Interpolate(bool ticked, float a, int skipIndex)
            {
                object[] arr = arrayField.GetValue(null) as object[];
                if (arr == null) return;
                if (prevX == null || prevX.Length != arr.Length) Allocate(arr.Length);

                for (int i = 0; i < arr.Length; i++)
                {
                    applied[i] = false;
                    object o = arr[i];
                    if (o == null || i == skipIndex || !getActive(o))
                    {
                        wasActive[i] = false;
                        continue;
                    }

                    float cx = getX(o), cy = getY(o);
                    if (!wasActive[i])
                    {
                        prevX[i] = cx; prevY[i] = cy; wasActive[i] = true;     // just appeared: no interpolation
                    }
                    else if (ticked)
                    {
                        prevX[i] = lastX[i]; prevY[i] = lastY[i];
                    }
                    lastX[i] = cx; lastY[i] = cy;

                    float dx = cx - prevX[i], dy = cy - prevY[i];
                    if (dx == 0f && dy == 0f) continue;
                    if (dx * dx + dy * dy > teleport2)
                    {
                        prevX[i] = cx; prevY[i] = cy;                          // big jump: no interpolation
                        continue;
                    }

                    realX[i] = cx; realY[i] = cy;
                    touched[i] = o;
                    applied[i] = true;
                    anyApplied = true;
                    setX(o, prevX[i] + dx * a);
                    setY(o, prevY[i] + dy * a);
                }
            }

            public void Restore()
            {
                if (!anyApplied) return;
                anyApplied = false;
                for (int i = 0; i < applied.Length; i++)
                {
                    if (!applied[i]) continue;
                    applied[i] = false;
                    object o = touched[i];
                    touched[i] = null;
                    if (o == null) continue;
                    setX(o, realX[i]);
                    setY(o, realY[i]);
                }
            }
        }

        // ---------- Dependency loading ----------

        // Looks for dependencies first in the game folder, then inside Terraria.exe
        static Assembly ResolveDependency(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            lock (cache)
            {
                Assembly found;
                if (cache.TryGetValue(name, out found)) return found;

                Assembly result = null;
                string path = Path.Combine(cfg.GameDir, name + ".dll");
                if (File.Exists(path))
                {
                    result = Assembly.LoadFrom(path);
                }
                else if (terrariaAsm != null)
                {
                    foreach (string res in terrariaAsm.GetManifestResourceNames())
                    {
                        if (res.EndsWith("." + name + ".dll", StringComparison.OrdinalIgnoreCase) ||
                            res.Equals(name + ".dll", StringComparison.OrdinalIgnoreCase))
                        {
                            using (Stream s = terrariaAsm.GetManifestResourceStream(res))
                            using (MemoryStream ms = new MemoryStream())
                            {
                                s.CopyTo(ms);
                                result = Assembly.Load(ms.ToArray());
                            }
                            Log("Loaded from Terraria.exe: " + name);
                            break;
                        }
                    }
                }

                if (result != null) cache[name] = result;
                return result;
            }
        }
    }
}