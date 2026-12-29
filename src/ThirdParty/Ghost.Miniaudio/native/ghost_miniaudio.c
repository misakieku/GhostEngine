#define STB_VORBIS_HEADER_ONLY
#include "stb_vorbis.c"

#define MINIAUDIO_IMPLEMENTATION
#include "miniaudio.h"

#undef STB_VORBIS_HEADER_ONLY
#include "stb_vorbis.c"

#include "ghost_miniaudio.h"

#include <math.h>
#include <stdlib.h>
#include <string.h>

#define GM_MAX_BUSES 8

typedef struct gm_limiter_node
{
    ma_node_base base;
    float ceiling;
    float release_coeff;
    float envelope;
    ma_uint32 channels;
    int32_t enabled;
} gm_limiter_node;

static void gm_limiter_process_pcm_frames(ma_node* p_node, const float** pp_frames_in, ma_uint32* p_frame_count_in, float** pp_frames_out, ma_uint32* p_frame_count_out)
{
    gm_limiter_node* node = (gm_limiter_node*)p_node;
    const float* p_in = pp_frames_in[0];
    float* p_out = pp_frames_out[0];
    ma_uint32 frames = *p_frame_count_out;
    ma_uint32 channels = node->channels;

    if (!p_in || !p_out)
    {
        return;
    }

    if (!node->enabled)
    {
        memcpy(p_out, p_in, (size_t)frames * channels * sizeof(float));
        *p_frame_count_in = frames;
        return;
    }

    float ceiling = node->ceiling;
    float env = node->envelope;
    float rel = node->release_coeff;

    for (ma_uint32 f = 0; f < frames; f++)
    {
        float peak = 0.0f;
        ma_uint32 base = f * channels;
        for (ma_uint32 c = 0; c < channels; c++)
        {
            float a = fabsf(p_in[base + c]);
            if (a > peak)
            {
                peak = a;
            }
        }

        if (peak > env)
        {
            env = peak;
        }
        else
        {
            env = peak + (env - peak) * rel;
        }

        float gain = (env > ceiling && env > 1e-6f) ? (ceiling / env) : 1.0f;
        for (ma_uint32 c = 0; c < channels; c++)
        {
            p_out[base + c] = p_in[base + c] * gain;
        }
    }

    node->envelope = env;
    *p_frame_count_in = frames;
}

static ma_node_vtable g_gm_limiter_vtable = {
    gm_limiter_process_pcm_frames,
    NULL,
    1,
    1,
    0
};

typedef struct gm_bus
{
    ma_sound_group group;
    ma_loshelf_node eq_low;
    ma_peak_node eq_mid;
    ma_hishelf_node eq_high;
    ma_lpf_node lpf;
    int32_t initialized;
    int32_t has_eq;
    int32_t has_lpf;
    float volume;
    int32_t paused;
} gm_bus;

struct gm_engine
{
    ma_engine engine;
    gm_limiter_node limiter;
    int32_t has_limiter;
    gm_bus buses[GM_MAX_BUSES];
    int32_t bus_count;
    ma_uint32 sample_rate;
    ma_uint32 channels;
};

struct gm_sound
{
    gm_engine* owner;
    ma_decoder decoder;
    ma_audio_buffer pcm_buffer;
    void* owned_pcm;
    ma_sound sound;
    ma_lpf_node lpf;
    int32_t has_decoder;
    int32_t has_pcm_buffer;
    int32_t has_lpf;
    int32_t bus_index;
    gm_read_cb on_read;
    gm_seek_cb on_seek;
    gm_tell_cb on_tell;
    void* user_data;
};

static ma_result gm_decoder_on_read(ma_decoder* p_decoder, void* p_buffer_out, size_t bytes_to_read, size_t* p_bytes_read)
{
    gm_sound* snd = (gm_sound*)p_decoder->pUserData;
    if (!snd || !snd->on_read)
    {
        if (p_bytes_read) *p_bytes_read = 0;
        return MA_ERROR;
    }

    size_t actual = 0;
    int32_t rc = snd->on_read(snd->user_data, p_buffer_out, bytes_to_read, &actual);
    if (p_bytes_read) *p_bytes_read = actual;
    return rc == 0 ? MA_SUCCESS : (rc == 1 ? MA_AT_END : MA_ERROR);
}

