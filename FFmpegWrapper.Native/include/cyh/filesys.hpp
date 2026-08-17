#pragma once
#include "typedef.hpp"
#include "exceptions.hpp"
#include "bstream.hpp"
#include <fstream>
#include <filesystem>
#include <functional>
#include <list>
#include <unordered_map>
#include <cyh/memory_helper.hpp>
#include <cyh/misc.hpp>
namespace cyh {
	namespace filesys {
		using namespace std::filesystem;
		struct file_read_options {
			uintmax_t begin{ 0 };
			uintmax_t count{ uintmax_t(-1) };
		};
		struct file_write_options {
			uintmax_t begin{ 0 };
			uintmax_t count{ uintmax_t(-1) };
			bool fill{};
			bool create_if_not_exists{1};
			bool modify{};
			bool overwrite{};
		};
		bool is_exists_regular_file(const std::filesystem::path& _path);
		bool is_readable_file(const std::filesystem::path& _path);
		bool is_writable_file(const std::filesystem::path& _path);

		namespace details {
			extern void append_path_impl_(std::filesystem::path& _path, const std::filesystem::path& _rpath);
			extern void append_path(std::filesystem::path& _path);

			template<class T, class ...Xs>
			static void append_path(std::filesystem::path& _path, const T& _rpath, Xs..._paths) {
				append_path_impl_(_path, _rpath);
				append_path(_path, _paths...);
			}

			int read_bytes_unchecked(std::fstream* ifstr,
									 void* _buff,
									 uintmax_t* io_size);
			int write_bytes_unchecked(std::fstream* ofstr,
									  const void* _buff,
									  uintmax_t* io_size);
		};

		int create_file_ex(const std::filesystem::path& _path,
						   bool _overwrite, bool _create_dir_recursize);
		int create_directory_ex(const std::filesystem::path& _path,
								bool _overwrite, bool _create_dir_recursive);
		int copy_file_ex(const std::filesystem::path& _src, const std::filesystem::path& _dst,
						 bool overwrite, bool create_dir_recursive);
		int create_symbol(const std::filesystem::path& _to, const std::filesystem::path& _newlink,
						  bool hard_if_file);

		int remove_entry(const std::filesystem::path& _path);

		bool read_bytes_callback(const std::filesystem::path& _path,
								 std::function<std::uintmax_t(void*, const void*, std::uintmax_t)> write_to_data,
								 void* data,
								 file_read_options opt = {});
		bool write_bytes_callback(const std::filesystem::path& _path,
								  std::function<std::uintmax_t(void*, void*, std::uintmax_t)> read_from_data,
								  void* data,
								  const void* _fill = 0,
								  std::uintmax_t _fillcount = 0,
								  file_write_options opt = {});
		template<type::mutable_container_of_v<char> T>
		bool read_bytes(const std::filesystem::path& _path, T& data, file_read_options opt = {})
		{
			return read_bytes_callback(_path,
									   [&](auto, const void* input, auto length)
									   {
										   auto size = data.size();
										   data.resize(size + length);
										   MemoryHelper::Copy<char>(data.data() + size, (void*)input, length);
										   return length;
									   }, 0, opt);
		}
		template<type::container_of_v<char> T>
		bool write_bytes(const std::filesystem::path& _path, const T& data, file_write_options opt = {}) 
		{
			size_t currentIndex = 0;
			size_t length = data.size();
			return write_bytes_callback(_path,
										[&](auto, void* output, auto bufflen)
										{
											auto maxRead = std::min((size_t)bufflen, length - currentIndex);
											MemoryHelper::Copy<char>(output, (char*)data.data() + currentIndex, maxRead);
											currentIndex += maxRead;
											return maxRead;
										}, 0, 0, 0, opt);
		}

		template<class T>
		std::vector<T> read_bytes(const std::filesystem::path& _path, bool* _isSuccess = 0, file_read_options options = {}) {
			std::vector<T> result;
			bool success = read_bytes(_path, result, options);
			if (_isSuccess)
				*_isSuccess = success;
			return result;
		}
		
