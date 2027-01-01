#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <memory>
#include <ogg/ogg.h>
#include <opus/opus.h>
#include <vorbis/codec.h>

namespace {
constexpr int maxPayload = 1024 * 1024;
constexpr int maxOggPage = 65307;

uint32_t little32(const uint8_t* data)
{
    return uint32_t(data[0]) | (uint32_t(data[1]) << 8) |
           (uint32_t(data[2]) << 16) | (uint32_t(data[3]) << 24);
}

uint16_t little16(const uint8_t* data)
{
    return uint16_t(data[0] | (uint16_t(data[1]) << 8));
}

struct Decoder {
    int rate = 0, channels = 0;
    OpusDecoder* opus = nullptr;
    ogg_sync_state sync{};
    ogg_stream_state stream{};
    vorbis_info info{};
    vorbis_comment comment{};
    vorbis_dsp_state dsp{};
    vorbis_block block{};
    bool synced = false, streamed = false, initialized = false, synthesizing = false, blockReady = false;
    ogg_int64_t granule = -1;
    int serial = 0;

    ~Decoder()
    {
        if (opus) opus_decoder_destroy(opus);
        if (blockReady) vorbis_block_clear(&block);
        if (synthesizing) vorbis_dsp_clear(&dsp);
        if (streamed) ogg_stream_clear(&stream);
        if (initialized) {
            vorbis_comment_clear(&comment);
            vorbis_info_clear(&info);
        }
        if (synced) ogg_sync_clear(&sync);
    }

    bool feed(const uint8_t* data, int length)
    {
        if (!data || length <= 0 || length > maxPayload) return false;
        if (sync.fill - sync.returned > maxOggPage) return false;
        char* buffer = ogg_sync_buffer(&sync, length);
        if (!buffer) return false;
        std::memcpy(buffer, data, length);
        return ogg_sync_wrote(&sync, length) == 0;
    }

    bool openOpus(const uint8_t* header, int length)
    {
        // Snapcast's OPUS identifier is a little-endian integer, not a literal four-character string.
        if (length != 12 || little32(header) != 0x4f505553 || little16(header + 8) != 16) return false;
        uint32_t hz = little32(header + 4);
        if (hz != 8000 && hz != 12000 && hz != 16000 && hz != 24000 && hz != 48000) return false;
        rate = int(hz);
        channels = little16(header + 10);
        if (channels < 1 || channels > 2) return false;
        int error = 0;
        opus = opus_decoder_create(rate, channels, &error);
        return opus && error == OPUS_OK;
    }

    bool openVorbis(const uint8_t* header, int length)
    {
        if (ogg_sync_init(&sync) != 0) return false;
        synced = true;
        if (!feed(header, length)) return false;
        vorbis_info_init(&info);
        vorbis_comment_init(&comment);
        initialized = true;
        int count = 0;
        ogg_page page{};
        int result;
        while ((result = ogg_sync_pageout(&sync, &page)) == 1) {
            if (!streamed) {
                if (!ogg_page_bos(&page)) return false;
                serial = ogg_page_serialno(&page);
                if (ogg_stream_init(&stream, serial) != 0) return false;
                streamed = true;
            }
            if (ogg_page_serialno(&page) != serial || ogg_stream_pagein(&stream, &page) != 0) return false;
            ogg_packet packet{};
            int packetResult;
            while ((packetResult = ogg_stream_packetout(&stream, &packet)) == 1) {
                if (count == 3 || vorbis_synthesis_headerin(&info, &comment, &packet) != 0) return false;
                ++count;
                if (count == 1 && (info.rate < 8000 || info.rate > 192000 || info.channels < 1 || info.channels > 8))
                    return false;
            }
            if (packetResult < 0) return false;
        }
        if (result < 0 || count != 3 || sync.fill != sync.returned) return false;
        rate = int(info.rate);
        channels = info.channels;
        if (vorbis_synthesis_init(&dsp, &info) != 0) return false;
        synthesizing = true;
        blockReady = vorbis_block_init(&dsp, &block) == 0;
        return blockReady;
    }

