package com.cloudcoresoft.sipclient;

import android.annotation.SuppressLint;
import android.app.ActivityOptions;
import android.app.KeyguardManager;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Person;
import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.content.pm.ServiceInfo;
import android.media.AudioDeviceInfo;
import android.media.AudioManager;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.net.Uri;
import android.os.Binder;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;

import org.json.JSONObject;

import java.io.IOException;
import java.net.InetAddress;
import java.util.Collections;
import java.util.HashSet;
import java.util.Objects;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.function.Consumer;

public final class SipService extends Service {
    enum Registration { Offline, Connecting, Registered, Failed }
    enum Call { Idle, Outgoing, Incoming, Connected }

    static final class Status {
        final Registration registration;
        final String registeredExtension;
        final Call call;
        final String peer;
        final long connectedAt;
        final String message;
        final boolean speakerOn;
        final String callId;
        final boolean transferring;

        Status(Registration registration, String registeredExtension, Call call, String peer,
               long connectedAt, String message, boolean speakerOn, String callId, boolean transferring) {
            this.registration = registration;
            this.registeredExtension = registeredExtension;
            this.call = call;
            this.peer = peer;
            this.connectedAt = connectedAt;
            this.message = message;
            this.speakerOn = speakerOn;
            this.callId = callId;
            this.transferring = transferring;
        }
    }

    final class LocalBinder extends Binder {
        SipService service() { return SipService.this; }
    }

    private static final String CONNECTION_CHANNEL = "sip-connection";
    static final String INCOMING_CHANNEL = "sip-incoming";
    static final String ACTION_RESTORE = "com.cloudcoresoft.sipclient.RESTORE";
    private static final String ACTION_DECLINE = "com.cloudcoresoft.sipclient.DECLINE";
    private static final String CALL_ACTION_SCHEME = "cloudcore-sip-call";
    private static final String ACTIVE_REMEMBERED_SESSION = "active_remembered_session";
    private static final String WAITING_FOR_NETWORK = "Waiting for a network to reconnect.";
    private static final String RECONNECTING = "Reconnecting to the SIP server…";
    private static final long FIRST_RETRY_MS = 2000;
    private static final long MAX_RETRY_MS = 60000;
    private static final long NETWORK_SETTLE_MS = 750;
    private static final String SPEAKER_ERROR = "The speaker output could not be changed.";
    private static final String TRANSFER_ERROR = "Call transfer failed. The call is still active.";
    private static final String TRANSFER_UNCONFIRMED =
        "The SIP server has not confirmed the transfer. The call is still active.";
    private static final int CONNECTION_NOTICE = 1;
    private static final int INCOMING_NOTICE = 2;
    private static final int LOCKED_INCOMING_NOTICE = 3;
    private record NetworkPath(Network network, String name, Set<LinkAddress> addresses, Set<InetAddress> dns) { }

