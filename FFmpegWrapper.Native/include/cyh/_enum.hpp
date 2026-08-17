#pragma once
#include <type_traits>
namespace cyh::enums {
	template<typename _Enum>
	bool has_flag(_Enum _src, _Enum _pattern)
	{
		return static_cast<uint64>(_src) & static_cast<uint64>(_pattern);
	}
	template<typename _Enum, type::same_v<_Enum> ..._Enums>
	bool has_any_flags(_Enum _src, _Enum&& _pattern1, _Enums&&..._patterns)
	{
		return cyh::is_any_of(std::function<bool(_Enum)>{[=](_Enum e) { return has_flag(_src, e); }},
					  std::forward<_Enum>(_pattern1),
					  std::forward<_Enums>(_patterns)...);
	}

	namespace operator_ex
	{
		template<typename _Enum>
		_Enum operator|(const _Enum& left, const _Enum& right) requires (std::is_enum_v<_Enum>)
		{
			return static_cast<_Enum>(static_cast<uint64>(left) | static_cast<uint64>(right));
		}
		template<typename _Enum>
		_Enum operator&(const _Enum& left, const _Enum& right) requires (std::is_enum_v<_Enum>)
		{
			return static_cast<_Enum>(static_cast<uint64>(left) & static_cast<uint64>(right));
		}

		template<typename _Enum>
		_Enum& operator|=(_Enum& left, const _Enum& right) requires (std::is_enum_v<_Enum>)
		{
			left = (left | right);
			return left;
		}
		template<typename _Enum>
		_Enum& operator&=(_Enum& left, const _Enum& right) requires (std::is_enum_v<_Enum>)
		{
			left = (left & right);
			return left;
		}

		template<typename _Enum, typename T>
		_Enum operator|(const _Enum& left, const T& right) requires (std::is_enum_v<_Enum> && std::is_integral_v<T>)
		{
			return static_cast<_Enum>(static_cast<uint64>(left) | static_cast<uint64>(right));
		}
		template<typename _Enum, typename T>
		_Enum operator&(const _Enum& left, const T& right) requires (std::is_enum_v<_Enum> && std::is_integral_v<T>)
		{
			return static_cast<_Enum>(static_cast<uint64>(left) & static_cast<uint64>(right));
		}

		template<typename _Enum, typename T>
		_Enum& operator|=(_Enum& left, const T& right) requires (std::is_enum_v<_Enum> && std::is_integral_v<T>)
		{
			left = (left | static_cast<_Enum>(right));
			return left;
		}
		template<typename _Enum, typename T>
		_Enum& operator&=(_Enum& left, const T& right) requires (std::is_enum_v<_Enum> && std::is_integral_v<T>)
		{
			left = (left & static_cast<_Enum>(right));
			return left;
		}
	};
};