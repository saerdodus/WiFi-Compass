package app.wificompass.local;

import android.Manifest;
import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.location.*;
import android.net.*;
import android.net.wifi.*;
import android.os.*;
import android.provider.Settings;
import android.text.InputType;
import android.view.*;
import android.webkit.*;
import android.widget.*;
import java.io.*;
import java.net.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.*;
import org.json.*;

// The Activity owns Android permissions, Wi-Fi observation and all socket I/O.
// Bundled WebView assets handle rendering and comparison state, including the queue.
@SuppressWarnings("deprecation")
public final class MainActivity extends Activity {
  WifiManager wifi;
  ConnectivityManager cm;
  SharedPreferences storage;
  WebView web;
  Handler ui = new Handler(Looper.getMainLooper());
  volatile boolean live, ready, destroyed;
  volatile String language = "zh";
  final AtomicBoolean running = new AtomicBoolean();
  final AtomicBoolean cancel = new AtomicBoolean();
  // Only one measurement job may run at a time. Use a separate DNS worker so a
  // slow resolver does not delay the start of the concurrent TCP probe.
  final ExecutorService worker = Executors.newSingleThreadExecutor();
  final ExecutorService resolver = Executors.newSingleThreadExecutor();
  String exportText;
  boolean registered = false;
  final BroadcastReceiver scanReceiver =
      new BroadcastReceiver() {
        public void onReceive(Context c, Intent i) {
          if (!running.get())
            refresh(
                i.getBooleanExtra(WifiManager.EXTRA_RESULTS_UPDATED, false) ? "fresh" : "cached");
        }
      };
  // Refresh from the Android cache while visible. A timed refresh never requests
  // an active radio scan, which Android may throttle.
  final Runnable poll =
      new Runnable() {
        public void run() {
          if (!live) return;
          if (!running.get() && ready) refresh("");
          ui.postDelayed(this, 6000);
        }
      };

  String text(String zh, String en, String ja) {
    return language.equals("en") ? en : language.equals("ja") ? ja : zh;
  }

  void toast(String s) {
    Toast.makeText(this, s, Toast.LENGTH_LONG).show();
  }

  static JSONObject obj(Object... fields) {
    JSONObject out = new JSONObject();
    try {
      for (int i = 0; i < fields.length; i += 2) out.put((String) fields[i], fields[i + 1]);
    } catch (Exception ignored) {
    }
    return out;
  }

  // Treat every SSID and label as data. Quote the complete JSON string before
  // inserting it into JavaScript, including line separators on older WebViews.
  void deliver(String kind, JSONObject value) {
    String payload =
        JSONObject.quote(value.toString())
            .replace("\u2028", "\\u2028")
            .replace("\u2029", "\\u2029");
    ui.post(
        () -> {
          if (!destroyed && ready)
            web.evaluateJavascript(
                "window.receive('" + kind + "',JSON.parse(" + payload + "))", null);
        });
  }

