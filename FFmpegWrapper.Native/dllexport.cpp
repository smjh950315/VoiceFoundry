#include "dllexport.h"

#include <algorithm>
#include <cstring>
#include <exception>
#include <filesystem>
#include <limits>
#include <mutex>
#include <new>
#include <string>

#include <cyh/FFMpegWrapper.hpp>
#pragma comment (lib, "Cyh_mt.lib")
#pragma comment (lib, "CyhFFmpeg_mt.lib")
struct media_handle {
    cyh::ref<cyh::media::FFMpegWrapper> wrapper;
    mutable std::recursive_mutex mutex;
    mutable std::string last_error;
};

namespace {

void set_error_locked(const media_handle* handle, const char* message)
{
    handle->last_error = message ? message : "Unknown media error.";
}

void set_exception_locked(const media_handle* handle)
{
    try {
        throw;
    }
    catch (const std::exception& exception) {
        handle->last_error = exception.what();
    }
    catch (...) {
        handle->last_error = "Unknown native media exception.";
    }
}

media_result require_handle_locked(const media_handle* handle)
{
    if (!handle || !handle->wrapper) {
        return MEDIA_INVALID_ARGUMENT;
    }

    if (!handle->wrapper->IsLoaded()) {
        return MEDIA_NOT_LOADED;
    }

    return MEDIA_OK;
}

template <typename T>
bool fits_uint64(T value)
{
    return static_cast<unsigned long long>(value) <=
        static_cast<unsigned long long>(std::numeric_limits<uint64_t>::max());
}

bool copy_audio_segment(
    const cyh::media::AudioSegment& source,
    media_audio_segment* destination)
{
    media_audio_segment copied{};

    try {
        if (!fits_uint64(source.Data.size()) || !fits_uint64(source.FrameOffsets.size())) {
            return false;
        }

        if (!source.Data.empty()) {
            copied.data = new uint8_t[source.Data.size()];
            std::copy(source.Data.begin(), source.Data.end(), copied.data);
        }

        if (!source.FrameOffsets.empty()) {
            copied.frame_offsets = new uint64_t[source.FrameOffsets.size()];
            for (size_t index = 0; index < source.FrameOffsets.size(); ++index) {
                if (!fits_uint64(source.FrameOffsets[index])) {
                    delete[] copied.data;
                    delete[] copied.frame_offsets;
                    return false;
                }
                copied.frame_offsets[index] = static_cast<uint64_t>(source.FrameOffsets[index]);
            }
        }

        copied.data_size = static_cast<uint64_t>(source.Data.size());
        copied.frame_offset_count = static_cast<uint64_t>(source.FrameOffsets.size());
        copied.start_time_millis = static_cast<uint64_t>(source.StartTimeMillis);
        copied.duration_millis = static_cast<uint64_t>(source.DurationMillis);
        copied.valid_frame_count = static_cast<int32_t>(source.ValidFrameCount);
        copied.sample_rate = static_cast<int32_t>(source.SampleRate);
        copied.channels = static_cast<int32_t>(source.Channels);
        copied.format = static_cast<media_sample_format>(source.Format);

        *destination = copied;
        return true;
    }
    catch (...) {
        delete[] copied.data;
        delete[] copied.frame_offsets;
        throw;
    }
}

void free_video_segment_noexcept(media_video_segment* segment) noexcept
{
    if (!segment) {
        return;
    }

    if (segment->frames) {
        for (uint64_t index = 0; index < segment->frame_count; ++index) {
            delete[] segment->frames[index].pixels;
        }
        delete[] segment->frames;
    }

    *segment = {};
}

bool copy_video_segment(
    const cyh::media::VideoSegment& source,
    media_video_segment* destination)
{
    media_video_segment copied{};

    try {
        if (!fits_uint64(source.FrameData.size())) {
            return false;
        }

        if (!source.FrameData.empty()) {
            copied.frames = new media_video_frame[source.FrameData.size()]{};
            copied.frame_count = static_cast<uint64_t>(source.FrameData.size());

            for (size_t index = 0; index < source.FrameData.size(); ++index) {
                const auto& source_frame = source.FrameData[index];
                auto& destination_frame = copied.frames[index];

                if (!fits_uint64(source_frame.Pixels.size())) {
                    free_video_segment_noexcept(&copied);
                    return false;
                }

                if (!source_frame.Pixels.empty()) {
                    destination_frame.pixels = new uint8_t[source_frame.Pixels.size()];
                    std::copy(
                        source_frame.Pixels.begin(),
                        source_frame.Pixels.end(),
                        destination_frame.pixels);
                }

                destination_frame.pixel_size = static_cast<uint64_t>(source_frame.Pixels.size());
                destination_frame.timestamp_millis = static_cast<uint64_t>(source_frame.TimestampMillis);
                destination_frame.has_timestamp = source_frame.HasTimestamp ? 1 : 0;
                destination_frame.duration_millis = source_frame.DurationMillis;
            }
        }

        copied.frame_width = static_cast<int32_t>(source.FrameWidth);
        copied.frame_height = static_cast<int32_t>(source.FrameHeight);
        copied.valid_frame_count = static_cast<int32_t>(source.ValidFrameCount);
        *destination = copied;
        return true;
    }
    catch (...) {
        free_video_segment_noexcept(&copied);
        throw;
    }
}

} // namespace

