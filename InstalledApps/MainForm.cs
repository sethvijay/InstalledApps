using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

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
    private readonly Dictionary<string, int> iconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Persistent open counts per app.</summary>
    private readonly Dictionary<string, int> openCounts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>All discovered application info objects.</summary>
    private readonly List<AppInfo> allApps = new();

    /// <summary>ListViewItem objects corresponding to <see cref="allApps"/>.</summary>
    private readonly List<ListViewItem> allItems = new();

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
    /// Creates the main form and starts background loading tasks.
    /// Heavy work is performed asynchronously to keep the UI responsive.
    /// </summary>
    public MainForm()
    {
        InitializeUI();
        LoadCounts();
        _ = LoadAppsAsync(); // fire-and-forget background load
        SortItems();
        RefreshView();
        UpdateCount();
    }

    /// <summary>
    /// Build UI and attach events.
    /// </summary>
    private void InitializeUI()
    {
        Text = "Installed Apps";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(920, 600);
        MinimumSize = new Size(700, 420);
        Font = new Font("Microsoft YaHei UI", 9f);
        BackColor = Color.White;

        iconList = new ImageList
        {
            ImageSize = new Size(16, 16),
            ColorDepth = ColorDepth.Depth32Bit,
            TransparentColor = Color.Transparent
        };
        iconList.Images.Add(SystemIcons.Application);

        searchBox = new TextBox { Dock = DockStyle.Top, Height = 30 };

        listView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Clickable,
            HideSelection = false,
            SmallImageList = iconList,
            ShowItemToolTips = true,
            BorderStyle = BorderStyle.None
        };
        listView.Columns.Add("Name", 300);
        listView.Columns.Add("Version", 90);
        listView.Columns.Add("Publisher", 200);
        listView.Columns.Add("Location", 250);
        listView.Columns.Add("Type", 70);

        var menu = new ContextMenuStrip();
        var miOpen = menu.Items.Add("Open", null, (_, _) => OpenSelected());
        var miLoc = menu.Items.Add("Open file location", null, (_, _) => { var i = CurrentItem(); if (i != null) OpenFileLocation(i); });
        menu.Items.Add(new ToolStripSeparator());
        var miCopy = menu.Items.Add("Copy name", null, (_, _) => { var i = CurrentItem(); if (i != null) { try { Clipboard.SetText(i.Name); } catch { } } });
        menu.Items.Add(new ToolStripSeparator());
        miCountSort = new ToolStripMenuItem("Sort by open count") { CheckOnClick = true };
        miCountSort.Click += (_, _) => { sortByCount = miCountSort.Checked; SortItems(); RefreshView(); };
        menu.Items.Add(miCountSort);
        listView.ContextMenuStrip = menu;
        menu.Opening += (_, __) =>
        {
            bool has = CurrentItem() != null;
            miOpen.Enabled = has;
            miLoc.Enabled = has;
            miCopy.Enabled = has;
        };

        var status = new StatusStrip { Dock = DockStyle.Bottom, SizingGrip = false };
        countLabel = new ToolStripStatusLabel("0 items");
        status.Items.Add(countLabel);

        Controls.Add(listView);
        Controls.Add(searchBox);
        Controls.Add(status);

        Shown += (_, _) =>
        {
            try { SendMessage(searchBox.Handle, EM_SETCUEBANNER, (IntPtr)1, "Search apps (name or publisher)"); } catch { }
        };

        searchBox.TextChanged += (_, _) => { RefreshView(); UpdateCount(); };

        listView.ColumnClick += (_, e) =>
        {
            sortByCount = false;
            if (miCountSort != null) miCountSort.Checked = false;
            if (sortColumn == e.Column) sortAsc = !sortAsc;
            else { sortColumn = e.Column; sortAsc = true; }
            SortItems();
            RefreshView();
        };

        listView.DoubleClick += (_, _) => OpenSelected();
        listView.MouseDown += (_, e) =>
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
    private AppInfo? CurrentItem()
    {
        return listView.SelectedItems.Count == 0 ? null : listView.SelectedItems[0].Tag as AppInfo;
    }

    /// <summary>
    /// Opens the selected application (UWP or desktop).
    /// </summary>
    private void OpenSelected()
    {
        var info = CurrentItem();
        if (info == null) return;

        if (info.Type == "UWP App") LaunchUwp(info);
        else LaunchDesktop(info);
    }

    /// <summary>
    /// Launch a desktop app or open its location as a fallback.
    /// </summary>
    /// <param name="info">Application info to launch.</param>
    private void LaunchDesktop(AppInfo info)
    {
        if (!string.IsNullOrEmpty(info.LaunchPath) && File.Exists(info.LaunchPath))
        {
            try { Process.Start(info.LaunchPath); RecordOpen(info); return; } catch (Exception ex) { Debug.WriteLine(ex); }
        }
        OpenFileLocation(info);
    }

    /// <summary>
    /// Launch a UWP app by AUMID; fallback to file location.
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
    /// Open Explorer to the executable or install folder.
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
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    /// <summary>
    /// Top-level async loader. Loads Win32 and UWP apps on background threads and updates UI when ready.
    /// </summary>
    private async Task LoadAppsAsync()
    {
        // Run the Win32 enumeration on a background thread
        var win32Task = Task.Run(() => LoadWin32AppsInternal());

        // Run UWP enumeration async as well
        var uwpTask = Task.Run(() => LoadUwpAppsInternal());

        await Task.WhenAll(win32Task, uwpTask).ConfigureAwait(false);

        // Merge results and update UI on UI thread
        BeginInvoke((MethodInvoker)delegate
        {
            var newApps = win32Task.Result.Concat(uwpTask.Result).ToList();
            var existingNames = new HashSet<string>(allApps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var app in newApps)
            {
                if (!existingNames.Contains(app.Name))
                {
                    allApps.Add(app);
                    var item = CreateItem(app);
                    allItems.Add(item);
                }
            }
            SortItems();
            RefreshView();
            UpdateCount();
        });
    }

    /// <summary>
    /// Enumerate Win32 apps and return AppInfo list (no UI work).
    /// </summary>
    private List<AppInfo> LoadWin32AppsInternal()
    {
        var result = new List<AppInfo>();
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
                RegistryKey? key = null;
                try { key = root.OpenSubKey(sp); } catch { }
                if (key == null) continue;
                using (key)
                {
                    string[]? names = null;
                    try { names = key.GetSubKeyNames(); } catch { }
                    if (names == null) continue;

                    foreach (var name in names)
                    {
                        RegistryKey? sub = null;
                        try { sub = key.OpenSubKey(name); } catch { }
                        if (sub == null) continue;
                        using (sub)
                        {
                            string? displayName = sub.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(displayName)) continue;

                            string? sysComponent = sub.GetValue("SystemComponent") as string;
                            if (sysComponent == "1") continue;

                            string? releaseType = sub.GetValue("ReleaseType") as string;
                            if (string.Equals(releaseType, "Security Update", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(releaseType, "Update Rollup", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(releaseType, "Hotfix", StringComparison.OrdinalIgnoreCase))
                                continue;

                            string? displayIcon = sub.GetValue("DisplayIcon") as string;
                            string? installLoc = sub.GetValue("InstallLocation") as string;

                            string iconPath = string.Empty;
                            if (!string.IsNullOrWhiteSpace(displayIcon)) iconPath = StripIconIndex(displayIcon);

                            string launchExe = string.Empty;
                            if (!string.IsNullOrWhiteSpace(displayIcon))
                            {
                                string p = StripIconIndex(displayIcon);
                                if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) launchExe = p;
                            }
                            if (string.IsNullOrEmpty(launchExe) && !string.IsNullOrWhiteSpace(installLoc) && Directory.Exists(installLoc))
                            {
                                try
                                {
                                    var fs = Directory.GetFiles(installLoc, "*.exe", SearchOption.TopDirectoryOnly);
                                    if (fs.Length > 0) launchExe = fs[0];
                                }
                                catch { }
                            }
                            if (string.IsNullOrEmpty(iconPath)) iconPath = launchExe;

                            var info = new AppInfo
                            {
                                Name = displayName.Trim(),
                                Version = (sub.GetValue("DisplayVersion") as string) ?? "",
                                Publisher = (sub.GetValue("Publisher") as string) ?? "",
                                Location = installLoc ?? "",
                                Type = "Desktop App",
                                IconPath = iconPath,
                                LaunchPath = launchExe
                            };

                            string dedupeKey = (info.Name + "|" + info.Publisher).ToLowerInvariant();
                            if (!seen.Add(dedupeKey)) continue;

                            result.Add(info);
                        }
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Enumerate UWP apps via PowerShell and return AppInfo list (no UI work).
    /// </summary>
    private List<AppInfo> LoadUwpAppsInternal()
    {
        var result = new List<AppInfo>();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $sa = Get-StartApps | Where-Object { $_.AppID -like '*!*' }; $pkgs = Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage }; $details = @{}; foreach($p in $pkgs){$details[$p.Name]=@{Ver=$p.Version;Pub=$p.Publisher;Loc=$p.InstallLocation}}; foreach($app in $sa){$d=$details[$app.Name];$v='';$pub='';$loc='';if($d){$v=$d.Ver;$pub=$d.Pub;$loc=$d.Loc};'{0}||{1}||{2}||{3}||{4}' -f $app.Name,$v,$pub,$loc,$app.AppID}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            using var p = Process.Start(psi);
            if (p == null) return result;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();

                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(new[] { "||" }, StringSplitOptions.None);
                    if (parts.Length < 5 || string.IsNullOrWhiteSpace(parts[0])) continue;
                var info = new AppInfo
                {
                    Name = parts[0].Trim(),
                    Version = parts[1].Trim(),
                    Publisher = parts[2].Trim(),
                    Location = parts[3].Trim(),
                    Type = "UWP App",
                    AppId = parts[4].Trim()
                };
                var aumid = info.AppId;
                    int bang = aumid.IndexOf('!');
                    if (bang > 0)
                    {
                        info.Family = aumid.Substring(0, bang);
                        info.AppId = aumid.Substring(bang + 1);
                    }
                result.Add(info);
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }

        return result;
    }

    /// <summary>
    /// Remove index portion from display icon string.
    /// </summary>
    /// <param name="path">Original display icon string.</param>
    /// <returns>Path trimmed of surrounding quotes and index.</returns>
    private static string StripIconIndex(string path)
    {
        path = (path ?? string.Empty).Trim().Trim('"');
        int comma = path.IndexOf(',');
        if (comma > 0) path = path.Substring(0, comma);
        return path;
    }

    /// <summary>
    /// Create a ListViewItem for the app. Icon extraction is performed asynchronously
    /// to avoid blocking the UI; default icon is used until the real icon is available.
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
        item.ImageIndex = 0; // default
        item.ToolTipText = info.Name;
        item.Tag = info;

        // Asynchronously load icon if we have a path and it's not cached
        if (!string.IsNullOrEmpty(info.IconPath))
    {
            string path = info.IconPath;
            if (iconCache.ContainsKey(path))
            {
                item.ImageIndex = iconCache[path];
            }
            else
        {
                // Extract icon off the UI thread, then add it on UI thread
                _ = Task.Run(() =>
                {
                    Icon? extracted = null;
                    try { extracted = Icon.ExtractAssociatedIcon(path); } catch { }
                    return extracted;
                }).ContinueWith(t =>
            {
                    var icon = t.Result;
                    if (icon == null) return;
                    // If another thread already added, reuse existing index
                    if (iconCache.TryGetValue(path, out int existingIndex))
                {
                        item.ImageIndex = existingIndex;
                        return;
                    }
                    int index = iconList.Images.Count;
                    iconList.Images.Add(icon);
                    iconCache[path] = index;
                    item.ImageIndex = index;
                }, TaskScheduler.FromCurrentSynchronizationContext());
                }
            }

        return item;
    }

    /// <summary>
    /// Sort the in-memory ListViewItem list according to settings.
    /// </summary>
    private void SortItems()
    {
        if (sortByCount)
        {
            allItems.Sort((a, b) =>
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
        allItems.Sort((a, b) =>
        {
            string sa = col < a.SubItems.Count ? a.SubItems[col].Text : string.Empty;
            string sb = col < b.SubItems.Count ? b.SubItems[col].Text : string.Empty;
            int c = string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase);
            if (c == 0) c = string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase);
            return asc ? c : -c;
        });
    }

    /// <summary>
    /// Apply filter and refresh the ListView UI.
    /// </summary>
    private void RefreshView()
    {
        listView.BeginUpdate();
        listView.Items.Clear();
        string filter = searchBox.Text.Trim();
        if (string.IsNullOrEmpty(filter))
        {
            listView.Items.AddRange(allItems.ToArray());
        }
        else
        {
            var lowered = filter;
        foreach (var item in allItems)
        {
                if (item.Text.IndexOf(lowered, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (item.SubItems.Count > 2 && item.SubItems[2].Text.IndexOf(lowered, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                listView.Items.Add(item);
            }
        }
        }
        listView.EndUpdate();
    }

    /// <summary>
    /// Update the status text with counts.
    /// </summary>
    private void UpdateCount()
    {
        int shown = listView.Items.Count;
        int total = allApps.Count;
        countLabel.Text = $"{total} items, showing {shown}";
    }

    private string CountKey(AppInfo info) => info.Type + "|" + info.Name;

    private int GetCount(AppInfo? info)
    {
        if (info == null) return 0;
        return openCounts.TryGetValue(CountKey(info), out var c) ? c : 0;
    }

    /// <summary>
    /// Record open count and persist asynchronously.
    /// </summary>
    private void RecordOpen(AppInfo info)
    {
        try
        {
            string key = CountKey(info);
            openCounts.TryGetValue(key, out int c);
            openCounts[key] = c + 1;
            _ = Task.Run(SaveCounts); // persist on background thread
            if (sortByCount) { SortItems(); RefreshView(); }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    /// <summary>
    /// Path to counts file in AppData.
    /// </summary>
    /// <returns>Full path to counts file.</returns>
    private string CountsFilePath()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InstalledApps");
        return Path.Combine(dir, "open_counts.txt");
    }

    /// <summary>
    /// Load counts from disk (robust, non-blocking small IO).
    /// </summary>
    private void LoadCounts()
    {
        try
        {
            string path = CountsFilePath();
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var parts = line.Split('\t');
                if (parts.Length < 2) continue;
                if (int.TryParse(parts[1], out int c)) openCounts[parts[0]] = c;
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    /// <summary>
    /// Persist counts to disk.
    /// </summary>
    private void SaveCounts()
    {
        try
        {
            string path = CountsFilePath();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            var lines = openCounts.Select(kv => kv.Key + "\t" + kv.Value).ToArray();
            File.WriteAllLines(path, lines);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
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