  @Override
  public void onCreate(Bundle state) {
    super.onCreate(state);
    wifi = (WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE);
    cm = (ConnectivityManager) getSystemService(CONNECTIVITY_SERVICE);
    storage = getSharedPreferences("compass", MODE_PRIVATE);
    if (Build.VERSION.SDK_INT >= 33) {
      getOnBackInvokedDispatcher()
          .registerOnBackInvokedCallback(
              android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::onBackPressed);
    }
    web = new WebView(this);
    FrameLayout root = new FrameLayout(this);
    root.setBackgroundColor(Color.rgb(244, 247, 252));
    root.addView(web);
    setContentView(root);
    if (Build.VERSION.SDK_INT >= 30) {
      getWindow().setDecorFitsSystemWindows(false);
      root.setOnApplyWindowInsetsListener(
          (v, i) -> {
            android.graphics.Insets b =
                i.getInsets(
                    WindowInsets.Type.systemBars()
                        | WindowInsets.Type.displayCutout()
                        | WindowInsets.Type.ime());
            v.setPadding(b.left, b.top, b.right, b.bottom);
            return WindowInsets.CONSUMED;
          });
      root.requestApplyInsets();
    }
    // The Device bridge must be reachable only from bundled code. Disable external
    // resource loads, local file access and navigation before installing the bridge.
    WebSettings settings = web.getSettings();
    settings.setJavaScriptEnabled(true);
    settings.setAllowFileAccess(false);
    settings.setAllowContentAccess(false);
    settings.setBlockNetworkLoads(true);
    settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
    settings.setJavaScriptCanOpenWindowsAutomatically(false);
    web.setBackgroundColor(Color.rgb(244, 247, 252));
    web.setOverScrollMode(View.OVER_SCROLL_NEVER);
    web.setWebViewClient(
        new WebViewClient() {
          public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest r) {
            return true;
          }

          public boolean shouldOverrideUrlLoading(WebView view, String url) {
            return true;
          }

          public void onPageFinished(WebView view, String url) {
            ready = true;
            refresh("");
          }
        });
    web.addJavascriptInterface(new Bridge(), "Device");
    try {
      String html =
          asset("index.html")
              .replace("/*STYLE*/", asset("style.css"))
              .replace("/*CORE*/", asset("core.js"))
              .replace("/*APP*/", asset("app.js"));
      web.loadDataWithBaseURL("https://compass.invalid/", html, "text/html", "UTF-8", null);
    } catch (IOException e) {
      toast("App resources unavailable");
      finish();
    }
  }

  String asset(String name) throws IOException {
    try (InputStream in = getAssets().open(name);
        ByteArrayOutputStream out = new ByteArrayOutputStream()) {
      byte[] buf = new byte[8192];
      int n;
      while ((n = in.read(buf)) != -1) out.write(buf, 0, n);
      return out.toString("UTF-8");
    }
  }

  @Override
  public void onResume() {
    super.onResume();
    live = true;
    if (!registered) {
      IntentFilter f = new IntentFilter(WifiManager.SCAN_RESULTS_AVAILABLE_ACTION);
      if (Build.VERSION.SDK_INT >= 33) registerReceiver(scanReceiver, f, Context.RECEIVER_EXPORTED);
      else registerReceiver(scanReceiver, f);
      registered = true;
    }
    ui.removeCallbacks(poll);
    ui.post(poll);
  }

  @Override
  public void onPause() {
    live = false;
    ui.removeCallbacks(poll);
    if (registered) {
      unregisterReceiver(scanReceiver);
      registered = false;
    }
    super.onPause();
  }

  // Do not let an interrupted or backgrounded run become a completed measurement.
  @Override
  public void onStop() {
    if (running.get()) cancel.set(true);
    super.onStop();
  }

  @Override
  public void onDestroy() {
    destroyed = true;
    cancel.set(true);
    worker.shutdownNow();
    resolver.shutdownNow();
    ui.removeCallbacksAndMessages(null);
    web.removeJavascriptInterface("Device");
    web.destroy();
    super.onDestroy();
  }

  @Override
  public void onBackPressed() {
    if (ready)
      web.evaluateJavascript(
          "window.backAction()",
          s -> {
            if ("false".equals(s) && !destroyed) moveTaskToBack(true);
          });
    else super.onBackPressed();
  }

  boolean fine() {
    return checkSelfPermission(Manifest.permission.ACCESS_FINE_LOCATION)
        == PackageManager.PERMISSION_GRANTED;
  }

  boolean near() {
    return Build.VERSION.SDK_INT < 33
        || checkSelfPermission(Manifest.permission.NEARBY_WIFI_DEVICES)
            == PackageManager.PERMISSION_GRANTED;
  }

  boolean gps() {
    LocationManager lm = (LocationManager) getSystemService(LOCATION_SERVICE);
    return lm != null && lm.isLocationEnabled();
  }

  void ask() {
    List<String> p = new ArrayList<>();
    if (!fine()) {
      p.add(Manifest.permission.ACCESS_COARSE_LOCATION);
      p.add(Manifest.permission.ACCESS_FINE_LOCATION);
    }
    if (!near()) p.add(Manifest.permission.NEARBY_WIFI_DEVICES);
    if (p.size() > 0) requestPermissions(p.toArray(new String[0]), 5);
    else refresh("");
  }

  @Override
  public void onRequestPermissionsResult(int code, String[] p, int[] g) {
    super.onRequestPermissionsResult(code, p, g);
    refresh("permissions");
  }

  static String mac(String b) {
    return b == null ? "" : b.toUpperCase(Locale.ROOT);
  }

  WifiInfo info() {
    return wifi == null ? null : wifi.getConnectionInfo();
  }

  static boolean same(WifiInfo i, String ssid, String id, int f) {
    return i != null
        && mac(i.getBSSID()).equals(id)
        && Probe.name(i.getSSID()).equals(ssid)
        && i.getFrequency() == f;
  }

  JSONObject ap(String ssid, String id, int freq, int dbm, String security, long age) {
    return obj(
        "ssid",
        ssid,
        "id",
        id,
        "freq",
        freq,
        "band",
        Probe.band(freq),
        "ch",
        Probe.channel(freq),
        "rssi",
        dbm,
        "security",
        security,
        "age",
        age);
  }

  // Prefer the most recent scan for a duplicate SSID/BSSID pair. The live Wi-Fi
  // association overrides cached signal data and may be missing from the scan.
  void refresh(String event) {
    if (!ready || destroyed || running.get()) return;
    boolean permission = fine();
    boolean location = gps();
    JSONObject result =
        obj(
            "fine",
            permission,
            "near",
            near(),
            "location",
            location,
            "enabled",
            wifi != null && wifi.isWifiEnabled(),
            "event",
            event,
            "suggestion",
            storage.getString("suggestion", ""));
    try {
      if (permission && location && wifi != null && wifi.isWifiEnabled()) {
        WifiInfo current = info();
        String ssid = current == null ? "" : Probe.name(current.getSSID());
        String id = current == null ? "" : mac(current.getBSSID());
        boolean connected = Probe.valid(id) && !ssid.isEmpty();
        Map<String, JSONObject> list = new LinkedHashMap<>();
        try {
          for (ScanResult s : wifi.getScanResults()) {
            if (!Probe.valid(s.BSSID) || !Probe.allowed(ssid, s.SSID)) continue;
            long age = Math.max(0, SystemClock.elapsedRealtime() - s.timestamp / 1000) / 1000;
            String b = mac(s.BSSID);
            String key = s.SSID + "/" + b;
            JSONObject old = list.get(key);
            if (old == null || old.optLong("age") > age)
              list.put(
                  key, ap(s.SSID, b, s.frequency, s.level, Probe.security(s.capabilities), age));
          }
        } catch (SecurityException ex) {
          result.put("scanBlocked", true);
        }
        if (connected) {
          JSONObject row = list.get(ssid + "/" + id);
          JSONObject active =
              ap(
                  ssid,
                  id,
                  current.getFrequency(),
                  current.getRssi(),
                  row == null ? "OTHER" : row.optString("security"),
                  0);
          active.put("speed", current.getLinkSpeed());
          result.put("current", active);
          list.put(ssid + "/" + id, active);
        }
        result.put("aps", new JSONArray(list.values()));
      }
    } catch (Exception e) {
      try {
        result.put("event", "blocked");
      } catch (Exception ignored) {
      }
    }
    deliver("state", result);
  }

  // Prefer an exact BSSID match. When Android redacts identifiers, accept only
  // one unambiguous Wi-Fi network. Do not fall back to cellular or the default VPN.
  Network wlan(String id) {
    Network candidate = null;
    int total = 0;
    for (Network n : cm.getAllNetworks()) {
      NetworkCapabilities c = cm.getNetworkCapabilities(n);
      if (c == null
          || !c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
          || c.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
          || !c.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) continue;
      total++;
      candidate = n;
      if (Build.VERSION.SDK_INT >= 31 && c.getTransportInfo() instanceof WifiInfo) {
        String b = mac(((WifiInfo) c.getTransportInfo()).getBSSID());
        if (Probe.valid(b)) {
          if (id.equals(b)) return n;
          candidate = null;
        }
      }
    }
    return total == 1 ? candidate : null;
  }

  // Snapshot the requested link and validate it before and after every pair of
  // probes. A changed network, AP or frequency invalidates the whole run.
  void measure(String source) {
    if (!live || !running.compareAndSet(false, true)) {
      deliver("end", obj("reason", "busy"));
      return;
    }
    cancel.set(false);
    getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
    worker.execute(
        () -> {
          String reason = "error";
          try {
            JSONObject job = new JSONObject(source);
            int count = job.getInt("n"), wait = job.optInt("wait", 0);
            String id = job.getString("id"), ssid = job.getString("ssid");
            int freq = job.getInt("freq");
            if (count < 3 || count > 180 || wait < 0 || wait > 15000 || !Probe.valid(id))
              throw new IllegalArgumentException();
            int failLimit = job.getInt("fail"), peakLimit = job.getInt("peak");
            boolean early = job.optBoolean("early", false);
            Network net = wlan(id);
            if (net == null) {
              reason = "network";
              return;
            }
            LinkProperties link = cm.getLinkProperties(net);
            InetAddress first = null;
            if (link != null)
              for (InetAddress addr : link.getDnsServers())
                if (addr instanceof Inet4Address && !addr.isLoopbackAddress()) {
                  first = addr;
                  break;
                }
            final InetAddress server = first;
            for (int i = 0; i < wait && !cancel.get(); i += 100)
              Thread.sleep(Math.min(100, wait - i));
            int failed = 0;
            for (int i = 0; i < count; i++) {
              if (cancel.get()) {
                reason = "stop";
                return;
              }
              WifiInfo before = info();
              if (!same(before, ssid, id, freq) || !net.equals(wlan(id))) {
                reason = "moved";
                return;
              }
              long t = SystemClock.elapsedRealtime();
              Future<Double> dns = resolver.submit(() -> Probe.dns(net::bindSocket, server));
              double tcp = Probe.tcp(net.getSocketFactory());
              double dnsMs = dns.get(2300, TimeUnit.MILLISECONDS);
              if (cancel.get()) {
                reason = "stop";
                return;
              }
              WifiInfo after = info();
              if (!same(after, ssid, id, freq) || !net.equals(wlan(id))) {
                reason = "moved";
                return;
              }
              if (tcp < 0) failed++;
              deliver(
                  "point",
                  obj("tcp", tcp, "dns", dnsMs, "rssi", after.getRssi(), "hasDns", server != null));
              // Use the planned denominator for early rejection. A failure ratio can still
              // recover until even perfect remaining samples would exceed the limit.
              if (early
                  && i + 1 < count
                  && (failed * 100 >= count * failLimit || (peakLimit > 0 && tcp > peakLimit))) {
                reason = "early";
                return;
              }
              if (i + 1 < count) {
                long left = 1000 - (SystemClock.elapsedRealtime() - t);
                if (left > 0) Thread.sleep(left);
              }
            }
            reason = "done";
          } catch (Exception e) {
            reason = cancel.get() ? "stop" : "error";
          } finally {
            final String why = reason;
            ui.post(
                () -> {
                  if (!destroyed) {
                    running.set(false);
                    getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                    deliver("end", obj("reason", why));
                    refresh("");
                  }
                });
          }
        });
  }

  void open(String what) {
    try {
      if (what.equals("permissions"))
        startActivity(
            new Intent(
                Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                Uri.parse("package:" + getPackageName())));
      else if (what.equals("location"))
        startActivity(new Intent(Settings.ACTION_LOCATION_SOURCE_SETTINGS));
      else startActivity(new Intent(Settings.ACTION_WIFI_SETTINGS));
    } catch (Exception e) {
      toast(text("请手动打开系统设置。", "Open system settings manually.", "システム設定を開いてください。"));
    }
  }

  // A suggestion is optional, never treated as proof of connection. EAP authentication stays in
  // Settings.
  void suggest(String ssid, String bssid) {
    try {
      if (!near()) {
        ask();
        return;
      }
      if (!storage.getString("suggestion", "").isEmpty()) {
        deliver("notice", obj("code", "removeFirst"));
        return;
      }
      WifiInfo i = info();
      if (i == null || !Probe.allowed(Probe.name(i.getSSID()), ssid) || !Probe.valid(bssid))
        throw new IllegalStateException();
      ScanResult seen = null;
      for (ScanResult s : wifi.getScanResults())
        if (ssid.equals(s.SSID) && bssid.equals(mac(s.BSSID))) {
          seen = s;
          break;
        }
      if (seen == null || SystemClock.elapsedRealtime() - seen.timestamp / 1000 > 120000)
        throw new IllegalStateException();
      final String sec = Probe.security(seen.capabilities);
      if (!sec.equals("WPA2") && !sec.equals("WPA3")) throw new IllegalArgumentException();
      // Keep the passphrase in a native secure dialog. Never send it over the WebView
      // bridge or store it in the app. Android owns the submitted suggestion.
      EditText secret = new EditText(this);
      secret.setSingleLine(true);
      secret.setHint(text("此网络的共享密钥", "Wi-Fi passphrase", "Wi-Fi の共有キー"));
      secret.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
      secret.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
      secret.setImeOptions(android.view.inputmethod.EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING);
      AlertDialog dlg =
          new AlertDialog.Builder(this)
              .setTitle(text("建议连接指定 AP", "Suggest this AP", "この AP を提案"))
              .setMessage(
                  ssid
                      + "\n"
                      + bssid
                      + "  ·  "
                      + sec
                      + "\n\n"
                      + text(
                          "仅输入此 Wi-Fi 的共享密钥。不要输入学号、校园账号或个人登录密码。应用不保存密钥，Android 会保留建议直到移除。系统可能继续使用原"
                              + " AP。",
                          "Enter only this Wi-Fi’s shared passphrase. Never enter campus login"
                              + " details. Android keeps the suggestion until removed. The app does"
                              + " not save the key. A switch is not guaranteed.",
                          "Wi-Fi 共有キーのみ入力してください。学内の個人用パスワードは入力しないでください。アプリはキーを保存しません。Android"
                              + " が提案を保持し、接続先を決定します。"))
              .setView(secret)
              .setNegativeButton(android.R.string.cancel, null)
              .setPositiveButton(
                  text("提交建议", "Suggest", "提案する"),
                  (d, k) -> {
                    try {
                      String key = secret.getText().toString();
                      secret.setText("");
                      WifiNetworkSuggestion.Builder b =
                          new WifiNetworkSuggestion.Builder()
                              .setSsid(ssid)
                              .setBssid(MacAddress.fromString(bssid));
                      if (sec.equals("WPA3")) b.setWpa3Passphrase(key);
                      else b.setWpa2Passphrase(key);
                      int code = wifi.addNetworkSuggestions(Collections.singletonList(b.build()));
                      if (code == WifiManager.STATUS_NETWORK_SUGGESTIONS_SUCCESS) {
                        storage.edit().putString("suggestion", ssid + " · " + bssid).apply();
                        deliver("notice", obj("code", "submitted"));
                      } else deliver("notice", obj("code", "declined", "detail", code));
                    } catch (Exception ex) {
                      deliver("notice", obj("code", "badKey"));
                    }
                    refresh("");
                  })
              .create();
      dlg.getWindow().addFlags(WindowManager.LayoutParams.FLAG_SECURE);
      dlg.setOnDismissListener(d -> secret.setText(""));
      dlg.show();
    } catch (Exception ex) {
      deliver("notice", obj("code", "unavailable"));
    }
  }

  void removeSuggestion() {
    try {
      int r =
          Build.VERSION.SDK_INT >= 33
              ? wifi.removeNetworkSuggestions(
                  Collections.emptyList(), WifiManager.ACTION_REMOVE_SUGGESTION_LINGER)
              : wifi.removeNetworkSuggestions(Collections.emptyList());
      if (r == WifiManager.STATUS_NETWORK_SUGGESTIONS_SUCCESS
          || r == WifiManager.STATUS_NETWORK_SUGGESTIONS_ERROR_REMOVE_INVALID) {
        storage.edit().remove("suggestion").apply();
        deliver("notice", obj("code", "removed"));
      } else deliver("notice", obj("code", "declined", "detail", r));
    } catch (Exception ex) {
      deliver("notice", obj("code", "blocked"));
    }
    refresh("");
  }

  @Override
  protected void onActivityResult(int request, int result, Intent d) {
    super.onActivityResult(request, result, d);
    if (request != 12) return;
    String body = exportText;
    exportText = null;
    if (result != RESULT_OK || d == null || d.getData() == null || body == null) return;
    Uri target = d.getData();
    worker.execute(
        () -> {
          try (OutputStream out = getContentResolver().openOutputStream(target, "wt")) {
            if (out == null) throw new IOException();
            out.write(body.getBytes("UTF-8"));
            out.flush();
            deliver("notice", obj("code", "exported"));
          } catch (Exception e) {
            deliver("notice", obj("code", "exportFail"));
          }
        });
  }

  // WebView invokes these methods on its bridge thread. Post operations touching
  // Activity views to the main looper. Cancellation uses a thread-safe flag.
  final class Bridge {
    @JavascriptInterface
    public String load() {
      return storage.getString("data", "{}");
    }

    @JavascriptInterface
    public void save(String s) {
      if (s != null && s.length() < 5000000) storage.edit().putString("data", s).apply();
    }

    @JavascriptInterface
    public void language(String s) {
      language = s;
    }

    @JavascriptInterface
    public void stop() {
      cancel.set(true);
    }

    @JavascriptInterface
    public void runTest(String s) {
      ui.post(() -> measure(s));
    }

    @JavascriptInterface
    public void action(String name) {
      ui.post(
          () -> {
            if (destroyed || running.get()) return;
            if (name.equals("ask")) ask();
            else if (name.equals("read")) refresh("read");
            else if (name.equals("scan")) {
              try {
                refresh(wifi.startScan() ? "scanning" : "cached");
              } catch (Exception e) {
                refresh("blocked");
              }
            } else if (name.equals("remove")) removeSuggestion();
            else open(name);
          });
    }

    @JavascriptInterface
    public void target(String ssid, String id) {
      ui.post(
          () -> {
            if (!running.get()) suggest(ssid, id);
          });
    }

    @JavascriptInterface
    public void copy(String s) {
      ui.post(
          () -> {
            try {
              ((ClipboardManager) getSystemService(CLIPBOARD_SERVICE))
                  .setPrimaryClip(ClipData.newPlainText("Wi-Fi Compass", s));
              deliver("notice", obj("code", "copied"));
            } catch (Exception ex) {
              deliver("notice", obj("code", "blocked"));
            }
          });
    }

    @JavascriptInterface
    public void exportData(String s) {
      ui.post(
          () -> {
            try {
              exportText = s;
              Intent i =
                  new Intent(Intent.ACTION_CREATE_DOCUMENT)
                      .addCategory(Intent.CATEGORY_OPENABLE)
                      .setType("application/json")
                      .putExtra(
                          Intent.EXTRA_TITLE,
                          "WiFi-Compass-" + System.currentTimeMillis() + ".json");
              startActivityForResult(i, 12);
            } catch (Exception ex) {
              exportText = null;
              deliver("notice", obj("code", "exportFail"));
            }
          });
    }
  }
}