    private final LocalBinder binder = new LocalBinder();
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService operations = Executors.newSingleThreadExecutor();
    private final Runnable connectionRetry = this::startConnectionAttempt;
    private final Runnable networkChanged = this::checkNetworkPath;
    private final Runnable registrationTimeout = () -> retryAfterFailure("The SIP server did not respond.");
    private final ConnectivityManager.NetworkCallback networkCallback = new ConnectivityManager.NetworkCallback() {
        @Override public void onAvailable(Network network) { checkNetworkSoon(); }
        @Override public void onLost(Network network) { checkNetworkSoon(); }
        @Override public void onLinkPropertiesChanged(Network network, LinkProperties properties) { checkNetworkSoon(); }
    };
    private final BroadcastReceiver screenReceiver = new BroadcastReceiver() {
        @Override public void onReceive(Context context, Intent intent) {
            if (Intent.ACTION_SCREEN_OFF.equals(intent.getAction())) refreshIncomingAlertAfterLock();
            updateConnectionWakeLock();
        }
    };
    private Registration registration = Registration.Offline;
    private Call call = Call.Idle;
    private BaresipRuntime runtime;
    private Consumer<Status> listener;
    private Consumer<Status> callScreenListener;
    private boolean mainCallUiVisible;
    private SipAccount account;
    private PhoneStore store;
    private SharedPreferences lifecycle;
    private IncomingRingtone ringtone;
    private volatile int generation;
    private boolean foreground;
    private boolean restoreAfterRestart;
    private boolean reconnectPending;
    private boolean restartForNetworkChange;
    private String deferredFailure;
    private long retryDelay = FIRST_RETRY_MS;
    private ConnectivityManager connectivity;
    private NetworkPath networkPath;
    private boolean watchingNetwork;
    private PowerManager.WakeLock wakeLock;
    private int incomingNoticeId;
    private boolean incomingNoticeForeground;
    private String lastCallAlertSummary;
    private boolean audioMode;
    private boolean speakerOn;
    private boolean speakerRequested;
    private AudioManager.OnCommunicationDeviceChangedListener audioDeviceListener;
    private String message;
    private String peer;
    private String callId;
    private Object pendingTransfer;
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
        lifecycle = getSharedPreferences("sip_connection", MODE_PRIVATE);
        connectivity = getSystemService(ConnectivityManager.class);
        ringtone = new IncomingRingtone(this, main);
        NotificationChannel connection = new NotificationChannel(CONNECTION_CHANNEL, "SIP connection",
            NotificationManager.IMPORTANCE_LOW);
        NotificationChannel incoming = new NotificationChannel(INCOMING_CHANNEL, "Incoming SIP calls",
            NotificationManager.IMPORTANCE_HIGH);
        incoming.setSound(null, null);
        incoming.setLockscreenVisibility(Notification.VISIBILITY_PRIVATE);
        notifications().createNotificationChannel(connection);
        notifications().createNotificationChannel(incoming);
        IntentFilter screenChanges = new IntentFilter(Intent.ACTION_SCREEN_OFF);
        screenChanges.addAction(Intent.ACTION_SCREEN_ON);
        if (Build.VERSION.SDK_INT >= 33)
            registerReceiver(screenReceiver, screenChanges, Context.RECEIVER_NOT_EXPORTED);
        else registerReceiver(screenReceiver, screenChanges);
    }

    @Override
    public IBinder onBind(Intent intent) {
        return binder;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent == null ? null : intent.getAction();
        if (ACTION_DECLINE.equals(action)) {
            Uri data = intent.getData();
            if (incomingToken != null && data != null && CALL_ACTION_SCHEME.equals(data.getScheme())
                && incomingToken.equals(data.getSchemeSpecificPart())) {
                resolveIncoming(false);
            }
            if (!foreground) stopSelf(startId);
            return foreground ? START_STICKY : START_NOT_STICKY;
        }
        if (foreground) return START_STICKY;
        boolean restoring = account == null && (intent == null || ACTION_RESTORE.equals(action));
        boolean restoreAllowed = restoring && canRestoreRememberedConnection();
        try {
            showForegroundNotice(CONNECTION_NOTICE, connectionNotice());
            foreground = true;
        } catch (SecurityException | IllegalStateException ex) {
            if (restoring) stopSelf(startId);
            else failConnection("Allow microphone access and open the app to connect.");
            return START_NOT_STICKY;
        }
        if (restoring) {
            SipAccount restored = restoreAllowed ? savedAccount() : null;
            if (restored == null) {
                setRememberedSession(false);
                leaveForeground();
                return START_NOT_STICKY;
            }
            beginConnection(restored, true);
        } else if (account != null) startConnectionAttempt();
        else updateNotifications();
        return START_STICKY;
    }

    void observe(Consumer<Status> value, boolean visible) {
        listener = value;
        mainCallUiVisible = visible;
        if (listener != null) listener.accept(snapshot());
        updateNotifications();
    }

    void setMainCallUiVisible(boolean visible) {
        mainCallUiVisible = visible;
        updateConnectionWakeLock();
        updateNotifications();
    }

    boolean isCurrentIncomingCall(String token) {
        return token != null && token.equals(incomingToken) && (call == Call.Incoming || call == Call.Connected);
    }

    void observeCallScreen(Consumer<Status> observer) {
        callScreenListener = observer;
        observer.accept(snapshot());
    }

    void removeCallScreenObserver(Consumer<Status> observer) {
        if (callScreenListener == observer) callScreenListener = null;
    }

    String lastCallAlertSummary() {
        return lastCallAlertSummary;
    }

    void markCallScreenVisible(String token) {
        if (isCurrentIncomingCall(token)) lastCallAlertSummary = "The incoming call screen opened.";
    }

    Status snapshot() {
        String extension = registration == Registration.Registered && account != null ? account.user : null;
        return new Status(registration, extension, call, peer, connectedAt, message, speakerOn,
            callId, pendingTransfer != null);
    }

    boolean canRestoreRememberedConnection() {
        return !foreground && account == null && registration == Registration.Offline
            && lifecycle.getBoolean(ACTIVE_REMEMBERED_SESSION, false);
    }

    private SipAccount savedAccount() {
        PhoneStore.Settings saved = store.loadSettings();
        if (!saved.remember) return null;
        try {
            return new SipAccount(saved.server, saved.user, saved.password, saved.authUser, saved.transport);
        } catch (IllegalArgumentException ignored) {
            return null;
        }
    }

    void connect(SipAccount profile, boolean restoreAfterRestart) {
        if (registration == Registration.Registered || registration == Registration.Connecting) return;
        setRememberedSession(false);
        beginConnection(profile, restoreAfterRestart);
    }

    private void beginConnection(SipAccount profile, boolean restoreAfterRestart) {
        account = profile;
        this.restoreAfterRestart = restoreAfterRestart;
        registration = Registration.Connecting;
        message = null;
        watchNetwork();
        networkPath = defaultNetwork();
        if (foreground) startConnectionAttempt();
        else notifyStatus();
    }

    private void startConnectionAttempt() {
        if (account == null || !foreground || call != Call.Idle || deferredFailure != null) return;
        if (networkPath == null) {
            prepareReconnect(WAITING_FOR_NETWORK, 0);
            return;
        }
        reconnectPending = false;
        restartForNetworkChange = false;
        registration = Registration.Connecting;
        SipAccount profile = account;
        int attempt = ++generation;
        main.removeCallbacks(registrationTimeout);
        main.postDelayed(registrationTimeout, 45000);
        updateConnectionWakeLock();
        notifyStatus();
        operations.execute(() -> {
            if (attempt != generation) return;
            try {
                closeRuntime();
                runtime = BaresipRuntime.start(this, profile,
                    event -> main.post(() -> { if (attempt == generation) handleEvent(event); }),
                    () -> main.post(() -> { if (attempt == generation) runtimeDisconnected(); }));
                if (attempt != generation) closeRuntime();
                else if (!runtime.register(profile))
                    main.post(() -> { if (attempt == generation) retryAfterFailure(RECONNECTING); });
            } catch (IOException | InterruptedException | RuntimeException | LinkageError ex) {
                closeRuntime();
                boolean unavailable = ex instanceof LinkageError || ex.getCause() instanceof LinkageError;
                main.post(() -> {
                    if (attempt != generation) return;
                    if (unavailable) failConnection("The SIP engine is unavailable. Reinstall CloudCore SIP Client.");
                    else retryAfterFailure(RECONNECTING);
                });
            }
        });
    }

    void disconnect() {
        stopRegistration();
        finishCall();
        registration = Registration.Offline;
        message = null;
        leaveForeground();
        notifyStatus();
    }

    private void watchNetwork() {
        if (connectivity == null || watchingNetwork) return;
        connectivity.registerDefaultNetworkCallback(networkCallback, main);
        watchingNetwork = true;
    }

    private NetworkPath defaultNetwork() {
        if (connectivity == null) return null;
        Network network = connectivity.getActiveNetwork();
        if (network == null) return null;
        LinkProperties properties = connectivity.getLinkProperties(network);
        if (properties == null) return new NetworkPath(network, null, Collections.emptySet(), Collections.emptySet());
        return new NetworkPath(network, properties.getInterfaceName(),
            new HashSet<>(properties.getLinkAddresses()), new HashSet<>(properties.getDnsServers()));
    }

    private void checkNetworkSoon() {
        if (!watchingNetwork) return;
        main.removeCallbacks(networkChanged);
        main.postDelayed(networkChanged, NETWORK_SETTLE_MS);
    }

    private void checkNetworkPath() {
        NetworkPath next = defaultNetwork();
        if (Objects.equals(next, networkPath)) return;
        networkPath = next;
        updateConnectionWakeLock();
        if (account == null || deferredFailure != null) return;
        restartForNetworkChange = true;
        retryDelay = FIRST_RETRY_MS;
        prepareReconnect(RECONNECTING, 0);
    }

    private void retryAfterFailure(String reason) {
        if (account == null || deferredFailure != null || reconnectPending) return;
        long delay = retryDelay;
        retryDelay = Math.min(delay * 2, MAX_RETRY_MS);
        prepareReconnect(reason, delay);
    }

    private void prepareReconnect(String reason, long delay) {
        main.removeCallbacks(registrationTimeout);
        main.removeCallbacks(connectionRetry);
        reconnectPending = true;
        registration = Registration.Connecting;
        if (call == Call.Idle) {
            message = networkPath == null ? WAITING_FOR_NETWORK : reason;
            if (foreground && networkPath != null) main.postDelayed(connectionRetry, delay);
        }
        notifyStatus();
    }

    private void runtimeDisconnected() {
        generation++;
        if (call != Call.Idle) finishCall();
        if (!reconnectAfterCall()) retryAfterFailure(RECONNECTING);
    }

    private boolean reconnectAfterCall() {
        if (deferredFailure != null) {
            failConnection(deferredFailure);
            return true;
        }
        if (!reconnectPending) return false;
        prepareReconnect(RECONNECTING, 0);
        return true;
    }

    private void setRememberedSession(boolean active) {
        if (lifecycle.getBoolean(ACTIVE_REMEMBERED_SESSION, false) != active)
            lifecycle.edit().putBoolean(ACTIVE_REMEMBERED_SESSION, active).apply();
    }

    @SuppressLint("WakelockTimeout")
    private void updateConnectionWakeLock() {
        PowerManager power = getSystemService(PowerManager.class);
        boolean hold = power != null && foreground && account != null && networkPath != null
            && !power.isInteractive();
        if (!hold) {
            if (wakeLock != null && wakeLock.isHeld()) wakeLock.release();
            return;
        }
        if (wakeLock == null) {
            // Keep native SIP timers running after screen-off. Android still controls deep idle.
            wakeLock = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, getPackageName() + ":sip");
            wakeLock.setReferenceCounted(false);
        }
        if (!wakeLock.isHeld()) wakeLock.acquire();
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

    void sendDtmf(char digit) {
        if (call != Call.Connected || callId == null || "0123456789*#".indexOf(digit) < 0) return;
        String target = callId;
        int attempt = generation;
        operations.execute(() -> {
            try {
                if (runtime == null || !runtime.send("cloudcore-dtmf", digit + " " + target))
                    throw new IOException("The SIP engine could not send a keypad tone.");
            } catch (IOException | InterruptedException | RuntimeException ex) {
                main.post(() -> {
                    if (attempt == generation && call == Call.Connected && target.equals(callId)) {
                        message = "The keypad tone could not be sent.";
                        notifyStatus();
                    }
                });
            }
        });
    }

    void transfer(String expectedCall, String extension) {
        if (call != Call.Connected || account == null || callId == null || !callId.equals(expectedCall))
            throw new IllegalStateException("This call is no longer active.");
        if (pendingTransfer != null) throw new IllegalStateException("A transfer is already pending.");
        String destination = account.transferDestination(extension);
        Object request = new Object();
        pendingTransfer = request;
        message = "Transferring call…";
        notifyStatus();
        main.postDelayed(() -> reportUnconfirmedTransfer(request), 45000);
        operations.execute(() -> {
            try {
                if (runtime == null || !runtime.send("cloudcore-transfer", expectedCall + " " + destination))
                    main.post(() -> finishTransfer(request, TRANSFER_ERROR));
            } catch (IOException | InterruptedException | RuntimeException ex) {
                // A missing control reply does not prove the engine did not send the REFER.
                main.post(() -> reportUnconfirmedTransfer(request));
            }
        });
    }

    private void reportUnconfirmedTransfer(Object request) {
        if (pendingTransfer != request) return;
        message = TRANSFER_UNCONFIRMED;
        notifyStatus();
    }

    private void finishTransfer(Object request, String result) {
        if (pendingTransfer != request) return;
        pendingTransfer = null;
        message = result;
        notifyStatus();
    }

    void toggleSpeaker() {
        if (call != Call.Connected) return;
        AudioManager audio = getSystemService(AudioManager.class);
        boolean enabled = !speakerOn;
        if (audio != null && setSpeaker(audio, enabled)) {
            speakerRequested = enabled;
            speakerOn = speakerActive(audio);
            if (SPEAKER_ERROR.equals(message)) message = null;
        } else {
            message = SPEAKER_ERROR;
        }
        notifyStatus();
    }

    private void resolveIncoming(boolean accept) {
        if (call != Call.Incoming || incomingActionPending) return;
        incomingActionPending = true;
        ringtone.stop();
        if (accept) {
            routeAudio(true);
            command("accept", callId, false);
        } else {
            String arguments = (callId == null ? "" : callId + " ") + "scode=603 reason=Decline";
            command("hangup", arguments, false);
        }
    }

    private void command(String name, String parameter, boolean dialing) {
        int attempt = generation;
        String actionToken = call == Call.Incoming ? incomingToken : null;
        operations.execute(() -> {
            try {
                if (runtime == null || !runtime.send(name, parameter))
                    throw new IOException("Native SIP command failed.");
            } catch (IOException | InterruptedException | RuntimeException ex) {
                main.post(() -> {
                    if (attempt != generation || (actionToken != null && !actionToken.equals(incomingToken))) return;
                    if (actionToken != null && call == Call.Incoming) {
                        incomingActionPending = false;
                        routeAudio(false);
                        ringtone.play();
                    }
                    if (dialing && call == Call.Outgoing) {
                        finishCall();
                        if (reconnectAfterCall()) return;
                    }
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
                if (deferredFailure != null || restartForNetworkChange) return;
                reconnectPending = false;
                retryDelay = FIRST_RETRY_MS;
                main.removeCallbacks(connectionRetry);
                main.removeCallbacks(registrationTimeout);
                registration = Registration.Registered;
                if (restoreAfterRestart) setRememberedSession(true);
                if (call == Call.Idle) message = null;
                break;
            case "REGISTER_FAIL":
                String detail = event.optString("param");
                if (detail.startsWith("401") || detail.startsWith("403") || detail.startsWith("407")) {
                    String denied = "The SIP server rejected authentication. Check the username and password.";
                    if (call == Call.Idle) failConnection(denied);
                    else {
                        deferredFailure = denied;
                        setRememberedSession(false);
                        prepareReconnect(denied, 0);
                    }
                } else {
                    retryAfterFailure(RECONNECTING);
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
                    ringtone.stop();
                    routeAudio(true);
                    call = Call.Connected;
                    callId = id;
                    incomingActionPending = false;
                    answered = true;
                    connectedAt = SystemClock.elapsedRealtime();
                    message = null;
                }
                break;
            case "TRANSFER_FAILED":
                if (current && pendingTransfer != null) {
                    String result = event.optString("param");
                    boolean uncertain = result.startsWith("Transport error:");
                    finishTransfer(pendingTransfer, uncertain ? TRANSFER_UNCONFIRMED : TRANSFER_ERROR);
                }
                return;
            case "CALL_CLOSED":
                if (current && call != Call.Idle) {
                    String reason = event.optString("param");
                    finishCall();
                    if (reconnectAfterCall()) return;
                    if ("Call transfered".equals(reason)) message = "Call transferred.";
                    else message = reason.startsWith("486") ? "The other party is busy." : "Call ended.";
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
        if (direction == Call.Incoming) {
            lastCallAlertSummary = "The SIP call reached the app.";
            ringtone.play();
        } else routeAudio(true);
    }

    private void finishCall() {
        ringtone.stop();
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
        pendingTransfer = null;
        incomingToken = null;
        incomingActionPending = false;
        peer = null;
        connectedAt = 0;
        routeAudio(false);
    }

    private void failConnection(String reason) {
        stopRegistration();
        finishCall();
        registration = Registration.Failed;
        message = reason;
        leaveForeground();
        notifyStatus();
    }

    private void stopRegistration() {
        generation++;
        account = null;
        restoreAfterRestart = false;
        reconnectPending = false;
        restartForNetworkChange = false;
        retryDelay = FIRST_RETRY_MS;
        deferredFailure = null;
        setRememberedSession(false);
        stopWatchingNetwork();
        main.removeCallbacks(connectionRetry);
        main.removeCallbacks(registrationTimeout);
        operations.execute(this::closeRuntime);
    }

    private void stopWatchingNetwork() {
        if (watchingNetwork) {
            watchingNetwork = false;
            connectivity.unregisterNetworkCallback(networkCallback);
        }
        main.removeCallbacks(networkChanged);
        networkPath = null;
        updateConnectionWakeLock();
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
        if (audio == null) return;
        if (!active) {
            if (Build.VERSION.SDK_INT >= 31 && audioDeviceListener != null) {
                audio.removeOnCommunicationDeviceChangedListener(audioDeviceListener);
                audioDeviceListener = null;
            }
            if (speakerRequested) setSpeaker(audio, false);
            speakerRequested = false;
        }
        try {
            audio.setMode(active ? AudioManager.MODE_IN_COMMUNICATION : AudioManager.MODE_NORMAL);
            audioMode = active;
        } catch (SecurityException ignored) {
            audioMode = false;
        }
        speakerOn = audioMode && speakerActive(audio);
        if (audioMode && Build.VERSION.SDK_INT >= 31) {
            audioDeviceListener = device -> {
                boolean usingSpeaker = isBuiltInSpeaker(device);
                if (!audioMode || speakerOn == usingSpeaker) return;
                speakerOn = usingSpeaker;
                notifyStatus();
            };
            audio.addOnCommunicationDeviceChangedListener(getMainExecutor(), audioDeviceListener);
        }
    }

    private static boolean isBuiltInSpeaker(AudioDeviceInfo device) {
        return device != null && device.getType() == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER;
    }

    @SuppressWarnings("deprecation")
    private static boolean speakerActive(AudioManager audio) {
        return Build.VERSION.SDK_INT >= 31
            ? isBuiltInSpeaker(audio.getCommunicationDevice())
            : audio.isSpeakerphoneOn();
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
            AudioDeviceInfo speaker = IncomingRingtone.builtInSpeaker(audio.getAvailableCommunicationDevices());
            return speaker != null && audio.setCommunicationDevice(speaker);
        } catch (IllegalArgumentException | SecurityException ignored) {
            return false;
        }
    }

    private void notifyStatus() {
        if (listener != null) listener.accept(snapshot());
        if (callScreenListener != null) callScreenListener.accept(snapshot());
        updateNotifications();
    }

    private void updateNotifications() {
        if (!foreground) return;
        if (call == Call.Incoming) {
            boolean locked = screenLockedOrOff();
            if (!mainCallUiVisible || locked) {
                if (incomingNoticeId == 0) postIncomingNotice(locked ? LOCKED_INCOMING_NOTICE : INCOMING_NOTICE);
                return;
            }
        }
        clearIncomingNotice();
        notifications().notify(CONNECTION_NOTICE, connectionNotice());
    }

    private void refreshIncomingAlertAfterLock() {
        if (!foreground || call != Call.Incoming || callScreenListener != null || !screenLockedOrOff()) return;
        if (incomingNoticeId == INCOMING_NOTICE && fullScreenAllowed()) clearIncomingNotice();
        if (incomingNoticeId == 0) postIncomingNotice(LOCKED_INCOMING_NOTICE);
    }

    private boolean screenLockedOrOff() {
        KeyguardManager keyguard = getSystemService(KeyguardManager.class);
        PowerManager power = getSystemService(PowerManager.class);
        return (keyguard != null && keyguard.isKeyguardLocked()) || (power != null && !power.isInteractive());
    }

    private boolean fullScreenAllowed() {
        return Build.VERSION.SDK_INT < 34 || notifications().canUseFullScreenIntent();
    }

    private void postIncomingNotice(int id) {
        NotificationManager manager = notifications();
        NotificationChannel channel = manager.getNotificationChannel(INCOMING_CHANNEL);
        if (!manager.areNotificationsEnabled() || channel == null || channel.getImportance() == NotificationManager.IMPORTANCE_NONE) {
            lastCallAlertSummary = "The SIP call reached the app. Android notifications for incoming calls were off.";
            return;
        }

        boolean fullScreen = fullScreenAllowed();
        try {
            // Older Android versions give calls higher notification rank when associated with a foreground service.
            showForegroundNotice(id, incomingNotice(true));
            incomingNoticeForeground = true;
        } catch (IllegalArgumentException | IllegalStateException | SecurityException ex) {
            try {
                manager.notify(id, incomingNotice(false));
            } catch (IllegalArgumentException | IllegalStateException | SecurityException rejected) {
                lastCallAlertSummary = "The SIP call reached the app. Android rejected its notification.";
                return;
            }
        }

        incomingNoticeId = id;
        if (!fullScreen) {
            lastCallAlertSummary = "The SIP call reached the app. Android full-screen access was off.";
        } else if (channel.getImportance() < NotificationManager.IMPORTANCE_HIGH) {
            lastCallAlertSummary = "The SIP call reached the app. Incoming SIP calls was not set to show pop-up alerts.";
        } else {
            lastCallAlertSummary = id == LOCKED_INCOMING_NOTICE
                ? "The SIP call reached the app. The lock-screen alert was sent to Android."
                : "The SIP call reached the app. The incoming call alert was sent to Android while the screen was on.";
        }
    }

    private void clearIncomingNotice() {
        if (incomingNoticeId == 0) return;
        if (incomingNoticeForeground && foreground) showForegroundNotice(CONNECTION_NOTICE, connectionNotice());
        notifications().cancel(incomingNoticeId);
        incomingNoticeId = 0;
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
        PendingIntent openScreen = openCallScreen(false, false);
        PendingIntent fullScreen = openCallScreen(false, true);
        PendingIntent answer = openCallScreen(true, false);
        Notification publicNotice = incomingNoticeBuilder(openScreen)
            .setContentTitle("Incoming SIP call")
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .addAction(new Notification.Action.Builder(null, "Decline", decline).build())
            .addAction(new Notification.Action.Builder(null, "Answer", answer).build())
            .build();
        Notification.Builder builder = incomingNoticeBuilder(openScreen)
            .setContentTitle(peer)
            .setContentText("Incoming SIP call")
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setPublicVersion(publicNotice)
            .setFullScreenIntent(fullScreen, true);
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

    private Notification.Builder incomingNoticeBuilder(PendingIntent openScreen) {
        return new Notification.Builder(this, INCOMING_CHANNEL)
            .setSmallIcon(android.R.drawable.sym_action_call)
            .setContentIntent(openScreen)
            .setCategory(Notification.CATEGORY_CALL)
            .setOngoing(true);
    }

    private PendingIntent openCallScreen(boolean answer, boolean fullScreen) {
        Intent intent = IncomingCallActivity.forCall(this,
            Uri.fromParts(CALL_ACTION_SCHEME, incomingToken, null), answer);
        Bundle options = null;
        if (fullScreen && Build.VERSION.SDK_INT >= 35 && notifications().canUseFullScreenIntent()) {
            int mode = Build.VERSION.SDK_INT >= 36
                ? ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOW_ALWAYS
                : ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED;
            options = ActivityOptions.makeBasic().setPendingIntentCreatorBackgroundActivityStartMode(mode).toBundle();
        }
        return PendingIntent.getActivity(this, fullScreen ? 1 : 0, intent, PendingIntent.FLAG_IMMUTABLE, options);
    }

    private PendingIntent incomingAction(String action) {
        Intent intent = new Intent(this, SipService.class).setAction(action)
            .setData(Uri.fromParts(CALL_ACTION_SCHEME, incomingToken, null));
        return PendingIntent.getService(this, 0, intent, PendingIntent.FLAG_IMMUTABLE);
    }

    private Notification connectionNotice() {
        String text = call != Call.Idle ? "Call with " + peer
            : registration == Registration.Registered ? "SIP account connected"
            : WAITING_FOR_NETWORK.equals(message) ? "Waiting for a network"
            : reconnectPending || RECONNECTING.equals(message) ? "Reconnecting to SIP" : "Connecting your SIP account";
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
        updateConnectionWakeLock();
        stopForeground(STOP_FOREGROUND_REMOVE);
        clearIncomingNotice();
        stopSelf();
    }

    @Override
    public void onDestroy() {
        generation++;
        unregisterReceiver(screenReceiver);
        stopWatchingNetwork();
        main.removeCallbacksAndMessages(null);
        listener = null;
        callScreenListener = null;
        finishCall();
        foreground = false;
        clearIncomingNotice();
        operations.execute(this::closeRuntime);
        operations.shutdown();
        super.onDestroy();
    }
}