media_handle* FFMPEGWRAPPER_CALL media_create()
{
    try {
        auto* handle = new media_handle{};
        handle->wrapper = cyh::media::FFMpegWrapper::Create();
        if (!handle->wrapper) {
            delete handle;
            return nullptr;
        }
        return handle;
    }
    catch (...) {
        return nullptr;
    }
}

void FFMPEGWRAPPER_CALL media_destroy(media_handle* handle)
{
    if (!handle) {
        return;
    }

    try {
        std::lock_guard lock(handle->mutex);
        if (handle->wrapper && handle->wrapper->IsLoaded()) {
            handle->wrapper->UnloadMedia();
        }
    }
    catch (...) {
        // Destruction must not allow a C++ exception to cross the C ABI.
    }

    delete handle;
}

media_result FFMPEGWRAPPER_CALL media_load(
    media_handle* handle,
    const char* utf8_file_path)
{
    if (!handle || !utf8_file_path || *utf8_file_path == '\0') {
        return MEDIA_INVALID_ARGUMENT;
    }

    try {
        std::lock_guard lock(handle->mutex);
        const auto utf8_length = std::strlen(utf8_file_path);
        const auto utf8_path = std::u8string(
            reinterpret_cast<const char8_t*>(utf8_file_path),
            utf8_length);
        const std::filesystem::path path(utf8_path);
        if (!handle->wrapper->LoadMedia(path)) {
            set_error_locked(handle, "FFmpeg failed to load the media file.");
            return MEDIA_FAILED;
        }
        handle->last_error.clear();
        return MEDIA_OK;
    }
    catch (...) {
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

media_result FFMPEGWRAPPER_CALL media_set_audio_format(
    media_handle* handle,
    int32_t sample_rate,
    int32_t channels,
    media_sample_format format)
{
    if (!handle || sample_rate <= 0 || channels <= 0 ||
        format < MEDIA_SAMPLE_S16 || format > MEDIA_SAMPLE_F32) {
        return MEDIA_INVALID_ARGUMENT;
    }

    try {
        std::lock_guard lock(handle->mutex);
        if (!handle->wrapper) {
            return MEDIA_INVALID_ARGUMENT;
        }

        if (!handle->wrapper->SetAudioFormat(
                sample_rate,
                channels,
                static_cast<cyh::media::SampleFormat>(format))) {
            set_error_locked(handle, "FFmpeg rejected the requested audio format.");
            return MEDIA_FAILED;
        }

        handle->last_error.clear();
        return MEDIA_OK;
    }
    catch (...) {
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

void FFMPEGWRAPPER_CALL media_unload(media_handle* handle)
{
    if (!handle) {
        return;
    }

    try {
        std::lock_guard lock(handle->mutex);
        if (handle->wrapper) {
            handle->wrapper->UnloadMedia();
        }
    }
    catch (...) {
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
    }
}

uint8_t FFMPEGWRAPPER_CALL media_is_loaded(const media_handle* handle)
{
    if (!handle) {
        return 0;
    }

    try {
        std::lock_guard lock(handle->mutex);
        return handle->wrapper && handle->wrapper->IsLoaded() ? 1 : 0;
    }
    catch (...) {
        return 0;
    }
}

media_result FFMPEGWRAPPER_CALL media_get_frame_format(
    const media_handle* handle,
    int32_t* width,
    int32_t* height,
    media_pixel_format* format)
{
    if (!handle || !width || !height || !format) {
        return MEDIA_INVALID_ARGUMENT;
    }

    try {
        std::lock_guard lock(handle->mutex);
        const auto state = require_handle_locked(handle);
        if (state != MEDIA_OK) {
            return state;
        }

        int native_width = 0;
        int native_height = 0;
        cyh::media::PixelFormat native_format{};
        if (!handle->wrapper->GetFrameFormat(native_width, native_height, native_format)) {
            set_error_locked(handle, "FFmpeg failed to read the video format.");
            return MEDIA_FAILED;
        }

        *width = native_width;
        *height = native_height;
        *format = static_cast<media_pixel_format>(native_format);
        return MEDIA_OK;
    }
    catch (...) {
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

media_result FFMPEGWRAPPER_CALL media_get_audio_format(
    const media_handle* handle,
    int32_t* sample_rate,
    int32_t* channels,
    media_sample_format* format)
{
    if (!handle || !sample_rate || !channels || !format) {
        return MEDIA_INVALID_ARGUMENT;
    }

    try {
        std::lock_guard lock(handle->mutex);
        const auto state = require_handle_locked(handle);
        if (state != MEDIA_OK) {
            return state;
        }

        int native_sample_rate = 0;
        int native_channels = 0;
        cyh::media::SampleFormat native_format{};
        if (!handle->wrapper->GetAudioFormat(
                native_sample_rate,
                native_channels,
                native_format)) {
            set_error_locked(handle, "FFmpeg failed to read the audio format.");
            return MEDIA_FAILED;
        }

        *sample_rate = native_sample_rate;
        *channels = native_channels;
        *format = static_cast<media_sample_format>(native_format);
        return MEDIA_OK;
    }
    catch (...) {
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

media_result FFMPEGWRAPPER_CALL media_get_total_frame_count(
    const media_handle* handle,
    uint64_t* frame_count)
{
    if (!handle || !frame_count) {
        return MEDIA_INVALID_ARGUMENT;
    }

    *frame_count = 0;
    try {
        std::lock_guard lock(handle->mutex);
        const auto state = require_handle_locked(handle);
        if (state != MEDIA_OK) {
            return state;
        }

        size_t native_frame_count = 0;
        if (!handle->wrapper->GetTotalFrameCount(native_frame_count)) {
            return MEDIA_UNAVAILABLE;
        }

        *frame_count = static_cast<uint64_t>(native_frame_count);
        return MEDIA_OK;
    }
    catch (...) {
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

media_result FFMPEGWRAPPER_CALL media_get_total_duration(
    const media_handle* handle,
    uint64_t* duration_millis)
{
    if (!handle || !duration_millis) {
        return MEDIA_INVALID_ARGUMENT;
    }

    *duration_millis = 0;
    try {
        std::lock_guard lock(handle->mutex);
        const auto state = require_handle_locked(handle);
        if (state != MEDIA_OK) {
            return state;
        }

        size_t native_duration = 0;
        if (!handle->wrapper->GetTotalDuration(native_duration)) {
            set_error_locked(handle, "FFmpeg failed to read the media duration.");
            return MEDIA_FAILED;
        }

        *duration_millis = static_cast<uint64_t>(native_duration);
        return MEDIA_OK;
    }
    catch (...) {
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

media_result FFMPEGWRAPPER_CALL media_get_video_segment(
    media_handle* handle,
    uint64_t time_offset_millis,
    uint64_t requested_duration_millis,
    media_video_segment* segment,
    uint64_t* fetched_duration_millis)
{
    if (!handle || !segment || !fetched_duration_millis) {
        return MEDIA_INVALID_ARGUMENT;
    }

    *segment = {};
    *fetched_duration_millis = 0;
    try {
        std::lock_guard lock(handle->mutex);
        const auto state = require_handle_locked(handle);
        if (state != MEDIA_OK) {
            return state;
        }

        cyh::media::VideoSegment native_segment;
        size_t native_fetched_duration = 0;
        if (!handle->wrapper->GetVideoSegmentData(
                native_segment,
                static_cast<size_t>(time_offset_millis),
                native_fetched_duration,
                static_cast<size_t>(requested_duration_millis))) {
            set_error_locked(handle, "FFmpeg failed to decode the video segment.");
            return MEDIA_FAILED;
        }

        if (!copy_video_segment(native_segment, segment)) {
            set_error_locked(handle, "The video segment is too large for the C ABI.");
            return MEDIA_OUT_OF_MEMORY;
        }

        *fetched_duration_millis = static_cast<uint64_t>(native_fetched_duration);
        return MEDIA_OK;
    }
    catch (const std::bad_alloc&) {
        media_free_video_segment(segment);
        std::lock_guard lock(handle->mutex);
        set_error_locked(handle, "Not enough memory for the video segment.");
        return MEDIA_OUT_OF_MEMORY;
    }
    catch (...) {
        media_free_video_segment(segment);
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

media_result FFMPEGWRAPPER_CALL media_get_audio_segment(
    media_handle* handle,
    uint64_t time_offset_millis,
    uint64_t requested_duration_millis,
    media_audio_segment* segment,
    uint64_t* fetched_duration_millis)
{
    if (!handle || !segment || !fetched_duration_millis) {
        return MEDIA_INVALID_ARGUMENT;
    }

    *segment = {};
    *fetched_duration_millis = 0;
    try {
        std::lock_guard lock(handle->mutex);
        const auto state = require_handle_locked(handle);
        if (state != MEDIA_OK) {
            return state;
        }

        cyh::media::AudioSegment native_segment;
        size_t native_fetched_duration = 0;
        if (!handle->wrapper->GetAudioSegmentData(
                native_segment,
                static_cast<size_t>(time_offset_millis),
                native_fetched_duration,
                static_cast<size_t>(requested_duration_millis))) {
            set_error_locked(handle, "FFmpeg failed to decode the audio segment.");
            return MEDIA_FAILED;
        }

        if (!copy_audio_segment(native_segment, segment)) {
            set_error_locked(handle, "The audio segment is too large for the C ABI.");
            return MEDIA_OUT_OF_MEMORY;
        }

        *fetched_duration_millis = static_cast<uint64_t>(native_fetched_duration);
        return MEDIA_OK;
    }
    catch (const std::bad_alloc&) {
        media_free_audio_segment(segment);
        std::lock_guard lock(handle->mutex);
        set_error_locked(handle, "Not enough memory for the audio segment.");
        return MEDIA_OUT_OF_MEMORY;
    }
    catch (...) {
        media_free_audio_segment(segment);
        std::lock_guard lock(handle->mutex);
        set_exception_locked(handle);
        return MEDIA_FAILED;
    }
}

void FFMPEGWRAPPER_CALL media_free_video_segment(media_video_segment* segment)
{
    free_video_segment_noexcept(segment);
}

void FFMPEGWRAPPER_CALL media_free_audio_segment(media_audio_segment* segment)
{
    if (!segment) {
        return;
    }

    delete[] segment->data;
    delete[] segment->frame_offsets;
    *segment = {};
}

uint64_t FFMPEGWRAPPER_CALL media_get_last_error(
    const media_handle* handle,
    char* buffer,
    uint64_t buffer_size)
{
    if (!handle) {
        return 0;
    }

    std::lock_guard lock(handle->mutex);
    const uint64_t length = static_cast<uint64_t>(handle->last_error.size());
    if (buffer && buffer_size > 0) {
        const auto copy_size = static_cast<size_t>(std::min<uint64_t>(
            length,
            buffer_size - 1));
        std::memcpy(buffer, handle->last_error.data(), copy_size);
        buffer[copy_size] = '\0';
    }
    return length;
}
