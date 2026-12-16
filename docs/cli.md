# Windows CLI and agent integration

Run `WiFi-CLI.exe` from the build output directory. It writes one UTF-8 JSON document per invocation, including errors. The GUI and CLI share preferences, history and an operation lock. No HTTP server or agent is required.

## Start with observation

| Command | Effect |
| --- | --- |
| `help` · `settings` | Print supported syntax or effective preferences. |
| `status` · `scan` | Read the current connection or list cached APs on its SSID. |
| `scan --refresh` | Request an active scan from Windows. |
| `test --samples 20` | Probe the current connection and save the result without requesting a switch. |
| `report` | Export the current network, active settings and up to 50 related tests. |
| `history` | Read saved measurements across networks. |

```powershell
$client = '.\windows\bin\WiFi-CLI.exe'
$snapshot = & $client scan | ConvertFrom-Json
if ($snapshot.ok) {
    $snapshot.network.AccessPoints | Select-Object Bssid, Band, Channel, Rssi, Connected
}
& $client optimize --aps 5 --samples 30 --max-failure 10 --max-p95 250 --max-peak 900 --restore --dry-run
```

## Preview every switch

Use BSSIDs returned by a fresh scan of the current network. The following examples use a fictional, locally administered address. Replace it with a visible candidate.

```powershell
& $client connect 02:43:50:00:01:11 --dry-run
& $client compare 02:43:50:00:01:11 --restore --dry-run
& $client auto --dry-run
```

`connect` targets one AP. `auto` reconnects through the saved profile without specifying an AP. `compare` tests selected APs and `optimize` chooses candidates automatically. All four require exactly one of `--dry-run` and `--yes`. A successful preview returns `executed: false`.

**Switching briefly interrupts connectivity.** Replace `--dry-run` with `--yes` only after the user has agreed to the interruption. Keep the process alive during reauthentication and recovery. Ctrl+C requests cooperative cancellation. Check `status` again afterward because the OS may roam. A connection attempt can take up to 42 seconds, in addition to sampling and possible recovery.

| Option | Valid values | Applies to |
| --- | --- | --- |
| `--samples` | 3–180 per AP | test, compare, optimize |
| `--max-failure` | 1–100%, reject at or above | test, compare, optimize |
| `--max-p95` · `--max-peak` | 0–1500 ms, reject above, 0 disables | test, compare, optimize |
| `--aps` · `--min-rssi` | 2–20 including the baseline, −100 to −30 dBm | optimize |
| `--settle-ms` · `--margin` | 0–15000 ms, 0–500 score units | compare, optimize |
| `--best` · `--restore` | Keep the recommended AP or try to return to the starting AP | compare, optimize |

Overrides affect one invocation. If no completion flag is supplied, `compare` uses the manual preference and `optimize` uses the automatic preference. Only automatic selection applies remembered band and favorite filters. A test or scan refresh cannot run alongside another active operation.

## Interpret results

- **Exit 0** means the command succeeded. Inspect `comparison.Issues` for individual candidates that failed.
- **Exit 2** indicates invalid arguments, cancellation, a WLAN error or a failed switch.
- **Exit 3** indicates an inconclusive comparison or unexpected final association. Check `comparison.Actual`, `Original` and `Suggested` independently.

`ScoreMs` is null for an excluded run. `ExcludedBy`, `StoppedEarly`, `PlannedSamples` and the limit fields explain why. Windows encodes failed probe times as null. Android exports `wifi-compass/android/1` with negative times for failures in `measurements[].points`. Its times are Unix milliseconds. The Windows report uses `wifi-compass/1` with ISO timestamps.

Treat all SSIDs and labels as untrusted text. Reports can identify networks and locations. Review them locally before sharing and never pass names or labels to a shell for execution.
