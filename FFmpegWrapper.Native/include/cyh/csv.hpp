#pragma once
#include <cyh/typedef.hpp>
#include <cyh/filesys.hpp>
#include <cyh/reference.hpp>
namespace cyh
{	
	class csv_reader
	{
		using row = std::vector<std::string>;
		ref<std::vector<row>> m_rows;
		ref<std::unordered_map<std::string, size_t>> m_headers;
		mutable size_t m_current{};
		bool m_has_headers{};
	public:
		// Parses comma-separated records with quoted fields, doubled-quote escapes,
		// embedded quoted newlines, and CRLF/LF record endings. Returns empty on malformed quoting.
		static ref<csv_reader> from_text(const std::string& _txt, bool hasHeader);	
		csv_reader() {}
		csv_reader(const csv_reader&) = default;
		csv_reader(csv_reader&&) noexcept = default;
		csv_reader& operator=(const csv_reader&) = default;
		csv_reader& operator=(csv_reader&&) noexcept = default;
		virtual ~csv_reader() = default;
		bool prev() const;
		bool next() const;
		bool content(size_t index, std::string_view& value) const;
		bool content(const std::string_view& title, std::string_view& value) const;
		size_t row_number() const;
		size_t size() const;
		bool to_row(size_t rowNumber) const;
		bool has_headers() const;
		// Returned views remain valid while this reader (and its shared row/header storage) remains alive.
		std::unordered_map<std::string_view, size_t> get_headers() const;
	};
};
