#pragma once
#include <cstddef>
#include <cstdint>
#include <memory>
#include <mutex>
#include <string>
#include <vector>
#include <cyh/reference.hpp>
#include <cyh/media.hpp>
namespace cyh::media {
	class FFMpegWrapper : public IMediaLoader {
	public:
		// threadCount == 0 selects a bounded automatic decoder thread count.
		static ref<FFMpegWrapper> Create(size_t threadCount = 0);

		FFMpegWrapper(const FFMpegWrapper&) = delete;
        FFMpegWrapper(FFMpegWrapper&&);
		FFMpegWrapper& operator=(const FFMpegWrapper&) = delete;
		FFMpegWrapper &operator=(FFMpegWrapper &&);
		~FFMpegWrapper();
		bool LoadMedia(const std::filesystem::path &filePath) override;
		void UnloadMedia() override;
		bool IsLoaded() const;
		bool GetFrameFormat(int &width, int &height, PixelFormat &format) const override;
		// Selects the converted format returned by GetAudioSegmentData.
		// The setting may be changed before or after LoadMedia and applies to
		// subsequent audio extraction calls.
		bool SetAudioFormat(int sampleRate, int channels, SampleFormat format);
		bool GetAudioFormat(int &sampleRate, int &channels, SampleFormat &format) const override;
        // Returns false if frame count is not available
		bool GetTotalFrameCount(size_t &frameCount) const override;
		bool GetTotalDuration(size_t &durationMillis) const override;
		bool GetVideoSegmentData(VideoSegment &segment, size_t timeOffsetMillis, size_t &fetchedDurationMillis, size_t getDurationMillis = 0) const override;
		bool GetAudioSegmentData(AudioSegment &segment, size_t timeOffsetMillis, size_t &fetchedDurationMillis, size_t getDurationMillis = 0) const override;

	private :
        FFMpegWrapper();
		// Private members for FFMpeg implementation
        struct Impl;
        std::unique_ptr<Impl> m_impl;
		mutable std::recursive_mutex m_mutex;
	};
}
