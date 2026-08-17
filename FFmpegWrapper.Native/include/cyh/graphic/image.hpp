#pragma once
#include "graphic_.hpp"
#include <algorithm>
#include <filesystem>
namespace cyh::graphic
{
	namespace details
	{
		using func_write_byte = void(*)(void* _dst, void* _src, int size);
		using func_get_byte = pvoid(*)(void*, int, int, int);
		extern bool to_gray_scale(container::ndarray* _output, const container::ndarray* _input, bool is_bgr);
		extern bool to_gray(container::ndarray* _output, const container::ndarray* _input, bool is_bgr);
	};

	template<class T>
	T get_channel_count(IMAGE_COLOR _color)
	{
		return ((T)_color) & ~(T)IMAGE_COLOR::B_R;
	}

	template<class T, class U = T, class V = T, class X = T>
	cyh::container::vec2_<T> calculate_new_size_fix_aspect(const cyh::container::vec2_<U>& current,
														   const cyh::container::vec2_<V>& min,
														   const cyh::container::vec2_<X>& max)
	{
		if (current.w <= 0 || current.h <= 0)
			return {};

		long double scale = 1;
		if (current.w < min.w || current.h < min.h) {
			scale = std::max(static_cast<long double>(min.w) / current.w,
							 static_cast<long double>(min.h) / current.h);
		}

		if (static_cast<long double>(current.w) * scale > max.w ||
			static_cast<long double>(current.h) * scale > max.h) {
			scale = std::min(static_cast<long double>(max.w) / current.w,
							 static_cast<long double>(max.h) / current.h);
		}

		return {
			static_cast<T>(static_cast<long double>(current.w) * scale),
			static_cast<T>(static_cast<long double>(current.h) * scale)
		};
	}

	class image : public container::ndarray_<uint8>
	{
	public:
		using ndarray_<uint8>::begin;
		using ndarray_<uint8>::end;
		using ndarray::to_unique;
		using ndarray::operator[];
		using Rect2D = container::myvec<uint, 4>;
		using Size2D = container::myvec<uint, 2>;
		struct pixel { uint8 r{}, g{}, b{}, a{}; };
		using IMAGE_COLOR = cyh::graphic::IMAGE_COLOR;
		using IMAGE_CODE = cyh::graphic::IMAGE_CODE;
	private:
		IMAGE_COLOR m_color_type = IMAGE_COLOR::AUTO;
		image(size_t height, size_t width, size_t channel, image* _unused);
		// shape (**height**, width, channel)
		static bool resize_image(image* _output, const image* _input, const std::vector<size_t>& newShape);
		static bool resize_image(image* _output, const image* _input, size_t height, size_t width, size_t channel);
		static void resize_image(image* _inoutput, const std::vector<size_t>& newShape, bool reserve_data);
		static void fill_image(image* _inoutput, pixel* _rgba);
		static Size2D calculate_new_wh(size_t myWidth, size_t myHeight, size_t width, size_t height);
	public:
		image();
		~image();
		template<class T, class U, class V>
		image(T width, U height, V channel)
			: image(static_cast<size_t>(height), static_cast<size_t>(width), static_cast<size_t>(channel), (image*)0) {
		}
		template<class V>
		image(const Size2D& sz, V chnn) : image(sz.x, sz.y, chnn) {}
		image(const ndarray_<uint8>& other);
		image(ndarray_<uint8>&& other);
		image(const image&) = default;
		image(image&&) noexcept = default;
		image& operator=(const image&) = default;
		image& operator=(image&&) noexcept = default;
		uint width() const { return cols(); }
		uint height() const { return rows(); }
		uint channel() const;
		image to_gray() const;
		image convert_coler_to(IMAGE_COLOR _colortype) const;
		ndarray_<double> get_gray_scale() const;
		IMAGE_COLOR color_type() const;
		void color_type(IMAGE_COLOR _colortype);

		static uint64 ahash(const image& _src);
		static uint64 dhash(const image& _src);
		static uint64 phash(const image& _src);
		static image from_memory(const void* data, size_t length, IMAGE_COLOR _colortype = IMAGE_COLOR::AUTO);
		static image from_file(const std::filesystem::path& _path, IMAGE_COLOR _colortype = IMAGE_COLOR::AUTO);
		static bool to_memory(void* out, details::func_write_byte func, const image& _in, IMAGE_CODE _code, int quality);
		static bool to_file(const std::filesystem::path& _path, const image& _in, IMAGE_CODE _code, int quality);
		static bool read_info(image_info& img_info, const void* data, size_t length);
		static double ssim(const image& left, const image& right);
		static void batch_resize(uint inputW, uint inputH,
								 uint outputW, uint outputH,
								 uint chnn,
								 const std::function<bool(const std::function<bool(void*, void*)>)> _next);

		uint cols() const;
		uint rows() const;
		uint channels() const { return channel(); }
		void resize(const std::vector<size_t>& shape) override;
		Rect2D Rect() const { return Rect2D{ {}, Size() }; };
		Size2D Size() const { return { width(), height() }; }
		uint8* raw_pointer() const { return (uint8*)ndarray::internal_data(); }
		double aspect() const { return static_cast<double>(this->width()) / static_cast<double>(this->height()); }
		void filled_with(pixel _rgba);
		template<class T, class U, class V>
		void resize(T width, U height, V channel, bool reserve_data = 1, bool sampling = 1) {
			std::vector<size_t> newShape = { static_cast<size_t>(height), static_cast<size_t>(width), static_cast<size_t>(channel) };
			resize_image(this, newShape, reserve_data);
		}
		template<class T, class U, class V>
		image get_resize(T width, U height, V channel, bool reserve_data = 1, bool sampling = 1) const {
			image result = *this;
			result.resize(width, height, channel, reserve_data, sampling);
			return result;
		}
		template<class T, class U>
		void resize_fixed_aspect(T width, U height, bool reserve_data = 1, bool sampling = 1) {
			if (!this->elements() || (width == this->width() && height == this->height()))
				return;
			auto newSize2D = calculate_new_wh(this->width(), this->height(), width, height);
			resize(newSize2D.w, newSize2D.h, this->channel(), reserve_data, sampling);
		}
		template<class T, class U>
		void resize_fixed_aspect_with_filled(T width, U height, pixel _filledRGBA, bool reserve_data = 1, bool sampling = 1) {
			if (!this->elements() || (width == this->width() && height == this->height()))
				return;
			image temp = *this;
			temp.resize_fixed_aspect(width, height, reserve_data, sampling);
			this->resize(width, height, this->channels(), false, sampling);
			fill_image(this, &_filledRGBA);
			size_t xbegin = (width - temp.width()) / 2;
			size_t ybegin = (height - temp.height()) / 2;
			this->crop({ ybegin, xbegin, 0 }, { ybegin + temp.height() - 1, xbegin + temp.width() - 1, this->channels() - 1 }).copy_from(temp);
		}
	};
};
