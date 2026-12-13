package com.cloudcoresoft.sipclient;

import android.app.Activity;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.ServiceConnection;
import android.graphics.Color;
import android.graphics.Typeface;
import android.media.AudioManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.SystemClock;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.Locale;
import java.util.function.Consumer;

public final class IncomingCallActivity extends Activity {
    private static final String ANSWER_CALL = "com.cloudcoresoft.sipclient.ANSWER_CALL";
    private static final String SHOW_CALL = "com.cloudcoresoft.sipclient.SHOW_CALL";
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Consumer<SipService.Status> observer = this::render;
    private final Runnable tick = this::updateElapsed;
    private final ServiceConnection connection = new ServiceConnection() {
        @Override public void onServiceConnected(ComponentName name, IBinder binder) {
            service = ((SipService.LocalBinder) binder).service();
            showCurrentCall();
        }

        @Override public void onServiceDisconnected(ComponentName name) {
            service = null;
            finish();
        }
    };

    private SipService service;
    private SipService.Status status;
    private boolean bound;
    private boolean answerRequested;
    private String token;
    private TextView state;
    private TextView caller;
    private TextView elapsed;
    private TextView notice;
    private Button answer;
    private Button end;
    private Button speaker;
    private Button transfer;
    private CallKeypad keypad;

