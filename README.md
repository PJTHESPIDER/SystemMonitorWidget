# SystemMonitor

[![CI](https://github.com/PJTHESPIDER/SystemMonitorWidget/actions/workflows/ci.yml/badge.svg)](https://github.com/PJTHESPIDER/SystemMonitorWidget/actions/workflows/ci.yml)

SystemMonitor is a Windows 11 widget that displays live system metrics on the Widgets board. It is an active-development prototype, not an official release; its package identity and signing setup are for development use. The checked-in manifest holds a placeholder version; `Create-TestMsix.ps1 -PackageVersion` stamps the real version into the packaged manifest.

<!-- TODO: Add screenshots of the widgets (Small, Medium, Large) here -->

## Features

- **CPU:** utilization and clock speed; temperature when a supported sensor is available.
- **GPU:** best-effort utilization, temperature, and memory readings. Device support and available sensors vary by hardware. The widget selects a primary GPU automatically and may show eligible secondary devices; there is no in-widget device picker.
- **Memory:** RAM usage.
- **Disk:** system drive utilization.
- **Network:** upload and download throughput.
- **Sensor availability:** unsupported or unavailable temperature readings are shown as N/A rather than fabricated values.

## Requirements

- **Windows:** the app project targets `net11.0-windows10.0.26100.0` with a minimum Windows version of 10.0.22000.0 (build 22000 or later).
- **.NET:** .NET 11. The SDK is pinned by [global.json](global.json) to 11.0.100 with `latestPatch` roll-forward.
- **Admin rights / UAC:** needed for some sensor access — the ACPI thermal zone collector fails with Access denied when the app is not elevated, and the CPU-temperature helper and the PawnIO installer are launched elevated (UAC).

## Build and test

Run these commands from the repo root.

```powershell
dotnet build -c Release -p:Platform=x64
dotnet test -c Release
```

A plain `dotnet build` fails, because the self-contained WindowsAppSDK project requires a platform (`-p:Platform=x64`).

Key packages: Windows App SDK 2.7.2, LibreHardwareMonitorLib 0.9.6, and System.Management / System.Diagnostics.PerformanceCounter 11.0.1 (see [SystemMonitor.csproj](SystemMonitor/SystemMonitor.csproj)).

Package a test MSIX. The signing password comes from the `SYSTEMMONITOR_CERT_PASSWORD` environment variable, the `-CertPassword` parameter, or an interactive prompt; it is never stored in the repository:

```powershell
$env:SYSTEMMONITOR_CERT_PASSWORD = '<your password>'
./build/Create-TestMsix.ps1 -Runtime win-x64
```

Useful `Create-TestMsix.ps1` parameters:

- `-Runtime` (default `win-x64`): accepts `win-x64`, `win-x86` and `win-arm64`.
- `-PackageVersion` (default: none): four-part version (for example `1.2.3.4`) stamped into the packaged manifest. When omitted, the placeholder version in the checked-in manifest is kept.
- `-CertificateThumbprint` (default: none): SHA-1 thumbprint of a certificate in `CurrentUser\My` to sign with. It is validated up front (private key present, currently valid, subject exactly `CN=Developer`); validation failure is a hard error with no fallback. When omitted, a trusted root certificate is reused if available, otherwise a new self-signed certificate is created.
- `-OutputFolder` (default `msix-output`): folder under `build/` that receives the outputs.

The interactive password prompt needs an interactive console; in a non-interactive shell, set `SYSTEMMONITOR_CERT_PASSWORD` instead. Outputs land in `build/msix-output/` (`SystemMonitor.msix`, `testcert.pfx`). The PFX contains the signing private key and is left in the output folder — delete it after installing. Then trust the test signer and install:

```powershell
# Run this PowerShell session as Administrator; the certificate is trusted machine-wide.
./build/install-cert.ps1
./build/install-msix.ps1
```

To upgrade an installed package, close the running app first, then install with `Add-AppxPackage -Path <msix>`; running it while the app is open fails with `0x80073D02`. `install-msix.ps1` instead removes the existing `com.test.systemmonitor` package first, so it is a clean reinstall. Full details are in the [build and package guide](docs/build-and-package.md).

## PawnIO

CPU temperature and clock readings use MSR access, which needs either elevation or the PawnIO driver. Without either, those sensors report N/A.

The app downloads the official installer from the PawnIO.Setup 2.2.0 release:

`https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe`

It verifies the pinned SHA-256 (`1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032`) and the Authenticode signer (`E=admin@namazso.eu, CN=namazso.eu, O=namazso, L=Debrecen, C=HU`), then launches the installer elevated (UAC).

Licensing: PawnIO is GPL-2.0-or-later with the linking exception. It is installed as a separate driver and is not linked into this app.

Upstream: [github.com/namazso/PawnIO](https://github.com/namazso/PawnIO) and [github.com/namazso/PawnIO.Setup](https://github.com/namazso/PawnIO.Setup).

## Project layout

- [SystemMonitor/](SystemMonitor/) — the widget app (Windows App SDK, self-contained).
- [SystemMonitor.CpuTempHelper/](SystemMonitor.CpuTempHelper/) — the elevated CPU-temperature helper (`net11.0`, `win-x64`); see below.
- [SystemMonitor.Tests/](SystemMonitor.Tests/) — xUnit tests; run with `dotnet test`.
- [ElevatedHelperStub/](ElevatedHelperStub/) — a library stub for the elevated-helper handshake contract, with its own tests under `ElevatedHelperStub.Tests/`. It is not part of the solution file.

Shared production logic lives in [Models/](Models/) and [Services/](Services/) at the repository root and is linked into the projects above.

## Diagnostics

Diagnostics are off by default. Opt in with the `SYSTEMMONITOR_DIAGNOSTICS` environment variable (`1`, `true`, `on` or `yes`) or with a startup opt-in file at `%LOCALAPPDATA%\SystemMonitor\systemmonitor-startup-diagnostics.json` containing `{"Enabled": true}`; the file is read once at startup and never overrides an enabling environment opt-in. The log is written to `%LOCALAPPDATA%\SystemMonitor\systemmonitor.log` with UTC timestamps. Its header line shows the assembly build version, not the package version. See [DiagnosticHost.cs](Services/DiagnosticHost.cs).

The update pipeline polls only while a widget is active: `CreateWidget`/`Activate` start it and `Deactivate`/`DeleteWidget` stop it when no active widgets remain, so a quiet log while no widget is active is normal. See [SystemMonitorWidgetProvider.cs](Services/SystemMonitorWidgetProvider.cs).

## Sensors and known limitations

- **ACPI thermal zone:** the `MSAcpi_ThermalZoneTemperature` collector fails with Access denied when the app is not elevated. That failure is logged once and the collector is then skipped for the rest of the process; it is expected, not a fault. See [SystemMetricsService.cs](Services/SystemMetricsService.cs).
- **CPU temperature:** obtained from LibreHardwareMonitorLib 0.9.6 sensors. MSR-based CPU temperature/clock readings typically require elevation (or the PawnIO driver); without them the sensors exist but report no value, shown as N/A. The elevated helper (`SystemMonitor.CpuTempHelper`) runs the same sensor backend elevated via UAC and reports the CPU temperature over a named pipe. See [LibreHardwareMonitorSource.cs](Services/LibreHardwareMonitorSource.cs) and [cpu-temperature-support-design.md](docs/cpu-temperature-support-design.md).
- **VRAM fallback:** when the sensor backend cannot supply VRAM, the total comes from WMI `Win32_VideoController.AdapterRAM`, a 32-bit field capped at about 4 GB, and used VRAM can be unavailable there. See [GpuService.cs](Services/GpuService.cs) and [GpuMemoryFallbackPolicy.cs](Services/GpuMemoryFallbackPolicy.cs).

### Elevated helper

The helper is not built or installed by `Create-TestMsix.ps1`. Publish it separately and install the output to `C:\Program Files\SystemMonitor\CpuTempHelper`; the app launches only `SystemMonitor.CpuTempHelper.exe` from that folder, via UAC, after checking that the exe, its folder and each ancestor up to Program Files contain no reparse points and no write access for non-administrators:

```powershell
dotnet publish SystemMonitor.CpuTempHelper/SystemMonitor.CpuTempHelper.csproj -c Release -r win-x64 --self-contained true -o <output dir>
```

See [CpuTemperatureHelperPathPolicy.cs](Services/CpuTemperatureHelperPathPolicy.cs) and the [build and package guide](docs/build-and-package.md).

## Testing

Tests in the `OnlineRevocation` category need network access. The three PawnIO integration tests skip when the installer exe is absent.

## Contributing

- Branch from `main`.
- Run the tests before opening a PR.
- Use conventional-commit messages.

## License

See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Hardware validation

See [hardware validation](docs/hardware-validation.md) for the recorded device observations, known limitations, and validation gaps. Hardware-dependent readings are best-effort and can differ between systems.
