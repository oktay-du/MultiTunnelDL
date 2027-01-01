/* SPDX-License-Identifier: MIT */
/* Separate giFT-FastTrack codec process. Only byte buffers cross the pipes. */
#include <stdint.h>
#include <stdio.h>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

#include "fst_crypt.h"

enum {
    MAX_PAYLOAD = 65535,
    KEY_OFFER = 1,
    KEY_REPLY = 2,
    ENCODE = 3,
    DECODE = 4
};

static uint32_t load32(const unsigned char *bytes)
{
    return (uint32_t)bytes[0] | ((uint32_t)bytes[1] << 8) |
           ((uint32_t)bytes[2] << 16) | ((uint32_t)bytes[3] << 24);
}

static void store32(unsigned char *bytes, uint32_t value)
{
    for (int index = 0; index < 4; ++index) {
        bytes[index] = (unsigned char)(value >> (8 * index));
    }
}

static int reply(unsigned char status, const unsigned char *data, uint32_t size)
{
    unsigned char header[5] = { status, 0, 0, 0, 0 };
    store32(header + 1, size);
    return fwrite(header, 1, sizeof(header), stdout) == sizeof(header) &&
           (size == 0 || fwrite(data, 1, size, stdout) == size) &&
           fflush(stdout) == 0;
}

int main(void)
{
    static unsigned char payload[MAX_PAYLOAD];
    FSTCipher send = { 0 }, receive = { 0 };
    uint32_t local_seed = 0;
    int offered = 0, ready = 0;
#ifdef _WIN32
    if (_setmode(_fileno(stdin), _O_BINARY) < 0 ||
        _setmode(_fileno(stdout), _O_BINARY) < 0) {
        return 1;
    }
#endif
    if (fwrite("MTDLFT1", 1, 7, stdout) != 7 || fflush(stdout) != 0) {
        return 1;
    }

    for (;;) {
        unsigned char header[5];
        size_t received = fread(header, 1, sizeof(header), stdin);
        if (received == 0 && feof(stdin)) {
            return 0;
        }
        if (received != sizeof(header)) {
            return 1;
        }
        uint32_t size = load32(header + 1);
        if (size > MAX_PAYLOAD || fread(payload, 1, size, stdin) != size) {
            return 1;
        }

        switch (header[0]) {
        case KEY_OFFER:
            if (offered || size != 4) {
                return 1;
            }
            local_seed = load32(payload);
            store32(payload, fst_cipher_mangle_enc_type(local_seed, 0x29));
            offered = 1;
            break;
        case KEY_REPLY: {
            if (!offered || ready || size != 8) {
                return 1;
            }
            uint32_t remote_seed = load32(payload);
            uint32_t mode = fst_cipher_mangle_enc_type(remote_seed, load32(payload + 4));
            const uint32_t supported = 0xbb;
            if ((mode & ~supported) != 0 ||
                !fst_cipher_init(&send, local_seed ^ remote_seed, mode) ||
                !fst_cipher_init(&receive, remote_seed, mode)) {
                return reply(1, NULL, 0) ? 0 : 1;
            }
            ready = 1;
            store32(payload, mode);
            size = 4;
            break;
        }
        case ENCODE:
        case DECODE:
            if (!ready) {
                return 1;
            }
            fst_cipher_crypt(header[0] == ENCODE ? &send : &receive, payload, (int)size);
            break;
        default:
            return 1;
        }
        if (!reply(0, payload, size)) {
            return 1;
        }
    }
}
