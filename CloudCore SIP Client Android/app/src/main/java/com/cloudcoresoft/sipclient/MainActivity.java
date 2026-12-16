package com.cloudcoresoft.sipclient;

import android.Manifest;
import android.app.Activity;
import android.app.ActivityManager;
import android.app.AlertDialog;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.content.ActivityNotFoundException;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.ComponentName;
import android.content.Intent;
import android.content.ServiceConnection;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.media.AudioManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;
import android.provider.Settings;
import android.text.Editable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextWatcher;
import android.text.method.LinkMovementMethod;
import android.text.util.Linkify;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.inputmethod.EditorInfo;
import android.widget.ArrayAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageButton;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.PopupMenu;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;
import android.widget.Toast;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.util.ArrayList;
import java.util.Locale;
import java.util.function.Consumer;

public final class MainActivity extends Activity {
    private static final int INK = 0xFF14233A;
    private static final int MUTED = 0xFF44546B;
    private static final int BACKGROUND = 0xFFF0F4F9;
    private static final int LINE = 0xFFCAD6E6;
    private static final int BLUE = 0xFF1748A1;
    private static final int GREEN = 0xFF14603F;
    private static final int RED = 0xFFA32131;
    private static final int AUDIO_REQUEST = 1;

    private enum Page { Dial, History, Contacts, Settings }

    private final Handler timer = new Handler(Looper.getMainLooper());
    private final Runnable tick = new Runnable() {
        @Override public void run() {
            updateDuration();
            if (active) timer.postDelayed(this, 250);
        }
    };
    private final ServiceConnection serviceConnection = new ServiceConnection() {
        @Override public void onServiceConnected(ComponentName name, IBinder binder) {
            service = ((SipService.LocalBinder) binder).service();
            service.observe(MainActivity.this::updateStatus, resumed);
            if (permissionGrantedForPendingConnection) connectAfterPermission();
            restoreRememberedConnection();
        }

        @Override public void onServiceDisconnected(ComponentName name) {
            service = null;
            updateStatus(offline());
        }
    };

    private PhoneStore store;
    private SipService service;
    private SipService.Status status = offline();
    private Page page = Page.Dial;
    private Page previousPage = Page.Dial;
    private LinearLayout root;
    private LinearLayout navigation;
    private ScrollView body;
    private TextView badge;
    private TextView registeredExtension;
    private TextView duration;
    private TextView notice;
    private Button dialButton;
    private Button registrationButton;
    private Button speakerButton;
    private Button transferButton;
    private Button callAlertsButton;
    private EditText dialField;
    private EditText serverField;
    private EditText userField;
    private EditText passwordField;
    private EditText authField;
    private Spinner transportField;
    private CheckBox rememberField;
    private SipAccount pendingAccount;
    private boolean pendingRemember;
    private boolean permissionGrantedForPendingConnection;
    private boolean bound;
    private boolean active;
    private boolean resumed;
    private String number = "";
    private String settingsMessage;
    private String draftServer = "";
    private String draftUser = "";
    private String draftPassword = "";
    private String draftAuth = "";
    private String draftTransport = "udp";
    private boolean draftRemember;

    @Override
    public void onCreate(Bundle state) {
        super.onCreate(state);
        store = new PhoneStore(this);
        PhoneStore.Settings saved = store.loadSettings();
        draftServer = saved.server;
        draftUser = saved.user;
        draftPassword = saved.password;
        draftAuth = saved.authUser;
        draftTransport = saved.transport;
        draftRemember = saved.remember;
        if (state != null) number = state.getString("number", "");
        createLayout();
        renderPage();
    }

    @Override
    public void onStart() {
        super.onStart();
        active = true;
        bound = bindService(new Intent(this, SipService.class), serviceConnection, BIND_AUTO_CREATE);
        timer.post(tick);
    }

    @Override
    protected void onResume() {
        super.onResume();
        resumed = true;
        if (service != null) service.setMainCallUiVisible(true);
        restoreRememberedConnection();
        updateCallAlertsControl();
    }

    @Override
    protected void onPause() {
        resumed = false;
        if (service != null) service.setMainCallUiVisible(false);
        super.onPause();
    }

    @Override
    public void onStop() {
        active = false;
        timer.removeCallbacks(tick);
        captureSettings();
        if (service != null) {
            service.observe(null, false);
            service = null;
        }
        if (bound) {
            unbindService(serviceConnection);
            bound = false;
        }
        super.onStop();
    }

    @Override
    protected void onSaveInstanceState(Bundle out) {
        out.putString("number", number);
        super.onSaveInstanceState(out);
    }