static ma_result gm_decoder_on_seek(ma_decoder* p_decoder, ma_int64 byte_offset, ma_seek_origin origin)
{
    gm_sound* snd = (gm_sound*)p_decoder->pUserData;
    if (!snd || !snd->on_seek)
    {
        return MA_ERROR;
    }

    int32_t origin_int = (origin == ma_seek_origin_start) ? 0 : (origin == ma_seek_origin_current ? 1 : 2);
    return snd->on_seek(snd->user_data, (int64_t)byte_offset, origin_int) == 0 ? MA_SUCCESS : MA_ERROR;
}

static ma_result gm_decoder_on_tell(ma_decoder* p_decoder, ma_int64* p_cursor)
{
    gm_sound* snd = (gm_sound*)p_decoder->pUserData;
    if (!snd || !snd->on_tell)
    {
        return MA_ERROR;
    }

    int64_t cur = 0;
    int32_t rc = snd->on_tell(snd->user_data, &cur);
    if (p_cursor) *p_cursor = (ma_int64)cur;
    return rc == 0 ? MA_SUCCESS : MA_ERROR;
}

static float db_to_linear(float db)
{
    return powf(10.0f, db / 20.0f);
}

static ma_node* gm_get_bus_input_node(gm_engine* eng, int32_t bus_index)
{
    if (bus_index <= 0 || bus_index >= eng->bus_count)
    {
        if (eng->has_limiter)
        {
            return (ma_node*)&eng->limiter;
        }
        return ma_engine_get_endpoint(&eng->engine);
    }

    return (ma_node*)&eng->buses[bus_index].group;
}

static void gm_rewire_bus_chain(gm_engine* eng, int32_t bus_index)
{
    if (bus_index < 0 || bus_index >= eng->bus_count || !eng->buses[bus_index].initialized)
    {
        return;
    }

    gm_bus* bus = &eng->buses[bus_index];
    ma_node* dest = (bus_index == 0)
        ? (eng->has_limiter ? (ma_node*)&eng->limiter : ma_engine_get_endpoint(&eng->engine))
        : (ma_node*)&eng->buses[0].group;

    ma_node* prev = (ma_node*)&bus->group;

    if (bus->has_eq)
    {
        ma_node_attach_output_bus(prev, 0, (ma_node*)&bus->eq_low, 0);
        ma_node_attach_output_bus((ma_node*)&bus->eq_low, 0, (ma_node*)&bus->eq_mid, 0);
        ma_node_attach_output_bus((ma_node*)&bus->eq_mid, 0, (ma_node*)&bus->eq_high, 0);
        prev = (ma_node*)&bus->eq_high;
    }

    if (bus->has_lpf)
    {
        ma_node_attach_output_bus(prev, 0, (ma_node*)&bus->lpf, 0);
        prev = (ma_node*)&bus->lpf;
    }

    ma_node_attach_output_bus(prev, 0, dest, 0);
}

static void gm_rewire_sound_output(gm_sound* snd)
{
    if (!snd || !snd->owner)
    {
        return;
    }

    ma_node* dest = gm_get_bus_input_node(snd->owner, snd->bus_index);
    if (snd->has_lpf)
    {
        ma_node_attach_output_bus((ma_node*)&snd->sound, 0, (ma_node*)&snd->lpf, 0);
        ma_node_attach_output_bus((ma_node*)&snd->lpf, 0, dest, 0);
    }
    else
    {
        ma_node_attach_output_bus((ma_node*)&snd->sound, 0, dest, 0);
    }
}

