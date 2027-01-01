#include <winsock2.h>
#include <windows.h>
#include <libssh/libssh.h>
#include <libssh/server.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#if LIBSSH_VERSION_INT < SSH_VERSION_INT(0, 12, 2)
#error A libssh security release at least 0.12.2 is required.
#endif

#define API __declspec(dllexport)
typedef struct {
    ssh_bind binding;
    ssh_session session;
    ssh_channel channel;
    int keys_ready;
    int authenticated;
    int attempts;
    int mode;
    int allow_scp;
    int allow_password;
    char password[49];
    unsigned char peer_key[32];
    int has_peer_key;
    char command[4096];
} connection;

static INIT_ONCE initialization = INIT_ONCE_STATIC_INIT;
static BOOL CALLBACK init_library(PINIT_ONCE once, PVOID parameter, PVOID *context)
{
    (void)once; (void)parameter; (void)context;
    return ssh_version(SSH_VERSION_INT(0, 12, 2)) != NULL && ssh_init() == SSH_OK;
}
static int initialized(void)
{
    return InitOnceExecuteOnce(&initialization, init_library, NULL, NULL) != FALSE;
}
static int equal_bytes(const unsigned char *a, const unsigned char *b, size_t len)
{
    unsigned char diff = 0;
    for (size_t i = 0; i < len; ++i) diff |= a[i] ^ b[i];
    return diff == 0;
}
static int fingerprint(ssh_key key, unsigned char result[32])
{
    unsigned char *hash = NULL;
    size_t length = 0;
    if (ssh_get_publickey_hash(key, SSH_PUBLICKEY_HASH_SHA256, &hash, &length) != SSH_OK)
        return 0;
    int success = length == 32;
    if (success) memcpy(result, hash, 32);
    ssh_clean_pubkey_hash(&hash);
    return success;
}
API int mtdl_ssh_version(void)
{
    return initialized() ? 1 : 0;
}
API ssh_key mtdl_ssh_key(unsigned char result[32])
{
    ssh_key key = NULL, public_key = NULL;
    if (!initialized() || ssh_pki_generate(SSH_KEYTYPE_ED25519, 0, &key) != SSH_OK)
        return NULL;
    if (ssh_pki_export_privkey_to_pubkey(key, &public_key) != SSH_OK ||
        !fingerprint(public_key, result)) {
        ssh_key_free(public_key); ssh_key_free(key); return NULL;
    }
    ssh_key_free(public_key);
    return key;
}
API ssh_key mtdl_ssh_key_import(const char *pem, unsigned char result[32])
{
    ssh_key key = NULL, public_key = NULL;
    if (!initialized() || pem == NULL || ssh_pki_import_privkey_base64(pem, NULL, NULL, NULL, &key) != SSH_OK)
        return NULL;
    if (ssh_key_type(key) != SSH_KEYTYPE_RSA ||
        ssh_pki_export_privkey_to_pubkey(key, &public_key) != SSH_OK ||
        !fingerprint(public_key, result)) {
        ssh_key_free(public_key); ssh_key_free(key); return NULL;
    }
    ssh_key_free(public_key);
    return key;
}
API void mtdl_ssh_key_free(ssh_key key)
{
    ssh_key_free(key);
}
static SOCKET duplicate_socket(SOCKET original)
{
    WSAPROTOCOL_INFOW protocol;
    ZeroMemory(&protocol, sizeof(protocol));
    if (WSADuplicateSocketW(original, GetCurrentProcessId(), &protocol) != 0)
        return INVALID_SOCKET;
    return WSASocketW(FROM_PROTOCOL_INFO, FROM_PROTOCOL_INFO, FROM_PROTOCOL_INFO,
                      &protocol, 0, WSA_FLAG_OVERLAPPED | WSA_FLAG_NO_HANDLE_INHERIT);
}
static void destroy(connection *handle)
{
    if (handle == NULL) return;
    if (handle->channel != NULL) {
        ssh_channel_free(handle->channel);
    }
    if (handle->session != NULL) {
        ssh_disconnect(handle->session);
        ssh_free(handle->session);
    }
    if (handle->binding != NULL) ssh_bind_free(handle->binding);
    SecureZeroMemory(handle, sizeof(*handle));
    free(handle);
}
API connection *mtdl_ssh_open(uintptr_t socket, ssh_key host_key, const char *password,
                              const unsigned char *peer_key, int peer_key_length, int allow_scp, int allow_password)
{
    if (!initialized() || host_key == NULL || password == NULL || strlen(password) != 48 ||
        (peer_key_length != 0 && peer_key_length != 32) || (!allow_password && peer_key_length != 32)) return NULL;
    connection *handle = calloc(1, sizeof(*handle));
    if (handle == NULL) return NULL;
    memcpy(handle->password, password, 48);
    handle->allow_scp = allow_scp;
    handle->allow_password = allow_password;
    if (peer_key_length == 32 && peer_key != NULL) {
        memcpy(handle->peer_key, peer_key, 32); handle->has_peer_key = 1;
    }
    handle->binding = ssh_bind_new();
    handle->session = ssh_new();
    if (handle->binding == NULL || handle->session == NULL) goto fail;
    bool config = false;
    if (ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_PROCESS_CONFIG, &config) != SSH_OK ||
        ssh_options_set(handle->session, SSH_OPTIONS_PROCESS_CONFIG, &config) != SSH_OK ||
        ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_HOSTKEY_ALGORITHMS, ssh_key_type(host_key) == SSH_KEYTYPE_RSA ? "rsa-sha2-512,rsa-sha2-256" : "ssh-ed25519") != SSH_OK ||
        ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_KEY_EXCHANGE,
            "curve25519-sha256,curve25519-sha256@libssh.org,diffie-hellman-group14-sha256") != SSH_OK ||
        ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_CIPHERS_C_S,
            "chacha20-poly1305@openssh.com,aes256-gcm@openssh.com,aes128-gcm@openssh.com,aes256-ctr,aes128-ctr") != SSH_OK ||
        ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_CIPHERS_S_C,
            "chacha20-poly1305@openssh.com,aes256-gcm@openssh.com,aes128-gcm@openssh.com,aes256-ctr,aes128-ctr") != SSH_OK ||
        ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_HMAC_C_S,
            "hmac-sha2-256-etm@openssh.com,hmac-sha2-512-etm@openssh.com,hmac-sha2-256,hmac-sha2-512") != SSH_OK ||
        ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_HMAC_S_C,
            "hmac-sha2-256-etm@openssh.com,hmac-sha2-512-etm@openssh.com,hmac-sha2-256,hmac-sha2-512") != SSH_OK) goto fail;
    ssh_key copy = ssh_key_dup(host_key);
    if (copy == NULL) goto fail;
    if (ssh_bind_options_set(handle->binding, SSH_BIND_OPTIONS_IMPORT_KEY, copy) != SSH_OK) {
        ssh_key_free(copy); goto fail;
    }
    SOCKET duplicate = duplicate_socket((SOCKET)socket);
    if (duplicate == INVALID_SOCKET) goto fail;
    if (ssh_bind_accept_fd(handle->binding, handle->session, duplicate) != SSH_OK) {
        if (ssh_get_fd(handle->session) != duplicate) closesocket(duplicate);
        goto fail;
    }
    ssh_set_blocking(handle->session, 0);
    ssh_set_auth_methods(handle->session, (handle->allow_password ? SSH_AUTH_METHOD_PASSWORD : 0) |
        (handle->has_peer_key ? SSH_AUTH_METHOD_PUBLICKEY : 0));
    return handle;
