#pragma once
#include <cyh/typedef.hpp>
#include <cyh/reference.hpp>
#include <cyh/filesys.hpp>
namespace cyh::graphic {
	class gif_reader {
		reference m_impl{};
		bool m_cache_frames{};
	public:
		struct frame {
			std::string bytes;
			uint width{};
			uint height{};
			// centiseconds
			uint duration{};
			void* pixel{};
		};
	private:
		mutable ref<std::vector<ref<frame>>> m_frames;
	public:
		struct iterator_handle
		{
			reference parent;
			ref<std::vector<ref<frame>>> frames;
		};
		struct iterator {
			ref<iterator_handle> handle;
			reference impl;
			mutable ref<frame> temp_frame{};
			bool cache_frames{};
			iterator() noexcept {}
			~iterator() = default;
			iterator& operator++();
			void operator++(int);
			const frame& operator*() const;
			const frame* operator->() const;
			bool operator==(const iterator& other) const;
			bool operator!=(const iterator& other) const;
		};
	private:
		// pos: 0=begin non-zero=end
		void setup_iterator(iterator& it, int pos) const;
	public:
		gif_reader(bool cacheFrames=false);
		virtual ~gif_reader();
		gif_reader(const gif_reader&) = delete;
		gif_reader(gif_reader&& other) noexcept;
		gif_reader& operator=(const gif_reader&) = delete;
		gif_reader& operator=(gif_reader&& other) noexcept;
		bool is_open() const;
		bool open_read(void* data, size_t length);
		bool open_read(const std::filesystem::path& _gifFile);
		void close_read();
		uint width() const;
		uint height() const;
		uint frameCount() const;
		uint repeatCount() const;
		bool repeatsInfinitely() const;
		iterator begin() const;
		iterator end() const;
	};
};
