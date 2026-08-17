#pragma once
#include <cyh/typedef.hpp>
#include <filesystem>
namespace cyh::media
{
	enum class PixelFormat {
		RGBA = 0,
		BGRA = 1,
	};
	enum class SampleFormat {
		S16 = 0,
		S32 = 1,
		F32 = 2,

		PCM16 = S16,
		PCM32 = S32,
	};
	struct VideoSegment {
		struct Frame {
			std::vector<uint8_t> Pixels;
			size_t TimestampMillis{};
			bool HasTimestamp{};
			uint32_t DurationMillis{};
		};
		std::vector<Frame> FrameData;
		int FrameWidth{};
		int FrameHeight{};
		int ValidFrameCount{};
	};
	struct AudioSegment {
		std::vector<uint8_t> Data;
		std::vector<size_t> FrameOffsets;
		size_t StartTimeMillis{};
		size_t DurationMillis{};
		int ValidFrameCount{};
		int SampleRate{};
		int Channels{};
		SampleFormat Format{ SampleFormat::S16 };
	};
	struct Segment : VideoSegment {
		AudioSegment AudioData{};
	};
	class IMediaLoader {
	public:
		virtual ~IMediaLoader() = default;
		virtual bool LoadMedia(const std::filesystem::path& filePath) = 0;
		virtual void UnloadMedia() = 0;
		virtual bool IsLoaded() const = 0;
		virtual bool GetFrameFormat(int& width, int& height, PixelFormat& format) const = 0;
		virtual bool GetAudioFormat(int& sampleRate, int& channels, SampleFormat& format) const = 0;
		// Returns false if frame count is not available
		virtual bool GetTotalFrameCount(size_t& frameCount) const = 0;
		virtual bool GetTotalDuration(size_t& durationMillis) const = 0;
		virtual bool GetVideoSegmentData(VideoSegment& segment, size_t timeOffsetMillis, size_t& fetchedDurationMillis, size_t getDurationMillis = 0) const = 0;
		virtual bool GetAudioSegmentData(AudioSegment& segment, size_t timeOffsetMillis, size_t& fetchedDurationMillis, size_t getDurationMillis = 0) const = 0;
	};
};