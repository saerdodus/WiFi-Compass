using static Compass.Tr;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;

namespace Compass
{
    // Write exactly one UTF-8 JSON document, including on errors. Consumers can
    // check the exit code without parsing localized UI messages.
    public static class Cli
    {
        static void Print(object o)
        {
            Console.WriteLine(Store.Json(o));
        }

        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            var stop = new CancellationTokenSource();
            // Allow the engine to finish recovery before the process exits.
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                stop.Cancel();
            };
            try
            {
                string cmd = args.Length == 0 ? "help" : args[0].ToLowerInvariant();
                if (cmd == "help" || cmd == "--help")
                {
                    Print(new { schema = "wifi-compass/1", commands = new[] { "settings", "status", "scan [--refresh]", "test [--samples 20]", "history", "report", "connect BSSID --dry-run | --yes", "auto --dry-run | --yes", "compare BSSID [BSSID ...] [--best] [--samples 20] --dry-run | --yes", "optimize [--aps 2..20] [--min-rssi -100..-30] [--samples 3..180] [--best | --restore] --dry-run | --yes" }, options = "test / compare / optimize: --max-failure 1..100, --max-p95 0..1500, --max-peak 0..1500. Compare and optimize accept --settle-ms 0..15000, --margin 0..500, --best or --restore. Use settings for defaults.", notes = "Only current Wi-Fi. Switching briefly disconnects the device. Use --yes to execute. Ctrl+C requests restoration during comparisons. All output is UTF-8 JSON." });
                    return 0;
                }

                // Command-line overrides belong to this invocation and are never persisted.
                var p = Preferences.Load();
                Tr.Language = p.Language;
                var pos = new List<string>();
                var flags = new HashSet<string>();
                var used = new HashSet<string>();
                bool comparing = cmd == "compare" || cmd == "optimize";
                bool measuring = comparing || cmd == "test";
                for (int k = 1; k < args.Length; k++)
                {
                    string a = args[k];
                    if (!a.StartsWith("--"))
                    {
                        pos.Add(Wifi.Normalize(a));
                        continue;
                    }

                    if (!used.Add(a))
                        throw new Exception("Duplicate option " + a);
                    if (new[]
                    {
                        "--refresh",
                        "--dry-run",
                        "--yes",
                        "--best",
                        "--restore"
                    }.Contains(a))
                    {
                        flags.Add(a);
                        continue;
                    }

                    int value;
                    if (++k >= args.Length || !int.TryParse(args[k], out value))
                        throw new Exception("Expected integer for " + a);
                    switch (a)
                    {
                        case "--aps" when cmd == "optimize":
                            p.ApLimit = value;
                            break;
                        case "--min-rssi" when cmd == "optimize":
                            p.MinRssi = value;
                            break;
                        case "--samples" when measuring:
                            p.Samples = value;
                            break;
                        case "--max-failure" when measuring:
                            p.RejectFailurePercent = value;
                            break;
                        case "--max-p95" when measuring:
                            p.MaxP95Ms = value;
                            break;
                        case "--max-peak" when measuring:
                            p.MaxPeakMs = value;
                            break;
                        case "--settle-ms" when comparing:
                            p.SettleMs = value;
                            break;
                        case "--margin" when comparing:
                            p.StayMargin = value;
                            break;
                        default:
                            throw new Exception("Invalid option " + a);
                    }
                }

                p.Validate();
                int count = p.Samples;
                if (cmd == "settings" && args.Length == 1)
                {
                    Print(new { ok = true, settings = p, defaultsUsedDueToError = Preferences.LoadWarning });
                    return 0;
                }

                bool disruptive = new[]
                {
                    "connect",
                    "auto",
                    "compare",
                    "optimize"
                }.Contains(cmd);
                if (!disruptive && !new[]
                {
                    "scan",
                    "status",
                    "test",
                    "history",
                    "report"
                }.Contains(cmd))
                    throw new Exception(L("请运行 help 查看支持的命令。"));
                if (flags.Any(f => f == "--refresh" ? cmd != "scan" : (f == "--best" || f == "--restore") ? !comparing : !disruptive) || (flags.Contains("--best") && flags.Contains("--restore")))
                    throw new Exception(L("参数与命令不匹配。"));
                if (cmd == "connect" ? pos.Count != 1 : cmd == "compare" ? pos.Count < 1 : pos.Count > 0)
                    throw new Exception(L("BSSID 参数数量错误。"));
                // Require exactly one explicit mode before opening the radio. A bare switching
                // command must never be interpreted as consent to disconnect.
                if (disruptive && (flags.Contains("--yes") == flags.Contains("--dry-run")))
                    throw new Exception(L("切换操作需要指定 --yes 或 --dry-run，两者不能同时使用。"));
                if (cmd == "history")
                {
                    Print(new { ok = true, history = Store.Load().History });
                    return 0;
                }

                using (var hold = (disruptive || cmd == "test" || flags.Contains("--refresh")) ? new Exclusive() : null)
                using (var w = new Wifi())
                {
                    var e = new Engine(w, p);
                    var snap = e.Read(flags.Contains("--refresh"));
                    var data = Store.Load();
                    Store.Annotate(snap, data);
                    Link c = snap.Current;
                    if (cmd == "status")
                        Print(new { ok = true, current = c, captured = snap.Captured });
                    else if (cmd == "scan")
                        Print(new { ok = true, network = snap });
                    else if (cmd == "report")
                        Print(Store.Report(snap, data));
                    else if (cmd == "test")
                        Print(new { ok = true, result = e.Test(c, count, stop.Token) });
                    else
                    {
                        if (cmd == "optimize")
                            pos = Engine.Candidates(snap.AccessPoints.Where(x => x.Connected || !p.RememberFilters || ((p.Band == "" || p.Band == x.Band) && (!p.FavoritesOnly || x.Favorite))).ToList(), p.ApLimit, p.MinRssi).Select(a => a.Bssid).ToList();
                        bool best = comparing && !flags.Contains("--restore") && (flags.Contains("--best") || (cmd == "optimize" ? p.KeepBestAuto : p.KeepBestManual));
                        if (cmd == "compare" || cmd == "optimize")
                        {
                            pos = new[]
                            {
                                c.Bssid
                            }.Concat(pos).Distinct().ToList();
                            if (pos.Count < 2 || pos.Count > Preferences.MaxAps)
                                throw new Exception(L("对比需要 2 至 20 个 AP，含当前连接。"));
                        }

                        Engine.Validate(snap, pos);
                        // Preview and execution share validation and target selection up to this point.
                        if (flags.Contains("--dry-run"))
                        {
                            Print(new { ok = true, planned = cmd, targets = pos, original = c.Bssid, selectBest = best, samples = count, settings = p, executed = false });
                            return 0;
                        }

                        if (cmd == "connect" || cmd == "auto")
                        {
                            var connected = e.Switch(c, pos.FirstOrDefault(), stop.Token);
                            var current = e.Read();
                            Engine.Confirm(connected, current.Current);
                            Print(new { ok = true, current = current.Current });
                        }
                        else
                        {
                            var report = e.Compare(c, pos, count, best, stop.Token);
                            bool ok = report.Actual != null && c.SameNetwork(report.Actual) && report.Results.Count >= 2 && report.Suggested != null && report.Actual.Bssid == (best ? report.Suggested : c.Bssid);
                            Print(new { ok = ok, comparison = report });
                            return ok ? 0 : 3;
                        }
                    }
                }

                return 0;
            }
            catch (Exception ex)
            {
                Print(new { ok = false, error = ex is OperationCanceledException ? L("已取消。") : ex.Message });
                return 2;
            }
        }
    }
}
