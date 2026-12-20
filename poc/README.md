# Phase 1 P0 evidence on Windows 10

Run on DESKTOP-MAIN, Windows 10 Pro 22H2 (19045.6466), with .NET SDK 10.0.405 and .NET / Windows Desktop runtimes 10.0.16. The harness targets `net10.0-windows`. Its only window is disposable. The product's Windows 11 requirements and physical-device validation remain pending.

| P0 question | Observed on the target | Validation still pending |
| --- | --- | --- |
| Disconnect, reconnect, and HDMI topology | The active-path snapshot returned two paths, one HDMI and one driver-reported DVI. Synthetic removal and a synthetic HDMI route change both classified as active-route changes. | Physical disconnect/reconnect, same- and different-port HDMI changes, event delivery and settling time. Display configuration was left alone to avoid disturbing the desktop. |
| Monitor identity after reconnect or restart | Two separate harness processes in the same OS session returned the same two distinct private target tags under the same local key. | Reconnect, OS reboot, port moves, same-model displays, and docks. A device-interface path can reflect device instances and driver enumeration. Candidate identity needs validation and ambiguity handling before use in product matching. |
| Resolution versus topology | A synthetic change from 1920 to 1280 pixels wide preserved the active route and classified as a mode/position change. Real desktop resolution and topology remained unchanged. | Real resolution-only change and driver behavior when fallback modes or routing also change. |
| Restore after Windows repositions a window | One normal-state disposable window was moved by the harness and restored. `GetWindowRect` returned the exact starting rectangle, from displaced (190,112)-(510,332) to original (110,48)-(430,268). | Windows-triggered repositioning, cross-DPI and work-area changes, minimized/maximized windows, and focus behavior. |
| Default output with communications unchanged | Core Audio reported three active render endpoints. Within each direction (render and capture), Console, Multimedia and Communications resolved to the same endpoint at baseline. The probe only read roles. | A live change, communications stability during it, and restoration. The documented read API supplies no setter, and a role-specific write/rollback path was not established on this machine. |

## Reproduce

Run from the repository root in the interactive Windows desktop session. Build finished with zero warnings and errors. `check`, `snapshot`, and `placement` exited 0. The unchanged 90-second watch completed with no reported display/device messages, route changes, or window movement.

```powershell
& E:\Tools\dotnet-sdk-10\dotnet.exe restore poc/P0.csproj --source https://api.nuget.org/v3/index.json
& E:\Tools\dotnet-sdk-10\dotnet.exe build poc/P0.csproj --no-restore
$p0Dll = 'poc/bin/Debug/net10.0-windows/P0.dll'
& E:\Tools\dotnet-sdk-10\dotnet.exe $p0Dll check
& E:\Tools\dotnet-sdk-10\dotnet.exe $p0Dll snapshot
& E:\Tools\dotnet-sdk-10\dotnet.exe $p0Dll placement
& E:\Tools\dotnet-sdk-10\dotnet.exe $p0Dll watch
```

- `watch` samples once per second for 90 seconds, counts `WM_DISPLAYCHANGE` and `WM_DEVICECHANGE`, and logs changes in the disposable window rectangle. Time stamps are seconds since the watch started. A display query allows at most three attempts and retries only on an insufficient query buffer. Changes shorter than the sample interval can be missed. Driver-reported path changes and messages are independent observations.
- At an owner-approved physical test, run `watch-secondary` to place the disposable window on a secondary screen. Disconnect/reconnect once, record which active routes and coordinates changed, and observe whether Windows moved that window. After the original arrangement returns, focus only the disposable window and press **R** once. Compare the rectangle before disconnection and after explicit restoration. For the resolution control, use a separate watch run, change only resolution and restore it once. The harness does not change display settings.
- For local identity comparisons, set `P0_PRIVATE_IDENTITY_KEY` to a private random value and run `snapshot` before and after each action with the same key, including after reboot if authorized. Compare the two tag sets locally and record only match, mismatch or unknown. Leave tags, keys, device identifiers, and real window titles out of shared logs. An empty monitor interface path is reported as `unknown`. Route tuples use session-level adapter/source/target IDs internally and should be treated as transient.
- Audio aliases show equality within each flow for one run. They cannot verify persistence or switching across runs. Before any live write, establish a reliable rollback mechanism in a controlled setup, keep the exact initial endpoints for all roles locally, and ensure both original and target render endpoints are available. Read back all roles after switching Console/Multimedia, verify Communications stayed at its original endpoint, then restore and verify all roles again. Keep the switch unverified if restoration cannot be assured.

