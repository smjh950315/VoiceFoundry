#pragma once
#include <string>
#include <iostream>
#include <type_traits>
#include <typeinfo>
#include <cmath>
#include <cstdint>
#include <climits>
#include <cstring>
#include <functional>
#ifdef _MSVC_LANG
#if !defined(_DEBUG)
#ifndef NDEBUG
#define NDEBUG
#endif
#endif
#pragma warning (push)
#pragma warning (disable: 4068)
#endif

#ifndef NDEBUG
#include <cassert>
#define DEBUG_ASSERT(x) assert(x)
#else
#define DEBUG_ASSERT(x) {}
#endif // !NDEBUG

#ifdef __GNUC__
#pragma GCC diagnostic ignored "-Wreturn-type"
#endif // __GNUC__

#if UINTPTR_MAX != UINT_MAX
#define PLATFORM_64BIT
#else
#define PLATFORM_32BIT
#endif
#if defined(_WIN32) || defined(_WIN64)
#define __WINDOWS__
#elif defined(__linux__) || defined(__unix__)
#define __UNIX__
#endif
// this function shold be checked before call
#define __UNCHECKED__ 
// set up a functional pointer from extern func
#define SET_CALLBACK_API(_def, _impl) decltype(_def) _def = _impl
namespace cyh {

#if defined (__FILE__) && defined (__LINE__)
	namespace detail {
		template<class T = void>
		std::string dbg_GetCodePositionString(const char* file, int line) {
			std::string retVal = "File: ";
			retVal += file;
			retVal += ", ";
			retVal += "Line: ";
			retVal += std::to_string(line);
			return retVal;
		}
	};
#define __POSITION__ cyh::detail::dbg_GetCodePositionString( __FILE__ , __LINE__ )
#else
#define __POSITION__ std::string{}
#endif
	using pvoid = void*;
	using type_info = std::type_info;

	using uchar = std::make_unsigned_t<char>;
	using ushort = std::make_unsigned_t<short>;
	using uint = std::make_unsigned_t<int>;
	using ullong = std::make_unsigned_t<long long>;

	using nuint = size_t;
	using nint = std::make_signed_t<size_t>;
	using signed_t = std::make_signed_t<size_t>;
	using ulong = unsigned long;

	using uintptr = std::uintptr_t;
	using intptr = std::intptr_t;
	using byte = std::uint8_t;
	using int8 = std::int8_t;
	using uint8 = std::uint8_t;
	using int16 = std::int16_t;
	using uint16 = std::uint16_t;
	using int32 = std::int32_t;
	using uint32 = std::uint32_t;
	using int64 = std::int64_t;
	using uint64 = std::uint64_t;
	using f32 = float;
	using f64 = double;

	using ch8 = char8_t;
	using ch16 = char16_t;
	using ch32 = char32_t;

	class environment {
	private:
		static constexpr std::uint32_t uint32_ = 0x01234567;
		static constexpr std::uint8_t cs_lowAddressValue = (const uint8_t&)uint32_;
		static constexpr std::uint8_t cs_lowByte = 0x67;
		static constexpr std::uint8_t cs_heiByte = 0x01;
	public:
		static constexpr bool is_big_endian = cs_heiByte == cs_lowAddressValue;
		static constexpr bool is_little_endian = cs_lowByte == cs_lowAddressValue;
		static constexpr bool is_64bit = UINTPTR_MAX != UINT_MAX;
		static constexpr bool is_32bit = UINTPTR_MAX == UINT_MAX;
	};

	namespace type {
		template <typename T, typename... Ts>
		inline constexpr bool is_any_of_v = (std::is_same_v<T, Ts> || ...);

		template <typename T>
		inline constexpr bool is_char_v = is_any_of_v<std::remove_const_t<std::decay_t<T>>, char, uchar, ch8, ch16, ch32, wchar_t >;

		template<typename T, typename U>
		concept same_v = std::is_same_v<T, U>;

		template<typename T>
		concept char_v = is_char_v<T>;

