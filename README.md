# Desktop Snow – macOS Edition

A lightweight Windows 10/11 desktop snowfall overlay inspired by the look of
macOS. The application is written in C# with WPF and targets .NET 8.

## Features

- Transparent, always-on-top, click-through snowfall on every connected monitor.
- Snowflakes vary in size, speed, drift, and opacity.
- Snow gradually gathers along the bottom of each display and on visible window
  top edges.
- A notification-area icon offers light, medium, and heavy intensity, pause, and
  exit controls.
- Optional per-user Windows startup registration.

## Build and run

On Windows, install the .NET 8 SDK, then from the repository root run:

```powershell
dotnet run --project .\src\DesktopSnow\DesktopSnow.csproj
```

To publish a self-contained Windows x64 build:

```powershell
dotnet publish .\src\DesktopSnow\DesktopSnow.csproj -c Release -r win-x64 --self-contained true
```

The app starts in the notification area; right-click its icon to change
intensity, pause snowfall, enable startup, or exit. The startup option adds or
removes a value under the current user's Windows `Run` registry key.
