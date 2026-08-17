#pragma once
#include <cyh/typedef.hpp>
#include <cyh/reference.hpp>
#include <cyh/datatype.hpp>
#include <vector>
#include "my_vec.hpp"
namespace cyh::container
{
	class ndarray;

	// The enum to represent the internal datatype hold by `ndarray`, however there is some limitation (see below).
	// NOTE: The `ndarray` can accept numeric types only.
	using NDARRAY_TYPE = cyh::DATATYPE;

	template<class T>
	class ndarray_;

	namespace details
	{
		template<class T>
		using vec = std::vector<T>;

		template<class T>
		vec<T> get_begin_of(const vec<T>& in, size_t count) {
			auto max = count < in.size() ? count : in.size();
			vec<T> ret;
			for (size_t i = 0; i < max; ++i)
				ret.push_back(in[i]);
			return ret;
		}

		struct array_data
		{
			myvec<unsigned char> data;
			size_t typesize{1};
			array_data() = default;
			~array_data() = default;
			array_data(const array_data&) = delete;
			array_data(array_data&&) noexcept = delete;
			array_data& operator=(const array_data&) = delete;
			array_data& operator=(array_data&&) noexcept = delete;
			void resize(const vec<size_t>& _shape, size_t _typesize);
		};

		class nditerator
		{
		protected:
			static void copy_to_left(nditerator* l, const nditerator* r);
			static void move_to_left(nditerator* l, nditerator* r);
			static void move_next(nditerator* it);
			static void move_next(nditerator* it, int step);
		public:
			using value_type = unsigned char;
			using iterator = nditerator;
			using reference = value_type&;
			using pointer = value_type*;
			ref<array_data> data;
			ref<vec<size_t>> shape_r;
			ref<vec<MyVec2<size_t>>> range;
			vec<size_t> pos;
			size_t dim{};
			size_t typesize{};

			bool is_full_range{};
			size_t offset_if_fullrange{ 0 };
			nditerator() {}
			nditerator(const nditerator&);
			nditerator(nditerator&&) noexcept;
			nditerator& operator=(const nditerator&);
			nditerator& operator=(nditerator&&) noexcept;
			nditerator(const ref<array_data>& d, const vec<size_t>& dshape, const vec<MyVec2<size_t>>& r, bool is_fullrange = {});
			virtual ~nditerator();
			const value_type& operator*() const;
			value_type& operator*();
			const pointer operator->() const;
			pointer operator->();
			iterator& operator++();
			iterator operator++(int);
			void shift(int _offset);
			bool operator == (const iterator& rhs) const;
			bool operator != (const iterator& rhs) const;
		};

		template<class T>
		class nditerator_ final : private nditerator
		{
		public:
			using value_type = T;
			using iterator = nditerator_<T>;
			using reference = value_type&;
			using pointer = value_type*;
			nditerator_(const iterator& _other) {
				copy_to_left(this, &_other);
			}
			nditerator_(iterator&& _other) noexcept {
				move_to_left(this, &_other);
			}
			iterator& operator=(const iterator& _other) {
				copy_to_left(this, &_other);
				return *this;
			}
			iterator& operator=(iterator&& _other) noexcept {
				move_to_left(this, &_other);
				return *this;
			}
			nditerator_(const nditerator& it) { copy_to_left(this, &it); }
			nditerator_(nditerator&& it) { move_to_left(this, &it); }
			~nditerator_() {}
			const value_type& operator*() const {
				return *(this->operator->());
			}
			value_type& operator*() {
				return *(this->operator->());
			}
			const pointer operator->() const {
				return (pointer)(nditerator::operator->());
			}
			pointer operator->() {
				return (pointer)(nditerator::operator->());
			}
			iterator& operator++() {
				move_next(this);
				return *this;
			}
			iterator operator++(int) {
				iterator ret = *this;
				move_next(this);
				return ret;
			}
			void shift(int _offset) { 
				move_next(this, _offset);
			}
			bool operator == (const iterator& rhs) const {
				return nditerator::operator==(rhs);
			}
			bool operator != (const iterator& rhs) const {
				return !(*this == rhs);
			}
		};
	};

