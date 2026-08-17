#pragma once
#include <cyh/iterator.hpp>
#include <cyh/exceptions.hpp>
#include <functional>
#include <algorithm>
namespace cyh::container {
	template<class T>
	using ContentType = T::value_type;

	template<class T>
	inline constexpr bool is_primitive_container_v = cyh::type::is_container_v<std::decay_t<T>> && cyh::type::is_primitive_type_v<std::decay_t<ContentType<T>>>;

	template<class T>
	inline constexpr bool is_num_container_v = cyh::type::is_container_v<std::decay_t<T>> && cyh::type::is_numeric_v<std::decay_t<ContentType<T>>>;

	template<class T, type::container_v _Container>
	T multiply_(const _Container& _input)
	{
		if (_input.size() == 0)
			return T{};
		auto beg = _input.begin();
		auto end = _input.end();
		T result = 1;
		do {
			result *= static_cast<T>(*beg);
		} while (++beg != end);
		return result;
	}

	template<class T, type::container_v _Container>
	T sum_(const _Container& _input)
	{
		if (_input.size() == 0)
			return T{};
		auto beg = _input.begin();
		auto end = _input.end();
		T result = {};
		do {
			result += static_cast<T>(*beg);
		} while (++beg != end);
		return result;
	}

	template<type::container_v _Container>
	auto multiply(const _Container& _input)
	{
		return cyh::container::multiply_<std::remove_cvref_t<decltype(*std::declval<_Container>().begin())>>(_input);
	}

	template<type::container_v _Container>
	auto sum(const _Container& _input)
	{
		return cyh::container::sum_<std::remove_cvref_t<decltype(*std::declval<_Container>().begin())>>(_input);
	}

	template<type::container_v _Container1, type::container_v _Container2>
	bool is_equal(const _Container1& lhs, const _Container2& rhs)
		requires (cyh::type::is_equal_comparable_v<cyh::trait::elem_type<_Container1>, cyh::trait::elem_type<_Container2>>
				  && cyh::type::is_container_v<_Container1> && cyh::type::is_container_v<_Container2>)
	{
		auto beg1 = lhs.begin();
		auto end1 = lhs.end();
		auto beg2 = rhs.begin();
		auto end2 = rhs.end();
		auto size1 = std::distance(beg1, end1);
		if (size1 != std::distance(beg2, end2))
			return false;
		if (size1 == 0)
			return true;

		do {
			if (*beg1 != *beg2)
				return false;
			++beg2;
		} while (++beg1 != end1);
		return true;
	}

	template<type::mutable_container_v _Container, type::callable_v<cyh::trait::elem_type<_Container>> _Func>
	_Container generate_sequence(cyh::trait::elem_type<_Container>&& beg, size_t _count, _Func&& _gen) 
		requires (std::is_convertible_v<cyh::trait::elem_type<_Container>, cyh::trait::func_return_type<_Func, cyh::trait::elem_type<_Container>>>)
	{
		_Container result{};		
		auto last = beg;
		result.push_back(last);
		for (size_t i = 1; i < _count; ++i) {
			last = _gen(last);
			result.push_back(last);
		}
		return result;
	}

	// To use operators, specializtion `struct cyh::container::operator_ex::customize_op_<Your type>`
	// Then `implement static size_t size(T* t)` and `static auto data(T* t)`
	namespace operator_ex
	{
		template<class T>
		requires(std::is_class_v<std::remove_cvref_t<T>>)
		struct customize_op_
		{
			using value_type = std::remove_pointer_t<std::remove_cvref_t<decltype(std::declval<T>().data())>>;
			static constexpr size_t size(T* t) { return t->size(); }
			static constexpr value_type* data(T* t) { return t->data(); }
		};

		template<class T>
		concept CanOpSpecilize = requires(T* t)
		{
			customize_op_<T>::size(t);
			customize_op_<T>::data(t);
		};

