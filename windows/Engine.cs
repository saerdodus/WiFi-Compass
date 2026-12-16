using static Compass.Tr;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Compass
{
    // Suggested is a ranking decision. Actual is the observed link after all recovery
    // attempts. Callers must distinguish a good score from a successful association.
    public class Comparison
    {
        public Link Original { get; set; }

        public List<Result> Results = new List<Result>();
        public List<string> Issues = new List<string>();
        public string Suggested { get; set; }
        public Link Actual { get; set; }
        public string Outcome { get; set; }
    }

    // Both entry points share this session-local mutex. Acquire and release it on
    // the same worker thread because a Windows mutex is owned by its acquiring thread.
    public class Exclusive : IDisposable
    {
        Mutex m = new Mutex(false, "Local\\WiFiCompass.Operation.1");
        public Exclusive()
        {
            try
            {
                if (!m.WaitOne(0))
                {
                    m.Dispose();
                    throw new Exception(L("其他窗口或命令正在测量或切换，请稍后再试。"));
                }
            }
            catch (AbandonedMutexException)
            {
            }
        }

        public void Dispose()
        {
            m.ReleaseMutex();
            m.Dispose();
        }
    }

    public class Engine
    {
        public IRadio Radio;
        public Action<string> Note = s =>
        {
        };
        public Action<Result, int> Progress = (r, n) =>
        {
        };
        public Action<Result> Save = Store.Add;
        public Func<Link, int, CancellationToken, Result> MockProbe;
        public readonly Preferences Options;
        public Engine(IRadio radio, Preferences settings = null)
        {
            Radio = radio;
            Options = (settings ?? new Preferences()).Copy();
            Options.Validate();
        }

        // A scan can outlive the current association. Reject a mixed snapshot if the
        // radio roamed between reading the active link and collecting the BSS list.
        public Snapshot Read(bool scan = false)
        {
            var c = Radio.Current();
            if (c == null)
                throw new Exception(Wifi.Need);
            var aps = Radio.Nearby(c, scan);
            if (!c.Same(Radio.Current()))
                throw new Exception(L("正在漫游或重新认证，请稍后刷新。"));
            return new Snapshot
            {
                Captured = Store.Stamp(),
                Current = c,
                AccessPoints = aps
            };
        }

        // Reserve slot zero for the current AP, even if it is weak. Each subsequent pick
        // rewards a new channel and band to avoid testing only one congested radio group.
        public static List<Ap> Candidates(List<Ap> all, int n = 3, int minRssi = -76)
        {
            var list = all.Where(a => a.Connected).Take(1).ToList();
            var others = all.Where(a => !a.Connected && a.Rssi >= minRssi && a.Channel > 0).ToList();
            while (others.Count > 0 && list.Count < n)
            {
                var pick = others.OrderByDescending(a => a.Rssi + (a.Favorite ? 7 : 0) + (list.Any(b => b.Band == a.Band && b.Channel == a.Channel) ? 0 : 11) + (list.Any(b => b.Band == a.Band) ? 0 : 4)).First();
                list.Add(pick);
                others.Remove(pick);
            }

            return list;
        }

        public static void Confirm(Link expected, Link now)
        {
            if (!expected.Same(now))
                throw new Exception(L("连接已发生变化，请刷新后再试。没有执行新的换网操作。"));
        }

        public static void Validate(Snapshot s, IEnumerable<string> targets)
        {
            foreach (string id in targets)
                if (!s.AccessPoints.Any(a => a.Bssid == id))
                    throw new Exception(L("该 AP 已不在当前 Wi-Fi 列表中。请重新扫描。 ") + id);
        }

        // Recovery deliberately ignores the cancelled test token. If the user has changed
        // networks in the meantime, leave that new connection alone.
        Link Return(Link start)
        {
            var now = Radio.Current();
            if (start.Same(now))
                return now;
            if (now != null && !start.SameNetwork(now))
                return now;
            Note(L("正在恢复原接入点  ·  ") + start.Bssid);
            try
            {
                return Radio.Request(start, start.Bssid, CancellationToken.None, s => Note(L("恢复原连接  ·  ") + s));
            }
            catch
            {
                now = Radio.Current();
                if (now != null)
                    return now;
                Note(L("原接入点不可用，正在交给 Windows 自动选择"));
                try
                {
                    return Radio.Request(start, null, CancellationToken.None, Note);
                }
                catch
                {
                    return Radio.Current();
                }
            }
        }

        public static string Restored(Link start, Link actual)
        {
            return actual == null ? L("未恢复连接，请从 Windows 网络菜单重新连接。") : start.Same(actual) ? L("已恢复原接入点。") : start.SameNetwork(actual) ? L("当前连接其他 AP  ") + actual.Bssid : L("已保留新网络，未继续切换。");
        }

        // Check the selected AP against a fresh snapshot before any disconnect. A null
        // target hands AP selection back to the saved Windows profile.
        public Link Switch(Link expected, string target, CancellationToken token)
        {
            var before = Read();
            Confirm(expected, before.Current);
            if (target != null)
            {
                Validate(before, new[] { target });
                if (before.Current.Bssid == target)
                    return before.Current;
            }

            token.ThrowIfCancellationRequested();
            try
            {
                Note(target == null ? L("正在交给 Windows 自动选择") : L("正在切换到  ") + target);
                var actual = Radio.Request(expected, target, token, Note);
                token.ThrowIfCancellationRequested();
                if (!expected.SameNetwork(actual) || (target != null && actual.Bssid != target))
                    throw new Exception(L("未能确认目标接入点。"));
                return actual;
            }
            catch (Exception ex)
            {
                var restored = Return(expected);
                throw new Exception((ex is OperationCanceledException ? L("已停止。") : ex.Message + " ") + Restored(expected, restored));
            }
        }

        static readonly IPAddress Public = IPAddress.Parse("1.1.1.1");
        // Bind the local Wi-Fi IPv4 address before starting the clock. The TCP metric
        // ends at connect, before TLS or application traffic. DNS is diagnostic only.
        static double? Probe(IPAddress local, IPAddress endpoint, bool dns)
        {
            if (endpoint == null)
                return null;
            try
            {
                using (var s = new Socket(AddressFamily.InterNetwork, dns ? SocketType.Dgram : SocketType.Stream, dns ? ProtocolType.Udp : ProtocolType.Tcp))
                {
                    s.Bind(new IPEndPoint(local, 0));
                    s.ReceiveTimeout = 1500;
                    s.SendTimeout = 1500;
                    var t = Stopwatch.StartNew();
                    if (dns)
                    {
                        s.Connect(endpoint, 53);
                        // One recursive A query for example.com. Replace the transaction ID for each
                        // request and accept only a matching response with a successful status.
                        byte[] q =
                        {
                            0,
                            0,
                            1,
                            0,
                            0,
                            1,
                            0,
                            0,
                            0,
                            0,
                            0,
                            0,
                            7,
                            101,
                            120,
                            97,
                            109,
                            112,
                            108,
                            101,
                            3,
                            99,
                            111,
                            109,
                            0,
                            0,
                            1,
                            0,
                            1
                        };
                        byte[] id = Guid.NewGuid().ToByteArray();
                        q[0] = id[0];
                        q[1] = id[1];
                        s.Send(q);
                        var b = new byte[2048];
                        int n = s.Receive(b);
                        if (n < 12 || b[0] != q[0] || b[1] != q[1] || (b[2] & 128) == 0 || (b[3] & 15) != 0)
                            return null;
                    }
                    else
                    {
                        var ar = s.BeginConnect(endpoint, 443, null, null);
                        using (var wait = ar.AsyncWaitHandle)
                        {
                            if (!wait.WaitOne(1500))
                                return null;
                            s.EndConnect(ar);
                        }
                    }

                    return Math.Round(t.Elapsed.TotalMilliseconds, 1);
                }
            }
            catch (SocketException)
            {
                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        // Association can complete before DHCP. Retry on this adapter only, and ignore
        // link-local addresses that cannot reach the public probe.
        static IPAddress[] Addresses(Link link, CancellationToken token)
        {
            for (int i = 0; i < 12; i++)
            {
                token.ThrowIfCancellationRequested();
                var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => string.Equals(x.Id.Trim('{', '}'), link.Id.ToString(), StringComparison.OrdinalIgnoreCase));
                if (nic != null)
                {
                    var props = nic.GetIPProperties();
                    var ip = props.UnicastAddresses.Select(x => x.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254."));
                    var dns = props.DnsAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
                    if (ip != null)
                        return new[]
                        {
                            ip,
                            dns
                        };
                }

                token.WaitHandle.WaitOne(500);
            }

            throw new Exception(L("该无线连接暂未取得可用的 IPv4 地址。"));
        }

        public Result Test(Link link, int count, CancellationToken token, bool candidate = false)
        {
            Confirm(link, Radio.Current());
            if (count < 3 || count > 180)
                throw new Exception(L("采样次数应在 3 到 180 之间。"));
            if (MockProbe != null)
            {
                var mock = MockProbe(link, count, token);
                mock.PlannedSamples = count;
                mock.Finish(Options);
                Save(mock);
                return mock;
            }

            var ips = Addresses(link, token);
            var res = new Result
            {
                Time = Store.Stamp(),
                PlannedSamples = count,
                Ssid = link.Ssid,
                Bssid = link.Bssid,
                Band = link.Band,
                Channel = link.Channel,
                Samples = new List<Sample>(),
                DnsScope = ips[1] == null ? "unavailable" : "adapter"
            };
            var watch = Stopwatch.StartNew();
            for (int k = 0; k < count; k++)
            {
                token.ThrowIfCancellationRequested();
                var start = watch.ElapsedMilliseconds;
                Link now = Radio.Current();
                if (!link.Same(now) || link.Channel != now.Channel)
                    throw new Exception(L("检测到漫游或信道变化，本轮样本已丢弃。"));
                // Run the pair concurrently. Check the association on both sides of the probe
                // so a roam cannot silently attribute samples to the wrong AP.
                var dns = Task.Run(() => Probe(ips[0], ips[1], true));
                var tcp = Task.Run(() => Probe(ips[0], Public, false));
                Task.WaitAll(dns, tcp);
                token.ThrowIfCancellationRequested();
                var after = Radio.Current();
                if (!link.Same(after) || link.Channel != after.Channel)
                    throw new Exception(L("检测到漫游或信道变化，本轮样本已丢弃。"));
                res.Samples.Add(new Sample { ElapsedMs = (int)start, DnsMs = dns.Result, TcpMs = tcp.Result, Rssi = after.Rssi });
                res.Finish(Options);
                if (candidate && Options.EarlyExit && k + 1 < count && res.CannotQualify(Options))
                    res.StoppedEarly = true;
                Progress(res, count);
                if (res.StoppedEarly)
                    break;
                if (k < count - 1)
                    token.WaitHandle.WaitOne((int)Math.Max(0, 1000 - (watch.ElapsedMilliseconds - start)));
            }

            Save(res);
            return res;
        }

        // Always measure the baseline first. A broken baseline aborts the comparison,
        // while a later failure is recorded and the remaining candidates can still run.
        public Comparison Compare(Link expected, IEnumerable<string> picked, int count, bool best, CancellationToken token)
        {
            var s = Read();
            Confirm(expected, s.Current);
            var targets = new[]
            {
                expected.Bssid
            }.Concat(picked).Distinct().ToList();
            if (targets.Count < 2 || targets.Count > Preferences.MaxAps)
                throw new Exception(L("请对比 2 至 20 个 AP，含当前连接。"));
            Validate(s, targets);
            var report = new Comparison
            {
                Original = expected
            };
            int index = 0;
            bool switched = false;
            try
            {
                foreach (var id in targets)
                {
                    index++;
                    token.ThrowIfCancellationRequested();
                    var now = Radio.Current();
                    if (now != null && !expected.SameNetwork(now))
                        throw new Exception(L("用户已换到其他 Wi-Fi，停止对比。"));
                    try
                    {
                        Note(L("对比  ") + index + " / " + targets.Count + "   ·   " + id);
                        if (id != expected.Bssid)
                        {
                            switched = true;
                            now = Radio.Request(expected, id, token, Note);
                            if (token.WaitHandle.WaitOne(Options.SettleMs))
                                token.ThrowIfCancellationRequested();
                        }

                        if (now == null || now.Bssid != id || !expected.SameNetwork(now))
                            throw new Exception(L("目标 AP 未通过核对。"));
                        if (now.Same(expected))
                            now.Band = expected.Band;
                        else
                        {
                            var seen = s.AccessPoints.First(a => a.Bssid == id);
                            if (seen.Channel == now.Channel)
                                now.Band = seen.Band;
                        }

                        Note(L("正在测试  ") + index + " / " + targets.Count + "   ·   " + id);
                        var r = Test(now, count, token, index > 1);
                        report.Results.Add(r);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        report.Issues.Add(id + " · " + ex.Message);
                        if (index == 1)
                            throw;
                    }
                }

                token.ThrowIfCancellationRequested();
                // The stay margin prevents unnecessary reconnects when several APs are close.
                // A disqualified baseline can never win on this preference alone.
                var winner = report.Results.Where(x => x.ScoreMs.HasValue).OrderBy(x => x.ScoreMs).FirstOrDefault();
                var baseline = report.Results.FirstOrDefault();
                if (winner != null && baseline != null && baseline.ScoreMs.HasValue && baseline.ScoreMs <= winner.ScoreMs + Options.StayMargin)
                    winner = baseline;
                report.Suggested = winner?.Bssid;
                if (best && winner != null && winner.Bssid != expected.Bssid)
                {
                    try
                    {
                        var last = Radio.Current();
                        if (last != null && !expected.SameNetwork(last))
                            throw new Exception(L("当前已切换到其他网络。"));
                        Note(L("确认优选接入点  ·  ") + winner.Bssid);
                        report.Actual = Radio.Request(expected, winner.Bssid, token, Note);
                        token.ThrowIfCancellationRequested();
                        if (report.Actual == null || report.Actual.Bssid != winner.Bssid)
                            throw new Exception(L("未能保留优选接入点。"));
                        report.Outcome = L("已连接本轮优选 AP  ·  ") + winner.Bssid;
                        return report;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        report.Issues.Add(ex.Message);
                    }
                }

                report.Actual = Return(expected);
                report.Outcome = (report.Results.Count < 2 ? L("只有当前连接完成测试，暂时无法比较。") : winner == null ? L("没有 AP 通过本轮阈值。") : best && winner.Bssid == expected.Bssid ? L("当前连接表现最好或差异很小。") : "") + Restored(expected, report.Actual);
                return report;
            }
            catch (Exception ex)
            {
                var final = switched ? Return(expected) : Radio.Current();
                throw new Exception((ex is OperationCanceledException ? L("已停止对比。") : ex.Message + " ") + Restored(expected, final));
            }
        }
    }

    public static class Texts
    {
        public static string Ms(double? v)
        {
            return v.HasValue ? Math.Round(v.Value).ToString("0", CultureInfo.InvariantCulture) + " ms" : "—";
        }

        public static string Percent(Stats s)
        {
            return s == null || s.Sent == 0 ? "—" : (100.0 * s.Failed / s.Sent).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }

        public static string When(string iso)
        {
            DateTimeOffset t;
            return DateTimeOffset.TryParse(iso, out t) ? t.ToLocalTime().ToString("MM-dd  HH:mm") : iso;
        }

        public static string Summary(Snapshot s, Data data)
        {
            var sb = new StringBuilder();
            var c = s.Current;
            sb.AppendLine(L("Wi-Fi 选点助手  |  ") + s.Captured);
            sb.AppendLine(c.Ssid + "  ·  " + c.Adapter);
            sb.AppendLine(L("当前  ") + c.Bssid + "   " + c.Band + L("   信道 ") + c.Channel + "   " + c.Rssi + " dBm");
            sb.AppendLine(L("同网可见 AP（公网 TCP 建连时间，非 Parsec RTT）"));
            foreach (var a in s.AccessPoints)
            {
                var r = data.History.FirstOrDefault(x => x.Ssid == c.Ssid && x.Bssid == a.Bssid && x.Channel == a.Channel);
                sb.AppendLine(a.Bssid + "  " + a.Band + "  CH" + a.Channel + "  " + a.Rssi + " dBm  " + (r == null ? L("未测") : When(r.Time) + "  P50 " + Ms(r.Tcp.MedianMs) + "  P95 " + Ms(r.Tcp.P95Ms) + L("  失败 ") + r.Tcp.Failed + "/" + r.Tcp.Sent));
            }

            return sb.ToString();
        }
    }
}
