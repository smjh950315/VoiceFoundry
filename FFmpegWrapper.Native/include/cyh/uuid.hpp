#pragma once

#include <array>
#include <compare>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>

namespace cyh
{
	struct uuid
	{
		static constexpr std::size_t byte_size = 16;
		static constexpr std::size_t string_size = 36;
		using storage_type = std::array<std::uint8_t, byte_size>;

		uuid() noexcept = default;
		explicit uuid(const storage_type& bytes) noexcept;

		// Generate a random version 4 UUID. UUIDs from this generator are not
		// suitable for secrets or security tokens.
		static uuid generate();

		// Parse the canonical xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx form.
		// The output is unchanged when parsing fails.
		static bool parse(uuid& output, std::string_view text) noexcept;

		const storage_type& bytes() const noexcept;
		bool is_nil() const noexcept;
		std::string to_string() const;

		auto operator<=>(const uuid&) const noexcept = default;

	private:
		storage_type m_bytes{};
	};
}