    int decodeVorbis(const uint8_t* data, int length, int16_t* output, int capacity, int* offset)
    {
        if (!feed(data, length)) return -1;
        int frames = 0;
        ogg_int64_t previous = granule;
        // Vorbis channel order differs from the Windows PCM speaker order.
        static constexpr int channelMap[8][8] = {
            {0}, {0, 1}, {0, 2, 1}, {0, 1, 2, 3},
            {0, 2, 1, 3, 4}, {0, 2, 1, 5, 3, 4},
            {0, 2, 1, 6, 5, 3, 4}, {0, 2, 1, 7, 5, 6, 3, 4}
        };
        ogg_page page{};
        int result;
        while ((result = ogg_sync_pageout(&sync, &page)) == 1) {
            if (ogg_page_serialno(&page) != serial || ogg_page_bos(&page) || ogg_stream_pagein(&stream, &page) != 0)
                return -1;
            ogg_packet packet{};
            int packetResult;
            while ((packetResult = ogg_stream_packetout(&stream, &packet)) != 0) {
                if (packetResult < 0) {
                    // A live client can join after the stream's first media page.
                    if (vorbis_synthesis_restart(&dsp) != 0) return -1;
                    previous = -1;
                    frames = 0;
                    continue;
                }
                if (vorbis_synthesis(&block, &packet) != 0 || vorbis_synthesis_blockin(&dsp, &block) != 0) return -1;
                float** pcm = nullptr;
                int count = vorbis_synthesis_pcmout(&dsp, &pcm);
                if (count < 0 || count > capacity - frames) return -1;
                for (int i = 0; i < count; ++i) {
                    for (int channel = 0; channel < channels; ++channel) {
                        float value = pcm[channelMap[channels - 1][channel]][i];
                        if (!std::isfinite(value)) return -1;
                        output[(frames + i) * channels + channel] =
                            int16_t(std::lround(std::clamp(value, -1.0f, 32767.0f / 32768.0f) * 32768.0f));
                    }
                }
                if (vorbis_synthesis_read(&dsp, count) != 0) return -1;
                frames += count;
            }
            auto position = ogg_page_granulepos(&page);
            if (position >= 0) granule = position;
        }
        if (result < 0 || sync.fill - sync.returned > maxOggPage) return -1;
        if (previous >= 0 && granule >= previous && granule - previous <= capacity && granule - previous > frames)
            *offset = int(granule - previous - frames);
        return frames;
    }
};
}

extern "C" __declspec(dllexport) int __cdecl mtdl_snap_codec_version()
{
    return 1;
}

extern "C" __declspec(dllexport) Decoder* __cdecl mtdl_snap_codec_open(
    int kind, const uint8_t* header, int length, int* rate, int* channels)
{
    if (!header || !rate || !channels || length <= 0 || length > maxPayload) return nullptr;
    try {
        auto decoder = std::make_unique<Decoder>();
        bool valid = kind == 1 ? decoder->openOpus(header, length) :
                     kind == 2 && decoder->openVorbis(header, length);
        if (!valid) return nullptr;
        *rate = decoder->rate;
        *channels = decoder->channels;
        return decoder.release();
    } catch (...) {
        return nullptr;
    }
}

extern "C" __declspec(dllexport) int __cdecl mtdl_snap_codec_decode(
    Decoder* decoder, const uint8_t* data, int length, int16_t* output, int capacity, int* offset)
{
    if (!decoder || !data || !output || !offset || length <= 0 || length > maxPayload ||
        capacity <= 0 || capacity > 2 * decoder->rate) return -1;
    *offset = 0;
    try {
        if (decoder->opus)
            return opus_decode(decoder->opus, data, length, output, capacity, 0);
        return decoder->decodeVorbis(data, length, output, capacity, offset);
    } catch (...) {
        return -1;
    }
}

extern "C" __declspec(dllexport) void __cdecl mtdl_snap_codec_close(Decoder* decoder)
{
    delete decoder;
}

#include <vorbis/vorbisenc.h>
#include <vector>