		template<typename T>
		concept charpointer_v = is_char_v<std::remove_pointer_t<std::remove_const_t<std::decay_t<T>>>>;

		template<typename T>
		concept container_v = requires(T t)
		{
			t.size();
			t.begin();
			t.end();
		};
		template<typename T, typename V>
		concept container_of_v = container_v<T>
			&& std::is_same_v<std::remove_cv_t<V>,
				std::remove_const_t<std::remove_cvref_t<decltype(*std::declval<T>().begin())>>>;

		template<typename T>
		concept iterable_v = requires(T t)
		{
			t.begin();
			t.end();
		};

		template<typename T>
		concept pointer_v = std::is_pointer_v<T>;

		template<typename T>
		concept mutable_container_v = requires(T t)
		{
			cyh::type::container_v<T>;
			t.push_back(*t.begin());
		};
		template<typename T, typename V>
		concept mutable_container_of_v = container_of_v<T, V> && requires(T t, V v)
		{
			t.push_back(v);
		};
		template<typename T, typename ... S>
		concept callable_v = requires(T t, S&&...s)
		{
			t(std::forward<S>(s)...);
		};

		template<typename T, typename TChar>
		concept printable_v = requires(T t)
		{
			std::declval<std::basic_ostream<TChar, std::char_traits<TChar>>>() << t;
		};

		template<typename T>
		concept string_v =
			is_char_v<decltype(std::declval<T>()[0])>
			&& std::is_assignable_v<std::basic_string_view<std::remove_const_t<std::decay_t<decltype(std::declval<T>()[0])>>>, T>;

		template<typename T>
		concept mutable_string_v = requires(T t)
		{
			t.resize(size_t(0));
			t.c_str();
		}&& string_v<T>;

		template<typename T>
		concept pointer_wrapper_v = requires(T t)
		{
			t.operator*();
			t.operator->() == (void*)0;
		}&& std::is_class_v<std::remove_const_t<std::decay_t<T>>>;
		
		namespace string_concept
		{
			template<typename T>
			concept to_stringable = requires(T t)
			{
				{ t.to_string() } -> same_v<std::string>;
			};
			template<typename T>
			concept std_tostringable = requires(T t)
			{
				{ std::to_string(t) } -> same_v<std::string>;
			};
		}
	};

	namespace detail {

		template<typename T>
		struct member_class_type;

		template<typename ClassType, class MemberType>
		struct member_class_type<MemberType ClassType::*> {
			using type = ClassType;
			using self = MemberType;
			using self_ref = self&;
			using self_ptr = self*;
		};

		template<typename T>
		struct element_type_ {
			using pure_type = std::decay_t<std::remove_cvref_t<T>>;
			template<class X>
			static constexpr std::remove_pointer_t<X> test() requires(std::is_pointer_v<X>);
			template<cyh::type::iterable_v X>
			static constexpr std::remove_cvref_t<decltype(*std::declval<X>().begin())> test() requires(!std::is_pointer_v<X> && std::is_class_v<X>);
			using type = decltype(test<pure_type>());
		};

		template<typename T, typename ... Args>
		struct callableby_ {
			template<typename U, typename ... TArgs>
			static auto test(U&& u, TArgs&& ...args) -> decltype(u(std::forward<TArgs>(args)...), std::true_type{});
			template<typename ...>
			static auto test() -> std::false_type {};
			static constexpr bool value = !std::is_same_v<decltype(test(std::declval<T>(), std::declval<Args>()...)), std::false_type>;
		};

		template<typename T, typename ... Args> requires(callableby_<T, Args...>::value)
			struct functor_type_ {
			template<class X, class ... V>
			static auto test(X&& fn, V&&...args) -> decltype(fn(std::forward<V>(args)...));
			using return_type = decltype(test(std::declval<T>(), std::declval<Args>()...));
		};

