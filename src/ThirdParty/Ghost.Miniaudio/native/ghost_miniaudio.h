#pragma once

#include <stdint.h>
#include <stddef.h>

#ifdef _WIN32
  #ifdef GHOST_MINIAUDIO_BUILD_DLL
    #define GM_API __declspec(dllexport)
  #else
    #define GM_API __declspec(dllimport)
  #endif
#else
  #define GM_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct gm_engine gm_engine;
typedef struct gm_sound gm_sound;

typedef int32_t (*gm_read_cb)(void* user_data, void* buffer_out, size_t bytes_to_read, size_t* bytes_read);
typedef int32_t (*gm_seek_cb)(void* user_data, int64_t byte_offset, int32_t origin);
typedef int32_t (*gm_tell_cb)(void* user_data, int64_t* cursor_out);

typedef struct gm_engine_desc
{
    int32_t bus_count;
    int32_t enable_master_limiter;
    float limiter_ceiling_db;
    float limiter_release_ms;
    int32_t no_device;
} gm_engine_desc;

typedef struct gm_bus_eq
{
    float low_gain_db;
    float mid_gain_db;
    float high_gain_db;
    float low_crossover_hz;
    float high_crossover_hz;
} gm_bus_eq;

GM_API gm_engine* gm_engine_create(const gm_engine_desc* desc);
GM_API void gm_engine_destroy(gm_engine* engine);
GM_API uint32_t gm_engine_get_sample_rate(const gm_engine* engine);
GM_API uint32_t gm_engine_get_channels(const gm_engine* engine);

GM_API void gm_engine_set_listener(gm_engine* engine, float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz, float vx, float vy, float vz);

GM_API void gm_bus_set_volume(gm_engine* engine, int32_t bus_index, float volume);
GM_API void gm_bus_set_paused(gm_engine* engine, int32_t bus_index, int32_t paused);
GM_API void gm_bus_set_eq(gm_engine* engine, int32_t bus_index, const gm_bus_eq* eq);
GM_API void gm_bus_clear_eq(gm_engine* engine, int32_t bus_index);
GM_API void gm_bus_set_low_pass(gm_engine* engine, int32_t bus_index, float cutoff_hz, float q);
GM_API void gm_bus_clear_low_pass(gm_engine* engine, int32_t bus_index);

GM_API gm_sound* gm_sound_create_from_memory(gm_engine* engine, const void* data, size_t data_size, int32_t bus_index, int32_t spatialize, int32_t preload_pcm);
GM_API gm_sound* gm_sound_create_from_callbacks(gm_engine* engine, gm_read_cb on_read, gm_seek_cb on_seek, gm_tell_cb on_tell, void* user_data, int32_t bus_index, int32_t spatialize);
GM_API void gm_sound_destroy(gm_sound* sound);

GM_API int32_t gm_sound_start(gm_sound* sound);
GM_API int32_t gm_sound_stop(gm_sound* sound);
GM_API int32_t gm_sound_is_at_end(const gm_sound* sound);
GM_API void gm_sound_set_volume(gm_sound* sound, float volume);
GM_API void gm_sound_set_pitch(gm_sound* sound, float pitch);
GM_API void gm_sound_set_looping(gm_sound* sound, int32_t loop, uint32_t loop_start_samples, uint32_t loop_end_samples);
GM_API void gm_sound_set_spatialization(gm_sound* sound, int32_t enabled, int32_t attenuation_model, float min_distance, float max_distance, float rolloff);
GM_API void gm_sound_set_position(gm_sound* sound, float x, float y, float z);
GM_API void gm_sound_set_velocity(gm_sound* sound, float x, float y, float z);
GM_API int32_t gm_sound_seek_seconds(gm_sound* sound, float seconds);
GM_API float gm_sound_get_cursor_seconds(gm_sound* sound);
GM_API float gm_sound_get_length_seconds(gm_sound* sound);
GM_API void gm_sound_set_low_pass(gm_sound* sound, float cutoff_hz, float q);
GM_API void gm_sound_clear_low_pass(gm_sound* sound);

#ifdef __cplusplus
}
#endif