	// This class represents a multi-dimensional array with elements of the same type.
	// It provides functions for accessing and manipulating the data in the array, as well as some utility functions for working with the shape and type of the array.
	class ndarray
	{
	public:
		using iterator = details::nditerator;
		template<class T>
		using typed_iterator = details::nditerator_<T>;
		using func_op_from_data = void(*)(void*, const void*);
		using func_op_to_data = void(*)(const void*, void*);
		using func_print_data = void(*)(void*);
		template<class T>
		using vec = std::vector<T>;
		// The enum to represent the internal datatype hold by `ndarray`, however there is some limitation (see below).
		// NOTE: The `ndarray` can accept numeric types only.
		using NDARRAY_TYPE = cyh::container::NDARRAY_TYPE;
		template<class T>
		static NDARRAY_TYPE get_typeflag();
		static size_t get_typesize(NDARRAY_TYPE _type);
		static bool is_signed(NDARRAY_TYPE _type);
		static bool is_float(NDARRAY_TYPE _type);
		static bool is_supported_type(NDARRAY_TYPE _type);
	private:
		std::uint64_t m_typeflag;
		ref<details::array_data> m_data;
		vec<MyVec2<size_t>> m_range{};
		vec<size_t> m_datashape;
	protected:
		// This function will return the size of the dimension of this array with the given index, which is determined by the range of this array.
		// If the index is out of range, return 0.
		size_t shape_of_index(size_t _idx) const;
		template<class T>
		ndarray(T* ptr = nullptr) : m_typeflag((uint64_t)ndarray::get_typeflag<T>()) { }
	public:
		// This function will copy the content of the right array to the left array, 
		// including the internal buffer, the shape and the type. The internal buffer will be shared between the two arrays.
		static void copy_to_left(ndarray* l, const ndarray* r);
		// This function will move the content of the right array to the left array, 
		// including the internal buffer, the shape and the type. The internal buffer will be shared between the two arrays.
		static void move_to_left(ndarray* l, ndarray* r);
		// Get the function pointer of print function for the given type. The print function should take a pointer to the data and print it in a human-readable format.
		static func_print_data get_print_func(NDARRAY_TYPE _type);
		// Get the one of last dimension of array by index which shared internal buffer with current instance.
		ndarray operator[](size_t idx) const;
		// Get iterators of this array.
		// The type of the returned iterators is byte (unsigned char), and the size of each element is determined by the type of this array.
		iterator begin();
		// Get iterators of this array.
		// The type of the returned iterators is byte (unsigned char), and the size of each element is determined by the type of this array.
		iterator end();
		// Get iterators of this array.
		// The type of the returned iterators is byte (unsigned char), and the size of each element is determined by the type of this array.
		const iterator begin() const;
		// Get iterators of this array.
		// The type of the returned iterators is byte (unsigned char), and the size of each element is determined by the type of this array.
		const iterator end() const;
		// Get iterators with the given type. The type should be the same as the type of this array, otherwise the behavior is undefined.
		template<class T>
		[[nodiscard("type check is required")]] 
		typed_iterator<T> begin_t();
		// Get iterators with the given type. The type should be the same as the type of this array, otherwise the behavior is undefined.
		template<class T>
		[[nodiscard("type check is required")]] 
		typed_iterator<T> end_t();
		// Get iterators with the given type. The type should be the same as the type of this array, otherwise the behavior is undefined.
		template<class T>
		[[nodiscard("type check is required")]]
		const typed_iterator<T> begin_t() const;
		// Get iterators with the given type. The type should be the same as the type of this array, otherwise the behavior is undefined.
		template<class T>
		[[nodiscard("type check is required")]] 
		const typed_iterator<T> end_t() const;
		ndarray(NDARRAY_TYPE _type = NDARRAY_TYPE::U8);
		ndarray(const ndarray&);
		ndarray(ndarray&&) noexcept;
		ndarray& operator=(const ndarray&);
		ndarray& operator=(ndarray&&) noexcept;
		// The destructor of this class will not deallocate the internal buffer, but will decrease the reference count of the internal buffer.
		virtual ~ndarray() {}
		// This function will return true if the total number of elements in this array is 0, otherwise return false.
		bool empty() const;
		// This function will return true if this array is the only one that shares the internal buffer, otherwise return false.
		bool is_unique() const;
		// This function will return true if the range of this array is the same as the shape of internal buffer, otherwise return false.
		bool is_full_range() const;
		// Get the size of each element in this array, which is determined by the type of this array.
		size_t typesize() const;
		// Get the number of dimensions of this array, which is determined by the shape of this array.
		size_t dims() const;
		// Get the total number of elements in this array, which is determined by the shape of this array.
		size_t size() const;
		// Get the total number of elements in this array, which is determined by the shape of this array.
		size_t elements() const;
		// Get the type of element in this array.
		NDARRAY_TYPE element_type() const;
		// Get the shape of this array, which is determined by the range of this array.
		virtual vec<size_t> shape() const;
		// This function have no action if the shape is same as input and the typesize is matched to internal buffer
		// and trigger allocation only if resize is required.
		virtual void resize(const vec<size_t>& _shape);
		// This function will not trigger allocation, 
		// but will return false if the size of internal buffer is not match with the new shape.
		virtual bool reshape(const vec<size_t>& _shape);