		template<class T>
		struct array_length_
		{
			static constexpr size_t total_size = sizeof(T);
			static constexpr size_t first_size = sizeof(std::declval<T>()[0]);
			static constexpr size_t element_count = total_size / first_size;
		};
	};
	namespace trait {
		template<class T>
		using elem_type = detail::element_type_<T>::type;
		template<class MemberPtrType>
		using class_of_member = typename cyh::detail::member_class_type<std::decay_t<decltype(std::declval<MemberPtrType>())>>::type;
		template<class MemberPtrType>
		using class_member_type = typename cyh::detail::member_class_type<std::decay_t<decltype(std::declval<MemberPtrType>())>>::self;
		template<class TFunc, class...Args>
		using func_return_type = typename cyh::detail::functor_type_<TFunc, Args...>::return_type;
	};
	namespace detail {
		struct null_reference {
			template<class _Any>
			bool operator == (_Any&& _any) requires(std::is_pointer_v<std::decay_t<_Any>>) {
				return nullptr == (void*)(_any);
			}
			template<class _Any>
			operator _Any() const requires(std::is_pointer_v<std::decay_t<_Any>>) {
				return (_Any)nullptr;
			}
		};

		template <class T, class U>
		struct is_addable {
			template <class X, class Y>
			static auto test(X x, Y y) -> decltype(x + y);
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>(), std::declval<U>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

		template<class T, class U>
		struct is_add_equatable {
			template <class X, class Y>
			static auto test(X x, Y y) -> decltype(x += y);
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>(), std::declval<U>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

		template<class T, class CharType>
		struct is_string_convertable {
			template <class X>
			static auto test(X x) -> decltype((std::basic_string<CharType>)x);
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

		template<class T>
		struct is_to_string_convertable {
			template <class X>
			static auto test(X x) -> decltype(x.to_string(), std::true_type{});
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

		template<class T>
		struct is_std_to_string_convertable {
			template <class X>
			static auto test(X x) -> decltype(std::to_string(x));
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};
		template<class T>
		struct is_address_available {
			template <class X>
			static auto test(X x) -> decltype(&x);
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

		template <class T, template <class...> class Template>
		struct is_specialization : std::false_type {};

		template <template <class...> class Template, class... Args>
		struct is_specialization<Template<Args...>, Template> : std::true_type {};

		template<class T>
		struct is_std_buffer {
			template<typename U>
			static auto test(U u) -> decltype(u.size(), u.data(), u.begin(), u.end(), u.resize(0), std::true_type());
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

		template<class T>
		struct is_const_std_buffer {
			template<typename U>
			static auto test(U u) -> decltype(u.size(), u.data(), u.begin(), u.end(), std::true_type());
			static std::false_type test(...);
			using type = decltype(test(std::declval<T>()));
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

		template<class T>
		struct is_string {
			static constexpr bool value = is_specialization<std::decay_t<T>, std::basic_string>::value || is_specialization<std::decay_t<T>, std::basic_string_view>::value;
		};

		template<class T>
		struct is_string_data {
			using pure_type = std::decay_t<std::remove_cvref_t<T>>;
			template<class X>
			static std::true_type test() requires (is_string<X>::value && type::is_char_v<trait::elem_type<X>>);
			template<class X>
			static std::true_type test() requires (!is_string<X>::value && type::is_char_v<trait::elem_type<X>>);
			template<class X>
			static std::false_type test();
			using type = decltype(test<pure_type>());
			static constexpr bool value = !std::is_same_v<type, std::false_type>;
		};

#ifdef _MSVC_LANG
#pragma warning (pop)
#endif

		template<class T, class...Ts>
		struct is_same_multiple : std::false_type {};

		template<class T>
		struct is_same_multiple<T> : std::true_type {};

		template<class T, class U>
		struct is_same_multiple<T, U> : std::is_same<T, U> {};

		template<class T, class U, class...V>
		struct is_same_multiple<T, U, V...> {
			static constexpr bool value = std::is_same_v<T, U>&& is_same_multiple<U, V...>::value;
		};

		template<class Base, class...Ts>
		struct is_base_multiple : std::false_type {};

		template<class Base>
		struct is_base_multiple<Base> : std::true_type {};

		template<class Base, class U>
		struct is_base_multiple<Base, U> : std::is_base_of<Base, U> {};

