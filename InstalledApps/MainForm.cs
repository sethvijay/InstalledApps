using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace InstalledApps;

/// <summary>
/// Main window for browsing installed applications.
/// </summary>
public partial class MainForm : Form
{
    #region UI fields and state
    /// <summary>List view that displays discovered applications.</summary>
    private ListView listView;

    /// <summary>TextBox used for searching/filtering the list.</summary>
    private TextBox searchBox;

    /// <summary>Status label that shows counts.</summary>
    private ToolStripStatusLabel countLabel;

    /// <summary>ImageList that holds application icons.</summary>
    private ImageList iconList;

    /// <summary>Menu item used to toggle sorting by open count.</summary>
    private ToolStripMenuItem miCountSort;

    /// <summary>Cache mapping icon path to image index.</summary>
    private readonly Dictionary<string, int> iconCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Persistent open counts per app.</summary>
    private readonly Dictionary<string, int> openCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    /// <summary>All discovered application info objects.</summary>
    private readonly List<AppInfo> allApps = new List<AppInfo>();

    /// <summary>ListViewItem objects corresponding to <see cref="allApps"/>.</summary>
    private readonly List<ListViewItem> allItems = new List<ListViewItem>();

    /// <summary>Column index currently used for sorting.</summary>
    private int sortColumn = 0;

    /// <summary>Sort direction: true = ascending.</summary>
    private bool sortAsc = true;

    /// <summary>When true, sort by recorded open counts.</summary>
    private bool sortByCount = false;

    #endregion

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    private const int EM_SETCUEBANNER = 0x1501;

    /// <summary>
    /// Initializes a new instance of <see cref="MainForm"/>.
    /// </summary>
    public MainForm()
    {
        InitializeUI();
        LoadCounts();
        LoadApps();
        SortItems();
        RefreshView();
        UpdateCount();
    }

