// Mic Toggle - a Windows tray icon that turns a microphone on and off with one click.
// Written for C# 5 so it compiles with the csc.exe that ships with Windows (see build.ps1).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Mic Toggle")]
[assembly: AssemblyProduct("Mic Toggle")]
[assembly: AssemblyDescription("Turn a microphone on and off from the Windows tray")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace MicToggle
{
    // ---- Windows Core Audio COM interfaces (only the members we call are declared properly) ----

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(); // not used, keeps the vtable order
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        int Activate();          // not used
        int OpenPropertyStore(); // not used
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    // Undocumented, but stable since Windows 7 and used by many audio tools.
    // SetEndpointVisibility is what the "Disable"/"Enable" buttons in the Sound control panel call.
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        int GetMixFormat(); int GetDeviceFormat(); int ResetDeviceFormat(); int SetDeviceFormat();
        int GetProcessingPeriod(); int SetProcessingPeriod(); int GetShareMode(); int SetShareMode();
        int GetPropertyValue(); int SetPropertyValue(); int SetDefaultEndpoint();
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    class PolicyConfigClient { }

    // ---- Audio device helpers ----

    class MicDevice
    {
        public string Id;
        public string Name;
        public int State;
    }

    static class Audio
    {
        public const int Active = 1;
        public const int Disabled = 2;

        const string CaptureKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";
        const string CapturePrefix = "{0.0.1.00000000}.";
        const string DescriptionProp = "{a45c254e-df1c-4efd-8020-67d146a850e0},2";   // e.g. "Headset"
        const string InterfaceProp = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";     // e.g. "JBL TUNE670NC"

        static IMMDeviceEnumerator Enumerator()
        {
            return (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
        }

        // Returns Active, Disabled, or 0 when the device is missing, unplugged or unknown.
        public static int GetState(string id)
        {
            if (string.IsNullOrEmpty(id)) return 0;
            try
            {
                IMMDevice device;
                int state;
                if (Enumerator().GetDevice(id, out device) != 0) return 0;
                if (device.GetState(out state) != 0) return 0;
                return state == Active || state == Disabled ? state : 0;
            }
            catch
            {
                return 0;
            }
        }

        public static string DefaultMicId()
        {
            try
            {
                IMMDevice device;
                string id;
                if (Enumerator().GetDefaultAudioEndpoint(1, 0, out device) != 0) return null;
                return device.GetId(out id) == 0 ? id : null;
            }
            catch
            {
                return null;
            }
        }

        public static string NameOf(string id)
        {
            if (string.IsNullOrEmpty(id) || !id.StartsWith(CapturePrefix, StringComparison.OrdinalIgnoreCase)) return null;
            string guid = id.Substring(CapturePrefix.Length);
            try
            {
                using (var props = Registry.LocalMachine.OpenSubKey(CaptureKey + "\\" + guid + "\\Properties"))
                {
                    if (props == null) return null;
                    return FormatName(props.GetValue(DescriptionProp) as string, props.GetValue(InterfaceProp) as string);
                }
            }
            catch
            {
                return null;
            }
        }

        static string FormatName(string description, string interfaceName)
        {
            if (!string.IsNullOrEmpty(description) && !string.IsNullOrEmpty(interfaceName))
                return description + " (" + interfaceName + ")";
            if (!string.IsNullOrEmpty(interfaceName)) return interfaceName;
            if (!string.IsNullOrEmpty(description)) return description;
            return "Unknown microphone";
        }

        // All connected microphones, on or off.
        public static List<MicDevice> List()
        {
            var list = new List<MicDevice>();
            try
            {
                using (var root = Registry.LocalMachine.OpenSubKey(CaptureKey))
                {
                    if (root == null) return list;
                    foreach (var guid in root.GetSubKeyNames())
                    {
                        string id = CapturePrefix + guid;
                        int state = GetState(id);
                        if (state == 0) continue;
                        list.Add(new MicDevice { Id = id, State = state, Name = NameOf(id) ?? "Unknown microphone" });
                    }
                }
            }
            catch
            {
            }
            list.Sort(delegate(MicDevice a, MicDevice b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            return list;
        }

        public static bool SetEnabled(string id, bool enabled)
        {
            try
            {
                var policy = (IPolicyConfig)(new PolicyConfigClient());
                return policy.SetEndpointVisibility(id, enabled ? 1 : 0) == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    // ---- Settings, stored in %APPDATA%\MicToggle\settings.ini ----

    static class Settings
    {
        static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MicToggle");
        static readonly string FilePath = Path.Combine(Folder, "settings.ini");

        public static string DeviceId = "";
        public static bool Notifications = true;
        public static bool Hotkey = true;

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 1) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    if (key == "Device") DeviceId = value;
                    else if (key == "Notifications") Notifications = value != "0";
                    else if (key == "Hotkey") Hotkey = value != "0";
                }
            }
            catch
            {
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(FilePath, new[]
                {
                    "Device=" + DeviceId,
                    "Notifications=" + (Notifications ? "1" : "0"),
                    "Hotkey=" + (Hotkey ? "1" : "0"),
                });
            }
            catch
            {
            }
        }
    }

    // ---- "Start with Windows" via the per-user Run key ----

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "MicToggle";

        static string Command
        {
            get { return "\"" + Application.ExecutablePath + "\""; }
        }

        public static bool Enabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    return key != null && string.Equals(key.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command);
                else key.DeleteValue(ValueName, false);
            }
        }
    }

    // ---- Global hotkey (Ctrl+Alt+M) ----

    class HotkeyWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        const int WM_HOTKEY = 0x0312;
        const int HotkeyId = 1;
        const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
        const uint VK_M = 0x4D;

        public const string Display = "Ctrl+Alt+M";
        public event EventHandler Pressed;
        bool registered;

        public HotkeyWindow()
        {
            var cp = new CreateParams();
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE: an invisible message-only window
            CreateHandle(cp);
        }

        public bool Register()
        {
            if (!registered) registered = RegisterHotKey(Handle, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_M);
            return registered;
        }

        public void Unregister()
        {
            if (registered) UnregisterHotKey(Handle, HotkeyId);
            registered = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && Pressed != null) Pressed(this, EventArgs.Empty);
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            Unregister();
            DestroyHandle();
        }
    }

    // ---- Tray icons, drawn in code so there are no image files to ship ----

    static class Icons
    {
        public static Icon Microphone(Color color, bool crossedOut)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, 3f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                pen.StartCap = pen.EndCap = LineCap.Round;

                using (var capsule = new GraphicsPath())
                {
                    capsule.AddArc(11, 2, 10, 10, 180, 180);
                    capsule.AddArc(11, 10, 10, 10, 0, 180);
                    capsule.CloseFigure();
                    g.FillPath(brush, capsule);
                }
                g.DrawArc(pen, 6, 8, 20, 16, 0, 180);
                g.DrawLine(pen, 16, 24, 16, 29);
                g.DrawLine(pen, 11, 29, 21, 29);

                if (crossedOut)
                {
                    // Cut a transparent gap, then draw the slash inside it.
                    g.CompositingMode = CompositingMode.SourceCopy;
                    using (var gap = new Pen(Color.Transparent, 7f)) g.DrawLine(gap, 4, 4, 28, 28);
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.DrawLine(pen, 5, 5, 27, 27);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    // ---- The tray app ----

    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon tray;
        readonly HotkeyWindow hotkey;
        readonly System.Windows.Forms.Timer timer;
        readonly Icon iconOn, iconOff, iconMissing;
        readonly ToolStripMenuItem statusItem, toggleItem, deviceMenu, startupItem, notifyItem, hotkeyItem;
        int shownState = -1;

        public TrayApp()
        {
            Settings.Load();
            if (string.IsNullOrEmpty(Settings.DeviceId))
            {
                Settings.DeviceId = Audio.DefaultMicId();
                if (string.IsNullOrEmpty(Settings.DeviceId))
                {
                    var devices = Audio.List();
                    Settings.DeviceId = devices.Count > 0 ? devices[0].Id : "";
                }
                Settings.Save();
            }

            iconOn = Icons.Microphone(Color.FromArgb(46, 204, 113), false);
            iconOff = Icons.Microphone(Color.FromArgb(231, 76, 60), true);
            iconMissing = Icons.Microphone(Color.Gray, false);

            statusItem = new ToolStripMenuItem("") { Enabled = false };
            toggleItem = new ToolStripMenuItem("", null, delegate { Toggle(); });
            toggleItem.ShortcutKeyDisplayString = HotkeyWindow.Display;
            toggleItem.Font = new Font(toggleItem.Font, FontStyle.Bold);
            deviceMenu = new ToolStripMenuItem("Microphone");
            deviceMenu.DropDownItems.Add("(loading)");
            startupItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
            notifyItem = new ToolStripMenuItem("Show notifications", null, delegate
            {
                Settings.Notifications = !Settings.Notifications;
                Settings.Save();
            });
            hotkeyItem = new ToolStripMenuItem("Hotkey (" + HotkeyWindow.Display + ")", null, delegate
            {
                Settings.Hotkey = !Settings.Hotkey;
                Settings.Save();
                ApplyHotkey();
            });

            var menu = new ContextMenuStrip();
            menu.Items.AddRange(new ToolStripItem[]
            {
                statusItem,
                toggleItem,
                new ToolStripSeparator(),
                deviceMenu,
                startupItem,
                notifyItem,
                hotkeyItem,
                new ToolStripSeparator(),
                new ToolStripMenuItem("Sound settings", null, delegate { OpenSoundSettings(); }),
                new ToolStripMenuItem("Exit", null, delegate { ExitThread(); }),
            });
            menu.Opening += delegate { UpdateMenu(); };

            tray = new NotifyIcon { ContextMenuStrip = menu };
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Toggle(); };

            hotkey = new HotkeyWindow();
            hotkey.Pressed += delegate { Toggle(); };

            RefreshIcon(true);
            tray.Visible = true;
            ApplyHotkey();

            // Picks up changes made elsewhere (Sound settings, headphones connecting or disconnecting).
            timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += delegate { RefreshIcon(false); };
            timer.Start();
        }

        void Toggle()
        {
            string id = Settings.DeviceId;
            int state = Audio.GetState(id);
            if (state == 0)
            {
                Notify("The selected microphone isn't connected. Right-click the icon to pick another one.", ToolTipIcon.Warning, true);
                return;
            }

            bool turnOn = state == Audio.Disabled;
            if (!Audio.SetEnabled(id, turnOn))
            {
                Notify("Couldn't switch the microphone.", ToolTipIcon.Warning, true);
                return;
            }

            RefreshIcon(true);
            Notify((turnOn ? "Mic ON: " : "Mic OFF: ") + (Audio.NameOf(id) ?? "microphone"), ToolTipIcon.None, false);
        }

        void RefreshIcon(bool force)
        {
            int state = Audio.GetState(Settings.DeviceId);
            if (!force && state == shownState) return;
            shownState = state;

            tray.Icon = state == Audio.Active ? iconOn : state == Audio.Disabled ? iconOff : iconMissing;
            string label = state == Audio.Active ? "Mic ON" : state == Audio.Disabled ? "Mic OFF" : "Mic not connected";
            string name = Audio.NameOf(Settings.DeviceId);
            string text = name == null ? label : label + " - " + name;
            tray.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
        }

        void UpdateMenu()
        {
            int state = Audio.GetState(Settings.DeviceId);
            statusItem.Text = state == Audio.Active ? "Mic is ON" : state == Audio.Disabled ? "Mic is OFF" : "Mic not connected";
            toggleItem.Text = state == Audio.Active ? "Turn mic off" : "Turn mic on";
            toggleItem.Enabled = state != 0;

            deviceMenu.DropDownItems.Clear();
            bool selectedFound = false;
            foreach (var device in Audio.List())
            {
                var d = device;
                var item = new ToolStripMenuItem(d.Name + (d.State == Audio.Disabled ? "  (off)" : ""), null, delegate { SelectDevice(d.Id); });
                item.Checked = string.Equals(d.Id, Settings.DeviceId, StringComparison.OrdinalIgnoreCase);
                selectedFound |= item.Checked;
                deviceMenu.DropDownItems.Add(item);
            }
            if (!selectedFound && !string.IsNullOrEmpty(Settings.DeviceId))
            {
                string name = Audio.NameOf(Settings.DeviceId) ?? "Selected microphone";
                deviceMenu.DropDownItems.Insert(0, new ToolStripMenuItem(name + "  (not connected)") { Checked = true, Enabled = false });
            }
            if (deviceMenu.DropDownItems.Count == 0)
                deviceMenu.DropDownItems.Add(new ToolStripMenuItem("No microphones found") { Enabled = false });

            startupItem.Checked = Startup.Enabled;
            notifyItem.Checked = Settings.Notifications;
            hotkeyItem.Checked = Settings.Hotkey;
        }

        void SelectDevice(string id)
        {
            Settings.DeviceId = id;
            Settings.Save();
            RefreshIcon(true);
        }

        void ToggleStartup()
        {
            try
            {
                Startup.Set(!Startup.Enabled);
            }
            catch (Exception ex)
            {
                Notify("Couldn't change the startup setting: " + ex.Message, ToolTipIcon.Warning, true);
            }
        }

        void ApplyHotkey()
        {
            if (!Settings.Hotkey)
            {
                hotkey.Unregister();
                return;
            }
            if (!hotkey.Register())
                Notify(HotkeyWindow.Display + " is already used by another app, so the hotkey is unavailable.", ToolTipIcon.Warning, true);
        }

        static void OpenSoundSettings()
        {
            try
            {
                Process.Start("control.exe", "mmsys.cpl,,1"); // opens the Recording tab
            }
            catch
            {
            }
        }

        void Notify(string message, ToolTipIcon icon, bool always)
        {
            if (always || Settings.Notifications) tray.ShowBalloonTip(2000, "Mic Toggle", message, icon);
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            hotkey.Dispose();
            tray.Visible = false;
            tray.Dispose();
            base.ExitThreadCore();
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            bool firstInstance;
            using (var mutex = new Mutex(true, @"Local\MicToggleTray", out firstInstance))
            {
                if (!firstInstance)
                {
                    MessageBox.Show("Mic Toggle is already running. Look for the microphone icon next to the clock (it may be behind the ^ arrow).",
                        "Mic Toggle", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }
}
