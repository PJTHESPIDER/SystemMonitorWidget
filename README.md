# SystemMonitor

SystemMonitor is a Windows 11 widget that displays live system metrics on the Widgets board. It is an active-development prototype, not an official release; its package identity and signing setup are for development use.

## Features

- **CPU:** utilization and clock speed; temperature when a supported sensor is available.
- **GPU:** best-effort utilization, temperature, and memory readings. Device support and available sensors vary by hardware. The widget selects a primary GPU automatically and may show eligible secondary devices; there is no in-widget device picker.
- **Memory:** RAM usage.
- **Disk:** system drive utilization.
- **Network:** upload and download throughput.
- **Sensor availability:** unsupported or unavailable temperature readings are shown as N/A rather than fabricated values.

## Build and install

SystemMonitor targets Windows 11 (build 22000 or later) and .NET 8. Build and package commands, architecture options, test instructions, development signing, installation, and opt-in diagnostics are documented in the [build and package guide](docs/build-and-package.md).

## Hardware validation

See [hardware validation](docs/hardware-validation.md) for the recorded device observations, known limitations, and validation gaps. Hardware-dependent readings are best-effort and can differ between systems.
