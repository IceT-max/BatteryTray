using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApplicationContext());
    }
}

[StructLayout(LayoutKind.Sequential)]
struct SystemPowerStatus
{
    public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
    public uint BatteryLifeTime, BatteryFullLifeTime;
}

[StructLayout(LayoutKind.Sequential)]
struct SP_DEVINFO_DATA
{
    public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved;
}

[StructLayout(LayoutKind.Sequential)]
struct DEVPROPKEY { public Guid fmtid; public uint pid; }

// ── BLUETOOTH_DEVICE_INFO con padding corretto ────────────────────────────────
// BLUETOOTH_ADDRESS è un union con ULONGLONG → richiede allineamento a 8 byte
// quindi dopo dwSize (4 byte) ci sono 4 byte di padding impliciti
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct BLUETOOTH_DEVICE_INFO
{
    public uint  dwSize;
    private uint _pad;           // padding per allineare ULONGLONG a offset 8
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
    public byte[] Address;       // 6 byte indirizzo + 2 byte pad (ULONGLONG union)
    public uint  ClassOfDevice;
    public int   fConnected;
    public int   fRemembered;
    public int   fAuthenticated;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
    public ushort[] LastSeen;    // SYSTEMTIME = 8 x WORD
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
    public ushort[] LastUsed;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
    public string Name;
}

[StructLayout(LayoutKind.Sequential)]
struct BLUETOOTH_DEVICE_SEARCH_PARAMS
{
    public uint    dwSize;
    public int     fReturnAuthenticated;
    public int     fReturnRemembered;
    public int     fReturnUnknown;
    public int     fReturnConnected;
    public int     fIssueInquiry;
    public byte    cTimeoutMultiplier;
    public IntPtr  hRadio;
}

static class Native
{
    [DllImport("kernel32.dll")]
    public static extern bool GetSystemPowerStatus(out SystemPowerStatus s);

    [DllImport("setupapi.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr SetupDiGetClassDevs(IntPtr cls, IntPtr en, IntPtr hw, uint flags);
    [DllImport("setupapi.dll")]
    public static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint idx, ref SP_DEVINFO_DATA d);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)]
    public static extern bool SetupDiGetDeviceRegistryProperty(
        IntPtr set, ref SP_DEVINFO_DATA d, uint prop,
        out uint type, byte[] buf, uint sz, out uint req);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW")]
    public static extern bool SetupDiGetDeviceProperty(
        IntPtr set, ref SP_DEVINFO_DATA d, ref DEVPROPKEY key,
        out uint type, byte[] buf, uint sz, out uint req, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)]
    public static extern bool SetupDiGetDeviceInstanceId(
        IntPtr set, ref SP_DEVINFO_DATA d, StringBuilder buf, uint sz, out uint req);
    [DllImport("setupapi.dll")]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    public static extern IntPtr BluetoothFindFirstDevice(
        ref BLUETOOTH_DEVICE_SEARCH_PARAMS p, ref BLUETOOTH_DEVICE_INFO di);
    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    public static extern bool BluetoothFindNextDevice(IntPtr h, ref BLUETOOTH_DEVICE_INFO di);
    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    public static extern bool BluetoothFindDeviceClose(IntPtr h);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

    public const uint DIGCF_PRESENT    = 0x02;
    public const uint DIGCF_ALLCLASSES = 0x04;
    public const uint SPDRP_FRIENDLYNAME = 12;
    public const uint SPDRP_DEVICEDESC   = 0;
    public const uint DN_STARTED        = 0x00000008;

    public static DEVPROPKEY HFP_BATTERY = new DEVPROPKEY
        { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
}

record DeviceBattery(string Name, int Percent, bool Charging, bool IsBluetooth);

static class BatteryReader
{
    static readonly Regex InfJunk = new Regex(
        @"[a-z0-9_]+\.(sys|inf|dll)[^;]*;?|%[0-9]+%[0-9]*|[\r\n]+.*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly string[] HfpSuffixes =
        { " Hands-Free AG", " Hands-Free HF", " Hands-Free", " HandsFree", " HFP", " AG", " Audio Gateway" };

    // Indirizzi MAC dei device BT attualmente connessi (da BluetoothFindFirstDevice)
    static HashSet<string> GetConnectedBtAddresses()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Enumera TUTTI i device BT, filtra manualmente per fConnected
        // più affidabile di fReturnConnected=1 che esclude alcuni device (es. Xbox)
        var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize               = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = 1,
            fReturnRemembered    = 1,
            fReturnUnknown       = 1,
            fReturnConnected     = 1,
            fIssueInquiry        = 0,
            cTimeoutMultiplier   = 0,
            hRadio               = IntPtr.Zero,
        };

        var di = NewDeviceInfo();
        IntPtr h = Native.BluetoothFindFirstDevice(ref sp, ref di);
        if (h == IntPtr.Zero) return set;

        do
        {
            // Aggiungi solo se effettivamente connesso ora
            if (di.fConnected != 0)
            {
                string addr = "";
                for (int i = 5; i >= 0; i--) addr += di.Address[i].ToString("X2");
                set.Add(addr);
            }
            di = NewDeviceInfo();
        }
        while (Native.BluetoothFindNextDevice(h, ref di));