		template<class T>
		constexpr bool can_op_specilize_v = !cyh::type::is_pure_num_v<T> && CanOpSpecilize<T>;

#define __CYH_VEC_BATCH_OP( T, act ) \
	using op = customize_op_< T >; \
	auto ptr = get_ptr(src); \
	auto sz = op::size(ptr); \
	auto data = op::data(ptr); \
	for (decltype(sz) i = 0; i < sz; ++i) \
		data[i] act num; \
	return src

#define __CYH_VEC_VEC_OP( T, V, act ) \
	using op1 = customize_op_< T >; \
	using op2 = customize_op_< V >; \
	auto ptr1 = get_ptr(src1); \
	auto sz1 = op1::size(ptr1); \
	auto data1 = op1::data(ptr1); \
	auto ptr2 = get_ptr(src2); \
	auto sz2 = op2::size(ptr2); \
	auto data2 = op2::data(ptr2); \
	auto sz = std::min(sz1, sz2); \
	for (decltype(sz) i = 0; i < sz; ++i) \
		data1[i] act data2[i]; \
	return src1
		template<class _Container, typename N>
		_Container& operator+=(_Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			__CYH_VEC_BATCH_OP(_Container, += );
		}
		template<class _Container, typename N>
		_Container& operator-=(_Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			__CYH_VEC_BATCH_OP(_Container, -= );
		}
		template<class _Container, typename N>
		_Container& operator*=(_Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			__CYH_VEC_BATCH_OP(_Container, *= );
		}
		template<class _Container, typename N>
		_Container& operator/=(_Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			__CYH_VEC_BATCH_OP(_Container, /= );
		}

		template<class _Container1, class _Container2>
		_Container1& operator+=(_Container1& src1, const _Container2& src2) requires (can_op_specilize_v<_Container1> && can_op_specilize_v<_Container2>)
		{
			__CYH_VEC_VEC_OP(_Container1, _Container2, +=);
		}
		template<class _Container1, class _Container2>
		_Container1& operator-=(_Container1& src1, const _Container2& src2) requires (can_op_specilize_v<_Container1>&& can_op_specilize_v<_Container2>)
		{
			__CYH_VEC_VEC_OP(_Container1, _Container2, -=);
		}
		template<class _Container1, class _Container2>
		_Container1& operator*=(_Container1& src1, const _Container2& src2) requires (can_op_specilize_v<_Container1>&& can_op_specilize_v<_Container2>)
		{
			__CYH_VEC_VEC_OP(_Container1, _Container2, *=);
		}
		template<class _Container1, class _Container2>
		_Container1& operator/=(_Container1& src1, const _Container2& src2) requires (can_op_specilize_v<_Container1>&& can_op_specilize_v<_Container2>)
		{
			__CYH_VEC_VEC_OP(_Container1, _Container2, /=);
		}
#undef __CYH_VEC_BATCH_OP

		template<class _Container, typename N>
		_Container operator+(const _Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			_Container ret = src;
			ret += num;
			return ret;
		}
		template<class _Container, typename N>
		_Container operator-(const _Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			_Container ret = src;
			ret -= num;
			return ret;
		}
		template<class _Container, typename N>
		_Container operator*(const _Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			_Container ret = src;
			ret *= num;
			return ret;
		}
		template<class _Container, typename N>
		_Container operator/(const _Container& src, N num) requires (can_op_specilize_v<_Container>&& cyh::type::is_pure_num_v<N>)
		{
			_Container ret = src;
			ret /= num;
			return ret;
		}

		template<class _Container1, class _Container2>
		_Container1 operator+(const _Container1& src, const _Container2& src2) requires (can_op_specilize_v<_Container1>&& can_op_specilize_v<_Container2>)
		{
			_Container1 ret = src;
			ret += src2;
			return ret;
		}
		template<class _Container1, class _Container2>
		_Container1 operator-(const _Container1& src, const _Container2& src2) requires (can_op_specilize_v<_Container1>&& can_op_specilize_v<_Container2>)
		{
			_Container1 ret = src;
			ret -= src2;
			return ret;
		}
		template<class _Container1, class _Container2>
		_Container1 operator*(const _Container1& src, const _Container2& src2) requires (can_op_specilize_v<_Container1>&& can_op_specilize_v<_Container2>)
		{
			_Container1 ret = src;
			ret *= src2;
			return ret;
		}
		template<class _Container1, class _Container2>
		_Container1 operator/(const _Container1& src, const _Container2& src2) requires (can_op_specilize_v<_Container1>&& can_op_specilize_v<_Container2>)
		{
			_Container1 ret = src;
			ret /= src2;
			return ret;
		}
	};
};
