package com.cloudcoresoft.sipclient;

import android.content.Context;
import android.content.res.AssetFileDescriptor;
import android.media.AudioAttributes;
import android.media.AudioDeviceInfo;
import android.media.AudioFocusRequest;
import android.media.AudioManager;
import android.media.MediaPlayer;
import android.os.Build;
import android.os.Handler;
import android.util.Log;

import java.io.IOException;
import java.util.Arrays;

final class IncomingRingtone {
    private static final AudioAttributes ATTRIBUTES = new AudioAttributes.Builder()
        .setUsage(AudioAttributes.USAGE_NOTIFICATION_RINGTONE)
        .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
        .build();

    private final Context context;
    private final AudioManager audio;
    private final Handler main;
    private MediaPlayer player;
    private AudioFocusRequest focus;

    IncomingRingtone(Context context, Handler main) {
        this.context = context;
        this.main = main;
        audio = context.getSystemService(AudioManager.class);
    }

    void play() {
        if (player != null || !ringAudible()) return;

        try (AssetFileDescriptor source = context.getAssets().openFd("engine/sounds/ring.wav")) {
            MediaPlayer current = new MediaPlayer();
            player = current;
            current.setDataSource(source.getFileDescriptor(), source.getStartOffset(), source.getLength());
            current.setAudioAttributes(ATTRIBUTES);
            current.setOnPreparedListener(this::startPrepared);
            current.setOnErrorListener((failed, what, extra) -> {
                if (failed == player) {
                    Log.w("CloudCoreSip", "Ringtone playback failed: " + what + ", " + extra);
                    stop();
                }
                return true;
            });
            current.prepareAsync();
        } catch (IOException | IllegalStateException | IllegalArgumentException | SecurityException ex) {
            Log.w("CloudCoreSip", "Could not prepare the incoming ringtone.", ex);
            stop();
        }
    }

    void stop() {
        MediaPlayer current = player;
        player = null;
        if (current != null) current.release();
        if (focus != null) {
            audio.abandonAudioFocusRequest(focus);
            focus = null;
        }
    }

    private void startPrepared(MediaPlayer current) {
        if (current != player) return;
        if (!ringAudible()) {
            stop();
            return;
        }

        try {
            current.setLooping(true);
            if (Build.VERSION.SDK_INT >= 28) {
                AudioDeviceInfo speaker = builtInSpeaker(Arrays.asList(audio.getDevices(AudioManager.GET_DEVICES_OUTPUTS)));
                if (speaker != null) current.setPreferredDevice(speaker);
            }
            AudioFocusRequest request = new AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK)
                .setAudioAttributes(ATTRIBUTES)
                .setOnAudioFocusChangeListener(change -> focusChanged(current, change), main)
                .build();
            if (audio.requestAudioFocus(request) == AudioManager.AUDIOFOCUS_REQUEST_GRANTED) {
                focus = request;
                current.start();
            } else {
                stop();
            }
        } catch (IllegalStateException | IllegalArgumentException | SecurityException ex) {
            Log.w("CloudCoreSip", "Could not start the incoming ringtone.", ex);
            stop();
        }
    }

    private void focusChanged(MediaPlayer current, int change) {
        if (current != player) return;
        try {
            if (change == AudioManager.AUDIOFOCUS_LOSS) {
                stop();
            } else if (change == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT && current.isPlaying()) {
                current.pause();
            } else if (change == AudioManager.AUDIOFOCUS_GAIN && ringAudible() && !current.isPlaying()) {
                current.start();
            }
        } catch (IllegalStateException ex) {
            Log.w("CloudCoreSip", "Could not update the incoming ringtone.", ex);
            stop();
        }
    }

    private boolean ringAudible() {
        return audio != null && audio.getRingerMode() == AudioManager.RINGER_MODE_NORMAL
            && audio.getStreamVolume(AudioManager.STREAM_RING) > 0;
    }

    static AudioDeviceInfo builtInSpeaker(Iterable<AudioDeviceInfo> devices) {
        for (AudioDeviceInfo device : devices) {
            if (device.getType() == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER) return device;
        }
        return null;
    }
}
