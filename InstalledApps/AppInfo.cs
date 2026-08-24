using System;
using System.Collections.Generic;
using System.Text;

namespace InstalledApps;

public class AppInfo
{
    public string Name;
    public string Version;
    public string Publisher;
    public string Location;   // 安装目录（用于“打开文件所在位置”兜底）
    public string Type;
    public string IconPath;
    public string LaunchPath; // 桌面应用的启动 exe
    public string Family;     // UWP 包族名
    public string AppId;      // UWP 应用 ID
}
