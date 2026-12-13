package com.cloudcoresoft.sipclient;

import java.net.IDN;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.nio.charset.StandardCharsets;
import java.util.Locale;

final class SipAccount {
    final String server;
    final String user;
    final String password;
    final String authUser;
    final String transport;

    SipAccount(String server, String user, String password, String authUser, String transport) {
        this.server = normalizeServer(server);
        this.user = normalizeUser(user, false);
        this.password = credential(password);
        this.authUser = credential(authUser.trim());
        this.transport = transport.toLowerCase(Locale.ROOT);
        if (!this.transport.equals("udp") && !this.transport.equals("tcp") && !this.transport.equals("tls"))
            throw new IllegalArgumentException("Select UDP, TCP or TLS.");
    }

    String registration() {
        return "<sip:" + user + "@" + server + ";transport=" + transport
            + ">;regint=3600;answermode=manual;video_codecs=;mwi=no;call_transfer=no;dtmfmode=auto";
    }

    String destination(String value) {
        return dialAddress(value, server, transport);
    }

    String transferDestination(String value) {
        if (value.trim().isEmpty()) throw new IllegalArgumentException("Enter a SIP extension.");
        try {
            return "sip:" + normalizeUser(value, true) + "@" + server + ";transport=" + transport;
        } catch (IllegalArgumentException ex) {
            throw new IllegalArgumentException("Enter a valid SIP extension.");
        }
    }

    static String dialAddress(String value, String defaultServer, String transport) {
        String target = value.trim();
        if (target.regionMatches(true, 0, "sip:", 0, 4))
            target = target.substring(4);
        int at = target.indexOf('@');
        String number = normalizeUser(at < 0 ? target : target.substring(0, at), true);
        String host = at < 0 ? defaultServer : normalizeServer(target.substring(at + 1));
        return "sip:" + number + "@" + host + ";transport=" + transport;
    }

    static String peerLabel(String value) {
        if (value == null) return "Unknown number";
        String peer = value.trim();
        int left = peer.indexOf('<');
        int right = peer.indexOf('>', left + 1);
        if (left >= 0 && right > left) peer = peer.substring(left + 1, right);
        peer = peer.replaceFirst("(?i)^(sips?|tel):", "");
        int at = peer.indexOf('@');
        if (at >= 0) peer = peer.substring(0, at);
        peer = peer.split("[;?:]", 2)[0].replaceAll("(?i)%23", "#");
        if (peer.isEmpty() || peer.matches("[0-9.]+") && peer.indexOf('.') >= 0 ||
            !peer.matches("[\\p{L}\\p{N}._+*#()\\-!~'$]+")) return "Unknown number";
        return peer;
    }

    static String callback(String value) {
        if (value == null) return null;
        String target = value.trim();
        int suffix = target.indexOf(';');
        if (suffix >= 0) {
            String params = target.substring(suffix + 1).toLowerCase(Locale.ROOT);
            if (!params.matches("(?:transport=(?:udp|tcp)|user=phone)(?:;(?:transport=(?:udp|tcp)|user=phone))*"))
                return null;
            target = target.substring(0, suffix);
        }
        target = target.replaceAll("(?i)%23", "#");
        try {
            dialAddress(target, "example.invalid", "udp");
            return target;
        } catch (IllegalArgumentException ignored) {
            return null;
        }
    }

    private static String normalizeUser(String value, boolean featureCodes) {
        String user = value.trim();
        String pattern = featureCodes ? "[A-Za-z0-9_.!~*'()+$#\\-]{1,128}" : "[A-Za-z0-9_.!~*'()+$\\-]{1,128}";
        if (!user.matches(pattern))
            throw new IllegalArgumentException(featureCodes
                ? "Enter a number, extension or SIP address."
                : "Enter a valid SIP username or extension.");
        return user.replace("#", "%23");
    }

    private static String credential(String value) {
        if (value.getBytes(StandardCharsets.UTF_8).length > 512 ||
            value.chars().anyMatch(Character::isISOControl))
            throw new IllegalArgumentException("A SIP credential contains unsupported characters.");
        return value;
    }

    private static String normalizeServer(String value) {
        String address = value.trim();
        if (address.isEmpty() || address.length() > 255 ||
            address.chars().anyMatch(c -> Character.isWhitespace(c) || Character.isISOControl(c)))
            throw invalidServer();

        String host = address;
        String port = null;
        if (address.startsWith("[")) {
            int right = address.indexOf(']');
            if (right < 0 || (right + 1 < address.length() && address.charAt(right + 1) != ':'))
                throw invalidServer();
            String ipv6 = address.substring(1, right);
            try {
                if (!ipv6.matches("[A-Fa-f0-9:.]+") || !ipv6.contains(":") ||
                    !(InetAddress.getByName(ipv6) instanceof Inet6Address)) throw invalidServer();
            } catch (java.net.UnknownHostException ex) {
                throw invalidServer();
            }
            host = address.substring(0, right + 1);
            if (right + 1 < address.length()) port = address.substring(right + 2);
        } else {
            int separator = address.indexOf(':');
            if (separator >= 0) {
                host = address.substring(0, separator);
                port = address.substring(separator + 1);
            }
            try {
                host = IDN.toASCII(host, IDN.USE_STD3_ASCII_RULES);
                if (!host.matches("[A-Za-z0-9.-]+") || host.startsWith(".") || host.contains(".."))
                    throw invalidServer();
            } catch (IllegalArgumentException ex) {
                throw invalidServer();
            }
        }
        if (port == null) return host;
        if (!port.matches("[0-9]{1,5}")) throw invalidServer();
        int parsed = Integer.parseInt(port);
        if (parsed < 1 || parsed > 65535) throw invalidServer();
        return host + ":" + parsed;
    }

    private static IllegalArgumentException invalidServer() {
        return new IllegalArgumentException("Enter a SIP hostname or IP, with an optional port such as :5080.");
    }
}
