# Building, testing, packaging and installing SystemMonitor

This document is the reproducible path from a clean checkout to an
installed widget. Every command below was actually run on the machine this
was written on; where a step could not be verified there, it says so
explicitly under [Windows-only verification still pending](#windows-only-verification-still-pending).

## Prerequisites

| Requirement | Version used | Notes |
|---|---|---|
| .NET SDK | 11.0 | `dotnet --version` |
| Windows SDK | 10.0.26100.0 | Provides `makeappx.exe` and `signtool.exe` |
| Windows 11 | 22H2 (build 22000) or later | The widget extension requires 22000 |

The Windows App SDK (2.7.2) and the LibreHardwareMonitorLib sensor
backend (0.9.6) are NuGet package references, as are System.Management,
System.Diagnostics.PerformanceCounter and System.Security.Permissions
(11.0.1). They restore automatically; nothing is vendored into the
repository.

## 1. Clean checkout

```powershell
git clone <repository-url> SystemMonitor
cd SystemMonitor
git submodule update --init --recursive   # if the repository uses submodules
dotnet restore
```

The repository keeps diagnostic tools, projects and validation fixtures
under `build/`; it does not ignore that directory wholesale. The generated
`build/package-root/`, `build/publish-temp/` and `build/msix-output/`
directories and the retired deployment snapshots are ignored by narrow
path rules in `.gitignore`. The package outputs, signing `.pfx` and runtime
logs are generated. Everything the packaging script needs is created on
demand.

## 2. Build

The project targets `net11.0-windows10.0.26100.0` (with MinVersion 10.0.22000.0)
and uses the Windows App SDK in self-contained mode. It must be built for a specific architecture:
the self-contained Windows App SDK requires an explicit one, and the
default `AnyCPU` platform fails with *"WindowsAppSDKSelfContained requires
a supported Windows architecture."*

```powershell
# x64 (the architecture the package is normally built for)
dotnet build SystemMonitor/SystemMonitor.csproj -c Release -p:Platform=x64

# x86
dotnet build SystemMonitor/SystemMonitor.csproj -c Release -p:Platform=x86

# ARM64
dotnet build SystemMonitor/SystemMonitor.csproj -c Release -p:Platform=ARM64
```

All three were run and all three succeeded with 0 warnings and 0 errors.

## 3. Test

```powershell
dotnet test SystemMonitor.Tests/SystemMonitor.Tests.csproj
```

Result recorded for the current checkout at the final acceptance review on
2026-10-23:

```
Passed!  - Failed: 0, Passed: 598, Skipped: 0, Total: 598, Duration: 6 s
```

That count is historical (2026-10-23); the suite has since grown. Run
`dotnet test` for the current count.

The same suite was forced through a rebuild during that review and again
passed 598/598. The current source build, installed package identity, and
visual/lifecycle evidence are tracked separately in
`docs/hardware-validation.md`; this test result does not establish that the
installed package contains the current source.

The final test run emitted CA1416 analyzer warnings for Windows-only WMI
calls linked into the cross-platform test project. These were not suppressed;
the Release `win-x64` application build completed with zero warnings and
errors.

The suite includes update-pipeline lifecycle regression tests that guard
the activation/deactivation contract. Any change to
`Services/UpdatePipeline.cs` must leave them passing.

It also includes `CpuTemperatureDiagnosticsTests`, which cover the
sensor-selection and diagnostic-diagnosis logic behind an unavailable
temperature. See `docs/hardware-validation.md` §2.12.

The test project links selected production source files directly. It does
**not** reference the Windows App SDK; integration tests inject fake sensor
sources and do not open real hardware. The LibreHardwareMonitor adapter is
linked because the production service constructor references it, so its
package is required at compile time. The suite can therefore run on a build
agent without an attached hardware backend.

## 3a. Authenticode Verification Fixtures (for smoke tests)

The signed PawnIO installer is not part of the repository. Supply it
explicitly (for example, the official installer downloaded from the
PawnIO.Setup release, or the path from the `SYSTEMMONITOR_PAWNIO_SETUP`
environment variable). Its presence does **not** establish trustworthiness;
the smoke test validates its signature against the Windows trust store at
runtime.

### Generating test fixtures

Fixtures are generated on demand from an explicit unsigned publish output.
Use a new isolated temporary directory for the outputs — do not write them
into the repository.

```powershell
# 1. Build and publish to get an unsigned executable
dotnet publish SystemMonitor/SystemMonitor.csproj -c Release -r win-x64 -o <path/to/publish-temp> -p:SelfContained=false -p:PublishReadyToRun=true

# 2. Generate fixtures in a NEW isolated temporary directory
& build/verify-fixtures/create-fixtures.ps1 \
    -UnsignedPublishExe "<path/to/publish-temp>/SystemMonitor.exe" \
    -SignedInstaller "<path/to/PawnIO_setup.exe>" \
    -OutputDir "<new/isolated/temp/dir>"
```

Required parameters:
- `-UnsignedPublishExe`: Path to the unsigned `SystemMonitor.exe` produced by `dotnet publish`. Must be a PE executable with `NotSigned` / `None` Authenticode status.
- `-SignedInstaller`: Path to the valid signed PawnIO installer (expected `Valid` / `Authenticode`).
- `-OutputDir`: A new or empty directory that is **not** `build/verify-fixtures/` and does not already contain `unsigned_fixture.exe` or `modified_signed.exe`.

Optional parameters (recorded as supplied metadata only):
- `-SourceCommit`: Git commit hash (not validated)
- `-PublishCommand`: Command string used to publish (not validated)

The script writes two fixtures into `OutputDir`:
- `unsigned_fixture.exe` — copy of the input, validated as unsigned
- `modified_signed.exe` — copy of the supplied signed installer with one byte appended to break the signature

### Running the smoke test

```powershell
& build/verify-fixtures/run-smoke.ps1 \
    -UnsignedFixture "<new/isolated/temp/dir>/unsigned_fixture.exe" \
    -SignedInstaller "<path/to/PawnIO_setup.exe>" \
    -ModifiedFixture "<new/isolated/temp/dir>/modified_signed.exe"
```

All three parameters are mandatory. The test validates:
1. Unsigned fixture → `NotSigned` / `None`
2. PawnIO installer → `Valid` / `Authenticode`, signer subject matches expected value, timestamp present
3. Modified fixture → non-`Valid` (signature broken by tampering)

**These smoke tests cover Authenticode signature-handling logic only.**
They do **not** validate new-device installation, widget rendering, or CPU-temperature readings.

The extracted MSIX directory (`build/verify-extract8/`) is no longer required
for this workflow. Fixtures are generated directly from the unsigned publish
output.

Generated fixtures must remain untracked (they are excluded by `.gitignore`).

## 4. Package

```powershell
# The password is read from the environment. It is never stored in the
# repository and never has a default value.
$env:SYSTEMMONITOR_CERT_PASSWORD = '<your password>'

./build/Create-TestMsix.ps1 -Runtime win-x64
```

If `SYSTEMMONITOR_CERT_PASSWORD` is not set, the script prompts for the
password with `Read-Host -AsSecureString`, so the input is not echoed and
does not appear in the shell history. The prompt needs an interactive
console; in a non-interactive shell, set the environment variable
instead. The `-CertPassword` parameter is also accepted; prefer the
environment variable so the password does not end up in the shell
history or a process listing.

Useful parameters:

- `-Runtime` (default `win-x64`): `win-x64`, `win-x86` or `win-arm64`.
- `-PackageVersion` (default: none): four-part version stamped into the
  packaged manifest's `Identity/@Version`. When omitted, the placeholder
  version in the checked-in manifest is kept.
- `-CertificateThumbprint` (default: none): SHA-1 thumbprint of a
  certificate in `CurrentUser\My` to sign with. It is validated up front
  (private key present, currently valid, subject exactly matching the
  package publisher); validation failure is a hard error with no
  fallback. When omitted, a trusted root certificate is reused if
  available, otherwise a new self-signed certificate is created.
- `-OutputFolder` (default `msix-output`): folder under `build/` that
  receives the outputs.

The script:

1. publishes the project for the requested runtime,
2. assembles the package root from the published output,
3. rewrites the manifest's identity and architecture through the XML DOM
   (not with regular expressions over the raw text),
4. packs the root with `makeappx pack`,
5. signs the package with `signtool`.

The outputs land in `build/msix-output/`:

| File | Contents |
|---|---|
| `SystemMonitor.msix` | The signed package |
| `testcert.pfx` | The signing certificate **with its private key** — left in the output folder; delete it after installing |
| `testcert.cer` | The public half of that certificate |

### The manifest rewrite

`build/Create-TestMsix.ps1` edits `SystemMonitor/SystemMonitor/Package.appxmanifest`
through `System.Xml.XmlDocument` and sets only three attributes on the
`Identity` element: `Name`, `Publisher` and `ProcessorArchitecture`. It
also resolves the `$targetnametoken$` executable token on the element
that carries it.

Everything else is left untouched, deliberately:

- the package identity stays `com.test.systemmonitor` / `CN=Developer`,
- the COM class id stays `f72c45b3-9fa6-4155-82de-ab4ccf67cdb8`, in both
  the `com:Class` registration and the `uap3:CreateInstance` activation,
- the widget extension id stays `SystemMonitorWidget`,
- the `runFullTrust` capability stays.

### Architecture

`-Runtime` accepts `win-x64`, `win-x86` and `win-arm64`, and the manifest's
`ProcessorArchitecture` is set to match. Any other value is a hard error
rather than a silent fallback.

### Output path safety

The script deletes and recreates `build/publish-temp/`,
`build/package-root/` and `build/msix-output/`. Before any recursive
deletion, each path is resolved to an absolute path and checked to be
strictly inside `build/`, to be a directory rather than a file, and not to
be a symlink or junction. A path that fails any of those checks aborts
the run.

## 5. Install

```powershell
# Trust the test signer (only needed for a self-signed test package).
# Run this PowerShell session as Administrator; machine-wide trust requires elevation.
./build/install-cert.ps1

# Install the package
./build/install-msix.ps1
```

`install-cert.ps1` exports the public certificate from the PFX and adds it
to `LocalMachine\TrustedPeople`. It needs an elevated PowerShell session,
does not need the private key, and never writes one out. Before removing an
existing package, `install-msix.ps1` checks that the MSIX signer is trusted
on the machine: either its exact certificate is in
`LocalMachine\TrustedPeople`, or its certificate chain validates for code
signing using the machine trust context (roots trusted only by the current
user do not count). Expired certificates and certificates whose EKU excludes
code signing are rejected. If neither trust route applies, the script stops
and prints the exact elevated `install-cert.ps1` command to fix trust; the
existing package is left installed. After the trust check, the script
removes any existing `com.test.systemmonitor` package and installs the new
one, so it is a clean reinstall.

To upgrade an installed package directly, close the running app first,
then install with `Add-AppxPackage -Path <msix>`. Running it while the
app is open fails with `0x80073D02`.

Both scripts derive their paths from their own location, so they work from
any checkout path.

To remove the package:

```powershell
Get-AppxPackage -Name "com.test.systemmonitor" | Remove-AppxPackage
```

### Elevated helper publish and install

The elevated CPU-temperature helper is not built or installed by
`Create-TestMsix.ps1`. Publish it separately as a self-contained layout:

```powershell
dotnet publish SystemMonitor.CpuTempHelper/SystemMonitor.CpuTempHelper.csproj -c Release -r win-x64 --self-contained true -o <output dir>
```

The installed helper is a self-contained layout of about 200 files. Install
that output to `C:\Program Files\SystemMonitor\CpuTempHelper`. The app
launches only `SystemMonitor.CpuTempHelper.exe` from that folder, via UAC.

Before launch, the app's path policy requires no reparse points and no
write access for non-administrators on the exe, its folder, and each
ancestor up to Program Files. The file lock applies to the exe only.

### Elevated-helper packaging check

When validating a new elevated-helper build, publish it to a fresh output
directory so stale binaries cannot be mistaken for the candidate. Install
or exercise the helper from an elevated PowerShell prompt, then compare the
candidate and packaged/installed helper hashes:

```powershell
Get-FileHash -LiteralPath "<candidate helper path>" -Algorithm SHA256
Get-FileHash -LiteralPath "<packaged or installed helper path>" -Algorithm SHA256
```

Record the paths and hashes with the validation results. Matching hashes
confirm the compared files are byte-for-byte identical.

## 6. Diagnostics

Diagnostics are off by default. The shipping build previously produced no
diagnostics at all, because every log site was a `Debug.WriteLine`, which
the compiler removes from a Release build.

### Enabling the log

```powershell
$env:SYSTEMMONITOR_DIAGNOSTICS = "1"
```

Accepted values are `1`, `true`, `on` and `yes`. Alternatively, create
`%LOCALAPPDATA%\SystemMonitor\systemmonitor-startup-diagnostics.json`
containing `{"Enabled": true}`; the file is read once at startup, and a
file that did not opt in never overrides an enabling environment opt-in.

This writes a rate-limited log to
`%LOCALAPPDATA%\SystemMonitor\systemmonitor.log`, with UTC timestamps.
The log header shows the assembly build version, not the package
version. Each line records the backend, the operation, the status and
the elapsed time:

```
2026-10-21 06:17:35.234 DEBUG [collector/cpu-load] ok elapsed=0.1ms
2026-10-21 06:17:35.386 ERROR [collector/acpi-thermal-zone] failed elapsed=110.2ms | ManagementException: Access denied
2026-10-21 06:17:35.387 WARNING [sensor/acpi-thermal-zone] unavailable | read failed
2026-10-21 06:17:36.230 INFO [LHM/read] ok elapsed=170.2ms | devices=3
```

Opting in lowers the level threshold to `Debug`, so the successful
collection events are recorded alongside the failures. Without that, the
log would be empty on a healthy machine and there would be no way to
tell "nothing failed" from "nothing ran".

Repeated identical events are collapsed: the first few are written in
full, and then a summary line reports how many were suppressed and how
many occurred in total. A sensor that is genuinely unavailable is
explained once, with a reason, and is not reported again until it
recovers — so a permanently missing sensor does not alarm the user every
five seconds.

The log deliberately does **not** contain serial numbers, machine
identifiers, device names, instance ids, PCI device keys, widget ids,
network interface identities, the account name or file paths. Exception
messages are scrubbed of paths before they are written, and only the
exception *type* is kept — the type is what makes a failure actionable,
and the message is where the identifiers live.

This was verified against a real run: the log of a live collection
contains none of the account name, the CPU model, the LibreHardwareMonitor
device identifiers, the PCI vendor keys or the log's own path, while the
opt-in inventory contains all of them.

### Exporting an inventory

```powershell
# Through the widget host
SystemMonitor.exe --export-diagnostics C:\temp\inventory.txt
SystemMonitor.exe --export-diagnostics=C:\temp\inventory.txt
```

The export is a deliberate, per-request opt-in. It lists every device,
its identity and each sensor's metric, status, value and unit. **This
file describes one machine in detail and may contain device identifiers.**
It is not written unless it is asked for, and it is not written to the
log directory.

## 7. What is not in the repository

| Path | Why |
|---|---|
| `build/package-root/` | Generated by the packaging script |
| `build/publish-temp/` | Generated by `dotnet publish` |
| `build/msix-output/` | Generated by the packaging script |
| `*.msix`, `*.appx`, `*.appxbundle` | Build artifacts |
| `*.pfx`, `*.p12`, `*.snk` | Signing material — **never commit a private key** |
| `certs/` | Signing material — keep signing keys outside the repository |
| `*.log` | Runtime output, describes the author's machine |
| `systemmonitor-inventory.txt` | The opt-in inventory, describes the author's machine |
| `*.pubxml.user` | Per-user publish state |

`build/Create-TestMsix.ps1`, `build/install-cert.ps1` and
`build/install-msix.ps1` are the canonical packaging workflow. Other
tracked files under `build/` support diagnostics, hardware probes and
validation fixtures; those are not packaging inputs.

## 7a. Driving the live Widgets board

The `build/` directory also holds the helper scripts used to drive the
real Widgets board for the live-host validation. They are read-only with
respect to the widget provider: they open the card's own menus, pick a
size, read the rendered text, and capture images. They do not install,
remove or re-register anything.

| Script | What it does |
|---|---|
| `widget-board-probe.ps1` | Reads the card's rendered text; with `-Size`, changes the size through the host's own "More options" menu and verifies the change against the card's rectangle |
| `widget-card-measure.ps1` | Measures one card: the geometry of every rendered text run, and a screenshot cropped to the card |
| `widget-card-shot.ps1` | Captures a screenshot of one card, cropped to its rectangle |
| `widget-card-add.ps1` | Adds the card from the host's "Add widgets" picker |
| `widget-card-remove.ps1` | Removes the card through the card's own "More options" → "Remove" |
| `widget-card-menu.ps1` | Lists what the card's "More options" menu offers |
| `widget-card-menu-click.ps1` | Clicks one item of that menu by name |
| `widget-card-deactivate.ps1` | Measures the provider process's CPU rate, which is the observable that distinguishes "still polling" from "stopped" |
| `widget-provider-list.ps1` | Lists the providers the host's picker shows |
| `widget-desktop-dump.ps1` | Dumps the UI Automation tree of the widgets windows, for finding elements that live in windows of their own |

The board is opened with `Start-Process "ms-widgetboard:"`.

**Note on the picker.** The host's picker is a window of its own, in a
process of its own. It is found by searching the whole desktop for its
title, not by looking inside the board window.

**Note on the menu items.** The host's menu items do not expose an
invoke pattern, so they are clicked with synthetic mouse input at the
point UI Automation reports for them. The first click on a popup that
does not yet own the input focus only takes the focus, which is why
`widget-card-remove.ps1` retries.

## Windows-only verification still pending

The following was actually run on the machine this document was written
on, and passed:

- the packaging script end to end (publish → manifest rewrite → `makeappx
  pack` → `signtool sign`), producing a 67 MB signed package,
- `signtool verify /pa` on the produced package,
- `install-cert.ps1` (the exported `.cer` loads with `HasPrivateKey:
  False`, so only the public half was written out) and `install-msix.ps1`,
- `Add-AppxPackage` and `Get-AppxPackage` on the resulting package, which
  registers as `com.test.systemmonitor_1.0.0.1_x64__1b7q5sa4bwdpa` with
  both extensions present (the COM server and the widget
  `uap3:AppExtension`),
- the COM class id `f72c45b3-9fa6-4155-82de-ab4ccf67cdb8` and the widget
  activation `ClassId`, in the source manifest, in the packed manifest
  and in the installed manifest,
- every LibreHardwareMonitorLib dependency in the published output, in the
  package and in the installed package,
- the `--export-diagnostics` switch against the installed binary, and the
  opt-in log against a real collection, including the check that the log
  contains none of the account name, the CPU model, the device
  identifiers or the PCI vendor keys,
- **the widget rendering and updating on the Widgets board.** The card
  was pinned from the host's own picker, rendered in all three sizes,
  resized, deactivated, reactivated, removed, re-added and duplicated on
  the live board. The rendered text runs were measured with UI
  Automation and the cards were captured as images. The evidence is in
  `docs/hardware-validation.md` §2.6 and §2.9.

The following is still pending, because it needs hardware or an
interactive session that was not available:

- **The x86 and ARM64 packages install.** Both architectures build and
  publish cleanly, their output contains every sensor-backend
  dependency, and their manifests were rewritten to the matching
  `ProcessorArchitecture`, but only the x64 package was taken through the
  full install path.
- **The nvidia-smi fallback path** is exercised on NVIDIA hardware only.
  The parsing and reconciliation logic is covered by fixture tests.
- **AMD GPU paths.** No AMD machine was available; those paths are
  fixture-verified only.
- **Sensors requiring elevation.** The MSR-based CPU temperature and
  clock sensors generally need elevated privileges. On the machine this
  was written on they reported `Failed`, and the log showed the reason
  (`Access denied`) without alarming on every cycle — which is the
  intended behaviour, but it does mean the elevated path is untested.
- **The self-signed certificate is not a real publisher certificate.**
  The identity `CN=Developer` and the `com.test.systemmonitor` package
  identity are development placeholders and must be replaced before any
  real distribution.

## A note on the private key

`build/msix-output/testcert.pfx` contains a private key. It is generated
by `build/Create-TestMsix.ps1`, it is excluded by `.gitignore`, and it has
never been committed — `git log --all -- build/msix-output/testcert.pfx`
returns nothing. It is reported here without its contents.

It should nonetheless be treated as a local development secret. If a
copy of it ever reaches a shared location, the safe response is to
remove the copy and let the packaging script issue a fresh certificate;
the certificate is a self-signed test signer, so rotating it costs
nothing except re-running the install step. Nothing in this repository
rotates or deletes it automatically.

Signing keys are never stored in the repository. Keep them outside the
repository, for example under `Documents\SystemMonitor-signing`. Adding a
rule such as `certs/` to `.gitignore` is not protection: ignored folders
inside the repository are still deleted by `git clean -fdX`, so the
repository must not rely on ignoring to keep secrets safe.
