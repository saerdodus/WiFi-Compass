<p align="center"><a href="./README.md">English</a> &nbsp; · &nbsp; <strong>简体中文</strong> &nbsp; · &nbsp; <a href="./README.ja.md">日本語</a></p>

<p align="center"><img src="./docs/images/banner.svg" width="100%" alt="Wi-Fi Compass"></p>

<p align="center"><strong>同一个 Wi-Fi 名字下，找出延迟更稳的接入点。</strong></p>

<p align="center">
  <a href="https://github.com/saerdodus/WiFi-Compass/releases/latest/download/WiFi-Compass-Windows-x64.zip"><strong>Windows x64 便携版</strong></a> &nbsp; · &nbsp;
  <a href="https://github.com/saerdodus/WiFi-Compass/releases/latest/download/WiFi-Compass-Android.apk"><strong>安卓 10+ 安装包</strong></a> &nbsp; · &nbsp;
  <a href="https://github.com/saerdodus/WiFi-Compass/releases">所有版本与校验值</a>
</p>

教室里 Wi-Fi 满格，远程桌面却隔几秒就卡一下？Wi-Fi Compass 会按无线接入点的地址（BSSID）区分同名 Wi-Fi，记录每个接入点（AP）的延迟尖峰和连接失败率，帮你在远程办公、语音通话或游戏之前选好连接。

[编译应用](#编译应用) &nbsp; · &nbsp; [Windows 命令行](./docs/cli.md) &nbsp; · &nbsp; [开发指南](./docs/build.md) &nbsp; · &nbsp; [MIT 许可证](./LICENSE)

![Windows 主界面，列出六个接入点的信号强度和 P95 延迟](./docs/images/windows-zh-CN.png)

**怎么看这张图**　信道 36 的信号更强，达到 −48 dBm，但 P95 有 98 ms。信道 149 的信号只有 −59 dBm，P95 却低至 36 ms。两边的探测都没有失败。如果远程桌面经常卡顿，可以先试试信道 149 上的接入点。

## 换个教室，怎么测

1. **先正常联网。** 在系统里连好 Wi-Fi，完成网页或校园网认证。两端默认使用简体中文，可在「设置」里切换英语和日语。
2. **点「测当前延迟」。** 默认采样 20 次，过程中不会主动换网。除了 P95，也要看峰值。20 次里即使出现一次严重卡顿，P95 也可能看起来很低。
3. **挑几个 AP 对比。** 先从包含当前连接的 3 台开始，尽量覆盖不同信道和频段。切换 AP 会短暂断网，请避开通话或远程操作的关键时刻。

| Windows x64 | Android 10 及以上 |
| --- | --- |
| 用当前 Wi-Fi 已保存的配置请求连接指定 BSSID。「自动优选」可逐台测试，结束后保留优选 AP 或恢复原连接。 | 「对比」会引导你分步测量，从系统设置返回后核对实际连接的 BSSID。中途离开也能继续上次的对比。 |
| Windows 可能选择别的 AP，之后也可能漫游。应用会核对切换结果，失败时尝试恢复。 | Android 决定最终连接哪个 AP。支持的 WPA2/WPA3 个人网络可提交连接建议，企业或校园账号仍在系统里认证。 |

<p align="center">
  <img src="./docs/images/android-zh-CN.png" width="38%" alt="安卓端的当前连接与延迟曲线"> &nbsp; &nbsp;
  <img src="./docs/images/compare-zh-CN.png" width="38%" alt="安卓端的分步对比，已预选三个接入点">
</p>

<p align="center"><sub>截图由应用的实际界面和模拟数据生成。安卓预览使用模拟的设备接口。</sub></p>

## 怎么判断哪个 AP 更稳

每轮采样同时测两项，一项是连接 `1.1.1.1:443` 的 TCP 耗时，另一项是通过 Wi-Fi 网卡的 IPv4 DNS 服务器查询 `example.com` 的耗时。两项超时均约为 1.5 秒。DNS 用来辅助排查，只有 TCP 参与评分。用这些结果可以比较 AP，无法直接读出 Parsec 到家里电脑的延迟。

```text
评分 = 0.35 × 中位数（毫秒）+ 0.65 × P95（毫秒）+ 1500 ×（失败次数 / 总次数）
```

分数越低越好。失败的探测计入失败率，计算中位数和 P95 时只取成功样本。默认情况下，如果原 AP 达标，且与最低分相差不超过 5 分，优先保留原连接。

<details>
<summary><strong>展开查看采样数量、剔除阈值和提前结束设置</strong></summary>

| 设置 | 默认值 | 作用 |
| --- | --- | --- |
| AP 数量 / 每台采样 | 3 台 / 20 次 | 可选 2–20 台，每台 3–180 次。 |
| 最低信号强度 | −76 dBm | 仅影响自动预选，当前 AP 始终保留。 |
| 公网失败率 | 50% | 达到或超过阈值即剔除，超时也算失败。 |
| P95 / 单次峰值 | 均关闭 | 严格超过上限才剔除，填 0 表示关闭对应限制。 |
| 提前结束 | 关闭 | 当失败次数或峰值已足以淘汰候选 AP，可跳到下一台。当前 AP 仍完整测量。 |

![Windows 设置中的剔除阈值](./docs/images/rules-zh-CN.png)

</details>

## 编译应用

在 Windows 上用 PowerShell 7 进入仓库根目录。两端可单独编译，依赖安装、离线测试、签名和截图生成方式详见[开发指南](./docs/build.md)。

**Windows**　准备带 Roslyn 的 Visual Studio Build Tools 2022 和 .NET Framework 4.8.1 开发包。

```powershell
.\windows\build.ps1 -Checks
.\windows\bin\Checks.exe
.\windows\bin\WiFi-Compass.exe
```

**安卓**　准备 JDK 17、Android SDK Platform 36 和 Build Tools 36.0.0。首次构建会生成本地签名密钥，安装包位于 `apk-build/WiFi-Compass-Android.apk`。请妥善保管 `keys/` 目录，切勿公开。

```powershell
.\android\build.ps1 -Sdk $env:ANDROID_HOME
```

## 隐私与自动化

- 测试记录、收藏和备注保存在本机。开始测试时会访问上面列出的探测目标。两端均可独立使用，无需注册应用账号、自建服务器或接入智能助手。
- 读取 BSSID 需要系统授权。安卓端请授予精确位置权限、开启定位服务，并按系统提示授予附近 Wi-Fi 设备权限。扫描结果可能来自缓存。
- JSON 报告可能包含 Wi-Fi 名称、BSSID、时间、备注和最近 50 次相关测试，分享前请先检查。连接受支持的 MIND 校园网时，安卓端也会把相关网络名归到同一组。
- [Windows 命令行](./docs/cli.md)输出 UTF-8 JSON，方便脚本或智能助手协作。运行 `WiFi-CLI.exe optimize --dry-run` 可以预览计划。需要换网的命令只有明确加上 `--yes` 才会执行。

## 贡献者

[saerdodus](https://github.com/saerdodus) 发起并维护 Wi-Fi Compass。[OpenAI Codex](https://github.com/codex) 协助开发 Windows 和安卓客户端、编写自动化测试和整理文档。

欢迎提交改进。反馈问题时请使用模拟数据，改动后请运行对应平台的[离线测试](./docs/build.md)。项目采用 [MIT 许可证](./LICENSE)。
