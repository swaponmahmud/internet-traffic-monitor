#include <android/log.h>
#include <errno.h>
#include <jni.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdbool.h>
#include <string.h>
#include <re.h>
#include <baresip.h>

/* Implemented in the authenticated control module. */
bool cloudcore_ctrl_is_bound(void);

static pthread_mutex_t lifecycle = PTHREAD_MUTEX_INITIALIZER;
static struct mqueue *stop_queue;
static bool running;
static bool stop_requested;
static atomic_bool ready;

static void cancel_loop(void *arg)
{
    bool *graceful = arg;
    *graceful = true;
    re_cancel();
}

static void stop_on_engine_thread(int id, void *data, void *arg)
{
    (void)id;
    (void)data;
    (void)arg;
    re_cancel();
}

static int run_engine(const char *config, const char *sounds, const char *software)
{
    struct mqueue *queue = NULL;
    struct config *runtime_config = NULL;
    struct config previous_config;
    bool initialized = false;
    bool app_initialized = false;
    bool ua_initialized = false;
    bool graceful = false;
    const char *stage = "libre_init";
    int error;

    pthread_mutex_lock(&lifecycle);
    if (running) {
        pthread_mutex_unlock(&lifecycle);
        return EALREADY;
    }
    running = true;
    stop_requested = false;
    pthread_mutex_unlock(&lifecycle);

    error = libre_init();
    if (error)
        goto out;
    initialized = true;

    stage = "config";
    runtime_config = conf_config();
    previous_config = *runtime_config;
    error = conf_path_set(config);
    if (!error)
        error = conf_configure();
    if (error)
        goto out;

    stage = "async workers";
    error = re_thread_async_init(4);
    if (error)
        goto out;

    stage = "baresip_init";
    app_initialized = true;
    error = baresip_init(runtime_config);
    if (error)
        goto out;
    play_set_path(baresip_player(), sounds);

    stage = "sip transports";
    error = ua_init(software, true, true, true);
    if (error)
        goto out;
    ua_initialized = true;
    uag_set_exit_handler(cancel_loop, &graceful);

    stage = "modules";
    error = conf_modules();
    if (!error && (!cloudcore_ctrl_is_bound() || !list_count(baresip_aucodecl()) ||
                   !list_count(baresip_auplayl()) || !list_count(baresip_ausrcl())))
        error = ENODEV;
    if (error)
        goto out;

    stage = "stop queue";
    error = mqueue_alloc(&queue, stop_on_engine_thread, NULL);
    if (error)
        goto out;

    pthread_mutex_lock(&lifecycle);
    if (stop_requested) {
        error = ECANCELED;
    } else {
        stop_queue = queue;
        atomic_store(&ready, true);
    }
    pthread_mutex_unlock(&lifecycle);
    if (error)
        goto out;

    stage = "event loop";
    error = re_main(NULL);

out:
    pthread_mutex_lock(&lifecycle);
    atomic_store(&ready, false);
    stop_queue = NULL;
    pthread_mutex_unlock(&lifecycle);

    if (error && error != ECANCELED)
        __android_log_print(ANDROID_LOG_WARN, "CloudCoreSip", "Native SIP %s failed: %d", stage, error);

    mem_deref(queue);
    if (ua_initialized) {
        uag_set_exit_handler(NULL, NULL);
        if (!graceful)
            ua_stop_all(true);
        ua_close();
    }
    if (app_initialized) {
        module_app_unload();
        baresip_close();
        mod_close();
    }
    if (initialized) {
        conf_close();
        *runtime_config = previous_config;
        re_thread_async_close();
        libre_close();
    }

    pthread_mutex_lock(&lifecycle);
    running = false;
    stop_requested = false;
    pthread_mutex_unlock(&lifecycle);
    return error;
}

JNIEXPORT jint JNICALL
Java_com_cloudcoresoft_sipclient_NativeSip_run(JNIEnv *env, jclass cls, jobjectArray args)
{
    const char *config = NULL;
    const char *sounds = NULL;
    const char *software = "CloudCore SIP Client Android";
    const char *values[8] = {0};
    jstring strings[8] = {0};
    jsize size;
    jint result = EINVAL;
    (void)cls;

    if (!args)
        return result;
    size = (*env)->GetArrayLength(env, args);
    if (size < 1 || size > (jsize)(sizeof(values) / sizeof(*values)))
        return result;

    for (jsize index = 0; index < size; ++index) {
        strings[index] = (jstring)(*env)->GetObjectArrayElement(env, args, index);
        if (!strings[index])
            goto out;
        values[index] = (*env)->GetStringUTFChars(env, strings[index], NULL);
        if (!values[index])
            goto out;
    }

    for (jsize index = values[0][0] == '-' ? 0 : 1; index < size; ++index) {
        const char *option = values[index];
        if (strcmp(option, "-c") == 0)
            continue;
        if (++index >= size)
            goto out;
        if (strcmp(option, "-f") == 0)
            config = values[index];
        else if (strcmp(option, "-p") == 0)
            sounds = values[index];
        else if (strcmp(option, "-a") == 0)
            software = values[index];
        else
            goto out;
    }

    if (config && config[0] == '/' && sounds && sounds[0] == '/')
        result = run_engine(config, sounds, software);

out:
    for (jsize index = 0; index < size; ++index) {
        if (values[index])
            (*env)->ReleaseStringUTFChars(env, strings[index], values[index]);
        if (strings[index])
            (*env)->DeleteLocalRef(env, strings[index]);
    }
    return result;
}

JNIEXPORT jboolean JNICALL
Java_com_cloudcoresoft_sipclient_NativeSip_isReady(JNIEnv *env, jclass cls)
{
    (void)env;
    (void)cls;
    return atomic_load(&ready) ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT void JNICALL
Java_com_cloudcoresoft_sipclient_NativeSip_stop(JNIEnv *env, jclass cls)
{
    (void)env;
    (void)cls;
    pthread_mutex_lock(&lifecycle);
    if (running) {
        stop_requested = true;
        if (stop_queue)
            (void)mqueue_push(stop_queue, 0, NULL);
    }
    pthread_mutex_unlock(&lifecycle);
}
