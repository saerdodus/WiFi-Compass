<p align="center"><a href="./README.md">English</a> &nbsp; · &nbsp; <a href="./README.zh-CN.md">简体中文</a> &nbsp; · &nbsp; <strong>日本語</strong></p>

<p align="center"><img src="./docs/images/banner.svg" width="100%" alt="Wi-Fi Compass"></p>

<p align="center"><strong>同じ Wi-Fi 名の中から、遅延の少ない安定した接続先を探せます。</strong></p>

<p align="center">
  <a href="https://github.com/saerdodus/WiFi-Compass/releases/latest/download/WiFi-Compass-Windows-x64.zip"><strong>Windows x64 ポータブル版</strong></a> &nbsp; · &nbsp;
  <a href="https://github.com/saerdodus/WiFi-Compass/releases/latest/download/WiFi-Compass-Android.apk"><strong>Android 10 以降の APK</strong></a> &nbsp; · &nbsp;
  <a href="https://github.com/saerdodus/WiFi-Compass/releases">リリース一覧とチェックサム</a>
</p>

電波は強いのに、リモートデスクトップの画面がときどき止まる。そんなときに、Wi-Fi Compass は同じネットワーク名のアクセスポイント（AP）を BSSID で区別し、接続にかかる時間や遅延の急増、接続失敗の頻度を比較します。