		// Cached information of std::filesystem::directory_entry
		struct entry_status_ex {
			std::filesystem::path fullpath{};
			union {
				struct {
					uint64 hi{}, mi{}, lo{};
				} _placeholder{};
				struct {
					int64 updated{};
					uint64 size;
					int is_exist;
					int is_directory;
				} info;
			};
			entry_status_ex() {}
			entry_status_ex(const entry_status_ex& other);
			entry_status_ex(entry_status_ex&& other) noexcept;
			entry_status_ex& operator=(const entry_status_ex& other);
			entry_status_ex& operator=(entry_status_ex&& other) noexcept;
			~entry_status_ex() {}
		};

		struct entry_compare_result {
			union {
				uint64 _placeholder[3];
				struct {
					int64 size_diff;
					int is_deleted;
					int is_modified;
					int is_created;
					int is_difftype;
				} details{};
			};
			bool is_changed() const;
			entry_compare_result();
			entry_compare_result(const entry_compare_result&);
			entry_compare_result(entry_compare_result&&) noexcept;
			entry_compare_result& operator=(const entry_compare_result&);
			entry_compare_result& operator=(entry_compare_result&&) noexcept;
			~entry_compare_result() {}
			static entry_compare_result compare(const entry_status_ex& lhs, const entry_status_ex& rhs, void* _cmp_buffer = 0, size_t _cmp_buffer_length = 0);
			static entry_compare_result compare(const std::filesystem::path& lhs, const std::filesystem::path& rhs);
		};

		entry_status_ex get_status(const std::filesystem::path& _path);

		entry_status_ex get_status(const std::filesystem::directory_entry& _ent);

		int get_subentries_status(const std::filesystem::path& _path, void(*write)(void*, entry_status_ex*), void* output,
								  bool _recursive = false, const std::function<bool(const entry_status_ex&)>& _result_filter = {});

		int get_subentries_path(const std::filesystem::path& _path, void(*write)(void*, std::filesystem::path*), void* output,
								bool _recursive, bool _related = false, std::function<bool(const std::filesystem::directory_entry&)> filter = {});

		int compare_entries(std::unordered_map<std::filesystem::path, entry_compare_result>& result,
							void(_iterEntries)(const void*, const std::function<void(const entry_status_ex&)>&),
							const std::filesystem::path& lpath, const void* lhs,
							const std::filesystem::path& rpath, const void* rhs);

		int get_subentries_status(const std::filesystem::path& _path, std::list<entry_status_ex>& dest, bool _recursive = false,
								  const std::function<bool(const entry_status_ex&)>& _result_filter = {});

		int get_subentries_path(const std::filesystem::path& _path, std::list<std::filesystem::path>& dest, bool _recursive, bool _related = false,
								std::function<bool(const std::filesystem::directory_entry&)> filter = {});

		int compare_entry(entry_compare_result& result, const entry_status_ex& lhs, const entry_status_ex& rhs);

		int compare_entry(entry_compare_result& result, const std::filesystem::path& lhs, const std::filesystem::path& rhs);

		int compare_entries(std::unordered_map<std::filesystem::path, entry_compare_result>& result,
							const std::filesystem::path& lpath, const std::list<entry_status_ex>& lhs,
							const std::filesystem::path& rpath, const std::list<entry_status_ex>& rhs);

		int compare_entries(std::unordered_map<std::filesystem::path, entry_compare_result>& result, const std::filesystem::path& lpath, const std::filesystem::path& rpath);


		template <typename... Args>
		std::filesystem::path new_path(const std::filesystem::path& p, Args... args) {
			std::filesystem::path result = p;
			cyh::filesys::details::append_path(result, std::forward<Args>(args)...);
			return result;
		}
	};

	class file_stream : public cyh::iobstream_<std::fstream> {
	public:
		file_stream();
		file_stream(const file_stream&) = delete;
		file_stream(file_stream&& other) noexcept;
		file_stream& operator=(const file_stream&) = delete;
		file_stream& operator=(file_stream&& other) noexcept;
		file_stream(const std::filesystem::path& _path, std::fstream::openmode _openmode = std::ios::in | std::ios::out | std::ios::binary);
		virtual ~file_stream() = default;
		void open(const std::filesystem::path& _path, std::fstream::openmode _openmode = std::ios::in | std::ios::out | std::ios::binary);
	};
};
