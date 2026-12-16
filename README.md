<p align="center"><strong>English</strong> &nbsp; · &nbsp; <a href="./README.zh-CN.md">简体中文</a> &nbsp; · &nbsp; <a href="./README.ja.md">日本語</a></p>

<p align="center"><img src="./docs/images/banner.svg" width="100%" alt="Wi-Fi Compass"></p>

<p align="center"><strong>Find the steadier access point when several share one Wi-Fi name.</strong></p>

<p align="center">
  <a href="https://github.com/saerdodus/WiFi-Compass/releases/latest/download/WiFi-Compass-Windows-x64.zip"><strong>Windows x64 · Portable ZIP</strong></a> &nbsp; · &nbsp;
  <a href="https://github.com/saerdodus/WiFi-Compass/releases/latest/download/WiFi-Compass-Android.apk"><strong>Android 10+ · APK</strong></a> &nbsp; · &nbsp;
  <a href="https://github.com/saerdodus/WiFi-Compass/releases">All releases &amp; checksums</a>
</p>

Wi-Fi Compass measures how long connections take, how often they fail and how bad the spikes get. Compare access points (APs) by their individual radio addresses (BSSIDs) before a remote desktop session, a call or a game.

[Build the apps](#build-the-apps) &nbsp; · &nbsp; [Windows CLI](./docs/cli.md) &nbsp; · &nbsp; [Developer guide](./docs/build.md) &nbsp; · &nbsp; [MIT license](./LICENSE)

![Windows dashboard with six APs, their signal levels and P95 latency](./docs/images/windows-en.png)

**Reading the example** · Channel 36 has the stronger signal at −48 dBm, but its P95 is 98 ms. Channel 149 reaches only −59 dBm and has a P95 of 36 ms. Both completed every probe. Channel 149 is worth trying first if your session keeps stuttering.

## Try it on your network

1. **Connect normally.** Join Wi-Fi in system settings and complete any sign-in. Both apps start in Simplified Chinese. Open **设置 → 语言** and choose English or Japanese.
2. **Measure your baseline.** Choose **Test current AP**. The default run collects 20 samples without requesting a switch. Look at the peak as well as P95, which can miss a single large spike.
3. **Compare candidates.** Start with three APs, including the current one. Try different channels and bands. A comparison that switches APs can briefly interrupt a call or a remote desktop session.

| Windows x64 | Android 10+ |
| --- | --- |
| Select a row to request a specific BSSID on the current saved Wi-Fi profile. **Auto-select** can test candidates and keep the winner or restore the original connection. | **Compare** guides you through the list and verifies the actual BSSID after you return from system settings. You can resume a saved comparison. |
| Windows may choose another AP or roam later. The app checks the result and attempts recovery after a failed switch. | Android decides which AP to join. Supported WPA2/WPA3 personal networks can receive a suggestion. Enterprise sign-in stays in system settings. |

<p align="center">
  <img src="./docs/images/android-en.png" width="38%" alt="Android link quality and latency chart"> &nbsp; &nbsp;
  <img src="./docs/images/compare-en.png" width="38%" alt="Android guided AP comparison with three candidates selected">
</p>

<p align="center"><sub>Actual app layouts rendered with synthetic data. Android previews use a simulated device bridge.</sub></p>

## How the ranking works

Each sample times a TCP connection to `1.1.1.1:443` and a DNS query for `example.com` through the Wi-Fi adapter’s IPv4 resolver. Both probes have a timeout of about 1.5 seconds. DNS helps diagnose the path. The score uses only TCP and cannot tell you the exact latency to your Parsec host.

```text
score = 0.35 × median_ms + 0.65 × P95_ms + 1500 × (failed / sent)
```

Lower scores win. Failed probes count toward the failure rate and stay out of percentiles. With the defaults, an eligible starting AP stays preferred if it is within five points of the best score.

<details>
<summary><strong>Adjust the sample count, exclusions and early stop</strong></summary>

| Setting | Default | Behavior |
| --- | --- | --- |
| APs / samples per AP | 3 / 20 | Choose 2–20 APs and 3–180 samples each. |
| Minimum signal | −76 dBm | Filters automatic picks. The current AP is always included. |
| TCP failures | 50% | Reaching the limit excludes the AP. Timeouts count as failures. |
| P95 / peak | Off / Off | Exclude only above the limit. Zero disables each limit. |
| Early stop | Off | A challenger can stop once failures or a peak already rule it out. The baseline runs in full. |

![Windows exclusion rule settings](./docs/images/rules-en.png)

</details>

## Build the apps

Use PowerShell 7 on Windows from the repository root. Build either client independently. The [developer guide](./docs/build.md) covers setup, offline tests, signing and screenshot generation.

**Windows** · Visual Studio Build Tools 2022 with Roslyn and the .NET Framework 4.8.1 Developer Pack.

```powershell
.\windows\build.ps1 -Checks
.\windows\bin\Checks.exe
.\windows\bin\WiFi-Compass.exe
```

**Android** · JDK 17, Android SDK Platform 36 and Build Tools 36.0.0. The script creates a local signing key on first use and writes `apk-build/WiFi-Compass-Android.apk`. Keep `keys/` private.

```powershell
.\android\build.ps1 -Sdk $env:ANDROID_HOME
```

## Privacy and automation

- Measurements, favorites and labels stay on the device. Active tests contact the two endpoints described above. Both clients work without an agent, account or hosted backend of their own.
- Allow the system permissions needed to see BSSIDs. Android uses precise location access, enabled location services and, where applicable, nearby Wi-Fi access. A scan can return cached results.
- JSON reports can contain network names, BSSIDs, timestamps, notes and up to 50 related tests. Review them before sharing. Android also groups the supported MIND campus SSIDs when one is active.
- The [Windows CLI](./docs/cli.md) provides UTF-8 JSON. Preview a plan with `WiFi-CLI.exe optimize --dry-run`. Commands that switch networks require an explicit `--yes` to execute.

## Contributors

[saerdodus](https://github.com/saerdodus) created and maintains Wi-Fi Compass. [OpenAI Codex](https://github.com/codex) assisted with development of the Windows and Android clients, automated tests and documentation.

Contributions are welcome. Please use synthetic data in issues and run the [offline checks](./docs/build.md) for the client you change. Released under the [MIT license](./LICENSE).