		template<class Base, class U, class...V>
		struct is_base_multiple<Base, U, V...> {
			static constexpr bool value = std::is_base_of_v<Base, U>&& is_base_multiple<Base, V...>::value;
		};

		template<class T, class...Ts>
		struct is_assignable_multiple : std::false_type {};

		template<class T>
		struct is_assignable_multiple<T> : std::true_type {};

		template<class T, class U>
		struct is_assignable_multiple<T, U> : std::is_base_of<T, U> {};

		template<class T, class U, class...V>
		struct is_assignable_multiple<T, U, V...> {
			static constexpr bool value = std::is_assignable_v<T, U>&& is_assignable_multiple<T, V...>::value;
		};

		template<class To, class From>
		struct is_assignable_tolvalref {
			template<class T, class F>
			static auto test(T& t, F f) -> decltype(t = f, std::true_type());
			template<class T, class F>
			static auto test(...) -> std::false_type {};
			static constexpr bool value = std::is_same_v<decltype(test<To, From>(std::declval<std::add_lvalue_reference_t<To>>(), std::declval<From>())), std::true_type>;
		};

		template<class T>
		struct is_default_validator {
			template<class X>
			static auto test(X x) -> decltype(std::decay_t<X>::is_default_value((void*)0), std::true_type{});
			static auto test(...) -> decltype(std::false_type{});
			static constexpr bool value = decltype(test(std::declval<T>()))::value;
		};

		template <typename T>
		struct is_iterator {
			template <typename U>
			static auto test(U&&) -> decltype(
				++std::declval<U>(),
				std::declval<U>()++,
				*std::declval<U>(),
				std::declval<U>() != std::declval<U>(),
				std::true_type{});

			static std::false_type test(...);

			using type = decltype(test(std::declval<T>()));
			static constexpr bool value = !std::is_void_v<type>;
		};

		template<class X, class Y>
		struct is_equal_comparable
		{
			template<class A, class B>
			static auto test(A&& a, B&& b) -> decltype(a == b, a != b, std::true_type{});
			template<class...>
			static std::false_type test(...);
			static constexpr bool value = decltype(test(std::declval<X>(), std::declval<Y>()))::value;
		};
	};

	static constexpr cyh::detail::null_reference null{};

	namespace type {
		template <class T, template <class...> class Template>
		inline constexpr bool is_specialization_v = cyh::detail::is_specialization<T, Template>::value;

		template <typename T>
		inline constexpr bool is_primitive_type_v = !std::is_class_v<std::decay_t<T>>;

		template<class T>
		inline constexpr bool is_container_v = container_v<T>;

		template<class T>
		inline constexpr bool is_numeric_v = std::is_integral_v<std::decay_t<T>> || std::is_floating_point_v<std::decay_t<T>>;

		template<class T>
		inline constexpr bool is_pure_num_v = is_any_of_v<std::decay_t<T>, short, ushort, int, uint, long, ulong, long long, ullong, float, double, long double >;

		template<class T>
		inline constexpr bool is_std_buffer_v = cyh::detail::is_std_buffer<T>::value;

		template<class T>
		inline constexpr bool is_const_std_buffer_v = cyh::detail::is_const_std_buffer<T>::value;

		template<class T, typename TChar = char>
		inline constexpr bool is_printable_v = cyh::type::printable_v<T, TChar>;

		template<class T, class U>
		inline constexpr bool is_addable_v = cyh::detail::is_addable<T, U>::value;

		template<class T, class U>
		inline constexpr bool is_add_equatable_v = cyh::detail::is_add_equatable<T, U>::value;

		// (string<CharType>)value
		template<class T, class CharType = char>
		inline constexpr bool is_string_convertable_v = cyh::detail::is_string_convertable<T, CharType>::value;

		// value.to_string()
		template<class T>
		inline constexpr bool is_to_string_convertable_v = cyh::detail::is_to_string_convertable<T>::value;

		// std::to_string(value)
		template<class T>
		inline constexpr bool is_std_to_string_convertable_v = cyh::detail::is_std_to_string_convertable<T>::value;

