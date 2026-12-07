package com.cloudcoresoft.sipclient;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.LinkProperties;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.Closeable;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.KeyStore;
import java.security.SecureRandom;
import java.security.cert.Certificate;
import java.util.Arrays;
import java.util.Base64;
import java.util.Enumeration;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.Consumer;

final class BaresipRuntime implements Closeable {
    private static final AtomicBoolean nativeRunning = new AtomicBoolean();
    private static final int MAX_FRAME = 256 * 1024;
    private final Socket socket;
    private final File directory;
    private final String secret;
    private final Thread nativeThread;
    private final BufferedInputStream input;
    private final OutputStream output;
    private final Object responseLock = new Object();
    private final AtomicBoolean closing = new AtomicBoolean();
    private String pendingToken;
    private CompletableFuture<Boolean> pending;

    private BaresipRuntime(Socket socket, File directory, String secret, Thread nativeThread) throws IOException {
        this.socket = socket;
        this.directory = directory;
        this.secret = secret;
        this.nativeThread = nativeThread;
        input = new BufferedInputStream(socket.getInputStream());
        output = socket.getOutputStream();
    }

    static BaresipRuntime start(Context context, SipAccount account, Consumer<JSONObject> events, Runnable closed)
            throws IOException, InterruptedException {
        File directory = new File(context.getCacheDir(), "sip-" + UUID.randomUUID());
        if (!directory.mkdirs()) throw new IOException("Could not prepare the SIP engine.");
        Thread nativeThread = null;
        Socket peer = new Socket();
        try (ServerSocket reservation = new ServerSocket()) {
            File sounds = new File(directory, "sounds");
            if (!sounds.mkdir()) throw new IOException("Could not prepare SIP audio.");
            copyAsset(context, "engine/sounds/ring.wav", new File(sounds, "ring.wav"));
            copyAsset(context, "engine/sounds/ringback.wav", new File(sounds, "ringback.wav"));
            InetAddress loopback = InetAddress.getByAddress(new byte[]{127, 0, 0, 1});
            reservation.bind(new InetSocketAddress(loopback, 0));
            peer.bind(new InetSocketAddress(loopback, 0));
            InetSocketAddress control = new InetSocketAddress(loopback, reservation.getLocalPort());
            String secret = newSecret();
            writeConfig(context, new File(directory, "config"), account.transport,
                control.getPort(), peer.getLocalPort(), secret);

            AtomicBoolean terminated = new AtomicBoolean();
            reservation.close();
            if (!nativeRunning.compareAndSet(false, true))
                throw new IOException("The previous SIP session is still closing.");

            String[] args = {"-f", directory.getAbsolutePath(), "-p", sounds.getAbsolutePath(),
                "-a", "CloudCore SIP Client Android", "-c"};
            nativeThread = new Thread(() -> {
                try {
                    NativeSip.run(args);
                } catch (LinkageError | RuntimeException ignored) {
                    // A native startup failure is reported by the startup handshake.
                } finally {
                    terminated.set(true);
                    nativeRunning.set(false);
                }
            }, "sip-native");
            nativeThread.start();
            long deadline = android.os.SystemClock.elapsedRealtime() + 10000;
            while (!terminated.get() && !NativeSip.isReady() && android.os.SystemClock.elapsedRealtime() < deadline)
                Thread.sleep(25);
            if (terminated.get() || !NativeSip.isReady())
                throw new IOException("The SIP engine did not start.");
            peer.connect(control, 2000);

            File config = new File(directory, "config");
            if (!config.delete())
                throw new IOException("The temporary SIP engine configuration could not be removed.");

            BaresipRuntime runtime = new BaresipRuntime(peer, directory, secret, nativeThread);
            new Thread(() -> runtime.receive(events, closed), "sip-events").start();
            return runtime;
        } catch (IOException | InterruptedException | RuntimeException | LinkageError ex) {
            try { peer.close(); } catch (IOException ignored) { }
            stopNative(nativeThread);
            removeSession(directory);
            if (ex instanceof LinkageError)
                throw new IOException("The SIP engine is unavailable on this device.", ex);
            throw ex;
        }
    }

