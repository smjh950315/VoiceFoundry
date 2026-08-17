#pragma once
#include <cyh/typedef.hpp>
#include <cyh/misc.hpp>
namespace cyh::graphic
{
	class gif_writer
	{
		class writer_impl;
		writer_impl* m_impl{};
	public:
		gif_writer();
		virtual ~gif_writer();
		gif_writer(const gif_writer&) = delete;
		gif_writer(gif_writer&& other) noexcept;
		gif_writer& operator=(const gif_writer&) = delete;
		gif_writer& operator=(gif_writer&& other) noexcept;		
		bool is_open() const;
		// should be in RGBA format
		bool add_frame(void* pixels, int centiSecondsPerFrame);
		void open_write(int w, int h);
		void close_write();
		// result will only available after close_write() is been called.
		bool export_bytes(uint64(*_write)(void*, const void*, uint64), void* userData);
		bool export_bytes(const std::function<uint64(const void*, uint64)>& _write);
		template<cyh::type::mutable_container_of_v<char> _Output>
		bool export_bytes(_Output& output) {
			return this->export_bytes(write_std_container<_Output, uint64>, &output);
		}
	};
};
