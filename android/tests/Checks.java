package app.wificompass.local;

import java.io.*;
import java.net.*;
import java.util.*;

// These JVM checks require no Android runtime. The simulated binding failure
// occurs before a datagram can leave the process.
public class Checks {
  static void ok(boolean f, String label) {
    if (!f) throw new AssertionError(label);
    System.out.println("PASS " + label);
  }

  public static void main(String[] args) throws Exception {
    ok(
        Probe.channel(2412) == 1
            && Probe.channel(2437) == 6
            && Probe.channel(5180) == 36
            && Probe.channel(5955) == 1
            && Probe.channel(7115) == 233,
        "channel conversion");
    ok(
        Probe.band(2437).equals("2.4")
            && Probe.band(5200).equals("5")
            && Probe.band(5955).equals("6"),
        "band detection");
    ok(
        Probe.allowed("0000_MIND_1x", "MIND-wireless-ap-bg")
            && Probe.allowed("MIND-wireless-ap-n", "0000_MIND_1x")
            && !Probe.allowed("home", "0000_MIND_1x")
            && !Probe.allowed("", ""),
        "network scope");
    ok(
        Probe.security("[WPA2-EAP-CCMP][ESS]").equals("EAP")
            && Probe.security("[RSN-PSK-CCMP][ESS]").equals("WPA2")
            && Probe.security("[RSN-SAE-CCMP]").equals("WPA3")
            && Probe.security("[ESS]").equals("OTHER"),
        "EAP and PSK flows separated");
    ok(
        !Probe.valid("02:00:00:00:00:00")
            && !Probe.valid("00:00:00:00:00:00")
            && Probe.valid("A2:15:34:67:89:10"),
        "redacted BSSIDs rejected");
    ok(
        Probe.name("\"0000_MIND_1x\"").equals("0000_MIND_1x")
            && Probe.name("<unknown ssid>").isEmpty(),
        "SSID handling");
    ok(
        Probe.dns(
                    d -> {
                      throw new IOException();
                    },
                    InetAddress.getLoopbackAddress())
                == -1
            && Probe.dns(null, null) == -1,
        "unavailable DNS and socket binding failures stay failed");
  }
}