    static Intent forCall(Context context, Uri callId, boolean answer) {
        return new Intent(context, IncomingCallActivity.class)
            .setAction(answer ? ANSWER_CALL : SHOW_CALL)
            .setData(callId)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP);
    }

    @Override
    protected void onCreate(Bundle savedState) {
        super.onCreate(savedState);
        if (Build.VERSION.SDK_INT >= 27) {
            setShowWhenLocked(true);
            setTurnScreenOn(true);
        } else {
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_SHOW_WHEN_LOCKED
                | WindowManager.LayoutParams.FLAG_TURN_SCREEN_ON);
        }
        readCallIntent(getIntent());
        if (savedState != null) answerRequested = savedState.getBoolean("answerRequested");
        createLayout();
    }

    @Override
    protected void onSaveInstanceState(Bundle outState) {
        super.onSaveInstanceState(outState);
        outState.putBoolean("answerRequested", answerRequested);
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        readCallIntent(intent);
        if (service != null) showCurrentCall();
    }

    @Override
    protected void onStart() {
        super.onStart();
        bound = token != null && bindService(new Intent(this, SipService.class), connection, 0);
        if (!bound) finish();
    }

    @Override
    protected void onStop() {
        main.removeCallbacks(tick);
        getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        if (service != null) service.removeCallScreenObserver(observer);
        service = null;
        if (bound) unbindService(connection);
        bound = false;
        super.onStop();
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus && service != null) service.markCallScreenVisible(token);
    }

    private void readCallIntent(Intent intent) {
        Uri data = intent.getData();
        token = data == null ? null : data.getSchemeSpecificPart();
        answerRequested = ANSWER_CALL.equals(intent.getAction());
    }

    private void showCurrentCall() {
        if (!service.isCurrentIncomingCall(token)) {
            finish();
            return;
        }
        service.observeCallScreen(observer);
        if (hasWindowFocus()) service.markCallScreenVisible(token);
        if (answerRequested) {
            answerRequested = false;
            service.answer();
        }
    }

    private void createLayout() {
        ScrollView root = new ScrollView(this);
        root.setFillViewport(true);
        if (Build.VERSION.SDK_INT >= 30) {
            root.setOnApplyWindowInsetsListener((view, insets) -> {
                android.graphics.Insets safe = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                root.setPadding(safe.left, safe.top, safe.right, safe.bottom);
                return insets;
            });
        } else {
            root.setFitsSystemWindows(true);
        }

        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setGravity(Gravity.CENTER);
        content.setPadding(dp(24), dp(24), dp(24), dp(24));
        root.addView(content, new ScrollView.LayoutParams(-1, -2));

        ImageView callIcon = new ImageView(this);
        callIcon.setImageResource(android.R.drawable.sym_action_call);
        callIcon.setColorFilter(0xFF126542);
        LinearLayout.LayoutParams iconLayout = new LinearLayout.LayoutParams(dp(52), dp(52));
        iconLayout.bottomMargin = dp(14);
        content.addView(callIcon, iconLayout);
        state = label("Incoming SIP call", 26, true);
        content.addView(state);
        caller = label("", 28, true);
        content.addView(caller);
        elapsed = label("", 20, false);
        content.addView(elapsed);
        notice = label("", 14, false);
        content.addView(notice);

        LinearLayout actions = new LinearLayout(this);
        actions.setGravity(Gravity.CENTER);
        actions.setPadding(0, dp(20), 0, 0);
        content.addView(actions, new LinearLayout.LayoutParams(-1, -2));
        end = action(actions, "Decline", 0xFFAA2834, () -> service.hangup());
        answer = action(actions, "Answer", 0xFF126542, () -> service.answer());
        speaker = action(actions, "Speaker", 0xFF1748A1, () -> service.toggleSpeaker());
        speaker.setVisibility(View.GONE);
        transfer = action(actions, "Transfer", 0xFF1748A1,
            () -> CallTransferDialog.show(this, service, status.callId));
        transfer.setVisibility(View.GONE);
        keypad = new CallKeypad(this, digit -> {
            if (service != null && service.isCurrentIncomingCall(token)) service.sendDtmf((char) digit);
        });
        LinearLayout.LayoutParams keypadSize = new LinearLayout.LayoutParams(-1, -2);
        keypadSize.topMargin = dp(16);
        content.addView(keypad, keypadSize);
        keypad.setVisibility(View.GONE);
        setContentView(root);
        root.requestApplyInsets();
    }

    private void render(SipService.Status next) {
        if (service == null || !service.isCurrentIncomingCall(token)) {
            finish();
            return;
        }
        status = next;
        boolean connected = next.call == SipService.Call.Connected;
        if (connected) getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        else getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        setVolumeControlStream(connected ? AudioManager.STREAM_VOICE_CALL : AudioManager.STREAM_RING);
        state.setText(connected ? "Call in progress" : "Incoming SIP call");
        caller.setText(next.peer == null ? "Unknown number" : next.peer);
        answer.setVisibility(connected ? View.GONE : View.VISIBLE);
        end.setText(connected ? "End call" : "Decline");
        speaker.setVisibility(connected ? View.VISIBLE : View.GONE);
        speaker.setText(next.speakerOn ? "Speaker on" : "Speaker");
        speaker.setContentDescription(next.speakerOn ? "Turn speaker off" : "Turn speaker on");
        transfer.setVisibility(connected ? View.VISIBLE : View.GONE);
        transfer.setEnabled(connected && next.callId != null && !next.transferring);
        keypad.setVisibility(connected ? View.VISIBLE : View.GONE);
        notice.setText(next.message);
        notice.setVisibility(next.message == null ? View.GONE : View.VISIBLE);
        elapsed.setVisibility(connected ? View.VISIBLE : View.GONE);
        updateElapsed();
    }

    private void updateElapsed() {
        main.removeCallbacks(tick);
        if (status == null || status.connectedAt == 0 || service == null) return;
        long seconds = Math.max(0, SystemClock.elapsedRealtime() - status.connectedAt) / 1000;
        elapsed.setText(String.format(Locale.ROOT, "%02d:%02d", seconds / 60, seconds % 60));
        main.postDelayed(tick, 1000);
    }

    private TextView label(String text, int size, boolean bold) {
        TextView label = new TextView(this);
        label.setText(text);
        label.setTextSize(size);
        label.setTextColor(0xFF14233A);
        label.setGravity(Gravity.CENTER);
        if (bold) label.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        return label;
    }

    private Button action(LinearLayout actions, String title, int color, Runnable callback) {
        Button button = new Button(this);
        button.setText(title);
        button.setAllCaps(false);
        button.setTextColor(Color.WHITE);
        button.setBackgroundTintList(android.content.res.ColorStateList.valueOf(color));
        button.setMinHeight(dp(52));
        button.setOnClickListener(view -> { if (service != null) callback.run(); });
        actions.addView(button, new LinearLayout.LayoutParams(0, -2, 1));
        return button;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