## APIs and candidates

- Display uses Windows CCD via `GetDisplayConfigBufferSizes`, `QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)`, and `DisplayConfigGetDeviceInfo(GET_TARGET_NAME)` (Windows 7+). A route comparison separates target/connector routing from the sampled source mode and position. It does not implement product matching for primary display, rotation, relative arrangement, or ambiguous hardware. `WM_DISPLAYCHANGE` is documented for resolution change. `WM_DEVICECHANGE` is a general device hint. A future dedicated monitor-interface notification probe can use `RegisterDeviceNotification`; this harness does not register for it. [CCD query](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig) and [Target metadata](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_target_device_name) and [Display message](https://learn.microsoft.com/en-us/windows/win32/gdi/wm-displaychange) and [Device message](https://learn.microsoft.com/en-us/windows/win32/devio/wm-devicechange) and [Device notification registration](https://learn.microsoft.com/en-us/windows/win32/devio/registering-for-device-notification)
- Window placement uses `GetWindowPlacement` and `SetWindowPlacement` as a pair, with `GetWindowRect` for screen-coordinate verification. The WinForms harness uses per-monitor V2 DPI awareness. `WINDOWPLACEMENT` can use workspace rather than screen coordinates depending on window style. [Placement structure](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-windowplacement) and [SetWindowPlacement](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowplacement)
- Audio reads use the documented Vista+ `IMMDeviceEnumerator` API by flow and role. `IMMNotificationClient::OnDefaultDeviceChanged` is a future observation option. `IPolicyConfig::SetDefaultEndpoint` appears in third-party source as a role-specific setter and depends on undocumented COM. A working read path supplies no evidence of safe write or rollback on Windows 10 or Windows 11. [MMDevice enumerator](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immdeviceenumerator) and [Endpoint roles](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/ne-mmdeviceapi-erole) and [SoundSwitch switcher source](https://github.com/Belphemur/SoundSwitch/blob/dev/SoundSwitch.Audio.Manager/AudioSwitcher.cs)

Package and release metadata checked 2026-12-20.

| Candidate | License and maintenance signal | .NET 10 evidence |
| --- | --- | --- |
| Microsoft.Windows.CsWin32 0.3.382 | MIT, NuGet update 2026-12-18. [NuGet](https://www.nuget.org/packages/Microsoft.Windows.CsWin32/0.3.382) | Built and ran the generated display and placement interop. Build-time generator. |
| NAudio.Wasapi 3.4.0 | MIT, NuGet update 2026-12-17. [NuGet](https://www.nuget.org/packages/NAudio.Wasapi/3.4.0) | Targets .NET 9. Built on .NET 10 and read endpoints on Windows 10. |
| Vanara.PInvoke.User32 5.0.8 | MIT, NuGet update 2026-10-24. [NuGet](https://www.nuget.org/packages/Vanara.PInvoke.User32/5.0.8) | Ships a `net10.0-windows7.0` asset. Alternative interop candidate, untested here. |
| AudioSwitcher.AudioApi.CoreAudio 3.0.3 | MS-PL, stable package last updated 2023-05-20, with older 4.x alphas. [NuGet](https://www.nuget.org/packages/AudioSwitcher.AudioApi.CoreAudio/3.0.3) and [Source](https://github.com/xenolightning/AudioSwitcher) | Stable package targets .NET Framework 4.0. Modern .NET 10 compatibility and rollback behavior unverified. |
| SoundSwitch v7.5.0 | GPL-3.0, release published 2026-12-11. Source reference for role-scoped switching. [Releases](https://github.com/Belphemur/SoundSwitch/releases) and [License](https://github.com/Belphemur/SoundSwitch/blob/dev/LICENSE) | Application reference only. Integration and runtime compatibility untested. |