namespace {
constexpr int encodeLimit = 60000;
struct StreamEncoder {
    OpusEncoder* opus = nullptr;
    vorbis_info info{};
    vorbis_comment comment{};
    vorbis_dsp_state dsp{};
    vorbis_block block{};
    ogg_stream_state stream{};
    bool infoReady = false, commentReady = false, dspReady = false, blockReady = false, streamReady = false;
    bool ended = false;
    int64_t position = 0;
    std::vector<uint8_t> pending;
    ~StreamEncoder()
    {
        if (opus) opus_encoder_destroy(opus);
        if (streamReady) ogg_stream_clear(&stream);
        if (blockReady) vorbis_block_clear(&block);
        if (dspReady) vorbis_dsp_clear(&dsp);
        if (commentReady) vorbis_comment_clear(&comment);
        if (infoReady) vorbis_info_clear(&info);
    }
    bool page(ogg_page const& value)
    {
        if (value.header_len < 0 || value.body_len < 0 ||
            pending.size() + size_t(value.header_len) + size_t(value.body_len) > encodeLimit) return false;
        pending.insert(pending.end(), value.header, value.header + value.header_len);
        pending.insert(pending.end(), value.body, value.body + value.body_len);
        return true;
    }
    bool openOpus(int bitrate, int complexity)
    {
        if (bitrate < 6000 || bitrate > 512000 || complexity < 0 || complexity > 10) return false;
        int error = 0;
        opus = opus_encoder_create(48000, 2, OPUS_APPLICATION_AUDIO, &error);
        if (!opus || error != OPUS_OK ||
            opus_encoder_ctl(opus, OPUS_SET_BITRATE(bitrate)) != OPUS_OK ||
            opus_encoder_ctl(opus, OPUS_SET_COMPLEXITY(complexity)) != OPUS_OK ||
            opus_encoder_ctl(opus, OPUS_SET_VBR(1)) != OPUS_OK) return false;
        // ID_OPUS, 48 kHz, 16-bit stereo in Snapcast's little-endian header.
        pending = {0x53,0x55,0x50,0x4f,0x80,0xbb,0x00,0x00,0x10,0x00,0x02,0x00};
        return true;
    }
    bool openVorbis(float quality, int serial)
    {
        if (!std::isfinite(quality) || quality < -0.1f || quality > 1.0f) return false;
        vorbis_info_init(&info);infoReady = true;
        if (vorbis_encode_init_vbr(&info, 2, 48000, quality) != 0) return false;
        vorbis_comment_init(&comment);commentReady = true;
        if (vorbis_analysis_init(&dsp, &info) != 0) return false;
        dspReady = true;
        if (vorbis_block_init(&dsp, &block) != 0) return false;
        blockReady = true;
        if (ogg_stream_init(&stream, serial) != 0) return false;
        streamReady = true;
        ogg_packet identification{}, comments{}, setup{};
        if (vorbis_analysis_headerout(&dsp, &comment, &identification, &comments, &setup) != 0 ||
            ogg_stream_packetin(&stream, &identification) != 0 ||
            ogg_stream_packetin(&stream, &comments) != 0 ||
            ogg_stream_packetin(&stream, &setup) != 0) return false;
        ogg_page value{};
        while (ogg_stream_flush(&stream, &value) == 1) if (!page(value)) return false;
        return !pending.empty();
    }
    int encode(const int16_t* pcm, int frames, uint8_t* output, int capacity, int64_t* start, int* duration)
    {
        *start = position;*duration = 0;
        if (ended || frames < 0 || frames > 960 || (frames > 0 && !pcm)) return -1;
        if (opus) {
            if (frames == 0) { ended = true;return 0; }
            int16_t padded[1920]{};
            std::copy_n(pcm, frames * 2, padded);
            int bytes = opus_encode(opus, padded, 960, output, capacity);
            if (bytes < 0) return -1;
            *duration = 960;position += 960;
            return bytes;
        }
        if (frames > 0) {
            float** samples = vorbis_analysis_buffer(&dsp, frames);
            if (!samples) return -1;
            for (int i = 0; i < frames; ++i) {
                samples[0][i] = pcm[2*i] / 32768.0f;
                samples[1][i] = pcm[2*i+1] / 32768.0f;
            }
        }
        if (vorbis_analysis_wrote(&dsp, frames) != 0) return -1;
        int64_t latest = position;
        int blockResult;
        while ((blockResult = vorbis_analysis_blockout(&dsp, &block)) == 1) {
            if (vorbis_analysis(&block, nullptr) != 0 || vorbis_bitrate_addblock(&block) != 0) return -1;
            ogg_packet packet{};
            int packetResult;
            while ((packetResult = vorbis_bitrate_flushpacket(&dsp, &packet)) == 1) {
                if (ogg_stream_packetin(&stream, &packet) != 0) return -1;
                ogg_page value{};
                while (ogg_stream_flush(&stream, &value) == 1) {
                    if (!page(value)) return -1;
                    auto granule = ogg_page_granulepos(&value);
                    if (granule >= latest) latest = granule;
                }
            }
            if (packetResult < 0) return -1;
        }
        if (blockResult < 0 || latest - position > 96000) return -1;
        if (frames == 0) ended = true;
        if (latest == position && !ended) return 0;
        if (pending.empty()) return 0;
        if (pending.size() > size_t(capacity)) return -1;
        int bytes = int(pending.size());
        std::copy(pending.begin(), pending.end(), output);pending.clear();
        *duration = int(latest - position);position = latest;
        return bytes;
    }
};
}

extern "C" __declspec(dllexport) StreamEncoder* __cdecl mtdl_snap_encoder_open(
    int kind, int bitrate, int complexity, float quality, int serial, uint8_t* header, int capacity, int* length)
{
    if (!header || !length || capacity < 12 || capacity > encodeLimit) return nullptr;
    try {
        auto encoder = std::make_unique<StreamEncoder>();
        bool success = kind == 1 ? encoder->openOpus(bitrate, complexity) : kind == 2 && encoder->openVorbis(quality, serial);
        if (!success || encoder->pending.size() > size_t(capacity)) return nullptr;
        *length = int(encoder->pending.size());
        std::copy(encoder->pending.begin(), encoder->pending.end(), header);encoder->pending.clear();
        return encoder.release();
    } catch (...) { return nullptr; }
}
extern "C" __declspec(dllexport) int __cdecl mtdl_snap_encoder_encode(
    StreamEncoder* encoder, const int16_t* pcm, int frames, uint8_t* output, int capacity, int64_t* start, int* duration)
{
    if (!encoder || !output || capacity <= 0 || capacity > encodeLimit || !start || !duration) return -1;
    try { return encoder->encode(pcm, frames, output, capacity, start, duration); }
    catch (...) { return -1; }
}
extern "C" __declspec(dllexport) void __cdecl mtdl_snap_encoder_close(StreamEncoder* encoder)
{
    delete encoder;
}