GM_API gm_engine* gm_engine_create(const gm_engine_desc* desc)
{
    if (!desc)
    {
        return NULL;
    }

    gm_engine* eng = (gm_engine*)calloc(1, sizeof(gm_engine));
    if (!eng)
    {
        return NULL;
    }

    ma_engine_config cfg = ma_engine_config_init();
    if (desc->no_device)
    {
        cfg.noDevice = MA_TRUE;
        cfg.channels = 2;
        cfg.sampleRate = 48000;
    }

    if (ma_engine_init(&cfg, &eng->engine) != MA_SUCCESS)
    {
        free(eng);
        return NULL;
    }

    eng->sample_rate = ma_engine_get_sample_rate(&eng->engine);
    eng->channels = ma_engine_get_channels(&eng->engine);
    eng->bus_count = desc->bus_count;
    if (eng->bus_count < 1) eng->bus_count = 1;
    if (eng->bus_count > GM_MAX_BUSES) eng->bus_count = GM_MAX_BUSES;

    ma_node_graph* graph = ma_engine_get_node_graph(&eng->engine);

    if (desc->enable_master_limiter)
    {
        ma_uint32 in_ch = eng->channels;
        ma_uint32 out_ch = eng->channels;
        ma_node_config lcfg = ma_node_config_init();
        lcfg.vtable = &g_gm_limiter_vtable;
        lcfg.pInputChannels = &in_ch;
        lcfg.pOutputChannels = &out_ch;

        if (ma_node_init(graph, &lcfg, NULL, &eng->limiter.base) == MA_SUCCESS)
        {
            float release_sec = (desc->limiter_release_ms > 0.1f ? desc->limiter_release_ms : 60.0f) * 0.001f;
            eng->limiter.ceiling = db_to_linear(desc->limiter_ceiling_db);
            eng->limiter.release_coeff = expf(-1.0f / (release_sec * (float)eng->sample_rate));
            eng->limiter.envelope = 0.0f;
            eng->limiter.channels = eng->channels;
            eng->limiter.enabled = 1;
            ma_node_attach_output_bus((ma_node*)&eng->limiter, 0, ma_engine_get_endpoint(&eng->engine), 0);
            eng->has_limiter = 1;
        }
    }

    for (int32_t i = 0; i < eng->bus_count; i++)
    {
        gm_bus* bus = &eng->buses[i];
        bus->volume = 1.0f;
        ma_sound_group* parent = (i == 0) ? NULL : &eng->buses[0].group;
        if (ma_sound_group_init(&eng->engine, 0, parent, &bus->group) == MA_SUCCESS)
        {
            bus->initialized = 1;
            gm_rewire_bus_chain(eng, i);
        }
    }

    return eng;
}

GM_API void gm_engine_destroy(gm_engine* engine)
{
    if (!engine)
    {
        return;
    }

    for (int32_t i = engine->bus_count - 1; i >= 0; i--)
    {
        gm_bus* bus = &engine->buses[i];
        if (bus->has_lpf)
        {
            ma_lpf_node_uninit(&bus->lpf, NULL);
            bus->has_lpf = 0;
        }
        if (bus->has_eq)
        {
            ma_hishelf_node_uninit(&bus->eq_high, NULL);
            ma_peak_node_uninit(&bus->eq_mid, NULL);
            ma_loshelf_node_uninit(&bus->eq_low, NULL);
            bus->has_eq = 0;
        }
        if (bus->initialized)
        {
            ma_sound_group_uninit(&bus->group);
            bus->initialized = 0;
        }
    }

    if (engine->has_limiter)
    {
        ma_node_uninit(&engine->limiter.base, NULL);
        engine->has_limiter = 0;
    }

    ma_engine_uninit(&engine->engine);
    free(engine);
}

GM_API uint32_t gm_engine_get_sample_rate(const gm_engine* engine)
{
    return engine ? engine->sample_rate : 0;
}

GM_API uint32_t gm_engine_get_channels(const gm_engine* engine)
{
    return engine ? engine->channels : 0;
}

GM_API void gm_engine_set_listener(gm_engine* engine, float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz, float vx, float vy, float vz)
{
    if (!engine)
    {
        return;
    }

    ma_engine_listener_set_position(&engine->engine, 0, px, py, pz);
    ma_engine_listener_set_direction(&engine->engine, 0, fx, fy, fz);
    ma_engine_listener_set_world_up(&engine->engine, 0, ux, uy, uz);
    ma_engine_listener_set_velocity(&engine->engine, 0, vx, vy, vz);
}

GM_API void gm_bus_set_volume(gm_engine* engine, int32_t bus_index, float volume)
{
    if (!engine || bus_index < 0 || bus_index >= engine->bus_count || !engine->buses[bus_index].initialized)
    {
        return;
    }

    engine->buses[bus_index].volume = volume;
    ma_sound_group_set_volume(&engine->buses[bus_index].group, volume);
}

GM_API void gm_bus_set_paused(gm_engine* engine, int32_t bus_index, int32_t paused)
{
    if (!engine || bus_index < 0 || bus_index >= engine->bus_count || !engine->buses[bus_index].initialized)
    {
        return;
    }

    engine->buses[bus_index].paused = paused ? 1 : 0;
    if (paused)
    {
        ma_sound_group_stop(&engine->buses[bus_index].group);
    }
    else
    {
        ma_sound_group_start(&engine->buses[bus_index].group);
    }
}