    /// <summary>
    /// Constructs the UI controls and wires up event handlers.
    /// </summary>
    private void InitializeUI()
    {
        Text = "Installed Apps";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(920, 600);
        MinimumSize = new Size(700, 420);
        Font = new Font("Microsoft YaHei UI", 9f);
        BackColor = Color.White;

        iconList = new ImageList();
        iconList.ImageSize = new Size(16, 16);
        iconList.ColorDepth = ColorDepth.Depth32Bit;
        iconList.TransparentColor = Color.Transparent;
        iconList.Images.Add(SystemIcons.Application);

        searchBox = new TextBox();
        searchBox.Dock = DockStyle.Top;
        searchBox.Height = 30;

        listView = new ListView();
        listView.Dock = DockStyle.Fill;
        listView.View = View.Details;
        listView.FullRowSelect = true;
        listView.GridLines = true;
        listView.HeaderStyle = ColumnHeaderStyle.Clickable;
        listView.HideSelection = false;
        listView.SmallImageList = iconList;
        listView.ShowItemToolTips = true;
        listView.BorderStyle = BorderStyle.None;
        listView.Columns.Add("Name", 300);
        listView.Columns.Add("Version", 90);
        listView.Columns.Add("Publisher", 200);
        listView.Columns.Add("Location", 250);
        listView.Columns.Add("Type", 70);

        var menu = new ContextMenuStrip();
        var miOpen = menu.Items.Add("Open", null, delegate { OpenSelected(); });
        var miLoc = menu.Items.Add("Open file location", null, delegate { var i = CurrentItem(); if (i != null) OpenFileLocation(i); });
        menu.Items.Add(new ToolStripSeparator());
        var miCopy = menu.Items.Add("Copy name", null, delegate { var i = CurrentItem(); if (i != null) { try { Clipboard.SetText(i.Name); } catch { } } });
        menu.Items.Add(new ToolStripSeparator());
        miCountSort = new ToolStripMenuItem("Sort by open count");
        miCountSort.CheckOnClick = true;
        miCountSort.Click += delegate { sortByCount = miCountSort.Checked; SortItems(); RefreshView(); };
        menu.Items.Add(miCountSort);
        listView.ContextMenuStrip = menu;
        menu.Opening += delegate (object s, System.ComponentModel.CancelEventArgs e)
        {
            bool has = CurrentItem() != null;
            miOpen.Enabled = has;
            miLoc.Enabled = has;
            miCopy.Enabled = has;
        };

        var status = new StatusStrip();
        status.Dock = DockStyle.Bottom;
        status.SizingGrip = false;
        countLabel = new ToolStripStatusLabel("0 items");
        status.Items.Add(countLabel);

        Controls.Add(listView);
        Controls.Add(searchBox);
        Controls.Add(status);

        this.Shown += delegate { try { SendMessage(searchBox.Handle, EM_SETCUEBANNER, (IntPtr)1, "Search apps (name or publisher)"); } catch { } };

        searchBox.TextChanged += delegate { RefreshView(); UpdateCount(); };
        listView.ColumnClick += delegate (object s, ColumnClickEventArgs e)
        {
            sortByCount = false;
            if (miCountSort != null) miCountSort.Checked = false;
            if (sortColumn == e.Column) sortAsc = !sortAsc;
            else { sortColumn = e.Column; sortAsc = true; }
            SortItems();
            RefreshView();
        };
        listView.DoubleClick += delegate { OpenSelected(); };
        listView.MouseDown += delegate (object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                var item = listView.GetItemAt(e.X, e.Y);
                if (item != null) item.Selected = true;
            }
        };
    }

    /// <summary>
    /// Returns the currently selected AppInfo or null.
    /// </summary>
    private AppInfo CurrentItem()
    {
        if (listView.SelectedItems.Count == 0) return null;
        return listView.SelectedItems[0].Tag as AppInfo;
    }

    /// <summary>
    /// Opens the selected application (UWP or desktop) using the appropriate launcher.
    /// </summary>
    private void OpenSelected()
    {
        var info = CurrentItem();
        if (info == null) return;
        if (info.Type == "UWP App") LaunchUwp(info);
        else LaunchDesktop(info);
    }

    /// <summary>
    /// Launches a desktop application by its executable path or opens its file location if not launchable.
    /// </summary>
    /// <param name="info">Application info to launch.</param>
    private void LaunchDesktop(AppInfo info)
    {
        if (!string.IsNullOrEmpty(info.LaunchPath) && File.Exists(info.LaunchPath))
        {
            try { Process.Start(info.LaunchPath); RecordOpen(info); return; } catch { }
        }
        OpenFileLocation(info);
    }

    /// <summary>
    /// Attempts to launch a UWP app via its AUMID or opens its file location as fallback.
    /// </summary>
    /// <param name="info">Application info for the UWP app.</param>
    private void LaunchUwp(AppInfo info)
    {
        string appId = info.AppId;
        if (!string.IsNullOrEmpty(info.Family) && !string.IsNullOrEmpty(appId))
        {
            string target = "shell:AppsFolder\\" + info.Family + "!" + appId;
            try { Process.Start("explorer.exe", target); RecordOpen(info); return; } catch { }
            try { Process.Start(target); RecordOpen(info); return; } catch { }
        }
        else if (!string.IsNullOrEmpty(appId))
        {
            string target = "shell:AppsFolder\\" + appId;
            try { Process.Start("explorer.exe", target); RecordOpen(info); return; } catch { }
            try { Process.Start(target); RecordOpen(info); return; } catch { }
        }
        OpenFileLocation(info);
    }

    /// <summary>
    /// Opens the file explorer focused on the application's executable or install folder.
    /// </summary>
    /// <param name="info">Application info used to locate files.</param>
    private void OpenFileLocation(AppInfo info)
    {
        try
        {
            if (!string.IsNullOrEmpty(info.LaunchPath) && File.Exists(info.LaunchPath))
            {
                Process.Start("explorer.exe", "/select,\"" + info.LaunchPath + "\"");
                return;
            }
            if (Directory.Exists(info.Location))
            {
                Process.Start("explorer.exe", "\"" + info.Location + "\"");
                return;
            }
            if (info.Type == "UWP App")
            {
                Process.Start("explorer.exe", "shell:AppsFolder");
                return;
            }
        }
        catch { }
    }

    /// <summary>
    /// Starts loading discovered applications (both Win32 and UWP).
    /// </summary>
    private void LoadApps()
    {
        LoadWin32Apps();
        var t = new Thread(LoadUwpApps) { IsBackground = true };
        t.Start();
    }

    /// <summary>
    /// Enumerates Win32 installed applications from registry and creates AppInfo entries.
    /// </summary>
    private void LoadWin32Apps()
    {
        string[] subpaths =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };
        RegistryKey[] roots = { Registry.LocalMachine, Registry.CurrentUser };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var sp in subpaths)
            {
                RegistryKey key = null;
                try { key = root.OpenSubKey(sp); } catch { }
                if (key == null) continue;
                using (key)
                {
                    string[] names = null;
                    try { names = key.GetSubKeyNames(); } catch { }
                    if (names == null) continue;

                    foreach (var name in names)
                    {
                        RegistryKey sub = null;
                        try { sub = key.OpenSubKey(name); } catch { }
                        if (sub == null) continue;
                        using (sub)
                        {
                            string displayName = sub.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(displayName)) continue;

                            string sysComponent = sub.GetValue("SystemComponent") as string;
                            if (sysComponent == "1") continue;

                            string releaseType = sub.GetValue("ReleaseType") as string;
                            if (string.Equals(releaseType, "Security Update", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(releaseType, "Update Rollup", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(releaseType, "Hotfix", StringComparison.OrdinalIgnoreCase))
                                continue;

                            string displayIcon = sub.GetValue("DisplayIcon") as string;
                            string installLoc = sub.GetValue("InstallLocation") as string;

                            string iconPath = "";
                            if (!string.IsNullOrWhiteSpace(displayIcon)) iconPath = StripIconIndex(displayIcon);

                            string launchExe = "";
                            if (!string.IsNullOrWhiteSpace(displayIcon))
                            {
                                string p = StripIconIndex(displayIcon);
                                if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) launchExe = p;
                            }
                            if (launchExe.Length == 0 && !string.IsNullOrWhiteSpace(installLoc) && Directory.Exists(installLoc))
                            {
                                try
                                {
                                    var fs = Directory.GetFiles(installLoc, "*.exe", SearchOption.TopDirectoryOnly);
                                    if (fs.Length > 0) launchExe = fs[0];
                                }
                                catch { }
                            }
                            if (string.IsNullOrEmpty(iconPath)) iconPath = launchExe;

                            var info = new AppInfo();
                            info.Name = displayName.Trim();
                            info.Version = (sub.GetValue("DisplayVersion") as string) ?? "";
                            info.Publisher = (sub.GetValue("Publisher") as string) ?? "";
                            info.Location = installLoc ?? "";
                            info.Type = "Desktop App";
                            info.IconPath = iconPath;
                            info.LaunchPath = launchExe;

                            string dedupeKey = (info.Name + "|" + info.Publisher).ToLowerInvariant();
                            if (!seen.Add(dedupeKey)) continue;

                            allApps.Add(info);
                            allItems.Add(CreateItem(info));
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Loads UWP applications by invoking PowerShell and parsing Get-StartApps/Get-AppxPackage results.
    /// </summary>
    private void LoadUwpApps()
    {
        try
        {
            var psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $sa = Get-StartApps | Where-Object { $_.AppID -like '*!*' }; $pkgs = Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage }; $details = @{}; foreach($p in $pkgs){$details[$p.Name]=@{Ver=$p.Version;Pub=$p.Publisher;Loc=$p.InstallLocation}}; foreach($app in $sa){$d=$details[$app.Name];$v='';$pub='';$loc='';if($d){$v=$d.Ver;$pub=$d.Pub;$loc=$d.Loc};'{0}||{1}||{2}||{3}||{4}' -f $app.Name,$v,$pub,$loc,$app.AppID}\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = System.Text.Encoding.UTF8;

            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();

                var additions = new List<AppInfo>();
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(new[] { "||" }, StringSplitOptions.None);
                    if (parts.Length < 5 || string.IsNullOrWhiteSpace(parts[0])) continue;
                    var info = new AppInfo();
                    info.Name = parts[0].Trim();
                    info.Version = parts[1].Trim();
                    info.Publisher = parts[2].Trim();
                    info.Location = parts[3].Trim();
                    info.Type = "UWP App";
                    string aumid = parts[4].Trim();
                    info.AppId = aumid;
                    int bang = aumid.IndexOf('!');
                    if (bang > 0)
                    {
                        info.Family = aumid.Substring(0, bang);
                        info.AppId = aumid.Substring(bang + 1);
                    }
                    additions.Add(info);
                }

                if (additions.Count > 0)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var a in allApps) existingNames.Add(a.Name);
                        foreach (var a in additions)
                        {
                            if (!existingNames.Contains(a.Name))
                            {
                                allApps.Add(a);
                                allItems.Add(CreateItem(a));
                            }
                        }
                        SortItems();
                        RefreshView();
                        UpdateCount();
                    });
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Removes any index portion from an icon path like '...exe,0'.
    /// </summary>
    /// <param name="path">Original display icon string.</param>
    /// <returns>Path trimmed of surrounding quotes and index.</returns>
    private string StripIconIndex(string path)
    {
        path = (path ?? "").Trim().Trim('"');
        int comma = path.IndexOf(',');
        if (comma > 0) path = path.Substring(0, comma);
        return path;
    }

    /// <summary>
    /// Creates a ListViewItem for the provided AppInfo.
    /// </summary>
    /// <param name="info">Application information.</param>
    /// <returns>Constructed ListViewItem.</returns>
    private ListViewItem CreateItem(AppInfo info)
    {
        var item = new ListViewItem(info.Name);
        item.SubItems.Add(info.Version);
        item.SubItems.Add(info.Publisher);
        item.SubItems.Add(info.Location);
        item.SubItems.Add(info.Type);
        item.ImageIndex = GetIconIndex(info.IconPath);
        item.ToolTipText = info.Name;
        item.Tag = info;
        return item;
    }

    /// <summary>
    /// Returns cached image index for an icon path, extracting and caching if necessary.
    /// </summary>
    /// <param name="iconPath">Path to an icon or executable.</param>
    /// <returns>Index in <see cref="iconList"/>.</returns>
    private int GetIconIndex(string iconPath)
    {
        if (string.IsNullOrEmpty(iconPath)) return 0;
        int cached;
        if (iconCache.TryGetValue(iconPath, out cached)) return cached;
        try
        {
            using (var icon = Icon.ExtractAssociatedIcon(iconPath))
            {
                if (icon != null)
                {
                    int index = iconList.Images.Count;
                    iconList.Images.Add(icon);
                    iconCache[iconPath] = index;
                    return index;
                }
            }
        }
        catch { }
        return 0;
    }

    /// <summary>
    /// Sorts the internal <see cref="allItems"/> list according to the current sort settings.
    /// </summary>
    private void SortItems()
    {
        if (sortByCount)
        {
            allItems.Sort(delegate (ListViewItem a, ListViewItem b)
            {
                int ca = GetCount(a.Tag as AppInfo);
                int cb = GetCount(b.Tag as AppInfo);
                if (ca != cb) return cb.CompareTo(ca);
                return string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase);
            });
            return;
        }
        int col = sortColumn;
        bool asc = sortAsc;
        allItems.Sort(delegate (ListViewItem a, ListViewItem b)
        {
            string sa = col < a.SubItems.Count ? a.SubItems[col].Text : "";
            string sb = col < b.SubItems.Count ? b.SubItems[col].Text : "";
            int c = string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase);
            if (c == 0) c = string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase);
            return asc ? c : -c;
        });
    }

    /// <summary>
    /// Refreshes the ListView contents according to the current filter text.
    /// </summary>
    private void RefreshView()
    {
        listView.BeginUpdate();
        listView.Items.Clear();
        string filter = searchBox.Text.Trim();
        foreach (var item in allItems)
        {
            if (filter.Length == 0 ||
                item.Text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (item.SubItems.Count > 2 && item.SubItems[2].Text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                listView.Items.Add(item);
            }
        }
        listView.EndUpdate();
    }

    /// <summary>
    /// Updates the status label to reflect the total and visible item counts.
    /// </summary>
    private void UpdateCount()
    {
        int shown = listView.Items.Count;
        int total = allApps.Count;
        countLabel.Text = total + " items, " + shown + " shown";
    }

    /// <summary>
    /// Constructs a stable key used to record open counts for an app.
    /// </summary>
    /// <param name="info">Application info.</param>
    /// <returns>Count key string.</returns>
    private string CountKey(AppInfo info)
    {
        return info.Type + "|" + info.Name;
    }

    /// <summary>
    /// Gets the recorded open count for the specified app.
    /// </summary>
    private int GetCount(AppInfo info)
    {
        if (info == null) return 0;
        int c;
        openCounts.TryGetValue(CountKey(info), out c);
        return c;
    }

    /// <summary>
    /// Increments and persists the open count for the specified app.
    /// </summary>
    private void RecordOpen(AppInfo info)
    {
        try
        {
            string key = CountKey(info);
            int c;
            openCounts.TryGetValue(key, out c);
            openCounts[key] = c + 1;
            SaveCounts();
            if (sortByCount) { SortItems(); RefreshView(); }
        }
        catch { }
    }

    /// <summary>
    /// Path to the persisted counts file in AppData.
    /// </summary>
    /// <returns>Full path to counts file.</returns>
    private string CountsFilePath()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InstalledApps");
        return Path.Combine(dir, "open_counts.txt");
    }

    /// <summary>
    /// Loads persisted open counts from disk.
    /// </summary>
    private void LoadCounts()
    {
        try
        {
            string path = CountsFilePath();
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var parts = line.Split('\t');
                if (parts.Length < 2) continue;
                int c;
                if (int.TryParse(parts[1], out c)) openCounts[parts[0]] = c;
            }
        }
        catch { }
    }

    /// <summary>
    /// Persists open counts to disk.
    /// </summary>
    private void SaveCounts()
    {
        try
        {
            string path = CountsFilePath();
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var sb = new System.Text.StringBuilder();
            foreach (var kv in openCounts) sb.Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
            File.WriteAllText(path, sb.ToString());
        }
        catch { }
    }
}

public class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main()
    {
        try { SetProcessDPIAware(); } catch { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
