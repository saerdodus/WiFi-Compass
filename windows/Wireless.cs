using static Compass.Tr;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Compass
{
    public class Ap
    {
        public string Bssid { get; set; }
        public string Band { get; set; }
        public int Channel { get; set; }
        public int Rssi { get; set; }
        public bool Connected { get; set; }
        public string Radio { get; set; }
        public int? Stations { get; set; }
        public int? UtilizationPercent { get; set; }
        public int CenterMHz { get; set; }
        public string Alias { get; set; }
        public bool Favorite { get; set; }

        [ScriptIgnore]
        public string Short
        {
            get
            {
                return Bssid.Substring(9);
            }
        }
    }

    // A profile can roam between BSSIDs. Keep its original SSID bytes for equality checks,
    // since distinct byte strings can decode to the same display name.
    public class Link
    {
        public string Ssid { get; set; }
        public string Adapter { get; set; }
        public string Bssid { get; set; }
        public int Rssi { get; set; }
        public int Channel { get; set; }
        public string Band { get; set; }
        public double RxMbps { get; set; }
        public double TxMbps { get; set; }
        public string Radio { get; set; }

        [ScriptIgnore]
        public string Profile, Raw;
        [ScriptIgnore]
        public Guid Id;
        [ScriptIgnore]
        public bool Secured;
        public Ap AsAp()
        {
            return new Ap
            {
                Connected = true,
                Bssid = Bssid,
                Channel = Channel,
                Band = Band,
                Rssi = Rssi,
                Radio = Radio
            };
        }

        public bool SameNetwork(Link b)
        {
            return b != null && Id == b.Id && Raw == b.Raw && Profile == b.Profile;
        }

        public bool Same(Link b)
        {
            return SameNetwork(b) && b.Bssid == Bssid;
        }
    }

    // The engine owns the switch policy. Implementations only observe or request a link.
    // The offline test double can therefore simulate timeouts without calling wlanapi.dll.
    public interface IRadio : IDisposable
    {
        Link Current();
        List<Ap> Nearby(Link link, bool scan);
        Link Request(Link original, string target, CancellationToken token, Action<string> note);
    }

    // One instance owns a WLAN client handle and the selected interface GUID.
    // Copy variable-length buffers before releasing them with WlanFreeMemory.
    public sealed class Wifi : IRadio
    {
        const string Dll = "wlanapi.dll";
        [DllImport(Dll)]
        static extern uint WlanOpenHandle(uint v, IntPtr r, out uint version, out IntPtr h);
        [DllImport(Dll)]
        static extern uint WlanCloseHandle(IntPtr h, IntPtr r);
        [DllImport(Dll)]
        static extern void WlanFreeMemory(IntPtr p);
        [DllImport(Dll)]
        static extern uint WlanEnumInterfaces(IntPtr h, IntPtr r, out IntPtr p);
        [DllImport(Dll)]
        static extern uint WlanQueryInterface(IntPtr h, ref Guid id, uint code, IntPtr r, out uint len, out IntPtr p, IntPtr v);
        [DllImport(Dll)]
        static extern uint WlanGetNetworkBssList(IntPtr h, ref Guid id, IntPtr ssid, uint typ, int sec, IntPtr r, out IntPtr p);
        [DllImport(Dll)]
        static extern uint WlanScan(IntPtr h, ref Guid id, IntPtr ssid, IntPtr extras, IntPtr r);
        [DllImport(Dll)]
        static extern uint WlanConnect(IntPtr h, ref Guid id, ref Params par, IntPtr r);
        [DllImport(Dll)]
        static extern uint WlanDisconnect(IntPtr h, ref Guid id, IntPtr r);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Params
        {
            public uint Mode;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string Profile;
            public IntPtr Ssid, Targets;
            public uint Type, Flags;
        }

        IntPtr h;
        Guid id;
        string adapter;
        static readonly IntPtr Z = IntPtr.Zero;
        public static string Need => L("请先在 Windows 连接要使用的 Wi-Fi，完成认证后再刷新。");

        public Wifi()
        {
            uint n;
            Check(WlanOpenHandle(2, Z, out n, out h));
            try
            {
                Bind();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (h != Z)
            {
                WlanCloseHandle(h, Z);
                h = Z;
            }
        }

        static void Check(uint x)
        {
            if (x == 0)
                return;
            if (x == 5)
                throw new Exception(L("需要定位权限。请在 Windows 设置 → 隐私和安全性 → 位置中允许桌面应用访问位置，然后刷新。"));
            if (x == 1062)
                throw new Exception(L("请启动 Windows WLAN AutoConfig 服务。"));
            throw new Exception(L("Windows 无线接口返回 ") + x + " · " + new System.ComponentModel.Win32Exception((int)x).Message);
        }

        void Bind()
        {
            IntPtr p;
            Check(WlanEnumInterfaces(h, Z, out p));
            try
            {
                int n = Marshal.ReadInt32(p);
                if (n < 1)
                    throw new Exception(L("未找到无线网卡。请打开 Wi-Fi 后重试。"));
                for (int k = 0; k < n; k++)
                {
                    var q = IntPtr.Add(p, 8 + 532 * k);
                    if (k > 0 && Marshal.ReadInt32(q, 528) != 1)
                        continue;
                    id = (Guid)Marshal.PtrToStructure(q, typeof(Guid));
                    adapter = Marshal.PtrToStringUni(IntPtr.Add(q, 16), 256).Split('\0')[0];
                    if (Marshal.ReadInt32(q, 528) == 1)
                        break;
                }
            }
            finally
            {
                WlanFreeMemory(p);
            }
        }

        byte[] Query(uint op)
        {
            IntPtr p;
            uint n;
            uint err = WlanQueryInterface(h, ref id, op, Z, out n, out p, Z);
            if (err == 5023 || err == 1168 || err == 21)
                return null;
            if (err != 0 && op != 7)
                return null;
            Check(err);
            try
            {
                if (n > 1024 * 1024)
                    throw new Exception(L("无线接口数据异常。"));
                byte[] a = new byte[n];
                Marshal.Copy(p, a, 0, a.Length);
                return a;
            }
            finally
            {
                WlanFreeMemory(p);
            }
        }

        int Number(uint op)
        {
            var a = Query(op);
            return a == null || a.Length < 4 ? 0 : BitConverter.ToInt32(a, 0);
        }

        static int Int(byte[] a, int off)
        {
            return BitConverter.ToInt32(a, off);
        }

        static string Mac(byte[] a, int off)
        {
            return BitConverter.ToString(a, off, 6).Replace('-', ':');
        }

        public static string Normalize(string value)
        {
            string s = (value ?? "").Trim().Replace(":", "").Replace("-", "").ToUpperInvariant();
            if (s.Length != 12 || s.Any(x => !Uri.IsHexDigit(x)))
                throw new Exception(L("BSSID 应为 6 组十六进制数，如 AA:BB:CC:DD:EE:FF。"));
            return string.Join(":", Enumerable.Range(0, 6).Select(i => s.Substring(2 * i, 2)));
        }

        static string Phy(int x)
        {
            switch (x)
            {
                case 7:
                    return "802.11n";
                case 8:
                    return "802.11ac";
                case 10:
                    return "802.11ax";
                case 11:
                    return "802.11be";
                case 6:
                    return "802.11g";
                case 4:
                    return "802.11a";
                default:
                    return "Wi-Fi";
            }
        }

        // Use MHz, including the two exceptional channel centers at 2484 and 5935 MHz.
        public static int Channel(int f)
        {
            if (f == 2484)
                return 14;
            if (f == 5935)
                return 2;
            if (f >= 5955 && f <= 7115)
                return (f - 5950) / 5;
            if (f >= 5000 && f < 5935)
                return (f - 5000) / 5;
            if (f >= 2412 && f <= 2472)
                return (f - 2407) / 5;
            return 0;
        }

        public static string Band(int f)
        {
            return f >= 5925 ? "6 GHz" : f >= 4900 ? "5 GHz" : f >= 2400 ? "2.4 GHz" : "—";
        }

        public Link Current()
        {
            // WLAN_CONNECTION_ATTRIBUTES begins with state, mode and a 256-WCHAR profile.
            // The association block starts at byte 520 and contains a length-prefixed SSID.
            var b = Query(7);
            if (b == null || b.Length < 604 || Int(b, 0) != 1)
                return null;
            int len = Int(b, 520);
            if (len < 1 || len > 32)
                return null;
            string mac = Mac(b, 560);
            if (mac == "00:00:00:00:00:00")
                return null;
            int ch = Number(8), rssi = Number(0x10000102);
            var l = new Link
            {
                Id = id,
                Adapter = adapter,
                Profile = Encoding.Unicode.GetString(b, 8, 512).Split('\0')[0],
                Raw = Convert.ToBase64String(b, 524, len),
                Ssid = Encoding.UTF8.GetString(b, 524, len),
                Bssid = mac,
                Channel = ch,
                Rssi = rssi < 0 ? rssi : (Int(b, 576) / 2 - 100),
                Radio = Phy(Int(b, 568)),
                RxMbps = Int(b, 580) / 1000.0,
                TxMbps = Int(b, 584) / 1000.0,
                Secured = Int(b, 588) != 0,
                Band = ch == 0 ? "—" : ch <= 14 ? "2.4 GHz" : "5 GHz"
            };
            return l;
        }

        public List<Ap> Nearby(Link link, bool scan)
        {
            if (link == null)
                throw new Exception(Need);
            if (scan)
            {
                Check(WlanScan(h, ref id, Z, Z, Z));
                Thread.Sleep(2600);
            }

            IntPtr p;
            Check(WlanGetNetworkBssList(h, ref id, Z, 3, 0, Z, out p));
            byte[] b;
            try
            {
                int size = Marshal.ReadInt32(p);
                if (size < 8 || size > 16 * 1024 * 1024)
                    throw new Exception(L("系统返回的接入点列表不完整，请刷新。"));
                b = new byte[size];
                Marshal.Copy(p, b, 0, size);
            }
            finally
            {
                WlanFreeMemory(p);
            }

            var set = new Dictionary<string, Ap>();
            int total = Int(b, 4);
            // Native WLAN_BSS_ENTRY has 8-byte alignment. Its IE offsets are relative to the entry, not the list.
            for (int k = 0; k < total && k < (b.Length - 8) / 360; k++)
            {
                int i = 8 + 360 * k, n = Int(b, i);
                if (n < 1 || n > 32 || Convert.ToBase64String(b, i + 4, n) != link.Raw || Int(b, i + 48) != 1)
                    continue;
                var mac = Mac(b, i + 40);
                int f = Int(b, i + 92) / 1000;
                int cap = BitConverter.ToUInt16(b, i + 88);
                if (mac != link.Bssid && ((cap & 16) != 0) != link.Secured)
                    continue;
                var ap = new Ap
                {
                    Bssid = mac,
                    Rssi = Int(b, i + 56),
                    CenterMHz = f,
                    Channel = Channel(f),
                    Band = Band(f),
                    Radio = Phy(Int(b, i + 52)),
                    Connected = mac == link.Bssid
                };
                // Some APs advertise BSS Load (element 11). Bound the entire information-element
                // region first and then check each element before reading its optional fields.
                int pos = Int(b, i + 352), size = Int(b, i + 356);
                if (pos >= 360 && pos <= b.Length - i && size >= 0 && size <= b.Length - i - pos)
                {
                    int end = i + pos + size;
                    for (int j = i + pos; j + 2 <= end;)
                    {
                        int t = b[j], m = b[j + 1];
                        j += 2;
                        if (j + m > end)
                            break;
                        if (t == 11 && m >= 5)
                        {
                            ap.Stations = BitConverter.ToUInt16(b, j);
                            ap.UtilizationPercent = (int)Math.Round(b[j + 2] * 100 / 255.0);
                        }

                        j += m;
                    }
                }

                if (ap.Connected)
                {
                    ap.Rssi = link.Rssi;
                    link.Band = ap.Band;
                    if (ap.Channel > 0)
                        link.Channel = ap.Channel;
                }

                set[mac] = ap;
            }

            if (!set.ContainsKey(link.Bssid))
                set[link.Bssid] = link.AsAp();
            return set.Values.OrderByDescending(x => x.Connected).ThenByDescending(x => x.Rssi).ToList();
        }

        // Marshal a one-entry DOT11_BSSID_LIST. The header and two ULONG counts take
        // 12 bytes, followed by a six-byte MAC address and two bytes of alignment padding.
        public static byte[] Desired(string target)
        {
            var a = new byte[20];
            a[0] = 0x80;
            a[1] = 1;
            a[2] = 20;
            a[4] = a[8] = 1;
            var parts = Normalize(target).Split(':');
            for (int i = 0; i < 6; i++)
                a[12 + i] = Convert.ToByte(parts[i], 16);
            return a;
        }

        public Link Request(Link original, string target, CancellationToken token, Action<string> note)
        {
            if (string.IsNullOrWhiteSpace(original.Profile))
                throw new Exception(L("当前连接没有可复用的 Windows 配置文件，请先在系统内保存此 Wi-Fi。"));
            var now = Current();
            if (now != null && !original.SameNetwork(now))
                throw new Exception(L("检测到你已换到其他网络，操作已停止。"));
            if (target != null && now != null && now.Bssid == target)
                return now;
            token.ThrowIfCancellationRequested();
            var par = new Params
            {
                Profile = original.Profile,
                Type = 1
            };
            if (target != null)
            {
                var data = Desired(target);
                par.Targets = Marshal.AllocHGlobal(data.Length);
                Marshal.Copy(data, 0, par.Targets, data.Length);
            }

            try
            {
                if (now != null)
                {
                    Check(WlanDisconnect(h, ref id, Z));
                    Thread.Sleep(700);
                }

                var check = Current();
                if (check != null && !original.SameNetwork(check))
                    throw new Exception(L("已切换至其他网络，已停止。"));
                Check(WlanConnect(h, ref id, ref par, Z));
            }
            finally
            {
                if (par.Targets != Z)
                    Marshal.FreeHGlobal(par.Targets);
            }

            // WlanConnect only queues a request. Require a second observation of the same AP
            // after association, since authentication can fail or Windows can roam immediately.
            var sw = Stopwatch.StartNew();
            int wrong = 0;
            while (sw.Elapsed.TotalSeconds < 42)
            {
                if (token.WaitHandle.WaitOne(500))
                    token.ThrowIfCancellationRequested();
                var got = Current();
                if (got != null)
                {
                    if (!original.SameNetwork(got))
                        throw new Exception(L("Windows 已连接其他网络，停止切换。"));
                    if (target == null || got.Bssid == target)
                    {
                        Thread.Sleep(700);
                        var verify = Current();
                        if (got.Same(verify))
                            return verify;
                    }
                    else if (++wrong >= 5)
                        throw new Exception(L("Windows 选择了其他 AP，未连上目标。"));
                }
                else
                    wrong = 0;
                if (note != null)
                    note(L("正在等待 Wi-Fi 认证  ·  ") + (int)sw.Elapsed.TotalSeconds + L(" / 42 秒"));
            }

            throw new Exception(L("等待认证超时。"));
        }
    }

    public class Snapshot
    {
        public string Captured { get; set; }
        public Link Current { get; set; }
        public List<Ap> AccessPoints { get; set; }
    }

    public class Mark
    {
        public string Label { get; set; }
        public bool Favorite { get; set; }
    }

    public class Sample
    {
        public double? DnsMs { get; set; }
        public double? TcpMs { get; set; }
        public int Rssi { get; set; }
        public int ElapsedMs { get; set; }
    }

    public class Stats
    {
        public int Sent { get; set; }
        public int Failed { get; set; }
        public double? MedianMs { get; set; }
        public double? P95Ms { get; set; }
        public double? MaxMs { get; set; }
        public int Over250 { get; set; }

        // A timeout contributes to the failure ratio only. Compute the median and the
        // nearest-rank P95 from successful samples so a timeout never looks like 0 ms.
        public static Stats Summarize(IEnumerable<double?> values)
        {
            var data = values.ToList();
            var a = data.Where(x => x.HasValue).Select(x => x.Value).OrderBy(x => x).ToArray();
            int n = a.Length;
            var r = new Stats
            {
                Sent = data.Count,
                Failed = data.Count - n,
                Over250 = a.Count(x => x >= 250)
            };
            if (n > 0)
            {
                r.MedianMs = Math.Round((a[(n - 1) / 2] + a[n / 2]) / 2, 1);
                r.P95Ms = a[(int)Math.Ceiling(.95 * n) - 1];
                r.MaxMs = a[n - 1];
            }

            return r;
        }
    }

    public class Result
    {
        public string Time { get; set; }
        public string Ssid { get; set; }
        public string Bssid { get; set; }
        public string Band { get; set; }
        public int Channel { get; set; }
        public int Rssi { get; set; }
        public Stats Dns { get; set; }
        public Stats Tcp { get; set; }
        public string DnsScope { get; set; }
        public List<Sample> Samples { get; set; }
        public double? ScoreMs { get; set; }
        public int PlannedSamples { get; set; }
        public bool StoppedEarly { get; set; }
        public List<string> ExcludedBy { get; set; }
        public int? FailureLimitPercent { get; set; }
        public int? P95LimitMs { get; set; }
        public int? PeakLimitMs { get; set; }

        // Snapshot the thresholds with the result. Later preference edits must not
        // silently reinterpret a historical exclusion.
        public void Finish(Preferences settings = null)
        {
            var p = settings ?? new Preferences();
            Dns = Stats.Summarize(Samples.Select(x => x.DnsMs));
            Tcp = Stats.Summarize(Samples.Select(x => x.TcpMs));
            Rssi = (int)Math.Round(Samples.Average(x => x.Rssi));
            FailureLimitPercent = p.RejectFailurePercent;
            P95LimitMs = p.MaxP95Ms;
            PeakLimitMs = p.MaxPeakMs;
            ExcludedBy = Rejections(Tcp, p);
            ScoreMs = Quality(Tcp, p);
        }

        static List<string> Rejections(Stats s, Preferences p)
        {
            var reasons = new List<string>();
            if (s == null || s.Sent == 0 || !s.MedianMs.HasValue || s.Failed * 100 >= p.RejectFailurePercent * s.Sent)
                reasons.Add("failure");
            if (s != null && p.MaxP95Ms > 0 && s.P95Ms > p.MaxP95Ms)
                reasons.Add("p95");
            if (s != null && p.MaxPeakMs > 0 && s.MaxMs > p.MaxPeakMs)
                reasons.Add("peak");
            return reasons;
        }

        // Denominator uses the entire plan. Never reject on an unstable running percentile.
        public bool CannotQualify(Preferences p)
        {
            return PlannedSamples > 0 && (Tcp.Failed * 100 >= p.RejectFailurePercent * PlannedSamples || (p.MaxPeakMs > 0 && Tcp.MaxMs > p.MaxPeakMs));
        }

        // Keep this formula in sync with android/assets/core.js. Lower scores win.
        // An excluded AP has no score, keeping it out of all numeric comparisons.
        public static double? Quality(Stats s, Preferences settings = null)
        {
            if (Rejections(s, settings ?? new Preferences()).Count > 0)
                return null;
            return Math.Round(.35 * s.MedianMs.Value + .65 * s.P95Ms.Value + 1500.0 * s.Failed / s.Sent, 1);
        }
    }

    public class Data
    {
        public Dictionary<string, Mark> Marks = new Dictionary<string, Mark>();
        public List<Result> History = new List<Result>();
    }

    public static class Store
    {
        static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiFiCompass");
        static readonly string FileName = Path.Combine(Root, "measurements.json");
        public static string Json(object o)
        {
            return new JavaScriptSerializer
            {
                MaxJsonLength = 32 * 1024 * 1024
            }.Serialize(o);
        }

        public static Data Load()
        {
            if (!File.Exists(FileName))
                return new Data();
            var o = new JavaScriptSerializer
            {
                MaxJsonLength = 32 * 1024 * 1024
            }.Deserialize<Data>(File.ReadAllText(FileName, Encoding.UTF8));
            if (o == null || o.Marks == null || o.History == null)
                throw new Exception(L("无法读取本机记录，请检查 ") + FileName);
            return o;
        }

        // Serialize the entire read-modify-write across GUI and CLI processes. Replacing
        // the file in the same directory keeps readers from seeing incomplete JSON.
        public static void Update(Action<Data> change)
        {
            using (var m = new Mutex(false, "Local\\WiFiCompass.Data.1"))
            {
                try
                {
                    try
                    {
                        if (!m.WaitOne(3000))
                            throw new IOException(L("本机记录正忙。"));
                    }
                    catch (AbandonedMutexException)
                    {
                    }

                    var d = Load();
                    change(d);
                    Directory.CreateDirectory(Root);
                    string tmp = FileName + ".new";
                    File.WriteAllText(tmp, Json(d), new UTF8Encoding(false));
                    if (File.Exists(FileName))
                        File.Replace(tmp, FileName, null);
                    else
                        File.Move(tmp, FileName);
                }
                finally
                {
                    try
                    {
                        m.ReleaseMutex();
                    }
                    catch
                    {
                    }
                }
            }
        }

        public static void Add(Result r)
        {
            Update(d =>
            {
                d.History.Insert(0, r);
                if (d.History.Count > 200)
                    d.History.RemoveRange(200, d.History.Count - 200);
            });
        }

        public static string Key(string s, string m)
        {
            return s + "/" + m;
        }

        public static void Annotate(Snapshot s, Data d)
        {
            foreach (var a in s.AccessPoints)
            {
                Mark mark;
                if (d.Marks.TryGetValue(Key(s.Current.Ssid, a.Bssid), out mark))
                {
                    a.Favorite = mark.Favorite;
                    a.Alias = mark.Label;
                }
            }
        }

        public static void MarkAp(string ssid, Ap a, string name, bool fav)
        {
            Update(d =>
            {
                var key = Key(ssid, a.Bssid);
                if (!fav && string.IsNullOrWhiteSpace(name))
                    d.Marks.Remove(key);
                else
                    d.Marks[key] = new Mark
                    {
                        Favorite = fav,
                        Label = name
                    };
            });
        }

        public static string Stamp()
        {
            return DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        }

        // Export only this SSID. Names, BSSIDs and user labels are still identifying data.
        public static object Report(Snapshot snap, Data data)
        {
            return new
            {
                schema = "wifi-compass/1",
                settings = Preferences.Load(),
                generated = Stamp(),
                network = snap,
                measurements = data.History.Where(x => x.Ssid == snap.Current.Ssid).Take(50).ToList(),
                probe = new
                {
                    publicTcp = "1.1.1.1:443",
                    dns = "adapter DNS, UDP query for example.com. imported-campus samples used the campus resolver and www.meiji.ac.jp",
                    timeoutMs = 1500,
                    units = "milliseconds",
                    notes = "TCP connect and DNS response times, not Parsec RTT. Failed probes include errors. Only successful replies contribute to median and P95."
                }
            };
        }
    }
}
