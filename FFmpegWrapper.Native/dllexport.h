#pragma once

#include <stdint.h>

#if defined(_WIN32) || defined(_WIN64)
#if defined(FFMPEGWRAPPER_NATIVE_EXPORTS)
#define FFMPEGWRAPPER_API __declspec(dllexport)
#else
#define FFMPEGWRAPPER_API __declspec(dllimport)
#endif
#define FFMPEGWRAPPER_CALL __cdecl
#else
#define FFMPEGWRAPPER_API
#define FFMPEGWRAPPER_CALL
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct media_handle media_handle;

typedef enum media_result {
    MEDIA_OK = 0,
    MEDIA_FAILED = 1,
    MEDIA_INVALID_ARGUMENT = 2,
    MEDIA_NOT_LOADED = 3,
    MEDIA_UNAVAILABLE = 4,
    MEDIA_OUT_OF_MEMORY = 5
} media_result;

typedef enum media_pixel_format {
    MEDIA_PIXEL_RGBA = 0,
    MEDIA_PIXEL_BGRA = 1
} media_pixel_format;

typedef enum media_sample_format {
    MEDIA_SAMPLE_S16 = 0,
    MEDIA_SAMPLE_S32 = 1,
    MEDIA_SAMPLE_F32 = 2
} media_sample_format;

typedef struct media_video_frame {
    uint8_t* pixels;
    uint64_t pixel_size;
    uint64_t timestamp_millis;
    uint8_t has_timestamp;
    uint32_t duration_millis;
} media_video_frame;

typedef struct media_video_segment {
    media_video_frame* frames;
    uint64_t frame_count;
    int32_t frame_width;
    int32_t frame_height;
    int32_t valid_frame_count;
} media_video_segment;

typedef struct media_audio_segment {
    uint8_t* data;
    uint64_t data_size;
    uint64_t* frame_offsets;
    uint64_t frame_offset_count;
    uint64_t start_time_millis;
    uint64_t duration_millis;
    int32_t valid_frame_count;
    int32_t sample_rate;
    int32_t channels;
    media_sample_format format;
} media_audio_segment;

FFMPEGWRAPPER_API media_handle* FFMPEGWRAPPER_CALL media_create();
FFMPEGWRAPPER_API void FFMPEGWRAPPER_CALL media_destroy(media_handle* handle);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_load(
    media_handle* handle,
    const char* utf8_file_path);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_set_audio_format(
    media_handle* handle,
    int32_t sample_rate,
    int32_t channels,
    media_sample_format format);

FFMPEGWRAPPER_API void FFMPEGWRAPPER_CALL media_unload(media_handle* handle);
FFMPEGWRAPPER_API uint8_t FFMPEGWRAPPER_CALL media_is_loaded(const media_handle* handle);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_get_frame_format(
    const media_handle* handle,
    int32_t* width,
    int32_t* height,
    media_pixel_format* format);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_get_audio_format(
    const media_handle* handle,
    int32_t* sample_rate,
    int32_t* channels,
    media_sample_format* format);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_get_total_frame_count(
    const media_handle* handle,
    uint64_t* frame_count);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_get_total_duration(
    const media_handle* handle,
    uint64_t* duration_millis);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_get_video_segment(
    media_handle* handle,
    uint64_t time_offset_millis,
    uint64_t requested_duration_millis,
    media_video_segment* segment,
    uint64_t* fetched_duration_millis);

FFMPEGWRAPPER_API media_result FFMPEGWRAPPER_CALL media_get_audio_segment(
    media_handle* handle,
    uint64_t time_offset_millis,
    uint64_t requested_duration_millis,
    media_audio_segment* segment,
    uint64_t* fetched_duration_millis);

FFMPEGWRAPPER_API void FFMPEGWRAPPER_CALL media_free_video_segment(
    media_video_segment* segment);

FFMPEGWRAPPER_API void FFMPEGWRAPPER_CALL media_free_audio_segment(
    media_audio_segment* segment);

// Returns the full error-message length, excluding the null terminator.
// If a buffer is supplied, it is null terminated when buffer_size > 0.
FFMPEGWRAPPER_API uint64_t FFMPEGWRAPPER_CALL media_get_last_error(
    const media_handle* handle,
    char* buffer,
    uint64_t buffer_size);

#ifdef __cplusplus
}
#endif