		// This function will return a slice of this array with the given range.
		// The shape of the returned array will be the same as the size of the given range.
		// The internal buffer of the returned array will be shared with this array, and the range of the returned array will be updated accordingly.
		bool crop(ndarray& out, const vec<size_t>& beg, const vec<size_t>& end) const;
		// This function will return a slice of this array with the given range.
		// The shape of the returned array will be the same as the size of the given range.
		// The internal buffer of the returned array will be shared with this array, and the range of the returned array will be updated accordingly.
		ndarray crop(const vec<size_t>& beg, const vec<size_t>& end) const;
		// This function will return a copy of this array with the same shape and type, 
		// but with different internal buffer.
		bool clone(ndarray& out) const;
		// This function will return a copy of this array with the same shape and type,
		// but with different internal buffer.
		ndarray clone() const;
		// This function will return a slice of this array along the first dimension with the given index. 
		// The shape of the returned array will be the same as this array except the first dimension is 1. 
		// The internal buffer of the returned array will be shared with this array, and the range of the returned array will be updated accordingly. 
		// The type of the returned array will be the same as this array.
		ndarray slice(size_t index) const;
		// If the type is already the same as _type, return a copy of this array with shared internal buffer;
		// otherwise, return a array with new internal buffer with different type and converted data in the same shape.
		ndarray change_type(NDARRAY_TYPE _type) const;
		// This function will call the given function for each pair of elements in this array and other array.
		void operate_with_other(ndarray& _other, const std::function<void(void*, void*)>& _op);
		// This function will call the given function for each pair of elements in this array and other array.
		// The function should take a pointer to the data of each element and modify the data of this array if necessary.
		void operate_with_other(const ndarray& _other, const std::function<void(void*, const void*)>& _op);
		// This function will call the given function for each pair of elements in this array and other array.
		void operate_with_other(ndarray& _other, const std::function<void(const void*, void*)>& _op) const;
		// This function will call the given function for each element in this array. 
		// The function should take a pointer to the data of each element and modify it in place if necessary.
		void operate(const std::function<void(void*)>& _op);
		// Copy the data of this array to other array with type conversion if _convert is not nullptr and ignore the shape.. 
		// The internal buffer of other array will be reallocated if the size of internal buffer is not match with the new shape.
		void copy_to(ndarray& _other, func_op_to_data _convert = nullptr) const;
		// Copy the data of other array to this array with type conversion if _convert is not nullptr and ignore the shape.. 
		// The internal buffer of other array will be reallocated if the size of internal buffer is not match with the new shape.
		void copy_from(const ndarray& _other, func_op_from_data _convert = nullptr);
		// This function will trigger allocation if the internal buffer is shared with other arrays or the size of internal buffer is not match with the new shape.
		void to_unique();
		// This function will print the data of this array in a human-readable format using the print function of the type of this array.
		void print_format(func_print_data _print) const;
		// Get the pointer of internal buffer.
		void* internal_data();
		// Get the pointer of internal buffer. The pointer is const and should not be modified.
		void* internal_data() const;
		
