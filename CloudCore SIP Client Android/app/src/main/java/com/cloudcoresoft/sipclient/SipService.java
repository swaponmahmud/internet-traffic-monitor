package com.cloudcoresoft.sipclient;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Person;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.media.AudioDeviceInfo;
import android.media.AudioManager;
import android.net.Uri;
import android.os.Binder;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.SystemClock;

import org.json.JSONObject;

import java.io.IOException;
import java.util.UUID;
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
        final boolean speakerOn;

        Status(Registration registration, Call call, String peer, long connectedAt, String message,
               boolean speakerOn) {
            this.registration = registration;
            this.call = call;
            this.peer = peer;
            this.connectedAt = connectedAt;
            this.message = message;
            this.speakerOn = speakerOn;
        }
    }

    final class LocalBinder extends Binder {
        SipService service() { return SipService.this; }
    }

    private static final String CONNECTION_CHANNEL = "sip-connection";
    private static final String INCOMING_CHANNEL = "sip-incoming";
    private static final String ACTION_ANSWER = "com.cloudcoresoft.sipclient.ANSWER";
    private static final String ACTION_DECLINE = "com.cloudcoresoft.sipclient.DECLINE";
    private static final String CALL_ACTION_SCHEME = "cloudcore-sip-call";
    private static final String SPEAKER_ERROR = "The speaker output could not be changed.";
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
    private boolean incomingNoticePosted;
    private boolean incomingNoticeForeground;
    private boolean audioMode;
    private boolean speakerOn;
    private String message;
    private String peer;
    private String callId;
    private String incomingToken;
    private boolean incomingActionPending;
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
        String action = intent == null ? null : intent.getAction();
        if (ACTION_ANSWER.equals(action) || ACTION_DECLINE.equals(action)) {
            Uri data = intent.getData();
            if (incomingToken != null && data != null && CALL_ACTION_SCHEME.equals(data.getScheme())
                && incomingToken.equals(data.getSchemeSpecificPart())) {
                resolveIncoming(ACTION_ANSWER.equals(action));
            }
            if (!foreground) stopSelf(startId);
            return START_NOT_STICKY;
        }
        if (foreground) return START_NOT_STICKY;
        try {
            showForegroundNotice(CONNECTION_NOTICE, connectionNotice());
            foreground = true;
            updateNotifications();
        } catch (SecurityException ex) {
            failConnection("Allow microphone access and open the app to connect.");
        }
        return START_NOT_STICKY;
    }

    void observe(Consumer<Status> value) {
        listener = value;
        if (listener != null) listener.accept(snapshot());
        updateNotifications();
    }

    Status snapshot() {
        return new Status(registration, call, peer, connectedAt, message, speakerOn);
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
            beginCall(Call.Outgoing, value, null);
            notifyStatus();
            command("dial", address, true);
        } catch (IllegalArgumentException ex) {
            message = ex.getMessage();
            notifyStatus();
        }
    }

    void answer() {
        resolveIncoming(true);
    }

    void hangup() {
        if (call == Call.Incoming) resolveIncoming(false);
        else if (call != Call.Idle) command("hangup", callId, false);
    }

    void toggleSpeaker() {
        if (call != Call.Connected) return;
        AudioManager audio = getSystemService(AudioManager.class);
        if (audio != null && setSpeaker(audio, !speakerOn)) {
            speakerOn = !speakerOn;
            if (SPEAKER_ERROR.equals(message)) message = null;
        } else {
            message = SPEAKER_ERROR;
        }
        notifyStatus();
    }

    private void resolveIncoming(boolean accept) {
        if (call != Call.Incoming || incomingActionPending) return;
        incomingActionPending = true;
        if (accept) {
            command("accept", callId, false);
        } else {
            String arguments = (callId == null ? "" : callId + " ") + "scode=603 reason=Decline";
            command("hangup", arguments, false);
        }
    }

    private void command(String name, String parameter, boolean dialing) {
        int attempt = generation;
        String actionToken = incomingToken;
        operations.execute(() -> {
            try {
                if (runtime == null || !runtime.send(name, parameter))
                    throw new IOException("Native SIP command failed.");
            } catch (IOException | InterruptedException | RuntimeException ex) {
                main.post(() -> {
                    if (attempt != generation || (actionToken != null && !actionToken.equals(incomingToken))) return;
                    if (actionToken != null) incomingActionPending = false;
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
                if (call == Call.Idle) beginCall(Call.Incoming, address, id);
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
                    incomingToken = null;
                    incomingActionPending = false;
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

    private void beginCall(Call direction, String address, String id) {
        call = direction;
        outgoing = direction == Call.Outgoing;
        answered = false;
        connectedAt = 0;
        callStarted = System.currentTimeMillis();
        callId = id;
        incomingToken = direction == Call.Incoming ? UUID.randomUUID().toString() : null;
        incomingActionPending = false;
        peer = SipAccount.peerLabel(address);
        callTarget = outgoing ? address : SipAccount.callback(address);
        message = null;
        routeAudio(true);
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
        incomingToken = null;
        incomingActionPending = false;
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
                if (!active && speakerOn) setSpeaker(audio, false);
                audio.setMode(active ? AudioManager.MODE_IN_COMMUNICATION : AudioManager.MODE_NORMAL);
            } catch (SecurityException ignored) {
            }
        }
        if (!active) speakerOn = false;
        audioMode = active;
    }

    @SuppressWarnings("deprecation")
    private static boolean setSpeaker(AudioManager audio, boolean enabled) {
        try {
            if (Build.VERSION.SDK_INT < 31) {
                audio.setSpeakerphoneOn(enabled);
                return true;
            }
            if (!enabled) {
                audio.clearCommunicationDevice();
                return true;
            }
            for (AudioDeviceInfo device : audio.getAvailableCommunicationDevices()) {
                if (device.getType() == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER)
                    return audio.setCommunicationDevice(device);
            }
        } catch (IllegalArgumentException | SecurityException ignored) {
        }
        return false;
    }

    private void notifyStatus() {
        if (listener != null) listener.accept(snapshot());
        updateNotifications();
    }

    private void updateNotifications() {
        if (!foreground) return;
        if (call == Call.Incoming && listener == null) {
            if (!incomingNoticePosted) {
                try {
                    showForegroundNotice(INCOMING_NOTICE, incomingNotice(true));
                    incomingNoticeForeground = true;
                } catch (IllegalArgumentException | IllegalStateException | SecurityException ex) {
                    notifications().notify(INCOMING_NOTICE, incomingNotice(false));
                }
                incomingNoticePosted = true;
            }
            return;
        }
        if (incomingNoticeForeground) showForegroundNotice(CONNECTION_NOTICE, connectionNotice());
        else notifications().notify(CONNECTION_NOTICE, connectionNotice());
        if (incomingNoticePosted) notifications().cancel(INCOMING_NOTICE);
        incomingNoticePosted = false;
        incomingNoticeForeground = false;
    }

    private void showForegroundNotice(int id, Notification notification) {
        if (Build.VERSION.SDK_INT >= 29)
            startForeground(id, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE);
        else
            startForeground(id, notification);
    }

    private Notification incomingNotice(boolean useCallStyle) {
        PendingIntent decline = incomingAction(ACTION_DECLINE);
        PendingIntent answer = incomingAction(ACTION_ANSWER);
        Notification.Builder builder = new Notification.Builder(this, INCOMING_CHANNEL)
            .setSmallIcon(android.R.drawable.sym_action_call)
            .setContentTitle(peer)
            .setContentText("Incoming SIP call")
            .setContentIntent(openApp())
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setCategory(Notification.CATEGORY_CALL)
            .setOngoing(true);
        if (Build.VERSION.SDK_INT >= 31)
            builder.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        if (useCallStyle && Build.VERSION.SDK_INT >= 31) {
            Person caller = new Person.Builder().setName(peer).build();
            builder.setStyle(Notification.CallStyle.forIncomingCall(caller, decline, answer));
        } else {
            builder.addAction(new Notification.Action.Builder(null, "Decline", decline).build());
            builder.addAction(new Notification.Action.Builder(null, "Answer", answer).build());
        }
        return builder.build();
    }

    private PendingIntent incomingAction(String action) {
        Intent intent = new Intent(this, SipService.class).setAction(action)
            .setData(Uri.fromParts(CALL_ACTION_SCHEME, incomingToken, null));
        return PendingIntent.getService(this, 0, intent, PendingIntent.FLAG_IMMUTABLE);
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
        if (incomingNoticePosted) notifications().cancel(INCOMING_NOTICE);
        incomingNoticePosted = false;
        incomingNoticeForeground = false;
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
