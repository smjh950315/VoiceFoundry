#pragma once

#include <cstdint>
#include <filesystem>
#include <functional>
#include <limits>
#include <string>
#include <string_view>
#include <vector>

namespace cyh::archive
{
	enum class format
	{
		zip,
		seven_zip
	};

	enum class input_entry_type
	{
		filesystem,
		virtual_directory
	};

	struct input_entry
	{
		std::filesystem::path source_path;
		std::filesystem::path archive_path;
		input_entry_type type{ input_entry_type::filesystem };

		// Creates a directory entry without requiring a directory on disk.
		static input_entry virtual_directory(const std::filesystem::path& archive_path)
		{
			return { {}, archive_path, input_entry_type::virtual_directory };
		}
	};

	// An in-memory regular file or an archive-only directory.
	// data must be empty for virtual_directory entries.
	struct input_file
	{
		std::filesystem::path archive_path;
		input_entry_type type{ input_entry_type::filesystem };
		std::string data;
	};

	struct entry_info
	{
		std::filesystem::path pathname;
		std::uint64_t size{};
		bool is_directory{};
	};

	struct create_options
	{
		int compression_level{ 6 };
		bool overwrite{};
	};

	struct extract_options
	{
		bool overwrite{};
		std::uint64_t max_entry_size{ (std::numeric_limits<std::uint64_t>::max)() };
		std::uint64_t max_total_size{ (std::numeric_limits<std::uint64_t>::max)() };
	};

	struct result
	{
		bool succeeded{};
		int error_code{};
		std::string message;

		explicit operator bool() const noexcept { return succeeded; }
	};

	// Filesystem directories are added recursively. Symlinks and special files
	// are rejected. Use input_entry::virtual_directory for archive-only folders.
	result create(const std::filesystem::path& archive_path,
		format archive_format,
		const std::vector<input_entry>& entries,
		create_options options = {});

	result create(const std::filesystem::path& archive_path,
		format archive_format,
		const std::vector<input_file>& file_datas,
		create_options options = {});

	// ZIP and 7z are detected automatically. No other archive formats are enabled.
	result list_entries(const std::filesystem::path& archive_path,
		std::vector<entry_info>& entries);

	// Only regular files and directories are extracted. Absolute/traversing paths,
	// links, and device entries are rejected. filter returns true to include an
	// entry and receives its normalized archive-relative path.
	result extract(const std::filesystem::path& archive_path,
		const std::filesystem::path& destination,
		extract_options options = {},
		const std::function<bool(const std::filesystem::path&, input_entry_type)>& filter = {});

	// Invoked once for each regular file or directory. File data is valid only
	// for the duration of the callback. extract_options::overwrite is ignored.
	result extract(const std::filesystem::path& archive_path,
		const std::function<void(const std::filesystem::path&, input_entry_type, const std::string&)>& archive_reader,
		extract_options options = {},
		const std::function<bool(const std::filesystem::path&, input_entry_type)>& filter = {});

	// Creates an archive from the contents of source_directory.
	// ignore_path optionally excludes one relative path and its complete subtree.
	// If archive_path is inside the source directory, it is excluded automatically.
	// filter receives source-relative paths; rejecting a directory rejects its subtree.
	result from_directory(const std::filesystem::path& source_directory,
		const std::filesystem::path& archive_path,
		format archive_format,
		create_options options = {},
		const std::string_view& ignore_path = {},
		const std::function<bool(const std::filesystem::path&)>& filter = {});
}