[ビルド方法](#ビルド方法) &nbsp; · &nbsp; [Windows CLI](./docs/cli.md) &nbsp; · &nbsp; [開発ガイド](./docs/build.md) &nbsp; · &nbsp; [MIT ライセンス](./LICENSE)

![6 台の AP の信号強度と P95 を比較する Windows のメイン画面](./docs/images/windows-ja.png)

**画面の見方**　チャネル 36 は −48 dBm と電波が強い一方で、P95 は 98 ms です。チャネル 149 は −59 dBm でも P95 は 36 ms に収まっています。どちらも測定の失敗はありません。画面が頻繁に止まるなら、まずチャネル 149 の AP を試す価値があります。

## 教室や作業場所が変わったら

1. **Wi-Fi に接続する。** 端末の設定で Wi-Fi に接続し、必要な認証を済ませます。初期表示は簡体字中国語です。「设置」の言語欄から「日本語」を選べます。
2. **「現在の AP を測定」を選ぶ。** 初期設定では接続を切り替えずに 20 回測定します。大きな遅延が 1 回だけ発生した場合、P95 に表れないことがあるので、最大値も確認してください。
3. **候補を比較する。** まずは接続中の AP を含めて 3 台を選び、異なるチャネルや周波数帯を試します。AP の切り替え時には通信が一時的に途切れるため、通話中やリモート操作中は避けてください。

| Windows x64 | Android 10 以降 |
| --- | --- |
| 保存済みの Wi-Fi プロファイルで特定の BSSID への接続を要求できます。「自動比較」の完了後は、最適な AP に接続するか、元の AP に戻すかを選べます。 | 「比較」画面の案内に沿って測定します。端末の Wi-Fi 設定から戻ると、実際の BSSID を確認します。中断した比較も再開できます。 |
| Windows が別の AP を選んだり、その後ローミングしたりする場合があります。接続先を確認し、切り替えに失敗した場合は元の接続への復帰を試みます。 | 最終的な接続先は Android が決めます。対応する WPA2/WPA3 パーソナルネットワークでは AP を提案できます。企業や大学のアカウント認証は端末の設定で行います。 |

<p align="center">
  <img src="./docs/images/android-ja.png" width="38%" alt="Android の接続状態と遅延グラフ"> &nbsp; &nbsp;
  <img src="./docs/images/compare-ja.png" width="38%" alt="Android の比較画面で 3 台の AP を選択">
</p>

<p align="center"><sub>アプリの実際の画面にサンプルデータを表示しています。Android のプレビューでは端末との通信を模擬しています。</sub></p>

## スコアの仕組み

各回の測定では、`1.1.1.1:443` への TCP 接続時間と、Wi-Fi アダプターの IPv4 DNS サーバーに `example.com` を問い合わせた際の応答時間を同時に計測します。タイムアウトはそれぞれ約 1.5 秒です。DNS は切り分けに使い、スコアには TCP のみを使います。Parsec で接続する相手までの実際の遅延は、この値からは分かりません。

```text
スコア = 0.35 × 中央値（ms）+ 0.65 × P95（ms）+ 1500 ×（失敗回数 / 測定回数）
```

スコアが低いほど高評価です。失敗した測定は失敗率に含め、中央値と P95 は成功した測定だけで計算します。初期設定では、元の AP が除外条件に該当せず、最小スコアとの差が 5 点以内なら元の AP を優先します。

<details>
<summary><strong>測定回数、除外条件、早期終了の設定を見る</strong></summary>

| 設定 | 初期値 | 動作 |
| --- | --- | --- |
| AP 台数 / 1 台あたりの回数 | 3 台 / 20 回 | 2～20 台、各 3～180 回を指定できます。 |
| 最低信号強度 | −76 dBm | 候補の自動選択にのみ適用します。接続中の AP は必ず含めます。 |
| TCP 失敗率 | 50% | しきい値以上で除外します。タイムアウトも失敗に含みます。 |
| P95 / 最大値 | 両方とも無効 | 上限を超えた場合に除外します。0 で個別に無効にできます。 |
| 早期終了 | 無効 | 失敗回数または最大値で除外が確定した候補は測定を打ち切れます。元の AP は最後まで測定します。 |

![Windows の除外条件の設定画面](./docs/images/rules-ja.png)

</details>

## ビルド方法

Windows の PowerShell 7 でリポジトリのルートに移動します。各アプリは個別にビルドできます。環境の準備、オフラインテスト、署名、スクリーンショットの生成については[開発ガイド](./docs/build.md)をご覧ください。

**Windows**　Roslyn を含む Visual Studio Build Tools 2022 と .NET Framework 4.8.1 Developer Pack を用意します。

```powershell
.\windows\build.ps1 -Checks
.\windows\bin\Checks.exe
.\windows\bin\WiFi-Compass.exe
```

**Android**　JDK 17、Android SDK Platform 36、Build Tools 36.0.0 を用意します。初回ビルド時にローカル署名鍵が作成され、`apk-build/WiFi-Compass-Android.apk` が出力されます。`keys/` は公開せず、安全に保管してください。

```powershell
.\android\build.ps1 -Sdk $env:ANDROID_HOME
```

## プライバシーと自動化

- 測定履歴、お気に入り、メモは端末内に保存します。測定時には上記の接続先と通信します。どちらのアプリも単独で動作し、専用アカウント、サーバー、AI エージェントは不要です。
- BSSID の取得には端末の許可が必要です。Android では正確な位置情報の利用を許可して位置情報サービスを有効にし、必要に応じて付近の Wi-Fi デバイスへのアクセスも許可してください。スキャン結果はキャッシュの場合があります。
- JSON レポートにはネットワーク名、BSSID、時刻、メモ、直近 50 件までの関連する測定が含まれます。共有前に内容を確認してください。対応する MIND の学内 Wi-Fi に接続中は、Android 版で関連する SSID もまとめて表示します。
- [Windows CLI](./docs/cli.md) は UTF-8 の JSON を出力します。`WiFi-CLI.exe optimize --dry-run` で予定を確認できます。接続先を変更するコマンドは、明示的に `--yes` を指定した場合にのみ実行されます。

## コントリビューター

[saerdodus](https://github.com/saerdodus) が Wi-Fi Compass を立ち上げ、メンテナンスを担当しています。[OpenAI Codex](https://github.com/codex) は Windows 版と Android 版の開発、自動テストの作成、ドキュメントの整備を支援しました。

改善の提案やプルリクエストを歓迎します。不具合報告には架空のデータを使い、変更したアプリの[オフラインテスト](./docs/build.md)を実行してください。[MIT ライセンス](./LICENSE)で公開しています。
