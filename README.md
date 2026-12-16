# Installed Apps

A Windows desktop application for discovering, searching, sorting, and launching installed desktop and Microsoft Store applications.

## Features

- Lists desktop applications from Windows registry uninstall entries
- Lists Microsoft Store (UWP) applications
- Searches applications by name or publisher
- Sorts applications by every visible column
- Sorts applications by the number of times launched from the app
- Displays application icons and key installation details
- Opens applications or reveals their installation location in File Explorer
- Queries applications on a remote Windows machine
- Saves launch counts in the current user's AppData directory

## Requirements

- Windows
- .NET 10 SDK with Windows targeting support
- PowerShell for UWP application discovery

For remote Windows machines:

- The Remote Registry service must be running
- Your account must have permission to access the remote registry
- PowerShell remoting must be enabled and reachable for UWP application discovery
- Remote desktop application discovery supports the remote machine's `LocalMachine` registry; per-user `HKCU` entries are not queried remotely

## Build

Clone the repository and build the solution:

```powershell
git clone https://github.com/sethvijay/InstalledApps.git
cd InstalledApps
dotnet build InstalledApps.slnx
```

## Run

```powershell
dotnet run --project InstalledApps/InstalledApps.csproj
```

## Usage

- Leave the remote machine field blank to inspect the local computer
- Enter a computer name in the field and select **Fetch** to inspect that machine
- Use the search box to filter by application name or publisher
- Select a column header to sort by that column
- Use the context menu to sort by open count, copy an application's name, or open its file location
- Double-click an application or use the context menu to launch it

Launch counts are stored in:

```text
%APPDATA%\InstalledApps\open_counts.txt
```

## Project Structure

- `InstalledApps.slnx` - Solution file
- `InstalledApps/InstalledApps.csproj` - .NET 10 Windows Forms project
- `InstalledApps/Program.cs` - Application entry point
- `InstalledApps/MainForm.cs` - Application discovery and main UI logic
- `InstalledApps/AppInfo.cs` - Application details model

## License

No license has been specified for this repository.