GM_API void gm_bus_set_eq(gm_engine* engine, int32_t bus_index, const gm_bus_eq* eq)
{
    if (!engine || !eq || bus_index < 0 || bus_index >= engine->bus_count || !engine->buses[bus_index].initialized)
    {
        return;
    }

    gm_bus* bus = &engine->buses[bus_index];
    ma_node_graph* graph = ma_engine_get_node_graph(&engine->engine);
    double sr = (double)engine->sample_rate;
    double low_hz = eq->low_crossover_hz > 20.0f ? (double)eq->low_crossover_hz : 400.0;
    double high_hz = eq->high_crossover_hz > low_hz ? (double)eq->high_crossover_hz : 4000.0;
    double mid_hz = sqrt(low_hz * high_hz);

    if (!bus->has_eq)
    {
        ma_loshelf_node_config low_cfg = ma_loshelf_node_config_init(engine->channels, engine->sample_rate, (double)eq->low_gain_db, 0.707, low_hz);
        ma_peak_node_config mid_cfg = ma_peak_node_config_init(engine->channels, engine->sample_rate, (double)eq->mid_gain_db, 0.707, mid_hz);
        ma_hishelf_node_config high_cfg = ma_hishelf_node_config_init(engine->channels, engine->sample_rate, (double)eq->high_gain_db, 0.707, high_hz);

        if (ma_loshelf_node_init(graph, &low_cfg, NULL, &bus->eq_low) != MA_SUCCESS) return;
        if (ma_peak_node_init(graph, &mid_cfg, NULL, &bus->eq_mid) != MA_SUCCESS)
        {
            ma_loshelf_node_uninit(&bus->eq_low, NULL);
            return;
        }
        if (ma_hishelf_node_init(graph, &high_cfg, NULL, &bus->eq_high) != MA_SUCCESS)
        {
            ma_peak_node_uninit(&bus->eq_mid, NULL);
            ma_loshelf_node_uninit(&bus->eq_low, NULL);
            return;
        }

        bus->has_eq = 1;
        gm_rewire_bus_chain(engine, bus_index);
    }
    else
    {
        ma_loshelf2_config low_cfg = ma_loshelf2_config_init(ma_format_f32, engine->channels, (ma_uint32)sr, (double)eq->low_gain_db, 0.707, low_hz);
        ma_peak2_config mid_cfg = ma_peak2_config_init(ma_format_f32, engine->channels, (ma_uint32)sr, (double)eq->mid_gain_db, 0.707, mid_hz);
        ma_hishelf2_config high_cfg = ma_hishelf2_config_init(ma_format_f32, engine->channels, (ma_uint32)sr, (double)eq->high_gain_db, 0.707, high_hz);

        ma_loshelf_node_reinit(&low_cfg, &bus->eq_low);
        ma_peak_node_reinit(&mid_cfg, &bus->eq_mid);
        ma_hishelf_node_reinit(&high_cfg, &bus->eq_high);
    }
}

GM_API void gm_bus_clear_eq(gm_engine* engine, int32_t bus_index)
{
    if (!engine || bus_index < 0 || bus_index >= engine->bus_count || !engine->buses[bus_index].has_eq)
    {
        return;
    }

    gm_bus* bus = &engine->buses[bus_index];
    bus->has_eq = 0;
    gm_rewire_bus_chain(engine, bus_index);
    ma_hishelf_node_uninit(&bus->eq_high, NULL);
    ma_peak_node_uninit(&bus->eq_mid, NULL);
    ma_loshelf_node_uninit(&bus->eq_low, NULL);
}