		// string v = value;
		template<class T, class CharType = char>
		inline constexpr bool is_string_assignable_v = std::is_assignable_v<std::basic_string<CharType>, T>;

		template<class T, class ... Ts>
		inline constexpr bool is_same_multipule_v = cyh::detail::is_same_multiple<T, Ts...>::value;

		template<class TBase, class ... Ts>
		inline constexpr bool is_base_multipule_v = cyh::detail::is_base_multiple<TBase, Ts...>::value;

		template<class T, class ... Ts>
		inline constexpr bool is_assignable_multiple_v = cyh::detail::is_assignable_multiple<T, Ts...>::value;

		template<class To, class From>
		inline constexpr bool is_assignable_tolvalref_v = cyh::detail::is_assignable_tolvalref<To, From>::value;

		template<class _Buffer, class T>
		inline constexpr bool is_buffer_of_v = cyh::type::is_std_buffer_v<_Buffer> && std::is_same_v<std::decay_t<T>, std::decay_t<decltype(*std::declval<_Buffer>().begin())>>;

		template<class T>
		inline constexpr bool is_char_buffer_v = cyh::type::is_std_buffer_v<T> && cyh::type::is_char_v<std::decay_t<decltype(*std::declval<T>().begin())>>;

		template<class T>
		inline constexpr bool is_const_char_buffer_v = cyh::type::is_const_std_buffer_v<T> && cyh::type::is_char_v<std::decay_t<decltype(*std::declval<T>().begin())>>;

		template<class T>
		inline constexpr bool is_default_validator_v = cyh::detail::is_default_validator<T>::value;

		template<class T>
		inline constexpr bool is_stdstring_v = is_specialization_v<T, std::basic_string>;

		template<class T>
		inline constexpr bool is_stdstring_view_v = is_specialization_v<T, std::basic_string_view>;

		template<class T>
		inline constexpr bool is_stdstring_data_v = cyh::detail::is_string_data<T>::value;

		template<class T, class V>
		inline constexpr bool is_diff_const_char_buffer_v = cyh::type::is_const_char_buffer_v<T>
			&& !std::is_same_v<cyh::trait::elem_type<T>, std::decay_t<V>>;

		template<class T>
		inline constexpr bool is_char_pointer_v = std::is_pointer_v<std::decay_t<T>> && cyh::type::is_char_v<std::remove_pointer_t<std::decay_t<T>>>;

		template <typename T>
		inline constexpr bool is_iterator_v = cyh::detail::is_iterator<T>::value;

		template<class T, typename ... Args>
		inline constexpr bool is_callableby_v = cyh::detail::callableby_<T, Args...>::value;

		template<class T>
		inline constexpr size_t array_length_v = cyh::detail::array_length_<T>::element_count;

		template<class X, class Y>
		inline constexpr bool is_equal_comparable_v = cyh::detail::is_equal_comparable<X, Y>::value;

		template<typename T, typename...TS>
		concept same_multi_v = is_same_multipule_v<T, TS...>;
	};

	template<class T>
	constexpr T* get_ptr(const T& const_ref) { return const_cast<T*>(&const_ref); }

	// get length of c-style string
	template<typename T>
	static constexpr size_t xstrlen(const T* _xstr, size_t _maxlen = ~size_t{}) requires(cyh::type::is_char_v<T>) {
		if (_xstr == nullptr)
			return 0;
		const T terminator = static_cast<T>('\0');
		size_t len = 0;
		while (len < _maxlen && _xstr[len] != terminator)
			++len;
		return len;
	}

	template<class T, size_t _Max = cyh::type::array_length_v<T>>
	void write_char_array(T& _arr, const char* _src) requires (std::is_bounded_array_v<T>&& cyh::type::array_length_v<T> != 0)
	{
		strncpy((char*)_arr, _src, cyh::type::array_length_v<T> -1);
		((char*)_arr)[_Max - 1] = '\0';
	}

