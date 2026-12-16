package app.wificompass.local;

import java.io.*;
import java.net.*;
import java.util.*;

/** All probes use an explicitly selected Wi-Fi network. */
final class Probe {
  // The frequency is in MHz. Handle exceptional 2.4 and 6 GHz centers before
  // applying the usual five-MHz channel spacing.
  static int channel(int f) {
    if (f == 2484) return 14;
    if (f >= 2412 && f <= 2472) return (f - 2407) / 5;
    if (f == 5935) return 2;
    if (f >= 5955 && f <= 7115) return (f - 5950) / 5;
    if (f >= 5000 && f < 5935) return (f - 5000) / 5;
    return 0;
  }

  static String band(int f) {
    return f >= 5935 ? "6" : f >= 4900 ? "5" : f > 2300 ? "2.4" : "?";
  }

  static String name(String s) {
    if (s == null || s.equals("<unknown ssid>")) return "";
    return s.length() >= 2 && s.startsWith("\"") && s.endsWith("\"")
        ? s.substring(1, s.length() - 1)
        : s;
  }

  // Reject placeholder BSSIDs returned when the system hides network identity.
  static boolean valid(String s) {
    return s != null
        && s.matches("(?i)([0-9a-f]{2}:){5}[0-9a-f]{2}")
        && !s.equals("02:00:00:00:00:00")
        && !s.equals("00:00:00:00:00:00");
  }

  // Match only the current SSID, with an explicit exception for the related MIND
  // profiles. Keep this allowlist synchronized with the UI in assets/core.js.
  static boolean mind(String s) {
    return Arrays.asList(
            "0000_MIND_1x", "0001_MIND_web", "MIND-wireless-ap-bg", "MIND-wireless-ap-n")
        .contains(s);
  }

  static boolean allowed(String active, String candidate) {
    return !active.isEmpty() && (active.equals(candidate) || (mind(active) && mind(candidate)));
  }

  // Classify enterprise networks first. A shared passphrase is valid only for
  // the supported personal network types.
  static String security(String cap) {
    cap = cap.toUpperCase(Locale.ROOT);
    if (cap.contains("EAP") || cap.contains("802.1X")) return "EAP";
    if (cap.contains("WEP") || cap.contains("WAPI") || cap.contains("DPP")) return "OTHER";
    if (cap.contains("PSK") && (cap.contains("RSN") || cap.contains("WPA2"))) return "WPA2";
    if (cap.contains("SAE")) return "WPA3";
    return "OTHER";
  }

  static double elapsed(long t) {
    return Math.round((System.nanoTime() - t) / 100000.0) / 10.0;
  }

  // The supplied factory binds the socket to Wi-Fi. Time only TCP connection
  // setup and return a negative sentinel for an unavailable or failed sample.
  static double tcp(javax.net.SocketFactory factory) {
    try (Socket s = factory.createSocket()) {
      InetAddress v4 = InetAddress.getByAddress(new byte[] {1, 1, 1, 1});
      long start = System.nanoTime();
      s.connect(new InetSocketAddress(v4, 443), 1500);
      return elapsed(start);
    } catch (Exception e) {
      return -1;
    }
  }

  interface Binding {
    void bind(DatagramSocket d) throws IOException;
  }

  static double dns(Binding binding, InetAddress server) {
    if (server == null) return -1;
    try (DatagramSocket d = new DatagramSocket(null)) {
      binding.bind(d);
      d.connect(server, 53);
      d.setSoTimeout(1500);
      // Send a single recursive A query for example.com. Require the same transaction
      // ID, the response bit and a successful DNS status before accepting the timing.
      byte[] q = {
        0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, 101, 120, 97, 109, 112, 108, 101, 3, 99, 111, 109, 0,
        0, 1, 0, 1
      };
      int id = java.util.concurrent.ThreadLocalRandom.current().nextInt(65536);
      q[0] = (byte) (id >> 8);
      q[1] = (byte) id;
      byte[] b = new byte[2048];
      DatagramPacket r = new DatagramPacket(b, b.length);
      long t = System.nanoTime();
      d.send(new DatagramPacket(q, q.length));
      d.receive(r);
      if (r.getLength() < 12
          || q[0] != b[0]
          || q[1] != b[1]
          || (b[2] & 128) == 0
          || (b[3] & 15) != 0) return -1;
      return elapsed(t);
    } catch (Exception e) {
      return -1;
    }
  }
}