GM_API void gm_bus_set_low_pass(gm_engine* engine, int32_t bus_index, float cutoff_hz, float q)
{
    if (!engine || bus_index < 0 || bus_index >= engine->bus_count || !engine->buses[bus_index].initialized)
    {
        return;
    }

    gm_bus* bus = &engine->buses[bus_index];
    ma_node_graph* graph = ma_engine_get_node_graph(&engine->engine);
    double clamped_hz = cutoff_hz > 20.0f ? (double)cutoff_hz : 20.0;
    if (clamped_hz > (double)engine->sample_rate * 0.45)
    {
        clamped_hz = (double)engine->sample_rate * 0.45;
    }
    ma_lpf_config cfg = ma_lpf_config_init(ma_format_f32, engine->channels, engine->sample_rate, clamped_hz, 2);
    (void)q;

    if (!bus->has_lpf)
    {
        ma_lpf_node_config ncfg = ma_lpf_node_config_init(engine->channels, engine->sample_rate, clamped_hz, 2);
        if (ma_lpf_node_init(graph, &ncfg, NULL, &bus->lpf) != MA_SUCCESS)
        {
            return;
        }
        bus->has_lpf = 1;
        gm_rewire_bus_chain(engine, bus_index);
    }
    else
    {
        ma_lpf_node_reinit(&cfg, &bus->lpf);
    }
}

GM_API void gm_bus_clear_low_pass(gm_engine* engine, int32_t bus_index)
{
    if (!engine || bus_index < 0 || bus_index >= engine->bus_count || !engine->buses[bus_index].has_lpf)
    {
        return;
    }

    gm_bus* bus = &engine->buses[bus_index];
    bus->has_lpf = 0;
    gm_rewire_bus_chain(engine, bus_index);
    ma_lpf_node_uninit(&bus->lpf, NULL);
}

GM_API gm_sound* gm_sound_create_from_memory(gm_engine* engine, const void* data, size_t data_size, int32_t bus_index, int32_t spatialize, int32_t preload_pcm)
{
    if (!engine || !data || data_size == 0)
    {
        return NULL;
    }

    gm_sound* snd = (gm_sound*)calloc(1, sizeof(gm_sound));
    if (!snd)
    {
        return NULL;
    }

    snd->owner = engine;
    snd->bus_index = (bus_index >= 0 && bus_index < engine->bus_count) ? bus_index : 0;

    ma_uint32 flags = spatialize ? 0 : MA_SOUND_FLAG_NO_SPATIALIZATION;
    ma_sound_group* group = (snd->bus_index >= 0 && snd->bus_index < engine->bus_count && engine->buses[snd->bus_index].initialized)
        ? &engine->buses[snd->bus_index].group
        : NULL;

    if (preload_pcm)
    {
        ma_decoder_config dcfg = ma_decoder_config_init(ma_format_f32, 0, engine->sample_rate);
        ma_decoder temp_dec;
        if (ma_decoder_init_memory(data, data_size, &dcfg, &temp_dec) != MA_SUCCESS)
        {
            free(snd);
            return NULL;
        }

        ma_uint32 out_channels = temp_dec.outputChannels;
        ma_uint32 out_rate = temp_dec.outputSampleRate;
        ma_uint64 frame_count = 0;
        if (ma_decoder_get_length_in_pcm_frames(&temp_dec, &frame_count) != MA_SUCCESS || frame_count == 0 || out_channels == 0)
        {
            ma_decoder_uninit(&temp_dec);
            free(snd);
            return NULL;
        }

        size_t sample_count = (size_t)frame_count * out_channels;
        float* pcm_data = (float*)malloc(sample_count * sizeof(float));
        if (!pcm_data)
        {
            ma_decoder_uninit(&temp_dec);
            free(snd);
            return NULL;
        }

        ma_uint64 frames_read = 0;
        ma_decoder_read_pcm_frames(&temp_dec, pcm_data, frame_count, &frames_read);
        ma_decoder_uninit(&temp_dec);
        if (frames_read == 0)
        {
            free(pcm_data);
            free(snd);
            return NULL;
        }

        ma_audio_buffer_config bcfg = ma_audio_buffer_config_init(ma_format_f32, out_channels, frames_read, pcm_data, NULL);
        bcfg.sampleRate = out_rate;
        if (ma_audio_buffer_init(&bcfg, &snd->pcm_buffer) != MA_SUCCESS)
        {
            free(pcm_data);
            free(snd);
            return NULL;
        }

        snd->owned_pcm = pcm_data;
        snd->has_pcm_buffer = 1;

        if (ma_sound_init_from_data_source(&engine->engine, &snd->pcm_buffer, flags, group, &snd->sound) != MA_SUCCESS)
        {
            ma_audio_buffer_uninit(&snd->pcm_buffer);
            free(pcm_data);
            free(snd);
            return NULL;
        }
    }
    else
    {
        ma_decoder_config dcfg = ma_decoder_config_init(ma_format_f32, 0, 0);
        if (ma_decoder_init_memory(data, data_size, &dcfg, &snd->decoder) != MA_SUCCESS)
        {
            free(snd);
            return NULL;
        }

        snd->has_decoder = 1;
        if (ma_sound_init_from_data_source(&engine->engine, &snd->decoder, flags, group, &snd->sound) != MA_SUCCESS)
        {
            ma_decoder_uninit(&snd->decoder);
            free(snd);
            return NULL;
        }
    }

    gm_rewire_sound_output(snd);
    return snd;
}

