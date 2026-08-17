#pragma once
#include <cyh/typedef.hpp>
#include <array>
#include <memory>
namespace cyh::encryption {

	namespace detail
	{
		class sha256_context;
		class md5_context;
	};

	class SHA256 final {
		std::unique_ptr<detail::sha256_context> m_context;
	public:
		SHA256();
		~SHA256();
		SHA256(const SHA256&) = delete;
		SHA256(SHA256&&) noexcept;
		SHA256& operator=(const SHA256&) = delete;
		SHA256& operator=(SHA256&&) noexcept;
		bool Update(const void* data, std::size_t size);
		bool Finish(std::array<unsigned char, 32>& digest);

		// output: must at lease large than 32 bytes
		static bool HashDataUnsafe(const void* data, std::size_t size, void* output);

		template<cyh::type::mutable_container_v T>
		static bool HashData(const void* data, size_t size, T* outputPtr)
		{
			if (!outputPtr) return false;
			outputPtr->resize(32);
			return HashDataUnsafe(data, size, outputPtr->data());
		}
	};

	class MD5 final {
		std::unique_ptr<detail::md5_context> m_context;
	public:
		MD5();
		~MD5();
		MD5(const MD5&) = delete;
		MD5(MD5&&) noexcept;
		MD5& operator=(const MD5&) = delete;
		MD5& operator=(MD5&&) noexcept;
		bool Update(const void* data, std::size_t size);
		bool Finish(std::array<unsigned char, 16>& digest);

		// output: must at lease large than 16 bytes
		static bool HashDataUnsafe(const void* data, std::size_t size, void* output);

		template<cyh::type::mutable_container_v T>
		static bool HashData(const void* data, size_t size, T* outputPtr)
		{
			if (!outputPtr) return false;
			outputPtr->resize(16);
			return HashDataUnsafe(data, size, outputPtr->data());
		}
	};

};
