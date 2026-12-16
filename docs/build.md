# Building and testing Wi-Fi Compass

Run the commands from the repository root in **PowerShell 7 on Windows**. Neither app needs a hosted service. The Windows and Android clients can be built independently.

## Windows desktop and CLI

Install Visual Studio Build Tools 2022 with the .NET desktop build tools, Roslyn and the .NET Framework 4.8.1 Developer Pack. The build locates the compiler through `vswhere`. No NuGet restore is required.

```powershell
.\windows\build.ps1 -Checks
.\windows\bin\Checks.exe
.\windows\bin\WiFi-CLI.exe help
.\windows\bin\WiFi-Compass.exe
```

The GUI and CLI are independent x64 executables. The XAML, icon and localization table are embedded at compile time. Run `windows/Icon.ps1` only when changing the icon. Preserve the exact text, spacing and escaped newlines in `windows/i18n.tsv`. The three columns are Simplified Chinese, English and Japanese.

The checks use a scripted radio, fake probes and an in-memory network history. They cover wrong associations, cancellation, recovery, threshold boundaries, language changes and WPF layout. The only test files written are in the build output folder. No real Wi-Fi connection is needed for these checks.

## Android

Install JDK 17 and the Android SDK with **Platform 36** and **Build Tools 36.0.0**. Put `java`, `javac`, `jar` and `keytool` on `PATH`. Set `ANDROID_HOME` to the SDK directory or supply the directory directly with `-Sdk`.

```powershell
.\android\build.ps1 -Sdk $env:ANDROID_HOME
```

The script compiles the resources, Java and DEX, assembles the APK, runs zipalign and verifies its signature. The installable file is `apk-build/WiFi-Compass-Android.apk`. Android 10 (API 29) or newer is required. Use a device with Wi-Fi and a current Android System WebView.

**Signing** · The first build creates `keys/compass.p12` and a DPAPI-protected passphrase in `keys/local.dpapi`. Keep both private. The protected passphrase depends on the Windows user profile. Plan your own secure backup and recovery before distributing an APK. Android requires a compatible signing certificate to update an installed app. `-KeyDir` and `-OutDir` accept alternative paths.

### Offline checks

```powershell
javac -encoding UTF-8 -d android/build/classes android/src/Probe.java android/tests/Checks.java
java -cp android/build/classes app.wificompass.local.Checks
```

The optional UI test needs Node.js, Playwright and Chrome. It launches an isolated headless browser with synthetic network data and a mock `Device` bridge. It does not test the Android permission dialog or a real radio.

```powershell
npm install --no-save --no-package-lock playwright
# Set CHROME_PATH if Chrome is installed outside its default Windows location.
node android/tests/android-ui.cjs
```

### Refresh the screenshots

After both offline suites pass, copy only the named fixture renders. Review the resulting screenshots before committing.

```powershell
foreach ($lang in 'en', 'zh-CN', 'ja') {
    Copy-Item "windows/bin/windows-$lang.png" docs/images/
    Copy-Item "windows/bin/options-$lang-1.png" "docs/images/rules-$lang.png"
    Copy-Item "android/build/previews/android-$lang.png" docs/images/
    Copy-Item "android/build/previews/compare-$lang.png" docs/images/
}
```

## Where to make changes

| Area | Entry points |
| --- | --- |
| Native WLAN calls and BSS parsing | [Wireless.cs](../windows/Wireless.cs) |
| Windows comparison, probes and rollback | [Engine.cs](../windows/Engine.cs) |
| Desktop layout and settings | [Main.xaml](../windows/Main.xaml) · [App.cs](../windows/App.cs) · [Settings.cs](../windows/Settings.cs) · [Preferences.cs](../windows/Preferences.cs) |
| JSON commands | [Cli.cs](../windows/Cli.cs) · [CLI guide](cli.md) |
| Android permissions, Wi-Fi and WebView bridge | [MainActivity.java](../android/src/MainActivity.java) · [Probe.java](../android/src/Probe.java) |
| Android scoring and interface | [core.js](../android/assets/core.js) · [app.js](../android/assets/app.js) · [style.css](../android/assets/style.css) |

When changing the score or thresholds, update the C# and JavaScript implementations together. Include boundary tests for failed samples, a single spike and a tied baseline. For UI changes, check all three languages at narrow widths. Use fabricated data in bug reports and remove SSIDs, BSSIDs, room names, timestamps and local paths from logs.
