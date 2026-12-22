# Third-party notices

This file lists the third-party packages that the build pulls in through the
`PackageReference` entries in the project files, plus the transitive
dependencies of `LibreHardwareMonitorLib`. Licenses were read from the
packages' nuspec/metadata on nuget.org (or from the package contents for
file-based license declarations).

## Direct dependencies

| Package | Version | License | Source |
|---|---|---|---|
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.3231 | Microsoft Windows SDK license (custom; license URL: <https://aka.ms/WinSDKLicenseURL>) | <https://www.nuget.org/packages/Microsoft.Windows.SDK.BuildTools/10.0.28000.3231> |
| Microsoft.WindowsAppSDK | 2.7.2 | Microsoft Windows App SDK license ("MICROSOFT SOFTWARE LICENSE TERMS", see `license.txt` in the package) | <https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.2> |
| System.Management | 11.0.1 | MIT | <https://www.nuget.org/packages/System.Management/11.0.1> |
| System.Diagnostics.PerformanceCounter | 11.0.1 | MIT | <https://www.nuget.org/packages/System.Diagnostics.PerformanceCounter/11.0.1> |
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | <https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.6> |
| Microsoft.NET.Test.Sdk | 18.13.0 | MIT | <https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/18.13.0> |
| xunit | 2.9.3 | Apache-2.0 | <https://www.nuget.org/packages/xunit/2.9.3> |
| xunit.runner.visualstudio | 4.0.2 | Apache-2.0 | <https://www.nuget.org/packages/xunit.runner.visualstudio/4.0.2> |
| coverlet.collector | 10.1.1 | MIT | <https://www.nuget.org/packages/coverlet.collector/10.1.1> |
| Microsoft.Extensions.TimeProvider.Testing | 11.1.0 | MIT | <https://www.nuget.org/packages/Microsoft.Extensions.TimeProvider.Testing/11.1.0> |

## Transitive dependencies of LibreHardwareMonitorLib 0.9.6

| Package | Version | License | Source |
|---|---|---|---|
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | <https://www.nuget.org/packages/DiskInfoToolkit/1.1.2> |
| HidSharp | 2.6.4 | Apache-2.0 | <https://www.nuget.org/packages/HidSharp/2.6.4> |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | <https://www.nuget.org/packages/RAMSPDToolkit-NDD/1.4.2> |
| System.Memory | 4.6.3 | MIT | <https://www.nuget.org/packages/System.Memory/4.6.3> |
| System.Threading.AccessControl | 10.0.3 | MIT | <https://www.nuget.org/packages/System.Threading.AccessControl/10.0.3> |

## PawnIO

PawnIO is **GPL-2.0-or-later**, with the linking exception described in the
upstream `COPYING` file. It is installed as a separate signed driver by the
app's setup flow and is not linked into this application.

- Source: <https://github.com/namazso/PawnIO>
- Setup installer: <https://github.com/namazso/PawnIO.Setup>