        Native.BluetoothFindDeviceClose(h);
        return set;
    }

    static BLUETOOTH_DEVICE_INFO NewDeviceInfo() => new BLUETOOTH_DEVICE_INFO
    {
        dwSize   = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>(),
        Address  = new byte[8],
        LastSeen = new ushort[8],
        LastUsed = new ushort[8],
        Name     = "",
    };

    // Estrae il MAC address dall'InstanceId del device
    // Es: "BTHENUM\{...}\7&2f8a5371&0&ACBF7161C90C_C00000000" → "ACBF7161C90C"
    static readonly Regex AddrFromId = new Regex(
        @"&0&([0-9A-Fa-f]{12})(?:_|$)", RegexOptions.Compiled);

    public static Task<List<DeviceBattery>> ReadAsync() => Task.Run(() =>
    {
        var list = new List<DeviceBattery>();

        // 1) Laptop
        if (Native.GetSystemPowerStatus(out var ps) && ps.BatteryLifePercent <= 100)
            list.Add(new DeviceBattery("Laptop", ps.BatteryLifePercent, ps.ACLineStatus == 1, false));

        // 2) BT devices: ottieni lista connessi
        var connectedAddrs = GetConnectedBtAddresses();

        var devSet = Native.SetupDiGetClassDevs(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                                                 Native.DIGCF_PRESENT | Native.DIGCF_ALLCLASSES);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            for (uint i = 0; ; i++)
            {
                var dev = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!Native.SetupDiEnumDeviceInfo(devSet, i, ref dev)) break;

                // Leggi batteria HFP
                var batBuf = new byte[4];
                if (!Native.SetupDiGetDeviceProperty(devSet, ref dev, ref Native.HFP_BATTERY,
                        out _, batBuf, (uint)batBuf.Length, out _, 0)) continue;
                int pct = batBuf[0];
                if (pct < 0 || pct > 100) continue;

                // Estrai indirizzo BT dall'InstanceId
                var sb = new StringBuilder(512);
                Native.SetupDiGetDeviceInstanceId(devSet, ref dev, sb, 512, out _);
                string instanceId = sb.ToString();
                var m = AddrFromId.Match(instanceId);
                string btAddr = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";

                // ── Filtro connettività ibrido ──────────────────────────────
                bool isBthle = instanceId.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase);

                if (isBthle)
                {
                    // BLE (Xbox, ecc.): DN_STARTED è affidabile per BLE
                    if (Native.CM_Get_DevNode_Status(out uint status, out _, dev.DevInst, 0) == 0)
                        if ((status & Native.DN_STARTED) == 0) continue;
                }
                else
                {
                    // Classic BT (cuffie HFP, telefono): usa BluetoothFindFirstDevice
                    if (!string.IsNullOrEmpty(btAddr) && connectedAddrs.Count > 0)
                        if (!connectedAddrs.Contains(btAddr)) continue;
                }

                // Nome
                string raw = GetRegStr(devSet, ref dev, Native.SPDRP_FRIENDLYNAME)
                          ?? GetRegStr(devSet, ref dev, Native.SPDRP_DEVICEDESC)
                          ?? "BT Device";
                string name = CleanName(raw);
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!seen.Add(name)) continue;

                list.Add(new DeviceBattery(name, pct, false, true));
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(devSet); }

        return list;
    });

    static string? GetRegStr(IntPtr set, ref SP_DEVINFO_DATA dev, uint prop)
    {
        var buf = new byte[512];
        if (!Native.SetupDiGetDeviceRegistryProperty(set, ref dev, prop, out _, buf, (uint)buf.Length, out _))
            return null;
        string s = Encoding.Unicode.GetString(buf).TrimEnd('\0').Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    static string CleanName(string raw)
    {
        string name = InfJunk.Replace(raw, "").Trim();
        var m = Regex.Match(name, @"\(([^)]+)\)\s*$");
        if (m.Success) name = m.Groups[1].Value.Trim();
        foreach (var s in HfpSuffixes)
            if (name.EndsWith(s, StringComparison.OrdinalIgnoreCase))
            { name = name[..^s.Length].Trim(); break; }
        return name;
    }
}

class TrayApplicationContext : ApplicationContext
{
    readonly NotifyIcon   _tray;
    readonly ContextMenuStrip _menu;
    readonly System.Windows.Forms.Timer _timer;
    readonly List<ToolStripItem> _dynItems = new();

    static readonly Font FontTitle   = new Font("Segoe UI",  9f,  FontStyle.Bold);
    static readonly Font FontSection = new Font("Segoe UI",  8f,  FontStyle.Bold);
    static readonly Font FontItem    = new Font("Consolas",  9f);
    static readonly Font FontAction  = new Font("Segoe UI",  9f);
    static readonly Font FontFooter  = new Font("Segoe UI",  7.5f, FontStyle.Italic);

