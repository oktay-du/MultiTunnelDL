// Local receiver-side bridge to an explicitly supplied RPiPlay source tree.
// This program exchanges bounded live-session frames over stdin/stdout.
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <fcntl.h>
#include <io.h>
#include <windows.h>
#include "fairplay.h"

static int read_frame(unsigned char kind, unsigned char *data, unsigned length)
{
    unsigned char header[5];
    if (fread(header, 1, sizeof(header), stdin) != sizeof(header)) return 0;
    uint32_t size = (uint32_t)header[1] | ((uint32_t)header[2] << 8) |
        ((uint32_t)header[3] << 16) | ((uint32_t)header[4] << 24);
    return header[0] == kind && size == length &&
        fread(data, 1, length, stdin) == length;
}
static int write_frame(FILE *output, unsigned char kind, const unsigned char *data, unsigned length)
{
    unsigned char header[5] = {kind, (unsigned char)length, (unsigned char)(length >> 8),
        (unsigned char)(length >> 16), (unsigned char)(length >> 24)};
    return fwrite(header, 1, sizeof(header), output) == sizeof(header) &&
        fwrite(data, 1, length, output) == length && fflush(output) == 0;
}
static int record(const unsigned char *data, unsigned char kind, unsigned length)
{
    return length >= 12 && memcmp(data, "FPLY", 4) == 0 &&
        data[4] == 3 && data[5] == 1 && data[6] == kind && data[7] == 0 &&
        data[8] == 0 && data[9] == 0 && data[10] == 0 && data[11] == length - 12;
}
int main(void)
{
    if (_setmode(_fileno(stdin), _O_BINARY) < 0 || _setmode(_fileno(stdout), _O_BINARY) < 0) return 1;
    int output_fd = _dup(_fileno(stdout));
    if (output_fd < 0) return 1;
    FILE *output = _fdopen(output_fd, "wb");
    if (!output) { _close(output_fd); return 1; }
    // Keep library diagnostics out of the binary control channel.
    if (_dup2(_fileno(stderr), _fileno(stdout)) != 0) { fclose(output); return 1; }
    fairplay_t *fp = fairplay_init(NULL);
    if (!fp) { fclose(output); return 1; }
    unsigned char request[164] = {0}, response[142] = {0};
    unsigned char wrapped[72] = {0}, key[16] = {0};
    int success = read_frame(1, request, 16) && record(request, 1, 16) &&
        request[14] <= 3 && fairplay_setup(fp, request, response) == 0 &&
        record(response, 2, 142) && write_frame(output, 2, response, 142) &&
        read_frame(3, request, 164) && record(request, 3, 164) &&
        fairplay_handshake(fp, request, response) == 0 &&
        record(response, 4, 32) && write_frame(output, 4, response, 32) &&
        read_frame(5, wrapped, 72) && fairplay_decrypt(fp, wrapped, key) == 0 &&
        write_frame(output, 6, key, 16);
    SecureZeroMemory(request, sizeof(request));SecureZeroMemory(response, sizeof(response));
    SecureZeroMemory(wrapped, sizeof(wrapped));SecureZeroMemory(key, sizeof(key));
    fairplay_destroy(fp);
    fclose(output);
    return success ? 0 : 1;
}
