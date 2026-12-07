package com.cloudcoresoft.sipclient;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.media.AudioManager;
import android.os.Binder;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.SystemClock;

import org.json.JSONObject;

import java.io.IOException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.function.Consumer;

public final class SipService extends Service {
    enum Registration { Offline, Connecting, Registered, Failed }
    enum Call { Idle, Outgoing, Incoming, Connected }

    static final class Status {
        final Registration registration;
        final Call call;
        final String peer;
        final long connectedAt;
        final String message;

        Status(Registration registration, Call call, String peer, long connectedAt, String message) {
            this.registration = registration;
            this.call = call;
            this.peer = peer;
            this.connectedAt = connectedAt;
            this.message = message;
        }
    }

    final class LocalBinder extends Binder {
        SipService service() { return SipService.this; }
    }

    private static final String CONNECTION_CHANNEL = "sip-connection";
    private static final String INCOMING_CHANNEL = "sip-incoming";
    private static final int CONNECTION_NOTICE = 1;
    private static final int INCOMING_NOTICE = 2;
    private final LocalBinder binder = new LocalBinder();
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService operations = Executors.newSingleThreadExecutor();
    private Registration registration = Registration.Offline;
    private Call call = Call.Idle;
    private BaresipRuntime runtime;
    private Consumer<Status> listener;
    private SipAccount account;
    private PhoneStore store;
    private int generation;
    private boolean foreground;
    private boolean audioMode;
    private String message;
    private String peer;
    private String callId;
    private String callTarget;
    private long callStarted;
    private long connectedAt;
    private boolean outgoing;
    private boolean answered;

    @Override
    public void onCreate() {
        super.onCreate();
        store = new PhoneStore(this);
        NotificationChannel connection = new NotificationChannel(CONNECTION_CHANNEL, "SIP connection",
            NotificationManager.IMPORTANCE_LOW);
        NotificationChannel incoming = new NotificationChannel(INCOMING_CHANNEL, "Incoming SIP calls",
            NotificationManager.IMPORTANCE_HIGH);
        incoming.setSound(null, null);
        incoming.setLockscreenVisibility(Notification.VISIBILITY_PRIVATE);
        notifications().createNotificationChannel(connection);
        notifications().createNotificationChannel(incoming);
    }

    @Override
    public IBinder onBind(Intent intent) {
        return binder;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        try {
            Notification notification = connectionNotice();
            if (Build.VERSION.SDK_INT >= 29)
                startForeground(CONNECTION_NOTICE, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE);
            else
                startForeground(CONNECTION_NOTICE, notification);
            foreground = true;
        } catch (SecurityException ex) {
            failConnection("Allow microphone access and open the app to connect.");
        }
        return START_NOT_STICKY;
    }

    void observe(Consumer<Status> value) {
        listener = value;
        if (listener != null) listener.accept(snapshot());
    }

    Status snapshot() {
        return new Status(registration, call, peer, connectedAt, message);
    }

    void connect(SipAccount profile) {
        if (registration == Registration.Registered || registration == Registration.Connecting) return;
        account = profile;
        registration = Registration.Connecting;
        message = null;
        int attempt = ++generation;
        notifyStatus();
        operations.execute(() -> {
            try {
                closeRuntime();
                runtime = BaresipRuntime.start(this, profile,
                    event -> main.post(() -> { if (attempt == generation) handleEvent(event); }),
                    () -> main.post(() -> { if (attempt == generation) failConnection("The SIP engine disconnected. Try again."); }));
                if (!runtime.register(profile))
                    main.post(() -> { if (attempt == generation) failConnection("The SIP engine could not submit registration."); });
            } catch (IOException | InterruptedException | RuntimeException ex) {
                closeRuntime();
                main.post(() -> {
                    if (attempt == generation) failConnection("Could not start SIP. Check the server, port and connection.");
                });
            }
        });
        main.postDelayed(() -> {
            if (attempt == generation && registration == Registration.Connecting)
                failConnection("The SIP server did not respond. Check its address, port and transport.");
        }, 35000);
    }

    void disconnect() {
        generation++;
        finishCall();
        registration = Registration.Offline;
        message = null;
        operations.execute(this::closeRuntime);
        leaveForeground();
        notifyStatus();
    }

    void dial(String value) {
        if (registration != Registration.Registered || call != Call.Idle || account == null) return;
        try {
            String address = account.destination(value);
            beginCall(Call.Outgoing, value);
            command("dial", address, true);
        } catch (IllegalArgumentException ex) {
            message = ex.getMessage();
            notifyStatus();
        }
    }

    void answer() {
        if (call == Call.Incoming) command("accept", callId, false);
    }

    void hangup() {
        if (call != Call.Idle) command("hangup", callId, false);
    }

    private void command(String name, String parameter, boolean dialing) {
        int attempt = generation;
        operations.execute(() -> {
            try {
                if (runtime == null || !runtime.send(name, parameter))
                    throw new IOException("Native SIP command failed.");
            } catch (IOException | InterruptedException | RuntimeException ex) {
                main.post(() -> {
                    if (attempt != generation) return;
                    if (dialing && call == Call.Outgoing) finishCall();
                    message = dialing ? "The call could not be started." : "The call command could not finish.";
                    notifyStatus();
                });
            }
        });
    }