    private void createLayout() {
        root = column();
        root.setBackgroundColor(BACKGROUND);
        root.setPadding(dp(16), dp(12), dp(16), dp(12));
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().setDecorFitsSystemWindows(false);
            getWindow().setStatusBarColor(Color.TRANSPARENT);
            getWindow().setNavigationBarColor(Color.TRANSPARENT);
            root.setOnApplyWindowInsetsListener((view, insets) -> {
                android.graphics.Insets bars = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                int bottom = Math.max(bars.bottom, insets.getInsets(WindowInsets.Type.ime()).bottom);
                root.setPadding(dp(16) + bars.left, dp(12) + bars.top, dp(16) + bars.right, dp(12) + bottom);
                return insets;
            });
        } else {
            getWindow().setStatusBarColor(BACKGROUND);
            getWindow().setNavigationBarColor(BACKGROUND);
            root.setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR | View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        }

        LinearLayout title = row();
        title.setGravity(Gravity.CENTER_VERTICAL);
        title.addView(text("CloudCore SIP Client", 19, INK, true), new LinearLayout.LayoutParams(0, -2, 1));
        ImageButton menu = new ImageButton(this);
        menu.setImageResource(R.drawable.ic_settings);
        menu.setScaleType(ImageView.ScaleType.CENTER);
        menu.setPadding(0, 0, 0, 0);
        menu.setBackground(ripple(Color.WHITE, LINE, 8));
        menu.setContentDescription("App menu");
        menu.setTooltipText("App menu");
        menu.setOnClickListener(this::openMenu);
        title.addView(menu, new LinearLayout.LayoutParams(dp(48), dp(48)));
        root.addView(title);

        LinearLayout registration = row();
        registration.setGravity(Gravity.CENTER_VERTICAL);
        badge = text("Offline", 13, MUTED, true);
        badge.setPadding(dp(12), dp(6), dp(12), dp(6));
        badge.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        registration.addView(badge, new LinearLayout.LayoutParams(-2, -2));
        registeredExtension = text("", 13, BLUE, true);
        registeredExtension.setGravity(Gravity.CENTER);
        registeredExtension.setPadding(dp(10), dp(6), dp(10), dp(6));
        registeredExtension.setBackground(shape(0xFFEAF1FE, 16, 0xFFD4E0F6));
        registeredExtension.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        FrameLayout extensionSlot = new FrameLayout(this);
        extensionSlot.addView(registeredExtension, new FrameLayout.LayoutParams(-2, -2, Gravity.START | Gravity.CENTER_VERTICAL));
        LinearLayout.LayoutParams extensionParams = new LinearLayout.LayoutParams(0, -2, 1);
        extensionParams.setMarginStart(dp(8));
        registration.addView(extensionSlot, extensionParams);
        root.addView(registration, marginParams(-1, -2, 0, 9));