GM_API gm_sound* gm_sound_create_from_callbacks(gm_engine* engine, gm_read_cb on_read, gm_seek_cb on_seek, gm_tell_cb on_tell, void* user_data, int32_t bus_index, int32_t spatialize)
{
    if (!engine || !on_read || !on_seek)
    {
        return NULL;
    }

    gm_sound* snd = (gm_sound*)calloc(1, sizeof(gm_sound));
    if (!snd)
    {
        return NULL;
    }

    snd->owner = engine;
    snd->bus_index = (bus_index >= 0 && bus_index < engine->bus_count) ? bus_index : 0;
    snd->on_read = on_read;
    snd->on_seek = on_seek;
    snd->on_tell = on_tell;
    snd->user_data = user_data;

    ma_decoder_config dcfg = ma_decoder_config_init(ma_format_f32, 0, 0);
    if (ma_decoder_init(gm_decoder_on_read, gm_decoder_on_seek, snd, &dcfg, &snd->decoder) != MA_SUCCESS)
    {
        free(snd);
        return NULL;
    }

    snd->has_decoder = 1;
    ma_uint32 flags = (spatialize ? 0 : MA_SOUND_FLAG_NO_SPATIALIZATION) | MA_SOUND_FLAG_STREAM;
    ma_sound_group* group = (snd->bus_index >= 0 && snd->bus_index < engine->bus_count && engine->buses[snd->bus_index].initialized)
        ? &engine->buses[snd->bus_index].group
        : NULL;

    if (ma_sound_init_from_data_source(&engine->engine, &snd->decoder, flags, group, &snd->sound) != MA_SUCCESS)
    {
        ma_decoder_uninit(&snd->decoder);
        free(snd);
        return NULL;
    }

    gm_rewire_sound_output(snd);
    return snd;
}

GM_API void gm_sound_destroy(gm_sound* sound)
{
    if (!sound)
    {
        return;
    }

    ma_sound_stop(&sound->sound);
    ma_sound_uninit(&sound->sound);

    if (sound->has_lpf)
    {
        ma_lpf_node_uninit(&sound->lpf, NULL);
        sound->has_lpf = 0;
    }
    if (sound->has_decoder)
    {
        ma_decoder_uninit(&sound->decoder);
        sound->has_decoder = 0;
    }
    if (sound->has_pcm_buffer)
    {
        ma_audio_buffer_uninit(&sound->pcm_buffer);
        sound->has_pcm_buffer = 0;
    }
    if (sound->owned_pcm)
    {
        free(sound->owned_pcm);
        sound->owned_pcm = NULL;
    }

    free(sound);
}

GM_API int32_t gm_sound_start(gm_sound* sound)
{
    if (!sound) return -1;
    return ma_sound_start(&sound->sound) == MA_SUCCESS ? 0 : -1;
}

GM_API int32_t gm_sound_stop(gm_sound* sound)
{
    if (!sound) return -1;
    return ma_sound_stop(&sound->sound) == MA_SUCCESS ? 0 : -1;
}

GM_API int32_t gm_sound_is_at_end(const gm_sound* sound)
{
    if (!sound) return 1;
    return ma_sound_at_end(&sound->sound) ? 1 : 0;
}

GM_API void gm_sound_set_volume(gm_sound* sound, float volume)
{
    if (sound) ma_sound_set_volume(&sound->sound, volume);
}

GM_API void gm_sound_set_pitch(gm_sound* sound, float pitch)
{
    if (sound) ma_sound_set_pitch(&sound->sound, pitch > 0.01f ? pitch : 0.01f);
}