fail:
    destroy(handle);
    return NULL;
}
static int auth(connection *handle, ssh_message message)
{
    const char *user = ssh_message_auth_user(message);
    int subtype = ssh_message_subtype(message);
    int methods = (handle->allow_password ? SSH_AUTH_METHOD_PASSWORD : 0) | (handle->has_peer_key ? SSH_AUTH_METHOD_PUBLICKEY : 0);
    if (user != NULL && strcmp(user, "mtdl") == 0 && !handle->authenticated) {
        if (subtype == SSH_AUTH_METHOD_PASSWORD && handle->allow_password) {
            const char *value = ssh_message_auth_password(message);
            if (value != NULL && strnlen(value, 49) == 48 &&
                equal_bytes((const unsigned char *)value, (const unsigned char *)handle->password, 48)) {
                if (ssh_message_auth_reply_success(message, 0) != SSH_OK) return -1;
                handle->authenticated = 1; return 0;
            }
        } else if (subtype == SSH_AUTH_METHOD_PUBLICKEY && handle->has_peer_key) {
            ssh_key key = ssh_message_auth_pubkey(message);
            unsigned char actual[32];
            if (key != NULL && fingerprint(key, actual) && equal_bytes(actual, handle->peer_key, 32)) {
                enum ssh_publickey_state_e state = ssh_message_auth_publickey_state(message);
                if (state == SSH_PUBLICKEY_STATE_NONE) return ssh_message_auth_reply_pk_ok_simple(message) == SSH_OK ? 0 : -1;
                if (state == SSH_PUBLICKEY_STATE_VALID) {
                    if (ssh_message_auth_reply_success(message, 0) != SSH_OK) return -1;
                    handle->authenticated = 1; return 0;
                }
            }
        }
    }
    ssh_message_auth_set_methods(message, methods);
    ssh_message_reply_default(message);
    if (subtype != SSH_AUTH_METHOD_NONE && ++handle->attempts >= 6) return -1;
    return 0;
}
API int mtdl_ssh_step(connection *handle, char *command, int capacity, int *authenticated)
{
    if (handle == NULL || authenticated == NULL || capacity < 4096 || command == NULL) return -1;
    *authenticated = handle->authenticated;
    if (!handle->keys_ready) {
        int result = ssh_handle_key_exchange(handle->session);
        if (result == SSH_AGAIN) return 0;
        if (result != SSH_OK) return -1;
        handle->keys_ready = 1;
    }
    for (int i = 0; i < 16; ++i) {
        ssh_message message = ssh_message_get(handle->session);
        if (message == NULL) return ssh_is_connected(handle->session) ? 0 : -1;
        int type = ssh_message_type(message), subtype = ssh_message_subtype(message), success = 0;
        if (type == SSH_REQUEST_AUTH) success = auth(handle, message);
        else if (type == SSH_REQUEST_SERVICE) {
            const char *service = ssh_message_service_service(message);
            if (service != NULL && (strcmp(service, "ssh-userauth") == 0 ||
                (handle->authenticated && strcmp(service, "ssh-connection") == 0)))
                success = ssh_message_service_reply_success(message);
            else ssh_message_reply_default(message);
        } else if (handle->authenticated && type == SSH_REQUEST_CHANNEL_OPEN &&
                   subtype == SSH_CHANNEL_SESSION && handle->channel == NULL) {
            handle->channel = ssh_message_channel_request_open_reply_accept(message);
            if (handle->channel == NULL) success = -1;
        } else if (handle->authenticated && type == SSH_REQUEST_CHANNEL && handle->channel != NULL &&
                   ssh_message_channel_request_channel(message) == handle->channel && handle->mode == 0) {
            if (subtype == SSH_CHANNEL_REQUEST_SUBSYSTEM) {
                const char *name = ssh_message_channel_request_subsystem(message);
                if (name != NULL && strcmp(name, "sftp") == 0) handle->mode = 1;
            } else if (subtype == SSH_CHANNEL_REQUEST_EXEC && handle->allow_scp) {
                const char *text = ssh_message_channel_request_command(message);
                if (text != NULL && strncmp(text, "scp ", 4) == 0 && strnlen(text, sizeof(handle->command)) < sizeof(handle->command)) {
                    strcpy(handle->command, text); handle->mode = 2;
                }
            }
            if (handle->mode != 0) success = ssh_message_channel_request_reply_success(message);
            else ssh_message_reply_default(message);
        } else ssh_message_reply_default(message);
        ssh_message_free(message);
        *authenticated = handle->authenticated;
        if (success != SSH_OK) return -1;
        if (handle->mode != 0) {
            memcpy(command, handle->command, sizeof(handle->command));
            return handle->mode;
        }
    }
    return 0;
}
API int mtdl_ssh_read(connection *handle, unsigned char *bytes, int length)
{
    if (handle == NULL || handle->mode == 0 || length < 1 || length > 262144) return -1;
    for (int i = 0; i < 8; ++i) {
        ssh_message extra = ssh_message_get(handle->session);
        if (extra == NULL) break;
        ssh_message_reply_default(extra);
        ssh_message_free(extra);
    }
    int result = ssh_channel_read_nonblocking(handle->channel, bytes, (uint32_t)length, 0);
    if (result == SSH_EOF || (result == 0 && ssh_channel_is_eof(handle->channel))) return 0;
    if (result == 0 || result == SSH_AGAIN) return -2;
    return result < 0 ? -1 : result;
}
API int mtdl_ssh_write(connection *handle, const unsigned char *bytes, int length)
{
    if (handle == NULL || handle->mode == 0 || length < 1 || length > 262144) return -1;
    int result = ssh_channel_write(handle->channel, bytes, (uint32_t)length);
    if (result == SSH_AGAIN || result == 0) return -2;
    return result < 0 ? -1 : result;
}
API void mtdl_ssh_finish(connection *handle, int status)
{
    if (handle == NULL || handle->channel == NULL || !ssh_is_connected(handle->session)) return;
    ssh_channel_request_send_exit_status(handle->channel, status);
    ssh_channel_send_eof(handle->channel);
    ssh_channel_close(handle->channel);
    ssh_blocking_flush(handle->session, 1000);
}
API void mtdl_ssh_close(connection *handle)
{
    destroy(handle);
}
