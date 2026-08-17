#pragma once
#include "reference.hpp"
namespace cyh
{
	// The type erased compare function prototype
	// The implementation may be like 
	// `bool (void* a, void* b) { return *static_cast<T*>(a) < *static_cast<T*>(b); }`
	using TypeDecayComparator = bool(*)(void*, void*);

	// The common data types
	// NOTE: The `UNKNOWN`,`SIGNED`,`FLOAT`,`MASK_SIZE`,`CUSTOMIZE`,`POINTER`,`NULLABLE` will not be use to represent a type directly
	enum class DATATYPE : std::uint64_t {
		UNKNOWN = 0,
		SIGNED = 1ull << 6,
		FLOAT = (1ull << 7) | SIGNED,
		MASK_SIZE = 0b1111,

		POINTER = 1ull << 10,
		NULLABLE = 1ull << 11,
		CUSTOMIZE = 1ull << 12,

		BIT = 1ull << 5,
		U8 = 1ull,
		U16 = 1ull << 1,
		U32 = 1ull << 2,
		U64 = 1ull << 3,

		S8 = SIGNED | U8,
		S16 = SIGNED | U16,
		S32 = SIGNED | U32,
		S64 = SIGNED | U64,

		F32 = S32 | FLOAT,
		F64 = S64 | FLOAT,

		STRING = 1ull << 8,
		BINARY = 1ull << 9
	};

	template<class T>
	DATATYPE GetTypeFlag()
	{
		using uint64 = std::uint64_t;
		using pure_type = std::remove_cvref_t<T>;
		if constexpr (std::is_same_v<pure_type, bool>)
			return DATATYPE::BIT;
		if constexpr (std::is_pointer_v<pure_type>)
			return (DATATYPE)((uint64)DATATYPE::POINTER | (uint64)GetTypeFlag<std::remove_pointer_t<pure_type>>());
		if constexpr (std::is_same_v<reference, pure_type>)
			return DATATYPE::NULLABLE;
		if constexpr (std::is_base_of_v<reference, pure_type>)
			return (DATATYPE)((uint64)DATATYPE::NULLABLE | (uint64)GetTypeFlag<typename pure_type::value_type>());
		if constexpr (std::is_same_v<pure_type, std::string>)
			return DATATYPE::STRING;
		if constexpr (std::is_same_v<pure_type, std::vector<char>>)
			return (DATATYPE)((uint64)DATATYPE::BINARY | (uint64)DATATYPE::SIGNED);
		if constexpr (std::is_same_v<pure_type, std::vector<unsigned char>>)
			return (DATATYPE)((uint64)DATATYPE::BINARY);
		if constexpr (std::is_class_v<T>)
			return DATATYPE::CUSTOMIZE;
		uint64 result = (uint64)DATATYPE::UNKNOWN;
		if constexpr (std::is_floating_point_v<T>) {
			result |= (uint64)DATATYPE::FLOAT;
		} else if constexpr (std::is_signed_v<pure_type>) {
			result |= (uint64)DATATYPE::SIGNED;
		}
		result |= static_cast<uint64>(sizeof(pure_type) & 0b1111);
		return (DATATYPE)result;
	}

	// Get the comparator of type what `dataType` indicated
	TypeDecayComparator GetTypeDecayComparator(DATATYPE dataType);

	// Get the comparator of type `T`
	template<class T>
	TypeDecayComparator GetTypeDecayComparator_() { return GetTypeDecayComparator(GetTypeFlag<T>()); }
};