    private void handleEvent(JSONObject event) {
        String type = event.optString("type");
        String id = event.optString("id", null);
        String address = event.optString("peeruri", null);
        boolean current = callId == null || callId.equals(id);
        switch (type) {
            case "REGISTER_OK":
                registration = Registration.Registered;
                message = null;
                break;
            case "REGISTER_FAIL":
                String detail = event.optString("param");
                if (detail.startsWith("401") || detail.startsWith("403") || detail.startsWith("407")) {
                    failConnection("The SIP server rejected authentication. Check the username and password.");
                } else {
                    failConnection("SIP registration failed. Check the server, port and transport.");
                }
                return;
            case "CALL_INCOMING":
                if (call == Call.Idle) {
                    beginCall(Call.Incoming, address);
                    callId = id;
                }
                break;
            case "CALL_OUTGOING":
            case "CALL_RINGING":
            case "CALL_PROGRESS":
                if (current && call == Call.Outgoing && id != null) callId = id;
                break;
            case "CALL_ESTABLISHED":
                if (current && call != Call.Idle && call != Call.Connected) {
                    call = Call.Connected;
                    callId = id;
                    answered = true;
                    connectedAt = SystemClock.elapsedRealtime();
                    message = null;
                }
                break;
            case "CALL_CLOSED":
                if (current && call != Call.Idle) {
                    String reason = event.optString("param");
                    finishCall();
                    message = reason.startsWith("486") ? "The other party is busy." : "Call ended.";
                }
                break;
            case "AUDIO_ERROR":
                if (current && call != Call.Idle)
                    message = "Audio could not start. Check microphone permission and audio output.";
                break;
            default:
                return;
        }
        notifyStatus();
    }

    private void beginCall(Call direction, String address) {
        call = direction;
        outgoing = direction == Call.Outgoing;
        answered = false;
        connectedAt = 0;
        callStarted = System.currentTimeMillis();
        callId = null;
        peer = SipAccount.peerLabel(address);
        callTarget = outgoing ? address : SipAccount.callback(address);
        message = null;
        routeAudio(true);
        notifyStatus();
    }

    private void finishCall() {
        if (call != Call.Idle) {
            String kind = outgoing ? "Outgoing" : answered ? "Incoming" : "Missed";
            try {
                store.addCall(new PhoneStore.History(peer, callTarget, kind, callStarted));
            } catch (IllegalStateException ignored) {
                // Existing history is kept if it cannot be read.
            }
        }
        call = Call.Idle;
        callId = null;
        peer = null;
        connectedAt = 0;
        routeAudio(false);
    }

    private void failConnection(String reason) {
        generation++;
        finishCall();
        registration = Registration.Failed;
        message = reason;
        operations.execute(this::closeRuntime);
        leaveForeground();
        notifyStatus();
    }

    private void closeRuntime() {
        if (runtime != null) {
            runtime.close();
            runtime = null;
        }
    }

    private void routeAudio(boolean active) {
        if (audioMode == active) return;
        AudioManager audio = getSystemService(AudioManager.class);
        if (audio != null) {
            try {
                audio.setMode(active ? AudioManager.MODE_IN_COMMUNICATION : AudioManager.MODE_NORMAL);
            } catch (SecurityException ignored) {
            }
        }
        audioMode = active;
    }

    private void notifyStatus() {
        if (listener != null) listener.accept(snapshot());
        if (foreground) notifications().notify(CONNECTION_NOTICE, connectionNotice());
        if (foreground && call == Call.Incoming) {
            Notification incoming = new Notification.Builder(this, INCOMING_CHANNEL)
                .setSmallIcon(android.R.drawable.sym_action_call)
                .setContentTitle("Incoming SIP call")
                .setContentText(peer)
                .setCategory(Notification.CATEGORY_CALL)
                .setContentIntent(openApp())
                .setOngoing(true)
                .build();
            notifications().notify(INCOMING_NOTICE, incoming);
        } else {
            notifications().cancel(INCOMING_NOTICE);
        }
    }

    private Notification connectionNotice() {
        String text = call != Call.Idle ? "Call with " + peer
            : registration == Registration.Registered ? "SIP account connected" : "Connecting your SIP account";
        return new Notification.Builder(this, CONNECTION_CHANNEL)
            .setSmallIcon(android.R.drawable.sym_action_call)
            .setContentTitle("CloudCore SIP Client")
            .setContentText(text)
            .setContentIntent(openApp())
            .setOngoing(true).build();
    }

    private PendingIntent openApp() {
        Intent intent = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP);
        return PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
    }

    private NotificationManager notifications() {
        return getSystemService(NotificationManager.class);
    }

    private void leaveForeground() {
        foreground = false;
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
    }

    @Override
    public void onDestroy() {
        generation++;
        listener = null;
        finishCall();
        notifications().cancel(INCOMING_NOTICE);
        operations.execute(this::closeRuntime);
        operations.shutdown();
        super.onDestroy();
    }
}