	namespace detail
	{
		template<typename T>
		bool is_any_of_(const std::function<bool(T)>& _validator) { return false; }
		template<typename T, type::same_v<T>... TS>
		bool is_any_of_(const std::function<bool(T)>& _validator, T&& first, TS&&...other) {
			if (_validator(std::forward<T>(first)))
				return true;
			return is_any_of_(_validator, std::forward<TS>(other)...);
		}
		template<typename T>
		bool all_valid_(const std::function<bool(T)>& _validator) { return true; }
		template<typename T, type::same_v<T>... TS>
		bool all_valid_(const std::function<bool(T)>& _validator, T&& first, TS&&...other) {
			if (!_validator(std::forward<T>(first)))
				return false;
			return all_valid_(_validator, std::forward<TS>(other)...);
		}
		template<class T>
		bool basic_equal(const T& lhs, const T& rhs) requires (cyh::type::is_equal_comparable_v<T, T>) { return lhs == rhs; }
	};
	template<typename T, type::same_v<T>... TS>
	bool is_any_of(const std::function<bool(T)>& _validator, T&& first, TS&&...other)
	{
		return cyh::detail::is_any_of_(_validator, std::forward<T>(first), std::forward<TS>(other)...);
	}
	template<class T, type::container_of_v<T> _Container, class _Comp = decltype(cyh::detail::basic_equal<T>)>
	bool is_any_of(const T& _val, const _Container& src, _Comp comp = cyh::detail::basic_equal<T>) requires (cyh::type::is_callableby_v<_Comp, const T&, const T&>)
	{
		return std::find_if(src.begin(), src.end(), [&](const T& v) { return comp(v, _val); }) != src.end();
	}
	template<typename T, type::same_v<T>... TS>
	bool is_all_valid(const std::function<bool(T)>& _validator, T&& first, TS&&...other)
	{
		return cyh::detail::all_valid_(_validator, std::forward<T>(first), std::forward<TS>(other)...);
	}

	class auto_release_handler
	{
		std::function<void()> m_finish{};
		void(*p_finish)() {};
		void(*p_delete)(void*) {};
		void* p_object{};
		void safe_reset() {
			if (m_finish) m_finish();
			if (p_finish) p_finish();
			if (p_delete) p_delete(p_object);
			directly_reset();
		}
		void directly_reset() {
			m_finish = nullptr;
			p_finish = nullptr;
			p_delete = nullptr;
			p_object = nullptr;
		}
		void directly_copy(auto_release_handler& other) {
			m_finish = other.m_finish;
			p_finish = other.p_finish;
			p_delete = other.p_delete;
			p_object = other.p_object;
		}
		void take_ownership(auto_release_handler& other) {
			safe_reset();
			directly_copy(other);
			other.directly_reset();
		}
		auto_release_handler(void(*pf)()) : p_finish(pf) {}
	public:
		static auto_release_handler from_funcptr(void(*pf)()) { auto_release_handler retval{}; retval.p_finish = pf; return retval; }
		static auto_release_handler from_deleter(void(*pf)(void*), void* _ptr) {
			auto_release_handler retval{};
			retval.p_delete = pf;
			retval.p_object = _ptr;
			return retval;
		}
		auto_release_handler() {}
		auto_release_handler(const std::function<void()>& fn) : m_finish(fn) {}
		auto_release_handler(const auto_release_handler&) = delete;
		auto_release_handler(auto_release_handler&& other) noexcept { take_ownership(other); }
		auto_release_handler& operator=(const auto_release_handler&) = delete;
		auto_release_handler& operator=(auto_release_handler&& other) noexcept { take_ownership(other); return *this; }
		auto_release_handler& operator=(const std::function<void()>& fn) { safe_reset(); m_finish = fn; return *this; }
		~auto_release_handler() { safe_reset(); }
		bool empty() const { return !m_finish && !p_finish; }
		void set_funcptr(void(*pf)()) { safe_reset(); p_finish = pf; }
		void set_deleter(void(*pf)(void*), void* _ptr) { safe_reset(); p_delete = pf; p_object = _ptr; }
	};
};
#include "_enum.hpp"