		// This function will replace the internal buffer with the given pointer and shape.
		// The size of internal buffer should be match with the new shape and type, otherwise the behavior is undefined.
		void replace_internal_buffer(void* _pblock, const vec<size_t>& _shape, NDARRAY_TYPE _type);

		// The following functions are type-safe wrapper of the above functions. 
		// They will check the type of this array and call the above functions with proper type conversion if necessary.
		// When the _ignoreType is true, the type of this array will be ignored and the data will be read/written with the given type,
		// which may cause undefined behavior if the size of each element is not match with the type of this array.
		template<class T>
		[[nodiscard("type check is required")]]
		ndarray_<T> as(bool _ignoreType);
		// This function will read the data of this array to the given pointer with type conversion if necessary. 
		// The size of data should be match with the shape of this array, otherwise the behavior is undefined.
		template<class T>
		void read_data(T* data, const vec<size_t>& _shape);
	};
	
	// This class is a wrapper of ndarray with specific type.
	// It provides type-safe access to the data and some convenient functions for operating on the data.
	template<class T>
	class ndarray_ : public ndarray
	{
		template<class U, class V>
		static void p_copy_from(U& l, const V& r) { l = static_cast<U>(r); }
		template<class U, class V>
		static void p_copy_to(const U& l, V& r) { r = static_cast<V>(l); }
		template<class U, class V>
		static void p_swap(U& l, V& r) { U t = static_cast<U>(r); r = static_cast<V>(l); l = t; }
	public:
		using value_type = T;
		using iterator = details::nditerator_<T>;
		ndarray_() : ndarray((T*)nullptr) {}
		virtual ~ndarray_() = default;
		iterator begin() { return ndarray::begin_t<T>(); }
		iterator end() { return ndarray::end_t<T>(); }
		const iterator begin() const { return ndarray::begin_t<T>(); }
		const iterator end() const { return ndarray::end_t<T>(); }
		template<class V>
		void operate_with_other(ndarray_<V>& _other, const std::function<void(T&, V&)>& _op) {
			ndarray::operate_with_other(_other,
										[_op](void* l, void* r)
										{
											_op(*((T*)l), *((V*)r));
										});
		}
		template<class V>
		void operate_with_other(const ndarray_<V>& _other, const std::function<void(T&, const V&)>& _op) {
			ndarray::operate_with_other(_other,
										[_op](void* l, const void* r)
										{
											_op(*((T*)l), *((V*)r));
										});
		}		
		template<class V>
		void operate_with_other(ndarray_<V>& _other, const std::function<void(const T&, V&)>& _op) const {
			ndarray::operate_with_other(_other,
										[_op](const void* l, void* r)
										{
											_op(*((T*)l), *((V*)r));
										});
		}
		void operate(const std::function<void(T&)>& _op) {
			ndarray::operate([_op](void* l)
							 {
								 _op(*((T*)l));
							 });
		}
		template<class V>
		void swap_val(const ndarray_<V>& _other) {
			this->operate_with_other<V>(_other, p_swap<T, V>);
		}
		template<class V>
		void copy_from(const ndarray_<V>& _other) {
			ndarray::copy_from(_other);
		}
		template<class V>
		void copy_to(ndarray_<V>& _other) const {
			ndarray::copy_to(_other);
		}
		ndarray_<T> crop(const vec<size_t>& beg, const vec<size_t>& end) const {
			ndarray_<T> tmp{};
			ndarray::crop(tmp, beg, end);
			return tmp;
		}
		ndarray_<T> clone() const {
			ndarray_<T> tmp{};
			ndarray::clone(tmp);
			return tmp;
		}