    boolean register(SipAccount account) throws IOException, InterruptedException {
        return send("cloudcore-register", account.registration(), account.authUser, account.password, 5);
    }

    boolean send(String command, String parameters) throws IOException, InterruptedException {
        return send(command, parameters, null, null, 5);
    }

    private boolean send(String command, String parameters, String user, String password, int timeout)
            throws IOException, InterruptedException {
        String token = UUID.randomUUID().toString();
        CompletableFuture<Boolean> response = new CompletableFuture<>();
        byte[] bytes;
        try {
            JSONObject request = new JSONObject();
            request.put("command", command).put("token", token).put("auth", secret);
            if (parameters != null) request.put("params", parameters);
            if (user != null && !user.isEmpty()) request.put("auth_user", user);
            if (password != null) request.put("auth_pass", password);
            bytes = request.toString().getBytes(StandardCharsets.UTF_8);
        } catch (JSONException ex) {
            throw new IOException("Could not encode the SIP request.", ex);
        }

        try {
            synchronized (responseLock) {
                if (pending != null) throw new IOException("Another SIP operation is still running.");
                pending = response;
                pendingToken = token;
            }
            output.write((bytes.length + ":").getBytes(StandardCharsets.US_ASCII));
            output.write(bytes);
            output.write(',');
            output.flush();
            return response.get(timeout, TimeUnit.SECONDS);
        } catch (ExecutionException | TimeoutException ex) {
            throw new IOException("The SIP engine stopped responding.", ex);
        } finally {
            Arrays.fill(bytes, (byte) 0);
            synchronized (responseLock) {
                if (pending == response) {
                    pending = null;
                    pendingToken = null;
                }
            }
        }
    }

    private void receive(Consumer<JSONObject> events, Runnable closed) {
        try {
            while (!socket.isClosed()) {
                int length = 0;
                int digits = 0;
                int c;
                while ((c = input.read()) != ':') {
                    if (c < '0' || c > '9' || ++digits > 6)
                        throw new IOException("Invalid SIP control frame.");
                    length = length * 10 + (c - '0');
                }
                if (digits == 0 || length < 1 || length > MAX_FRAME)
                    throw new IOException("Invalid SIP control frame size.");
                byte[] frame = new byte[length];
                int read = 0;
                while (read < length) {
                    int size = input.read(frame, read, length - read);
                    if (size < 0) throw new IOException("The SIP control connection closed.");
                    read += size;
                }
                if (input.read() != ',') throw new IOException("Invalid SIP control terminator.");
                JSONObject message = new JSONObject(new String(frame, StandardCharsets.UTF_8));
                if (message.optBoolean("response")) {
                    synchronized (responseLock) {
                        if (pending != null && pendingToken.equals(message.optString("token")))
                            pending.complete(message.optBoolean("ok"));
                    }
                } else if (message.optBoolean("event")) {
                    events.accept(message);
                }
            }
        } catch (IOException | JSONException ignored) {
            // The service turns a dropped control connection into a reconnectable status.
        } finally {
            synchronized (responseLock) {
                if (pending != null) pending.completeExceptionally(new IOException("The SIP engine disconnected."));
            }
            if (!closing.get()) closed.run();
        }
    }

    @Override
    public void close() {
        if (!closing.compareAndSet(false, true)) return;
        try {
            if (nativeThread.isAlive() && !socket.isClosed()
                && send("cloudcore-quit", null, null, null, 2))
                nativeThread.join(2200);
        } catch (IOException ignored) {
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
        } finally {
            try { socket.close(); } catch (IOException ignored) { }
            stopNative(nativeThread);
            if (!nativeThread.isAlive()) removeSession(directory);
        }
    }

    private static void stopNative(Thread thread) {
        if (thread == null || !thread.isAlive()) return;
        try {
            NativeSip.stop();
            thread.join(2500);
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
        } catch (LinkageError ignored) {
        }
    }