        navigation = row();
        root.addView(navigation, marginParams(-1, -2, 0, 10));
        body = new ScrollView(this);
        body.setFillViewport(false);
        root.addView(body, new LinearLayout.LayoutParams(-1, 0, 1));
        setContentView(root);
        if (Build.VERSION.SDK_INT >= 30) {
            root.post(() -> {
                WindowInsetsController controller = root.getWindowInsetsController();
                if (controller != null) controller.setSystemBarsAppearance(
                    WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS,
                    WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS);
            });
        }
        root.requestApplyInsets();
    }

    private void openMenu(View anchor) {
        PopupMenu menu = new PopupMenu(this, anchor, Gravity.END);
        menu.getMenu().add("SIP account").setOnMenuItemClickListener(item -> {
            if (page != Page.Settings) {
                previousPage = page;
                show(Page.Settings);
            }
            return true;
        });
        menu.getMenu().add("Call alerts").setOnMenuItemClickListener(item -> {
            showCallAlerts();
            return true;
        });
        menu.getMenu().add("About").setOnMenuItemClickListener(item -> {
            about();
            return true;
        });
        menu.show();
    }

    private void show(Page target) {
        captureSettings();
        page = target;
        renderPage();
        body.scrollTo(0, 0);
    }

    private void updateStatus(SipService.Status next) {
        SipService.Status previous = status;
        status = next;
        setVolumeControlStream(next.call == SipService.Call.Incoming ? AudioManager.STREAM_RING
            : next.call == SipService.Call.Idle ? AudioManager.USE_DEFAULT_STREAM_TYPE : AudioManager.STREAM_VOICE_CALL);
        if (next.call == SipService.Call.Incoming && previous.call != SipService.Call.Incoming) {
            show(Page.Dial);
        } else if (page == Page.Dial &&
            (previous.call != next.call || previous.registration != next.registration ||
                !java.util.Objects.equals(previous.peer, next.peer))) {
            renderPage();
        } else {
            updateBadge();
            updateSettingsControls();
            updateNotice();
            updateDuration();
            updateSpeakerControl();
            updateTransferControl();
            updateCallAlertsControl();
        }
    }

    private void renderPage() {
        duration = null;
        notice = null;
        dialField = null;
        dialButton = null;
        registrationButton = null;
        speakerButton = null;
        transferButton = null;
        callAlertsButton = null;
        serverField = null;
        userField = null;
        passwordField = null;
        authField = null;
        transportField = null;
        rememberField = null;
        body.removeAllViews();
        navigation.removeAllViews();
        navigation.setVisibility(page == Page.Settings ? View.GONE : View.VISIBLE);
        if (page != Page.Settings) {
            tab("Dial pad", Page.Dial, 0);
            tab("Calls", Page.History, 6);
            tab("Contacts", Page.Contacts, 6);
        }
        View content;
        switch (page) {
            case Settings: content = settingsPage(); break;
            case History: content = DirectoryPages.history(this, store, this::useNumber); break;
            case Contacts: content = DirectoryPages.contacts(this, store, this::useNumber, this::renderPage); break;
            default: content = dialPage(); break;
        }
        body.addView(content, new ScrollView.LayoutParams(-1, -2));
        updateBadge();
        updateSettingsControls();
        updateNotice();
        updateDuration();
        updateSpeakerControl();
        updateTransferControl();
        updateCallAlertsControl();
    }

    private void tab(String label, Page target, int left) {
        Button tab = button(label, page == target);
        LinearLayout.LayoutParams layout = new LinearLayout.LayoutParams(0, -2, 1);
        layout.leftMargin = dp(left);
        navigation.addView(tab, layout);
        tab.setOnClickListener(view -> show(target));
    }

    private View dialPage() {
        LinearLayout card = card();
        card.addView(text("Voice call", 20, INK, true));
        LinearLayout callStatus = row();
        callStatus.setGravity(Gravity.CENTER_VERTICAL);
        callStatus.setBackground(shape(BACKGROUND, 10, 0));
        callStatus.setPadding(dp(12), dp(12), dp(12), dp(12));
        LinearLayout identity = column();
        String state = status.call == SipService.Call.Outgoing ? "Calling…"
            : status.call == SipService.Call.Incoming ? "Incoming call"
            : status.call == SipService.Call.Connected ? "Call in progress" : "No active call";
        identity.addView(text(state, 16, INK, true));
        if (status.peer != null) identity.addView(text(status.peer, 14, MUTED, false));
        callStatus.addView(identity, new LinearLayout.LayoutParams(0, -2, 1));
        if (status.call == SipService.Call.Connected) {
            duration = text("00:00", 17, BLUE, true);
            duration.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
            callStatus.addView(duration);
        }
        card.addView(callStatus, marginParams(-1, -2, 0, 12));

        if (status.call == SipService.Call.Idle) {
            label(card, "Number or SIP address");
            LinearLayout entry = row();
            entry.setGravity(Gravity.CENTER_VERTICAL);
            dialField = input(number, InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI, 256);
            dialField.setContentDescription("Number or SIP address");
            dialField.setImeOptions(EditorInfo.IME_ACTION_GO);
            dialField.setOnEditorActionListener((view, id, event) -> {
                if (id == EditorInfo.IME_ACTION_GO && dialButton.isEnabled()) {
                    dial();
                    return true;
                }
                return false;
            });
            dialField.addTextChangedListener(new TextWatcher() {
                @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) { }
                @Override public void onTextChanged(CharSequence s, int start, int before, int count) {
                    number = s.toString();
                    if (dialButton != null)
                        dialButton.setEnabled(status.registration == SipService.Registration.Registered && !number.trim().isEmpty());
                }
                @Override public void afterTextChanged(Editable s) { }
            });
            entry.addView(dialField, new LinearLayout.LayoutParams(0, -2, 1));
            Button erase = button("⌫", false);
            erase.setContentDescription("Backspace");
            erase.setOnClickListener(view -> editNumber(null));
            entry.addView(erase, marginParams(-2, -2, 6, 0));
            card.addView(entry);
            String[] keys = {"1", "2", "3", "4", "5", "6", "7", "8", "9", "*", "0", "#"};
            for (int row = 0; row < 4; row++) {
                LinearLayout keyRow = row();
                for (int column = 0; column < 3; column++) {
                    String key = keys[row * 3 + column];
                    Button digit = button(key, false);
                    digit.setTextSize(19);
                    digit.setOnClickListener(view -> editNumber(key));
                    LinearLayout.LayoutParams keySize = new LinearLayout.LayoutParams(0, dp(48), 1);
                    keySize.leftMargin = dp(column == 0 ? 0 : 6);
                    keyRow.addView(digit, keySize);
                }
                card.addView(keyRow, marginParams(-1, -2, 0, 6));
            }
            dialButton = button("Call", true);
            dialButton.setEnabled(status.registration == SipService.Registration.Registered && !number.trim().isEmpty());
            dialButton.setOnClickListener(view -> dial());
            card.addView(dialButton, marginParams(-1, -2, 0, 12));
        } else {
            LinearLayout actions = row();
            if (status.call == SipService.Call.Incoming) {
                Button answer = button("Answer", true);
                answer.setOnClickListener(view -> { if (service != null) service.answer(); });
                actions.addView(answer);
            }
            if (status.call == SipService.Call.Connected) {
                speakerButton = button("Speaker", false);
                speakerButton.setOnClickListener(view -> { if (service != null) service.toggleSpeaker(); });
                actions.addView(speakerButton);
            }
            Button end = button(status.call == SipService.Call.Incoming ? "Decline" : "End call", true);
            end.setBackground(ripple(RED, 0, 8));
            end.setOnClickListener(view -> { if (service != null) service.hangup(); });
            actions.addView(end, marginParams(-2, -2, actions.getChildCount() > 0 ? 8 : 0, 0));
            card.addView(actions, marginParams(-1, -2, 0, 12));
            if (status.call == SipService.Call.Connected) {
                transferButton = button("Transfer", false);
                transferButton.setOnClickListener(view -> CallTransferDialog.show(this, service, status.callId));
                card.addView(transferButton, marginParams(-1, -2, 0, 12));
                CallKeypad keypad = new CallKeypad(this, digit -> { if (service != null) service.sendDtmf((char) digit); });
                card.addView(keypad, new LinearLayout.LayoutParams(-1, -2));
            }
        }
        notice = text("", 14, MUTED, false);
        card.addView(notice, marginParams(-1, -2, 0, 10));
        callAlertsButton = button("Enable call alerts", false);
        callAlertsButton.setOnClickListener(view -> openCallAlertsShortcut());
        card.addView(callAlertsButton, marginParams(-1, -2, 0, 6));
        return card;
    }

    private View settingsPage() {
        LinearLayout card = card();
        LinearLayout heading = row();
        heading.setGravity(Gravity.CENTER_VERTICAL);
        heading.addView(text("SIP account", 20, INK, true), new LinearLayout.LayoutParams(0, -2, 1));
        Button done = button("Done", false);
        done.setOnClickListener(view -> show(previousPage));
        heading.addView(done);
        card.addView(heading);
        label(card, "SIP server");
        serverField = input(draftServer, InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI, 255);
        serverField.setContentDescription("SIP server");
        serverField.setHint("Hostname or IP:port");
        card.addView(serverField);
        label(card, "Username or extension");
        userField = input(draftUser, InputType.TYPE_CLASS_TEXT, 128);
        userField.setContentDescription("Username or extension");
        card.addView(userField);
        label(card, "Password");
        passwordField = input(draftPassword, InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD, 256);
        passwordField.setContentDescription("SIP password");
        passwordField.setSaveEnabled(false);
        passwordField.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        card.addView(passwordField);
        label(card, "Authentication username (optional)");
        authField = input(draftAuth, InputType.TYPE_CLASS_TEXT, 128);
        authField.setContentDescription("Authentication username");
        card.addView(authField);
        label(card, "Transport");
        transportField = new Spinner(this);
        transportField.setContentDescription("SIP transport");
        ArrayAdapter<String> transports = new ArrayAdapter<>(this, android.R.layout.simple_spinner_item,
            new String[]{"UDP", "TCP", "TLS"});
        transports.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        transportField.setAdapter(transports);
        transportField.setSelection(draftTransport.equals("tls") ? 2 : draftTransport.equals("tcp") ? 1 : 0);
        card.addView(transportField);
        rememberField = new CheckBox(this);
        rememberField.setText("Remember password on this phone");
        rememberField.setTextColor(INK);
        rememberField.setChecked(draftRemember);
        card.addView(rememberField, marginParams(-1, -2, 0, 8));
        registrationButton = button("Connect", true);
        registrationButton.setOnClickListener(view -> changeConnection());
        card.addView(registrationButton, marginParams(-1, -2, 0, 10));
        notice = text("", 14, RED, false);
        card.addView(notice, marginParams(-1, -2, 0, 10));
        Button alerts = button("Call alerts", false);
        alerts.setOnClickListener(view -> showCallAlerts());
        card.addView(alerts);
        return card;
    }

    private void captureSettings() {
        if (serverField == null) return;
        draftServer = serverField.getText().toString();
        draftUser = userField.getText().toString();
        draftPassword = passwordField.getText().toString();
        draftAuth = authField.getText().toString();
        draftTransport = transportField.getSelectedItem().toString().toLowerCase(Locale.ROOT);
        draftRemember = rememberField.isChecked();
    }

    private void changeConnection() {
        if (service == null) return;
        if (status.registration == SipService.Registration.Registered || status.registration == SipService.Registration.Connecting) {
            service.disconnect();
            return;
        }
        captureSettings();
        settingsMessage = null;
        try {
            SipAccount profile = new SipAccount(draftServer, draftUser, draftPassword, draftAuth, draftTransport);
            ArrayList<String> permissions = new ArrayList<>();
            if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED)
                permissions.add(Manifest.permission.RECORD_AUDIO);
            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                && !getPreferences(MODE_PRIVATE).getBoolean("asked_notifications", false)) {
                permissions.add(Manifest.permission.POST_NOTIFICATIONS);
                getPreferences(MODE_PRIVATE).edit().putBoolean("asked_notifications", true).apply();
            }
            if (permissions.isEmpty()) connect(profile, draftRemember);
            else {
                pendingAccount = profile;
                pendingRemember = draftRemember;
                permissionGrantedForPendingConnection = false;
                requestPermissions(permissions.toArray(new String[0]), AUDIO_REQUEST);
            }
        } catch (IllegalArgumentException ex) {
            settingsMessage = ex.getMessage();
            updateNotice();
        }
    }

    @Override
    public void onRequestPermissionsResult(int request, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(request, permissions, results);
        if (request != AUDIO_REQUEST || pendingAccount == null) return;
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            pendingAccount = null;
            settingsMessage = "Allow microphone access to connect and make voice calls.";
            updateNotice();
            return;
        }
        permissionGrantedForPendingConnection = true;
        connectAfterPermission();
    }

    private void connectAfterPermission() {
        if (service == null || pendingAccount == null) return;
        SipAccount profile = pendingAccount;
        pendingAccount = null;
        permissionGrantedForPendingConnection = false;
        connect(profile, pendingRemember);
    }

    private void restoreRememberedConnection() {
        if (!resumed || service == null || pendingAccount != null || !service.canRestoreRememberedConnection()
            || checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) return;
        try {
            startForegroundService(new Intent(this, SipService.class).setAction(SipService.ACTION_RESTORE));
        } catch (IllegalStateException | SecurityException ex) {
            settingsMessage = "Open SIP account settings to reconnect.";
            updateNotice();
        }
    }

    private void connect(SipAccount profile, boolean remember) {
        if (service == null) return;
        boolean restoreAfterRestart = false;
        try {
            store.saveSettings(profile, remember);
            restoreAfterRestart = remember;
        } catch (GeneralSecurityException | IOException ex) {
            settingsMessage = "Android could not save the SIP password.";
            updateNotice();
        }
        try {
            startForegroundService(new Intent(this, SipService.class));
            service.connect(profile, restoreAfterRestart);
        } catch (IllegalStateException | SecurityException ex) {
            settingsMessage = "Could not open the SIP service. Check microphone permission.";
            updateNotice();
        }
    }

    private void editNumber(String key) {
        if (dialField == null) return;
        int start = Math.max(0, dialField.getSelectionStart());
        int end = Math.max(start, dialField.getSelectionEnd());
        Editable value = dialField.getText();
        if (key == null) {
            if (start == end && start > 0) start--;
            value.delete(start, end);
        } else {
            value.replace(start, end, key);
            start++;
        }
        dialField.setSelection(Math.min(start, value.length()));
    }

    private void useNumber(String value) {
        number = value;
        show(Page.Dial);
    }

    private void dial() {
        if (service != null && !number.trim().isEmpty()) service.dial(number.trim());
    }

    private void updateBadge() {
        boolean connected = status.registration == SipService.Registration.Registered;
        String text = connected ? "✓ Connected"
            : status.registration == SipService.Registration.Connecting ? "Connecting…"
            : status.registration == SipService.Registration.Failed ? "Registration failed" : "Offline";
        badge.setText(text);
        badge.setBackground(shape(connected ? GREEN : 0xFFE2EAF5, 16, 0));
        badge.setTextColor(connected ? Color.WHITE : MUTED);
        String extension = status.registeredExtension;
        registeredExtension.setText(extension == null ? "" : extension);
        registeredExtension.setContentDescription(extension == null ? null : "Registered SIP account " + extension);
        registeredExtension.setVisibility(extension == null ? View.GONE : View.VISIBLE);
    }

    private void updateSettingsControls() {
        if (registrationButton == null) return;
        boolean registered = status.registration == SipService.Registration.Registered;
        boolean connecting = status.registration == SipService.Registration.Connecting;
        boolean canEdit = !registered && !connecting;
        registrationButton.setText(registered ? "Disconnect" : connecting ? "Cancel" : "Connect");
        registrationButton.setEnabled(service != null && status.call == SipService.Call.Idle);
        serverField.setEnabled(canEdit);
        userField.setEnabled(canEdit);
        passwordField.setEnabled(canEdit);
        authField.setEnabled(canEdit);
        transportField.setEnabled(canEdit);
        rememberField.setEnabled(canEdit);
    }

    private void updateNotice() {
        if (notice == null) return;
        String description = page == Page.Settings && settingsMessage != null ? settingsMessage : status.message;
        if (description == null && page == Page.Dial && status.registration == SipService.Registration.Offline)
            description = "Open the gear menu and select SIP account to connect.";
        notice.setText(description == null ? "" : description);
        notice.setVisibility(description == null ? View.GONE : View.VISIBLE);
    }

    private void updateCallAlertsControl() {
        if (callAlertsButton == null) return;
        NotificationManager notifications = getSystemService(NotificationManager.class);
        boolean notificationIssue = notificationAlertIssue(notifications) != null;
        boolean lockScreenBlocked = fullScreenAlertsBlocked(notifications);
        boolean needsAttention = notificationIssue || lockScreenBlocked || backgroundRestricted() || batteryOptimized();
        boolean connectedIdle = status.registration == SipService.Registration.Registered && status.call == SipService.Call.Idle;
        callAlertsButton.setText(notificationIssue ? "Check call alerts"
            : lockScreenBlocked ? "Enable lock-screen calls" : "Background call settings");
        callAlertsButton.setVisibility(connectedIdle && needsAttention ? View.VISIBLE : View.GONE);
    }

    private String notificationAlertIssue(NotificationManager notifications) {
        if (!notifications.areNotificationsEnabled())
            return "Allow notifications so Android can show incoming SIP calls while the app is in the background.";
        NotificationChannel channel = notifications.getNotificationChannel(SipService.INCOMING_CHANNEL);
        if (channel != null && channel.getImportance() == NotificationManager.IMPORTANCE_NONE)
            return "Turn on the Incoming SIP calls notification category.";
        if (channel != null && channel.getImportance() < NotificationManager.IMPORTANCE_HIGH)
            return "Set Incoming SIP calls to Alerting and turn on Pop on screen if available.";
        if (channel != null && channel.getLockscreenVisibility() == Notification.VISIBILITY_SECRET)
            return "Allow the Incoming SIP calls category on the lock screen in Android Settings.";
        return null;
    }

    private boolean fullScreenAlertsBlocked(NotificationManager notifications) {
        return Build.VERSION.SDK_INT >= 34 && !notifications.canUseFullScreenIntent();
    }

    private boolean backgroundRestricted() {
        if (Build.VERSION.SDK_INT < 28) return false;
        ActivityManager manager = getSystemService(ActivityManager.class);
        return manager != null && manager.isBackgroundRestricted();
    }

    private boolean batteryOptimized() {
        PowerManager power = getSystemService(PowerManager.class);
        return power != null && !power.isIgnoringBatteryOptimizations(getPackageName());
    }

    private Intent fullScreenAlertSettings() {
        return new Intent(Settings.ACTION_MANAGE_APP_USE_FULL_SCREEN_INTENT,
            Uri.fromParts("package", getPackageName(), null));
    }

    private void openCallAlertsShortcut() {
        NotificationManager notifications = getSystemService(NotificationManager.class);
        if (notificationAlertIssue(notifications) == null && fullScreenAlertsBlocked(notifications)) {
            openCallAlertSettings(null, fullScreenAlertSettings());
        } else {
            showCallAlerts();
        }
    }

    private void showCallAlerts() {
        NotificationManager notifications = getSystemService(NotificationManager.class);
        NotificationChannel channel = notifications.getNotificationChannel(SipService.INCOMING_CHANNEL);
        LinearLayout details = column();
        details.setPadding(dp(22), dp(10), dp(22), dp(10));
        ScrollView scroll = new ScrollView(this);
        scroll.addView(details);
        String notificationIssue = notificationAlertIssue(notifications);
        if (notificationIssue != null)
            details.addView(text(notificationIssue, 14, INK, false), marginParams(-1, -2, 0, 8));
        if (fullScreenAlertsBlocked(notifications)) {
            details.addView(text("Allow full-screen alerts to show the incoming call controls when the phone is locked.",
                14, INK, false), marginParams(-1, -2, 0, 8));
        }
        int interruptionFilter = notifications.getCurrentInterruptionFilter();
        if (interruptionFilter == NotificationManager.INTERRUPTION_FILTER_NONE
            || interruptionFilter == NotificationManager.INTERRUPTION_FILTER_ALARMS) {
            details.addView(text("Do Not Disturb can hide incoming call alerts in this mode."
                + " Turn it off in Android settings to test lock-screen calls.", 14, INK, false),
                marginParams(-1, -2, 0, 8));
        }

        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("Call alerts").setView(scroll)
            .setPositiveButton("Close", null).create();
        boolean openChannel = notifications.areNotificationsEnabled() && channel != null;
        Intent notificationSettings = new Intent(openChannel
            ? Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS : Settings.ACTION_APP_NOTIFICATION_SETTINGS)
            .putExtra(Settings.EXTRA_APP_PACKAGE, getPackageName());
        if (openChannel) notificationSettings.putExtra(Settings.EXTRA_CHANNEL_ID, SipService.INCOMING_CHANNEL);
        Button notificationButton = button(openChannel ? "Incoming SIP calls" : "App notifications", false);
        notificationButton.setOnClickListener(view -> openCallAlertSettings(dialog, notificationSettings));
        details.addView(notificationButton, marginParams(-1, -2, 0, 8));

        if (Build.VERSION.SDK_INT >= 34) {
            Button fullScreenButton = button("Full-screen alerts", false);
            fullScreenButton.setOnClickListener(view -> openCallAlertSettings(dialog, fullScreenAlertSettings()));
            details.addView(fullScreenButton, marginParams(-1, -2, 0, 8));
        }
        if (backgroundRestricted()) {
            details.addView(text("Android restricts this app in the background. Open its battery settings and allow background use.",
                14, INK, false), marginParams(-1, -2, 0, 6));
            Button appButton = button("App battery settings", false);
            appButton.setOnClickListener(view -> openCallAlertSettings(dialog,
                new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", getPackageName(), null))));
            details.addView(appButton, marginParams(-1, -2, 0, 8));
        }
        if (batteryOptimized()) {
            details.addView(text("Battery optimization can pause the SIP connection when the screen is off."
                + " In Android settings, select CloudCore SIP Client and choose Don’t optimize or Unrestricted.",
                14, INK, false), marginParams(-1, -2, 0, 6));
            Button batteryButton = button("Battery optimization settings", false);
            batteryButton.setOnClickListener(view -> openCallAlertSettings(dialog,
                new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)));
            details.addView(batteryButton, marginParams(-1, -2, 0, 8));
        }
        String lastAlert = service == null ? null : service.lastCallAlertSummary();
        if (lastAlert != null) addLastCallAlert(details, lastAlert);
        dialog.show();
    }

    private void addLastCallAlert(LinearLayout details, String summary) {
        LinearLayout header = row();
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.addView(text("Last incoming call alert", 14, INK, true), new LinearLayout.LayoutParams(0, -2, 1));
        Button copy = button("Copy", false);
        copy.setContentDescription("Copy last incoming call alert");
        copy.setMinHeight(dp(48));
        copy.setMinWidth(dp(48));
        copy.setOnClickListener(view -> {
            ClipboardManager clipboard = getSystemService(ClipboardManager.class);
            clipboard.setPrimaryClip(ClipData.newPlainText("Last incoming call alert", summary));
            if (Build.VERSION.SDK_INT < 33)
                Toast.makeText(this, "Call alert copied", Toast.LENGTH_SHORT).show();
        });
        header.addView(copy, marginParams(-2, -2, 8, 0));
        details.addView(header, marginParams(-1, -2, 0, 12));
        details.addView(text(summary, 14, MUTED, false), marginParams(-1, -2, 0, 4));
    }

    private void openCallAlertSettings(AlertDialog dialog, Intent settings) {
        if (dialog != null) dialog.dismiss();
        try {
            startActivity(settings);
        } catch (ActivityNotFoundException | SecurityException ex) {
            try {
                startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                    Uri.fromParts("package", getPackageName(), null)));
            } catch (ActivityNotFoundException | SecurityException ignored) {
                new AlertDialog.Builder(this).setTitle("Call alerts")
                    .setMessage("Open Android Settings and find CloudCore SIP Client under Apps to manage its alerts.")
                    .setPositiveButton("Close", null).show();
            }
        }
    }

    private void updateSpeakerControl() {
        if (speakerButton == null) return;
        boolean enabled = status.speakerOn;
        speakerButton.setText(enabled ? "Speaker on" : "Speaker");
        speakerButton.setContentDescription(enabled ? "Turn speaker off" : "Turn speaker on");
        speakerButton.setSelected(enabled);
        speakerButton.setTextColor(enabled ? Color.WHITE : INK);
        speakerButton.setBackground(ripple(enabled ? BLUE : Color.WHITE, enabled ? 0 : LINE, 8));
    }

    private void updateTransferControl() {
        if (transferButton != null) transferButton.setEnabled(status.callId != null && !status.transferring);
    }

    private void updateDuration() {
        if (duration == null || status.connectedAt == 0) return;
        long seconds = Math.max(0, (SystemClock.elapsedRealtime() - status.connectedAt) / 1000);
        duration.setText(seconds >= 3600
            ? String.format(Locale.ROOT, "%d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
            : String.format(Locale.ROOT, "%02d:%02d", seconds / 60, seconds % 60));
    }

    private void about() {
        TextView details = text(getString(R.string.app_name) + "\nPublisher: " + getString(R.string.publisher)
            + "\nhttps://cloudcoresoft.com/", 16, INK, false);
        details.setPadding(dp(22), dp(10), dp(22), dp(10));
        Linkify.addLinks(details, Linkify.WEB_URLS);
        details.setMovementMethod(LinkMovementMethod.getInstance());
        new AlertDialog.Builder(this).setTitle("About").setView(details).setPositiveButton("Close", null).show();
    }

    @Override
    public void onBackPressed() {
        if (page == Page.Settings) show(previousPage);
        else if (page != Page.Dial) show(Page.Dial);
        else super.onBackPressed();
    }

    private LinearLayout card() {
        LinearLayout card = column();
        card.setPadding(dp(16), dp(16), dp(16), dp(16));
        card.setBackground(shape(Color.WHITE, 14, LINE));
        return card;
    }

    private LinearLayout column() {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }

    private LinearLayout row() {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.HORIZONTAL);
        return layout;
    }

    private void label(LinearLayout form, String label) {
        form.addView(text(label, 13, INK, true), marginParams(-1, -2, 0, 10));
    }

    private TextView text(String value, int size, int color, boolean bold) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextSize(size);
        view.setTextColor(color);
        if (bold) view.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        return view;
    }

    private EditText input(String value, int inputType, int limit) {
        EditText field = new EditText(this);
        field.setSingleLine(true);
        field.setTextColor(INK);
        field.setHintTextColor(MUTED);
        field.setTextSize(15);
        field.setInputType(inputType);
        field.setFilters(new InputFilter[]{new InputFilter.LengthFilter(limit)});
        field.setBackground(shape(Color.WHITE, 8, LINE));
        field.setPadding(dp(10), 0, dp(10), 0);
        field.setMinHeight(dp(42));
        field.setText(value);
        field.setSelection(field.length());
        return field;
    }

    private Button button(String label, boolean primary) {
        Button button = new Button(this);
        button.setText(label);
        button.setAllCaps(false);
        button.setTextSize(14);
        button.setTextColor(primary ? Color.WHITE : INK);
        button.setMinHeight(dp(43));
        button.setMinWidth(0);
        button.setPadding(dp(9), 0, dp(9), 0);
        button.setBackground(ripple(primary ? BLUE : Color.WHITE, primary ? 0 : LINE, 8));
        return button;
    }

    private RippleDrawable ripple(int color, int line, int radius) {
        return new RippleDrawable(ColorStateList.valueOf(0x33788CA8), shape(color, radius, line), null);
    }

    private GradientDrawable shape(int fill, int radius, int line) {
        GradientDrawable background = new GradientDrawable();
        background.setColor(fill);
        background.setCornerRadius(dp(radius));
        if (line != 0) background.setStroke(dp(1), line);
        return background;
    }

    private LinearLayout.LayoutParams marginParams(int width, int height, int left, int top) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(width, height);
        params.setMargins(dp(left), dp(top), 0, 0);
        return params;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private static SipService.Status offline() {
        return new SipService.Status(SipService.Registration.Offline, null, SipService.Call.Idle,
            null, 0, null, false, null, false);
    }
}