GM_API void gm_sound_set_looping(gm_sound* sound, int32_t loop, uint32_t loop_start_samples, uint32_t loop_end_samples)
{
    if (!sound) return;
    ma_sound_set_looping(&sound->sound, loop ? MA_TRUE : MA_FALSE);
    if (loop && loop_end_samples > loop_start_samples)
    {
        ma_data_source* ds = ma_sound_get_data_source(&sound->sound);
        if (ds)
        {
            ma_data_source_set_loop_point_in_pcm_frames(ds, loop_start_samples, loop_end_samples);
        }
    }
}

GM_API void gm_sound_set_spatialization(gm_sound* sound, int32_t enabled, int32_t attenuation_model, float min_distance, float max_distance, float rolloff)
{
    if (!sound) return;
    ma_sound_set_spatialization_enabled(&sound->sound, enabled ? MA_TRUE : MA_FALSE);
    if (!enabled) return;

    ma_attenuation_model model = ma_attenuation_model_inverse;
    if (attenuation_model == 1) model = ma_attenuation_model_linear;
    else if (attenuation_model == 2) model = ma_attenuation_model_exponential;

    ma_sound_set_attenuation_model(&sound->sound, model);
    ma_sound_set_min_distance(&sound->sound, min_distance > 0.001f ? min_distance : 0.001f);
    ma_sound_set_max_distance(&sound->sound, max_distance > min_distance ? max_distance : min_distance + 0.001f);
    ma_sound_set_rolloff(&sound->sound, rolloff > 0.0f ? rolloff : 1.0f);
}

GM_API void gm_sound_set_position(gm_sound* sound, float x, float y, float z)
{
    if (sound) ma_sound_set_position(&sound->sound, x, y, z);
}

GM_API void gm_sound_set_velocity(gm_sound* sound, float x, float y, float z)
{
    if (sound) ma_sound_set_velocity(&sound->sound, x, y, z);
}

GM_API int32_t gm_sound_seek_seconds(gm_sound* sound, float seconds)
{
    if (!sound || !sound->owner) return -1;
    ma_uint32 sr = 0;
    ma_sound_get_data_format(&sound->sound, NULL, NULL, &sr, NULL, 0);
    if (sr == 0) sr = sound->owner->sample_rate;
    ma_uint64 frame = seconds > 0.0f ? (ma_uint64)((double)seconds * (double)sr) : 0;
    return ma_sound_seek_to_pcm_frame(&sound->sound, frame) == MA_SUCCESS ? 0 : -1;
}

GM_API float gm_sound_get_cursor_seconds(gm_sound* sound)
{
    if (!sound) return 0.0f;
    float sec = 0.0f;
    if (ma_sound_get_cursor_in_seconds(&sound->sound, &sec) != MA_SUCCESS) return 0.0f;
    return sec;
}

GM_API float gm_sound_get_length_seconds(gm_sound* sound)
{
    if (!sound) return 0.0f;
    float sec = 0.0f;
    if (ma_sound_get_length_in_seconds(&sound->sound, &sec) != MA_SUCCESS) return 0.0f;
    return sec;
}

GM_API void gm_sound_set_low_pass(gm_sound* sound, float cutoff_hz, float q)
{
    if (!sound || !sound->owner) return;
    ma_engine* eng = &sound->owner->engine;
    ma_node_graph* graph = ma_engine_get_node_graph(eng);
    ma_uint32 sr = sound->owner->sample_rate;
    ma_uint32 ch = sound->owner->channels;
    double clamped_hz = cutoff_hz > 20.0f ? (double)cutoff_hz : 20.0;
    if (clamped_hz > (double)sr * 0.45) clamped_hz = (double)sr * 0.45;
    (void)q;

    if (!sound->has_lpf)
    {
        ma_lpf_node_config ncfg = ma_lpf_node_config_init(ch, sr, clamped_hz, 2);
        if (ma_lpf_node_init(graph, &ncfg, NULL, &sound->lpf) != MA_SUCCESS) return;
        sound->has_lpf = 1;
        gm_rewire_sound_output(sound);
    }
    else
    {
        ma_lpf_config cfg = ma_lpf_config_init(ma_format_f32, ch, sr, clamped_hz, 2);
        ma_lpf_node_reinit(&cfg, &sound->lpf);
    }
}

GM_API void gm_sound_clear_low_pass(gm_sound* sound)
{
    if (!sound || !sound->has_lpf) return;
    sound->has_lpf = 0;
    gm_rewire_sound_output(sound);
    ma_lpf_node_uninit(&sound->lpf, NULL);
}