    private static void copyAsset(Context context, String name, File file) throws IOException {
        try (InputStream input = context.getAssets().open(name); OutputStream output = new FileOutputStream(file)) {
            byte[] buffer = new byte[8192];
            int size;
            while ((size = input.read(buffer)) >= 0)
                output.write(buffer, 0, size);
        }
    }

    private static void writeConfig(Context context, File file, String transport, int port, int peer, String auth)
            throws IOException {
        StringBuilder config = new StringBuilder()
            .append("sip_transports ").append(transport).append('\n')
            .append("sip_trans_def ").append(transport).append('\n')
            .append("call_max_calls 1\nstatmode_default off\ndns_getaddrinfo yes\n")
            .append("audio_player opensles,communication\naudio_source opensles,default\naudio_alert opensles,default\n")
            .append("module_path .\nmodule opensles.so\nmodule g711.so\nmodule auconv.so\nmodule auresamp.so\n")
            .append("module_app menu.so\nmodule_app ctrl_tcp.so\n")
            .append("ctrl_tcp_listen 127.0.0.1:").append(port).append('\n')
            .append("ctrl_tcp_peer_port ").append(peer).append('\n')
            .append("ctrl_tcp_token ").append(auth).append('\n');
        if (transport.equals("tls")) {
            File roots = new File(file.getParentFile(), "trusted-roots.pem");
            writeTrustRoots(roots);
            config.append("sip_verify_server yes\nsip_cafile ").append(roots.getAbsolutePath()).append('\n');
        }
        ConnectivityManager manager = context.getSystemService(ConnectivityManager.class);
        if (manager != null) {
            LinkProperties network = manager.getLinkProperties(manager.getActiveNetwork());
            if (network != null) {
                for (InetAddress dns : network.getDnsServers()) {
                    String host = dns.getHostAddress();
                    if (host.indexOf('%') >= 0) continue;
                    config.append("dns_server ").append(host.indexOf(':') >= 0 ? "[" + host + "]" : host)
                        .append(":53\n");
                }
            }
        }
        try (OutputStream output = new FileOutputStream(file)) {
            output.write(config.toString().getBytes(StandardCharsets.UTF_8));
        }
    }

    private static String newSecret() {
        byte[] bytes = new byte[32];
        new SecureRandom().nextBytes(bytes);
        StringBuilder secret = new StringBuilder(64);
        for (byte value : bytes) secret.append(String.format(Locale.ROOT, "%02x", value & 0xff));
        Arrays.fill(bytes, (byte) 0);
        return secret.toString();
    }

    private static void writeTrustRoots(File destination) throws IOException {
        try (OutputStream output = new FileOutputStream(destination)) {
            KeyStore roots = KeyStore.getInstance("AndroidCAStore");
            roots.load(null);
            Enumeration<String> aliases = roots.aliases();
            Base64.Encoder encoder = Base64.getMimeEncoder(64, new byte[]{'\n'});
            boolean found = false;
            while (aliases.hasMoreElements()) {
                Certificate cert = roots.getCertificate(aliases.nextElement());
                if (cert == null) continue;
                String pem = "-----BEGIN CERTIFICATE-----\n" + encoder.encodeToString(cert.getEncoded())
                    + "\n-----END CERTIFICATE-----\n";
                output.write(pem.getBytes(StandardCharsets.US_ASCII));
                found = true;
            }
            if (!found) throw new IOException("Android has no available SIP trust roots.");
        } catch (GeneralSecurityException ex) {
            throw new IOException("Android could not load its SIP trust roots.", ex);
        }
    }

    private static void removeSession(File directory) {
        File sounds = new File(directory, "sounds");
        new File(sounds, "ring.wav").delete();
        new File(sounds, "ringback.wav").delete();
        sounds.delete();
        File[] files = directory.listFiles();
        if (files != null) for (File file : files) if (file.isFile()) file.delete();
        directory.delete();
    }
}