    public TrayApplicationContext()
    {
        _menu = new ContextMenuStrip();

        _menu.Items.Add(new ToolStripMenuItem("🔋  Stato Batterie")
            { Enabled = false, Font = FontTitle, ForeColor = Color.FromArgb(30, 30, 30) });
        _menu.Items.Add(new ToolStripSeparator());
        // [slot dinamico]
        _menu.Items.Add(new ToolStripSeparator());

        var btnRefresh = new ToolStripMenuItem("🔄  Aggiorna") { Font = FontAction };
        btnRefresh.Click += (_, _) => _ = RefreshAsync();
        _menu.Items.Add(btnRefresh);

        var btnExit = new ToolStripMenuItem("✖   Esci") { Font = FontAction };
        btnExit.Click += (_, _) => Exit();
        _menu.Items.Add(btnExit);

        _tray = new NotifyIcon
        {
            Icon = DrawIcon(100), Text = "BatteryTray",
            ContextMenuStrip = _menu, Visible = true,
        };

        _timer = new System.Windows.Forms.Timer { Interval = 5_000 };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    async Task RefreshAsync()
    {
        var devices = await BatteryReader.ReadAsync();
        if (_menu.IsHandleCreated) _menu.Invoke(() => UpdateUI(devices));
        else UpdateUI(devices);
    }

    void UpdateUI(List<DeviceBattery> devices)
    {
        foreach (var item in _dynItems) _menu.Items.Remove(item);
        _dynItems.Clear();
        int at = 2;

        var laptop = devices.FindAll(d => !d.IsBluetooth);
        var bt     = devices.FindAll(d =>  d.IsBluetooth);

        if (laptop.Count > 0)
        {
            AddLabel("💻  Computer", at++);
            foreach (var d in laptop) AddDevice(d, at++);
        }
        if (bt.Count > 0)
        {
            if (laptop.Count > 0) AddSep(at++);
            AddLabel("📡  Bluetooth", at++);
            bt.Sort((a, b) => a.Percent.CompareTo(b.Percent));
            foreach (var d in bt) AddDevice(d, at++);
        }
        if (devices.Count == 0)
        {
            var none = new ToolStripMenuItem("  Nessun dispositivo rilevato")
                { Enabled = false, Font = FontFooter };
            _dynItems.Add(none);
            _menu.Items.Insert(at++, none);
        }

        AddSep(at++);
        var ts = new ToolStripMenuItem($"  Aggiornato alle {DateTime.Now:HH:mm:ss}")
            { Enabled = false, Font = FontFooter, ForeColor = Color.FromArgb(90, 90, 90) };
        _dynItems.Add(ts);
        _menu.Items.Insert(at, ts);

        int lowest = devices.Count > 0 ? devices.MinBy(d => d.Percent)!.Percent : 100;
        _tray.Icon = DrawIcon(lowest);
        string tip = string.Join("\n", devices.ConvertAll(d => $"{d.Name}: {d.Percent}%{(d.Charging?" ⚡":"")}"));
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    void AddLabel(string text, int at)
    {
        var mi = new ToolStripMenuItem(text)
            { Enabled = false, Font = FontSection, ForeColor = Color.FromArgb(60, 60, 60) };
        _dynItems.Add(mi); _menu.Items.Insert(at, mi);
    }

    void AddDevice(DeviceBattery d, int at)
    {
        string charge = d.Charging ? " ⚡" : "";
        string name   = d.Name.Length > 16 ? d.Name[..15] + "…" : d.Name.PadRight(16);
        string label  = $"  {name}  {Bar(d.Percent)}  {d.Percent,3}%{charge}";
        Color color   = d.Percent <= 20 ? Color.FromArgb(180, 0,   0)
                      : d.Percent <= 40 ? Color.FromArgb(180, 90,  0)
                      : Color.FromArgb(0,  120, 60);
        var mi = new ToolStripMenuItem(label) { Enabled = false, Font = FontItem, ForeColor = color };
        _dynItems.Add(mi); _menu.Items.Insert(at, mi);
    }

    void AddSep(int at)
    {
        var s = new ToolStripSeparator(); _dynItems.Add(s); _menu.Items.Insert(at, s);
    }

    static string Bar(int pct)
    {
        int f = Math.Clamp(pct / 10, 0, 10);
        return "[" + new string('█', f) + new string('░', 10 - f) + "]";
    }

    static Icon DrawIcon(int pct)
    {
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Color fill = pct <= 20 ? Color.Crimson : pct <= 40 ? Color.OrangeRed : Color.LimeGreen;
        g.FillRectangle(Brushes.DimGray,     1, 3, 13, 10);
        g.FillRectangle(Brushes.Black,        2, 4, 11,  8);
        g.FillRectangle(new SolidBrush(fill), 2, 4, Math.Max(1, (int)(11.0 * pct / 100)), 8);
        g.FillRectangle(Brushes.DimGray,     14, 6,  2,  4);
        return Icon.FromHandle(bmp.GetHicon());
    }

    void Exit()
    {
        _timer.Stop(); _tray.Visible = false; _tray.Dispose(); Application.Exit();
    }
}
