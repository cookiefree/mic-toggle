// Mic Toggle - a Windows tray icon that turns a microphone on and off with one click.
// Written for C# 5 so it compiles with the csc.exe that ships with Windows (see build.ps1).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Mic Toggle")]
[assembly: AssemblyProduct("Mic Toggle")]
[assembly: AssemblyDescription("Turn a microphone on and off from the Windows tray")]
[assembly: AssemblyVersion("1.6.0.0")]
[assembly: AssemblyFileVersion("1.6.0.0")]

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
        public static uint HotkeyMods = Shortcut.DefaultMods;
        public static uint HotkeyKey = Shortcut.DefaultKey;
        public static string IconStyle = Icons.Styles[0];
        public static string Sound = Sounds.Ids[0];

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
                    else if (key == "HotkeyMods") uint.TryParse(value, out HotkeyMods);
                    else if (key == "HotkeyKey") uint.TryParse(value, out HotkeyKey);
                    else if (key == "IconStyle" && Array.IndexOf(Icons.Styles, value) >= 0) IconStyle = value;
                    else if (key == "Sound" && Array.IndexOf(Sounds.Ids, value) >= 0) Sound = value;
                }
                if (Shortcut.Problem(HotkeyMods, HotkeyKey) != null)
                {
                    HotkeyMods = Shortcut.DefaultMods;
                    HotkeyKey = Shortcut.DefaultKey;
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
                    "HotkeyMods=" + HotkeyMods,
                    "HotkeyKey=" + HotkeyKey,
                    "IconStyle=" + IconStyle,
                    "Sound=" + Sound,
                });
            }
            catch
            {
            }
        }
    }

    // ---- Mute/unmute sounds, embedded in the exe from the sounds folder ----

    static class Sounds
    {
        // Ids match the file names in the sounds folder ("triple_step" is shown as "Default tap").
        public const string None = "none";
        public static readonly string[] Ids = { "triple_step", "classic_tap", "deep_chime", "double_tap", "octave_jump", "pickup_knock", None };
        public static readonly string[] Names = { "Default tap", "Classic tap", "Deep chime", "Double tap", "Octave jump", "Pickup knock", "No sound" };

        // Bluetooth headsets put their audio link to sleep when idle and cut off the start of a new
        // sound while it wakes up. A short silent lead-in gets cut instead of the sound itself.
        const int LeadInMs = 200;

        static readonly Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();
        static SoundPlayer player;

        public static void Play(string id, bool unmute)
        {
            if (id == None) return;
            try
            {
                string name = id + (unmute ? "_unmute" : "_mute") + ".wav";
                byte[] wav;
                if (!cache.TryGetValue(name, out wav))
                {
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                    {
                        if (stream == null) return;
                        var buffer = new MemoryStream();
                        stream.CopyTo(buffer);
                        wav = WithLeadingSilence(buffer.ToArray(), LeadInMs);
                    }
                    cache[name] = wav;
                }
                if (player != null) { player.Stop(); player.Dispose(); }
                player = new SoundPlayer(new MemoryStream(wav));
                player.Play(); // plays in the background
            }
            catch
            {
            }
        }

        // Returns a copy of a PCM WAV file with silence added at the start.
        static byte[] WithLeadingSilence(byte[] wav, int ms)
        {
            int pos = 12, fmtPos = -1, fmtLen = 0, dataPos = -1, dataLen = 0;
            while (pos + 8 <= wav.Length)
            {
                string chunk = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
                int len = BitConverter.ToInt32(wav, pos + 4);
                if (chunk == "fmt ") { fmtPos = pos + 8; fmtLen = len; }
                else if (chunk == "data") { dataPos = pos + 8; dataLen = Math.Min(len, wav.Length - dataPos); break; }
                pos += 8 + len + (len & 1);
            }
            if (fmtPos < 0 || dataPos < 0 || BitConverter.ToInt16(wav, fmtPos) != 1) return wav; // not plain PCM: leave as is
            int byteRate = BitConverter.ToInt32(wav, fmtPos + 8);
            int blockAlign = BitConverter.ToInt16(wav, fmtPos + 12);
            int bits = BitConverter.ToInt16(wav, fmtPos + 14);
            int silenceLen = byteRate * ms / 1000 / blockAlign * blockAlign;
            var silence = new byte[silenceLen];
            if (bits == 8) for (int i = 0; i < silenceLen; i++) silence[i] = 128; // 8-bit PCM silence is 128, not 0

            using (var output = new MemoryStream())
            using (var w = new BinaryWriter(output))
            {
                w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                w.Write(4 + 8 + fmtLen + 8 + silenceLen + dataLen);
                w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(fmtLen);
                w.Write(wav, fmtPos, fmtLen);
                w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                w.Write(silenceLen + dataLen);
                w.Write(silence);
                w.Write(wav, dataPos, dataLen);
                w.Flush();
                return output.ToArray();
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

    // ---- Keyboard shortcut helpers ----

    static class Shortcut
    {
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetKeyNameText(int lParam, System.Text.StringBuilder name, int size);

        // RegisterHotKey modifier flags.
        public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8;
        public const uint DefaultMods = Alt, DefaultKey = 0x4D; // Alt+M

        public static string Describe(uint mods, uint vk)
        {
            var parts = new List<string>();
            if ((mods & Ctrl) != 0) parts.Add("Ctrl");
            if ((mods & Alt) != 0) parts.Add("Alt");
            if ((mods & Shift) != 0) parts.Add("Shift");
            if ((mods & Win) != 0) parts.Add("Win");
            if (vk != 0) parts.Add(KeyName(vk));
            return string.Join("+", parts.ToArray());
        }

        static string KeyName(uint vk)
        {
            var key = (Keys)vk;
            if (key >= Keys.D0 && key <= Keys.D9) return ((char)('0' + (vk - (uint)Keys.D0))).ToString();
            if ((key >= Keys.A && key <= Keys.Z) || (key >= Keys.F1 && key <= Keys.F24)) return key.ToString();
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9) return "Num " + (vk - (uint)Keys.NumPad0);
            switch (key)
            {
                case Keys.Space: return "Space";
                case Keys.Pause: return "Pause";
                case Keys.Scroll: return "Scroll Lock";
                case Keys.Insert: return "Insert";
                case Keys.Delete: return "Delete";
                case Keys.Home: return "Home";
                case Keys.End: return "End";
                case Keys.PageUp: return "Page Up";
                case Keys.PageDown: return "Page Down";
                case Keys.Up: return "Up";
                case Keys.Down: return "Down";
                case Keys.Left: return "Left";
                case Keys.Right: return "Right";
                case Keys.Back: return "Backspace";
                case Keys.Tab: return "Tab";
                case Keys.Enter: return "Enter";
                case Keys.Escape: return "Esc";
                case Keys.Multiply: return "Num *";
                case Keys.Add: return "Num +";
                case Keys.Subtract: return "Num -";
                case Keys.Divide: return "Num /";
                case Keys.Decimal: return "Num .";
            }
            uint scan = MapVirtualKey(vk, 0);
            var name = new System.Text.StringBuilder(32);
            if (scan != 0 && GetKeyNameText((int)(scan << 16), name, name.Capacity) > 0) return name.ToString();
            return key.ToString();
        }

        // Returns why a shortcut can't be used, or null if it's fine.
        public static string Problem(uint mods, uint vk)
        {
            var key = (Keys)vk;
            bool standalone = (key >= Keys.F1 && key <= Keys.F24) || key == Keys.Pause || key == Keys.Scroll;
            if (vk == 0) return "Now press a key to go with it.";
            if (mods == 0 && !standalone) return "Add Ctrl, Alt, Shift or Win, or use an F-key on its own.";
            if (mods == Shift && !standalone) return "Shift alone would get in the way of typing. Add Ctrl, Alt or Win.";
            if (mods == Alt && (key == Keys.F4 || key == Keys.Tab || key == Keys.Escape || key == Keys.Space)) return "Windows uses that one. Pick another.";
            return null;
        }
    }

    // ---- Hidden window: receives the global hotkey and owns the tray menu ----

    class HiddenWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        const int WM_HOTKEY = 0x0312;
        const int HotkeyId = 1;
        const uint MOD_NOREPEAT = 0x4000;

        public event EventHandler HotkeyPressed;
        bool registered;

        public HiddenWindow()
        {
            CreateHandle(new CreateParams()); // invisible top-level window
        }

        public bool RegisterHotkey(uint mods, uint vk)
        {
            UnregisterHotkey();
            registered = RegisterHotKey(Handle, HotkeyId, mods | MOD_NOREPEAT, vk);
            return registered;
        }

        public void UnregisterHotkey()
        {
            if (registered) UnregisterHotKey(Handle, HotkeyId);
            registered = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && HotkeyPressed != null) HotkeyPressed(this, EventArgs.Empty);
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            UnregisterHotkey();
            DestroyHandle();
        }
    }

    // ---- "Change shortcut" window: press the combo you want ----

    class ShortcutDialog : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);

        public uint Mods { get; private set; }
        public uint Key { get; private set; }

        readonly Func<uint, uint, string> tryApply; // registers the shortcut; returns an error or null
        readonly Label combo, hint;
        readonly Button save;
        readonly Color text, dim, warn;
        readonly bool dark;

        public ShortcutDialog(uint mods, uint key, Func<uint, uint, string> tryApply)
        {
            this.tryApply = tryApply;
            dark = !AppsUseLightTheme();
            Color back = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
            Color box = dark ? Color.FromArgb(45, 45, 45) : Color.White;
            text = dark ? Color.FromArgb(255, 255, 255) : Color.FromArgb(26, 26, 26);
            dim = dark ? Color.FromArgb(160, 160, 160) : Color.FromArgb(95, 95, 95);
            warn = dark ? Color.FromArgb(255, 153, 102) : Color.FromArgb(190, 70, 20);

            float s;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) s = g.DpiX / 96f;
            Func<float, int> px = delegate(float v) { return (int)Math.Round(v * s); };

            Text = "Mic Toggle shortcut";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = back;
            ForeColor = text;
            ClientSize = new Size(px(380), px(196));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var title = new Label { Text = "Press the shortcut you want to use", AutoSize = false, Location = new Point(px(20), px(16)), Size = new Size(px(340), px(22)) };
            combo = new Label
            {
                AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, BackColor = box,
                Font = new Font("Segoe UI Semibold", 16f), Location = new Point(px(20), px(42)), Size = new Size(px(340), px(56)),
            };
            hint = new Label { AutoSize = false, ForeColor = dim, Location = new Point(px(20), px(106)), Size = new Size(px(340), px(36)) };

            var reset = MakeButton("Reset", px(20), px(150), px(80), px(30));
            reset.Click += delegate { SetCombo(Shortcut.DefaultMods, Shortcut.DefaultKey); };
            var cancel = MakeButton("Cancel", px(196), px(150), px(80), px(30));
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            save = MakeButton("Save", px(282), px(150), px(78), px(30));
            save.Click += delegate { Save(); };

            Controls.AddRange(new Control[] { title, combo, hint, reset, cancel, save });
            SetCombo(mods, key);
            hint.Text = "Esc to cancel, Enter to save.";
        }

        Button MakeButton(string label, int x, int y, int w, int h)
        {
            var b = new Button { Text = label, Location = new Point(x, y), Size = new Size(w, h), TabStop = false };
            if (dark)
            {
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = Color.FromArgb(55, 55, 55);
                b.ForeColor = text;
                b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(65, 65, 65);
                b.FlatAppearance.MouseDownBackColor = Color.FromArgb(45, 45, 45);
            }
            return b;
        }

        static bool AppsUseLightTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key != null && Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) == 1;
            }
            catch
            {
                return true;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = dark ? 1 : 0;
            try { DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { } // dark title bar
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
        }

        void SetCombo(uint mods, uint key)
        {
            Mods = mods;
            Key = key;
            combo.Text = Shortcut.Describe(mods, key);
            string problem = Shortcut.Problem(mods, key);
            hint.Text = problem ?? "Press Save to use this shortcut.";
            hint.ForeColor = problem == null ? dim : warn;
            save.Enabled = problem == null;
        }

        void Save()
        {
            if (!save.Enabled) return;
            string error = tryApply(Mods, Key);
            if (error != null)
            {
                hint.Text = error;
                hint.ForeColor = warn;
                return;
            }
            DialogResult = DialogResult.OK;
        }

        // Catches every key, including Alt combos, Tab and Space, before the buttons see them.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            Keys mods = keyData & Keys.Modifiers;
            bool win = GetKeyState(0x5B) < 0 || GetKeyState(0x5C) < 0;

            if (mods == Keys.None && !win && key == Keys.Escape) { DialogResult = DialogResult.Cancel; return true; }
            if (mods == Keys.None && !win && key == Keys.Enter) { Save(); return true; }

            uint m = 0;
            if ((mods & Keys.Control) != 0) m |= Shortcut.Ctrl;
            if ((mods & Keys.Alt) != 0) m |= Shortcut.Alt;
            if ((mods & Keys.Shift) != 0) m |= Shortcut.Shift;
            if (win) m |= Shortcut.Win;

            bool modifierOnly = key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin;
            SetCombo(m, modifierOnly ? 0 : (uint)key);
            return true;
        }
    }

    // ---- The real Windows popup menu, so it looks exactly like other tray apps and follows the theme ----

    class NativeMenu : IDisposable
    {
        [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        // Undocumented uxtheme exports (Windows 10 1903+) that let Win32 menus use dark mode.
        [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();

        const uint MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
        const uint TPM_RIGHTBUTTON = 0x2, TPM_NONOTIFY = 0x80, TPM_RETURNCMD = 0x100;

        readonly IntPtr handle = CreatePopupMenu();
        bool owned = true;

        // Follow the Windows light/dark app theme.
        public static void UseSystemTheme()
        {
            try
            {
                SetPreferredAppMode(1); // AllowDark: dark when Windows is in dark mode
                FlushMenuThemes();
            }
            catch
            {
            }
        }

        public void Add(int id, string text, bool enabled, bool isChecked)
        {
            AppendMenu(handle, (enabled ? 0 : MF_GRAYED) | (isChecked ? MF_CHECKED : 0), (UIntPtr)(uint)id, text);
        }

        public void AddSeparator()
        {
            AppendMenu(handle, MF_SEPARATOR, UIntPtr.Zero, null);
        }

        public void AddSubmenu(string text, NativeMenu submenu)
        {
            AppendMenu(handle, MF_POPUP, (UIntPtr)(ulong)submenu.handle.ToInt64(), text);
            submenu.owned = false; // destroyed together with this menu
        }

        // Shows the menu at the cursor and returns the chosen id, or 0 if dismissed.
        public int Show(IntPtr owner)
        {
            SetForegroundWindow(owner);
            Point p = Cursor.Position;
            int id = TrackPopupMenuEx(handle, TPM_RIGHTBUTTON | TPM_NONOTIFY | TPM_RETURNCMD, p.X, p.Y, owner, IntPtr.Zero);
            PostMessage(owner, 0, IntPtr.Zero, IntPtr.Zero); // WM_NULL, so the menu closes properly next time
            return id;
        }

        public void Dispose()
        {
            if (owned) DestroyMenu(handle);
        }
    }

    // ---- Tray icons, drawn in code so there are no image files to ship ----

    static class Icons
    {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

        public static readonly string[] Styles = { "Color", "White", "Terminal", "Hanzi", "Critter" };
        public static readonly string[] StyleNames = { "Color", "White", "Terminal  >_", "Hanzi  漢字", "Claude critter" };

        public static bool LightTaskbar()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key != null && Convert.ToInt32(key.GetValue("SystemUsesLightTheme", 0)) == 1;
            }
            catch
            {
                return false;
            }
        }

        // Returns icons indexed by mic state: 0 = not connected, 1 = on, 2 = off.
        public static Icon[] Build(string style, bool light, int size = 0)
        {
            if (size <= 0) size = SystemInformation.SmallIconSize.Width;
            Color bright = light ? Color.FromArgb(25, 25, 25) : Color.FromArgb(240, 240, 240);
            Color muted = light ? Color.FromArgb(105, 105, 105) : Color.FromArgb(150, 150, 150);
            Color faint = light ? Color.FromArgb(170, 170, 170) : Color.FromArgb(90, 90, 90);

            if (style == "White")
                return new[] { Microphone(size, faint, false), Microphone(size, bright, false), Microphone(size, bright, true) };

            if (style == "Terminal")
            {
                Color green = light ? Color.FromArgb(0, 135, 60) : Color.FromArgb(80, 250, 123);
                string mono = FirstFont("Cascadia Mono", "Consolas", "Lucida Console");
                return new[]
                {
                    Glyph(size, "?_", faint, mono, FontStyle.Bold, 0.82f),
                    Glyph(size, ">_", green, mono, FontStyle.Bold, 0.82f),
                    Glyph(size, "x_", muted, mono, FontStyle.Bold, 0.82f),
                };
            }

            if (style == "Hanzi")
            {
                string cjk = FirstFont("Microsoft JhengHei UI", "Microsoft JhengHei", "Microsoft YaHei UI", "MingLiU", "SimSun");
                return new[]
                {
                    Glyph(size, "無", faint, cjk, FontStyle.Regular, 1.0f),  // none
                    Glyph(size, "聲", bright, cjk, FontStyle.Regular, 1.0f), // voice
                    Glyph(size, "靜", muted, cjk, FontStyle.Regular, 1.0f),  // silence
                };
            }

            if (style == "Critter")
            {
                Color orange = Color.FromArgb(217, 119, 87);
                return new[]
                {
                    Critter(size, Color.FromArgb(128, 128, 128), false, null),
                    Critter(size, orange, true, null),
                    Critter(size, orange, false, bright),
                };
            }

            return new[]
            {
                Microphone(size, Color.Gray, false),
                Microphone(size, Color.FromArgb(46, 204, 113), false),
                Microphone(size, Color.FromArgb(231, 76, 60), true),
            };
        }

        public static void Free(Icon[] icons)
        {
            if (icons == null) return;
            foreach (var icon in icons)
            {
                IntPtr handle = icon.Handle;
                icon.Dispose();
                DestroyIcon(handle);
            }
        }

        static string FirstFont(params string[] names)
        {
            using (var installed = new InstalledFontCollection())
            {
                foreach (var name in names)
                    foreach (var family in installed.Families)
                        if (string.Equals(family.Name, name, StringComparison.OrdinalIgnoreCase)) return name;
            }
            return names[names.Length - 1];
        }

        // Text drawn so its visible ink is centered in the icon.
        static Icon Glyph(int size, string text, Color color, string fontName, FontStyle style, float scale)
        {
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font(fontName, size * scale, style, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                RectangleF ink;
                using (var path = new GraphicsPath())
                {
                    path.AddString(text, font.FontFamily, (int)style, font.Size, PointF.Empty, format);
                    ink = path.GetBounds();
                }
                float x = (float)Math.Round((size - ink.Width) / 2f - ink.Left);
                float y = (float)Math.Round((size - ink.Height) / 2f - ink.Top);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.DrawString(text, font, brush, x, y, format);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        // 16x16 pixel art of the little orange Claude Code critter.
        // # body, e eye top (open only), E eye bottom, s closed-eyelid pixel (asleep only), z the sleeping "z".
        static readonly string[] CritterPixels =
        {
            "...........zzzz.",
            ".............z..",
            "............z...",
            "...........zzzz.",
            "................",
            "..############..",
            "..############..",
            "..##e######e##..",
            "..##Es####sE##..",
            "################",
            "################",
            "..############..",
            "..############..",
            "...#.#....#.#...",
            "...#.#....#.#...",
            "................",
        };

        // Awake: eyes open. Asleep: eyes shut (one-pixel slits), plus a "z" if zColor is given.
        static Icon Critter(int size, Color body, bool awake, Color? zColor)
        {
            Color eye = Color.FromArgb(25, 25, 25);
            using (var pixels = new Bitmap(16, 16))
            {
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        char c = CritterPixels[y][x];
                        if (c == '#') pixels.SetPixel(x, y, body);
                        else if (c == 'e') pixels.SetPixel(x, y, awake ? eye : body);
                        else if (c == 'E') pixels.SetPixel(x, y, eye);
                        else if (c == 's') pixels.SetPixel(x, y, awake ? body : eye);
                        else if (c == 'z' && !awake && zColor.HasValue) pixels.SetPixel(x, y, zColor.Value);
                    }

                using (var bmp = new Bitmap(size, size))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(pixels, 0, 0, size, size);
                    return Icon.FromHandle(bmp.GetHicon());
                }
            }
        }

        static Icon Microphone(int size, Color color, bool crossedOut)
        {
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, 3f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(size / 32f, size / 32f); // drawn on a 32x32 grid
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
                    using (var gap = new Pen(Color.Transparent, 8f)) g.DrawLine(gap, 3, 3, 29, 29);
                    g.CompositingMode = CompositingMode.SourceOver;
                    using (var slash = new Pen(color, 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(slash, 6, 6, 26, 26);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    // ---- The tray app ----

    class TrayApp : ApplicationContext
    {
        const int CmdToggle = 1, CmdStartup = 2, CmdNotifications = 3, CmdHotkey = 4, CmdSoundSettings = 5, CmdExit = 6, CmdHotkeyChange = 7;
        const int CmdDeviceFirst = 100, CmdStyleFirst = 200, CmdSoundFirst = 300;

        readonly NotifyIcon tray;
        readonly HiddenWindow window;
        readonly System.Windows.Forms.Timer timer;
        Icon[] icons;
        string iconsStyle;
        bool iconsLight;
        int shownState = -1;

        // Mics this app turned off, so Exit can turn them back on. Never includes mics disabled elsewhere.
        readonly List<string> disabledByApp = new List<string>();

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

            window = new HiddenWindow();
            window.HotkeyPressed += delegate { Toggle(); };

            tray = new NotifyIcon();
            tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) Toggle();
                else if (e.Button == MouseButtons.Right) ShowMenu();
            };
            RefreshIcon(true);
            tray.Visible = true;
            ApplyHotkey();

            // Picks up changes made elsewhere (Sound settings, headphones connecting or disconnecting).
            timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += delegate { RefreshIcon(false); ForgetMicsEnabledElsewhere(); };
            timer.Start();
        }

        void ShowMenu()
        {
            NativeMenu.UseSystemTheme(); // re-read in case the theme changed
            int state = Audio.GetState(Settings.DeviceId);
            var devices = Audio.List();
            int choice;

            using (var menu = new NativeMenu())
            {
                var micMenu = new NativeMenu();
                bool selectedFound = false;
                for (int i = 0; i < devices.Count; i++)
                {
                    bool selected = string.Equals(devices[i].Id, Settings.DeviceId, StringComparison.OrdinalIgnoreCase);
                    selectedFound |= selected;
                    micMenu.Add(CmdDeviceFirst + i, devices[i].Name + (devices[i].State == Audio.Disabled ? "  (off)" : ""), true, selected);
                }
                if (!selectedFound && !string.IsNullOrEmpty(Settings.DeviceId))
                    micMenu.Add(0, (Audio.NameOf(Settings.DeviceId) ?? "Selected microphone") + "  (not connected)", false, true);
                else if (devices.Count == 0)
                    micMenu.Add(0, "No microphones found", false, false);

                menu.Add(0, state == Audio.Active ? "Mic is ON" : state == Audio.Disabled ? "Mic is OFF" : "Mic not connected", false, false);
                string hotkeyText = Shortcut.Describe(Settings.HotkeyMods, Settings.HotkeyKey);
                menu.Add(CmdToggle, (state == Audio.Active ? "Turn mic off" : "Turn mic on") + (Settings.Hotkey ? "\t" + hotkeyText : ""), state != 0, false);
                menu.AddSeparator();
                menu.AddSubmenu("Microphone", micMenu);
                var styleMenu = new NativeMenu();
                for (int i = 0; i < Icons.Styles.Length; i++)
                    styleMenu.Add(CmdStyleFirst + i, Icons.StyleNames[i], true, Settings.IconStyle == Icons.Styles[i]);
                menu.AddSubmenu("Icon style", styleMenu);
                var soundMenu = new NativeMenu();
                for (int i = 0; i < Sounds.Ids.Length; i++)
                {
                    soundMenu.Add(CmdSoundFirst + i, Sounds.Names[i], true, Settings.Sound == Sounds.Ids[i]);
                    if (i == Sounds.Ids.Length - 2) soundMenu.AddSeparator(); // before "No sound"
                }
                menu.AddSubmenu("Sound", soundMenu);
                menu.Add(CmdStartup, "Start with Windows", true, Startup.Enabled);
                menu.Add(CmdNotifications, "Show notifications", true, Settings.Notifications);
                var hotkeyMenu = new NativeMenu();
                hotkeyMenu.Add(CmdHotkey, "Enabled", true, Settings.Hotkey);
                hotkeyMenu.Add(CmdHotkeyChange, "Change shortcut...", true, false);
                menu.AddSubmenu("Hotkey\t" + hotkeyText, hotkeyMenu);
                menu.AddSeparator();
                menu.Add(CmdSoundSettings, "Sound settings", true, false);
                menu.Add(CmdExit, "Exit", true, false);

                choice = menu.Show(window.Handle);
            }

            switch (choice)
            {
                case CmdToggle: Toggle(); break;
                case CmdStartup: ToggleStartup(); break;
                case CmdNotifications: Settings.Notifications = !Settings.Notifications; Settings.Save(); break;
                case CmdHotkey: Settings.Hotkey = !Settings.Hotkey; Settings.Save(); ApplyHotkey(); break;
                case CmdHotkeyChange: ChangeHotkey(); break;
                case CmdSoundSettings: OpenSoundSettings(); break;
                case CmdExit: ReenableMicsDisabledByApp(); ExitThread(); break;
                default:
                    int index = choice - CmdDeviceFirst;
                    if (index >= 0 && index < devices.Count) SelectDevice(devices[index].Id);
                    int styleIndex = choice - CmdStyleFirst;
                    if (styleIndex >= 0 && styleIndex < Icons.Styles.Length)
                    {
                        Settings.IconStyle = Icons.Styles[styleIndex];
                        Settings.Save();
                        RefreshIcon(true);
                    }
                    int soundIndex = choice - CmdSoundFirst;
                    if (soundIndex >= 0 && soundIndex < Sounds.Ids.Length)
                    {
                        Settings.Sound = Sounds.Ids[soundIndex];
                        Settings.Save();
                        Sounds.Play(Settings.Sound, true); // preview
                    }
                    break;
            }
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

            ForgetMic(id);
            if (!turnOn) disabledByApp.Add(id);

            RefreshIcon(true);
            Sounds.Play(Settings.Sound, turnOn);
            Notify((turnOn ? "Mic ON: " : "Mic OFF: ") + (Audio.NameOf(id) ?? "microphone"), ToolTipIcon.None, false);
        }

        void RefreshIcon(bool force)
        {
            // Rebuild the icons when the style or the taskbar's light/dark theme changes.
            Icon[] oldIcons = null;
            bool light = Icons.LightTaskbar();
            if (icons == null || iconsStyle != Settings.IconStyle || iconsLight != light)
            {
                oldIcons = icons;
                icons = Icons.Build(Settings.IconStyle, light);
                iconsStyle = Settings.IconStyle;
                iconsLight = light;
                force = true;
            }

            int state = Audio.GetState(Settings.DeviceId);
            if (!force && state == shownState) return;
            shownState = state;

            tray.Icon = icons[state];
            Icons.Free(oldIcons);
            string label = state == Audio.Active ? "Mic ON" : state == Audio.Disabled ? "Mic OFF" : "Mic not connected";
            string name = Audio.NameOf(Settings.DeviceId);
            string text = name == null ? label : label + " - " + name;
            tray.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
        }

        void ForgetMic(string id)
        {
            disabledByApp.RemoveAll(delegate(string d) { return string.Equals(d, id, StringComparison.OrdinalIgnoreCase); });
        }

        // A mic turned back on elsewhere (e.g. Sound settings) is no longer ours to restore,
        // even if it gets disabled again outside the app later.
        void ForgetMicsEnabledElsewhere()
        {
            disabledByApp.RemoveAll(delegate(string d) { return Audio.GetState(d) == Audio.Active; });
        }

        // Called on Exit from the tray menu. Covers every mic the app muted, not just the selected one.
        void ReenableMicsDisabledByApp()
        {
            ForgetMicsEnabledElsewhere();
            foreach (var id in disabledByApp)
                if (Audio.GetState(id) == Audio.Disabled) Audio.SetEnabled(id, true);
            disabledByApp.Clear();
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
                window.UnregisterHotkey();
                return;
            }
            if (!window.RegisterHotkey(Settings.HotkeyMods, Settings.HotkeyKey))
                Notify(Shortcut.Describe(Settings.HotkeyMods, Settings.HotkeyKey) + " is already used by another app. Right-click the icon to pick another hotkey.", ToolTipIcon.Warning, true);
        }

        bool shortcutDialogOpen;

        void ChangeHotkey()
        {
            if (shortcutDialogOpen) return;
            shortcutDialogOpen = true;
            window.UnregisterHotkey(); // so the current shortcut can be pressed inside the dialog
            try
            {
                using (var dialog = new ShortcutDialog(Settings.HotkeyMods, Settings.HotkeyKey, delegate(uint mods, uint key)
                {
                    return window.RegisterHotkey(mods, key) ? null : Shortcut.Describe(mods, key) + " is already used by another app. Try a different one.";
                }))
                {
                    if (dialog.ShowDialog() == DialogResult.OK)
                    {
                        Settings.HotkeyMods = dialog.Mods;
                        Settings.HotkeyKey = dialog.Key;
                        Settings.Hotkey = true;
                        Settings.Save();
                    }
                }
            }
            finally
            {
                shortcutDialogOpen = false;
                ApplyHotkey();
            }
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
            window.Dispose();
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