		template<class V>
		ndarray_<T>& operator=(const V& val) requires(cyh::type::is_numeric_v<T> && cyh::type::is_numeric_v<V>)
		{
			T _val = static_cast<T>(val);
			operate([_val](T& l) { l = _val; }); return *this;
		}
		template<class Func, class...Args>
		void set_value_by(Func pfunc, Args&& ... args) {
			auto& inst = *this;
			for (auto& v : inst) {
				pfunc(v, std::forward<Args>(args)...);
			}
		}
		template<class V>
		ndarray_<V> change_type_(bool _ignoreType) const { return change_type(get_typeflag<V>()).template as<V>(_ignoreType); }
	};

	template<class T, class V>
	ndarray_<T>& operator+=(ndarray_<T>& l, V r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		T _r = static_cast<T>(r);
		l.operate([_r](T& val) { val += _r; }); return l;
	}
	template<class T, class V>
	ndarray_<T>& operator-=(ndarray_<T>& l, V r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		T _r = static_cast<T>(r);
		l.operate([_r](T& val) { val -= _r; }); return l;
	}
	template<class T, class V>
	ndarray_<T>& operator*=(ndarray_<T>& l, V r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		l.operate([r](T& val) { val = static_cast<T>(static_cast<double>(val) * static_cast<double>(r)); });
		return l;
	}

	template<class T, class V>
	ndarray_<T> operator+(const ndarray_<T>& l, V r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		ndarray_<T> ret = l.clone(); ret += r; return ret;
	}
	template<class T, class V>
	ndarray_<T> operator-(const ndarray_<T>& l, V r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		ndarray_<T> ret = l.clone(); ret -= r; return ret;
	}
	template<class T, class V>
	ndarray_<T> operator*(const ndarray_<T>& l, V r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		ndarray_<T> ret = l.clone(); ret *= r; return ret;
	}

	template<class T, class V>
	ndarray_<T>& operator+=(ndarray_<T>& l, const ndarray_<V>& r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		l.operate_with_other(r,
							 [](T& vl, const V& vr) {
								 vl += static_cast<T>(vr);
							 });
		return l;
	}
	template<class T, class V>
	ndarray_<T>& operator-=(ndarray_<T>& l, const ndarray_<V>& r) requires(cyh::type::is_numeric_v<T>&& cyh::type::is_numeric_v<V>)
	{
		l.operate_with_other(r,
							 [](T& vl, const V& vr) {
								 vl -= static_cast<T>(vr);
							 });
		return l;
	}
	
	template<class T>
	inline NDARRAY_TYPE ndarray::get_typeflag()
	{
		return GetTypeFlag<T>();
	}

	template<class T>
	inline ndarray::typed_iterator<T> ndarray::begin_t()
	{
		return begin();
	}

	template<class T>
	inline ndarray::typed_iterator<T> ndarray::end_t()
	{
		return end();
	}

	template<class T>
	inline const ndarray::typed_iterator<T> ndarray::begin_t() const
	{
		return begin();
	}

	template<class T>
	inline const ndarray::typed_iterator<T> ndarray::end_t() const
	{
		return end();
	}
	
	template<class T>
	inline ndarray_<T> ndarray::as(bool _ignoreType)
	{
		ndarray_<T>* inst = dynamic_cast<ndarray_<T>*>(this);
		if (inst != nullptr)
			return *inst;
		auto flag = ndarray::get_typeflag<T>();
		if (this->element_type() != flag)
		{
			if (!_ignoreType) 
			{
				throw cyh::exception::invalid_argument_exception("ndarray::as<T>() type mismatch");
			}
		}
		ndarray_<T> ret{};
		ndarray::copy_to_left(&ret, this);
		ret.m_typeflag = (uint64_t)flag;
		return ret;
	}
	
	template<class T>
	void ndarray::read_data(T* data, const vec<size_t>& _shape) {
		this->m_typeflag = ndarray::get_typeflag<T>();
		this->resize(_shape);
		MemoryHelper::Copy<T>(this->internal_data(), data, cyh::container::multiply(_shape));
	}
};
