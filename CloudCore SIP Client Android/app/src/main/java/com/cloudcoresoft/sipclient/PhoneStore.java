package com.cloudcoresoft.sipclient;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.KeyStore;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.List;
import java.util.UUID;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

final class PhoneStore {
    private static final Object lock = new Object();
    private static final String KEY_ALIAS = "CloudCoreSoft.SipPassword";
    private static final int HISTORY_LIMIT = 250;
    private final SharedPreferences prefs;

    PhoneStore(Context context) {
        prefs = context.getSharedPreferences("phone", Context.MODE_PRIVATE);
    }

    static final class Settings {
        final String server;
        final String user;
        final String authUser;
        final String transport;
        final String password;
        final boolean remember;

        Settings(String server, String user, String authUser, String transport, String password, boolean remember) {
            this.server = server;
            this.user = user;
            this.authUser = authUser;
            this.transport = transport;
            this.password = password;
            this.remember = remember;
        }
    }

    static final class Contact {
        final String id;
        final String name;
        final String number;

        Contact(String id, String name, String number) {
            this.id = id;
            this.name = name;
            this.number = number;
        }
    }

    static final class History {
        final String peer;
        final String number;
        final String kind;
        final long time;

        History(String peer, String number, String kind, long time) {
            this.peer = peer;
            this.number = number;
            this.kind = kind;
            this.time = time;
        }
    }

    Settings loadSettings() {
        String password = "";
        String encrypted = prefs.getString("password", null);
        boolean remembered = false;
        if (encrypted != null) {
            try {
                password = decrypt(encrypted);
                remembered = true;
            } catch (GeneralSecurityException | java.io.IOException | IllegalArgumentException ignored) {
                // A replaced Android key requires the user to enter the password again.
            }
        }
        return new Settings(prefs.getString("server", ""), prefs.getString("user", ""),
            prefs.getString("authUser", ""), prefs.getString("transport", "udp"), password, remembered);
    }

    void saveSettings(SipAccount account, boolean remember) throws GeneralSecurityException, java.io.IOException {
        SharedPreferences.Editor editor = prefs.edit().putString("server", account.server)
            .putString("user", account.user).putString("authUser", account.authUser)
            .putString("transport", account.transport);
        if (remember) editor.putString("password", encrypt(account.password));
        else editor.remove("password");
        editor.apply();
    }

    List<Contact> contacts() {
        synchronized (lock) {
            return readContacts();
        }
    }

    void saveContact(Contact contact) {
        synchronized (lock) {
            List<Contact> contacts = readContacts();
            contacts.removeIf(item -> item.id.equals(contact.id));
            contacts.add(contact);
            writeContacts(contacts);
        }
    }

    void removeContact(String id) {
        synchronized (lock) {
            List<Contact> contacts = readContacts();
            contacts.removeIf(item -> item.id.equals(id));
            writeContacts(contacts);
        }
    }

    static Contact contact(String id, String name, String number) {
        if (name.trim().isEmpty()) throw new IllegalArgumentException("Enter a contact name.");
        SipAccount.dialAddress(number, "example.invalid", "udp");
        return new Contact(id == null ? UUID.randomUUID().toString() : id, name.trim(), number.trim());
    }

    private List<Contact> readContacts() {
        try {
            JSONArray array = new JSONArray(prefs.getString("contacts", "[]"));
            List<Contact> contacts = new ArrayList<>(array.length());
            for (int i = 0; i < array.length(); i++) {
                JSONObject row = array.getJSONObject(i);
                contacts.add(new Contact(row.getString("id"), row.getString("name"), row.getString("number")));
            }
            contacts.sort(Comparator.comparing(contact -> contact.name, String.CASE_INSENSITIVE_ORDER));
            return contacts;
        } catch (JSONException ex) {
            throw new IllegalStateException("Saved contacts could not be read.", ex);
        }
    }

    private void writeContacts(List<Contact> contacts) {
        try {
            JSONArray rows = new JSONArray();
            for (Contact contact : contacts)
                rows.put(new JSONObject().put("id", contact.id).put("name", contact.name).put("number", contact.number));
            prefs.edit().putString("contacts", rows.toString()).apply();
        } catch (JSONException ex) {
            throw new IllegalStateException("Contacts could not be saved.", ex);
        }
    }

    List<History> history() {
        synchronized (lock) {
            try {
                JSONArray array = new JSONArray(prefs.getString("history", "[]"));
                List<History> entries = new ArrayList<>(array.length());
                for (int i = 0; i < array.length(); i++) {
                    JSONObject row = array.getJSONObject(i);
                    entries.add(new History(row.getString("peer"), row.isNull("number") ? null : row.getString("number"),
                        row.getString("kind"), row.getLong("time")));
                }
                return entries;
            } catch (JSONException ex) {
                throw new IllegalStateException("Saved calls could not be read.", ex);
            }
        }
    }

    void addCall(History history) {
        synchronized (lock) {
            try {
                JSONArray previous = new JSONArray(prefs.getString("history", "[]"));
                JSONArray rows = new JSONArray().put(new JSONObject().put("peer", history.peer)
                    .put("number", history.number == null ? JSONObject.NULL : history.number)
                    .put("kind", history.kind).put("time", history.time));
                for (int i = 0; i < previous.length() && i < HISTORY_LIMIT - 1; i++)
                    rows.put(previous.getJSONObject(i));
                prefs.edit().putString("history", rows.toString()).apply();
            } catch (JSONException ex) {
                throw new IllegalStateException("The call could not be saved.", ex);
            }
        }
    }

    private static SecretKey key(boolean create) throws GeneralSecurityException, java.io.IOException {
        KeyStore keys = KeyStore.getInstance("AndroidKeyStore");
        keys.load(null);
        java.security.Key existing = keys.getKey(KEY_ALIAS, null);
        if (existing instanceof SecretKey) return (SecretKey) existing;
        if (!create) throw new GeneralSecurityException("The SIP password key is unavailable.");
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(KEY_ALIAS,
            KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build());
        return generator.generateKey();
    }

    private static String encrypt(String password) throws GeneralSecurityException, java.io.IOException {
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, key(true));
        byte[] clear = password.getBytes(StandardCharsets.UTF_8);
        try {
            return Base64.encodeToString(cipher.getIV(), Base64.NO_WRAP) + ":"
                + Base64.encodeToString(cipher.doFinal(clear), Base64.NO_WRAP);
        } finally {
            Arrays.fill(clear, (byte) 0);
        }
    }

    private static String decrypt(String stored) throws GeneralSecurityException, java.io.IOException {
        String[] fields = stored.split(":", 2);
        if (fields.length != 2) throw new GeneralSecurityException("The stored SIP password is invalid.");
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, key(false), new GCMParameterSpec(128, Base64.decode(fields[0], Base64.NO_WRAP)));
        byte[] clear = cipher.doFinal(Base64.decode(fields[1], Base64.NO_WRAP));
        try {
            return new String(clear, StandardCharsets.UTF_8);
        } finally {
            Arrays.fill(clear, (byte) 0);
        }
    }
}
