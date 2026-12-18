# Desktop Snow – macOS Edition

A Windows 10/11 desktop snowfall overlay built with C#/.NET 8 and WPF. The
transparent overlay is click-through and creates a separate simulation for
every connected display.

## Features

- Soft, varied snowflakes with different sizes, speeds, opacity, wind drift,
  rotation, and depth; the renderer follows WPF's display refresh cadence.
- Visible application windows are tracked using WinEvent notifications, with a
  low-frequency refresh as a fallback. Snow is masked out of window interiors,
  including maximized windows. Snow that reaches a window's top edge can build
  a thin, irregular ledge that follows the window as it moves or resizes.
- Bottom and window-edge snow melt over time and have hard height limits.
- A snowflake notification-area icon provides pause/resume, settings, startup,
  and exit controls. Double-click the icon to toggle snowfall.
- Settings are saved under `%APPDATA%\DesktopSnow\settings.json`; the settings
  window includes Light Snow, Natural Snow, and Heavy Snow presets.
- Optional per-user startup registration and single-instance protection.
- Display changes rebuild the overlay for the currently connected monitors.

## Run

Install the .NET 8 SDK on Windows and run from the repository root:

```powershell
dotnet run --project .\src\DesktopSnow\DesktopSnow.csproj
```

Or publish a self-contained Windows x64 build:

```powershell
dotnet publish .\src\DesktopSnow\DesktopSnow.csproj -c Release -r win-x64 --self-contained true
```

The app runs in the notification area without a main window. Right-click the
snowflake icon and choose **Open settings** to adjust intensity, flake size,
speed, wind, opacity, accumulation, melting, window/bottom accumulation, and
Windows startup. The settings take effect as they are changed.

## Display and window behavior

Snow is intentionally not drawn over application window interiors. For a
maximized window this means flakes are limited to uncovered desktop areas, while
its top edge can collect snow only where there is visible space outside that
window. This avoids obscuring application content.

The overlay works with ordinary and borderless-fullscreen windows managed by
the Windows desktop compositor. Exclusive-fullscreen applications can bypass
the compositor and may cover or hide the overlay; Windows does not provide a
reliable way for a normal WPF overlay to appear over every exclusive-fullscreen
surface. Protected video and other DRM surfaces may also suppress overlays or
appear black in captures. These cases are platform limitations, not guaranteed
display modes.

## Build verification

The project can be cross-built on non-Windows systems with Windows targeting
enabled:

```sh
dotnet build ./src/DesktopSnow/DesktopSnow.csproj -c Release -p:EnableWindowsTargeting=true
```

Interactive checks of click-through, window tracking, animation, and tray
behavior require a Windows desktop session.
