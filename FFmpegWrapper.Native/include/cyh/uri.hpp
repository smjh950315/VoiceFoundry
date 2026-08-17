#pragma once
#include <iostream>
#include <cyh/text.hpp>
namespace cyh
{
	class uri
	{
		std::string m_uri;
		std::string_view m_protocol, m_host, m_suburi;
		bool m_valid{};
		void clear();
		void parse();
	public:
		std::string_view protocol() const;
		std::string_view host() const;
		std::string_view suburi() const;
		bool is_valid() const;
		uri() = default;
		template<cyh::type::string_v T>
		uri(const T& str) : uri(cyh::to_string(str)) {}
		uri(const std::string& _uri);
		uri(const uri& other);
		uri(uri&& other) noexcept;
		uri& operator=(const uri& other);
		uri& operator=(uri&& other) noexcept;
		virtual ~uri() = default;
		bool operator==(const uri& _other) const;
		bool operator!=(const uri& _other) const;
		std::string to_string() const;
	};
};
