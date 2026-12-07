package com.cloudcoresoft.sipclient;

final class NativeSip {
    static {
        System.loadLibrary("cloudcore_sip_engine");
    }

    static native int run(String[] args);
    static native boolean isReady();
    static native void stop();

    private NativeSip() { }
}
