#pragma once
#include <cyh/typedef.hpp>
#include <cyh/container/ndarray.hpp>
#include <cyh/bstream.hpp>
namespace cyh::graphic 
{
	struct image_info
	{
		int width;
		int height;
		int channels;
		// for 8 byte alignment only
		int fill{};
		// static cstring, do not free!
		char* format;
	};

	struct image_data
	{
		void* data;
		int width;
		int height;
		int channels;
	};

	enum class IMAGE_COLOR
	{
		AUTO,
		GRAY = 1,

		C3 = 0b0011,
		C4 = 0b0100,
		B_R = 1 << 4,

		RGB = C3 | 0b0000,
		RGBA = C4 | 0b0000,		
		BGR = C3 | B_R,
		BGRA = C4 | B_R,
	};

	enum class IMAGE_CODE
	{
		UNKNOWN,
		BMP,
		JPG,
		PNG,
		TGA,
		HDR,
		WEBP,
		AVIF,
		HEIF
	};
};

