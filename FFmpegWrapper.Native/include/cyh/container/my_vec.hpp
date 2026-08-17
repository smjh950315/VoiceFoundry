#pragma once
#include "container_.hpp"
#include <cyh/buffer.hpp>
#include <cyh/numeric.hpp>
#include <iterator>
namespace cyh::container {
	template <class T, size_t _Size = 0>
	struct myvec {
		using value_type = T;
	};

	namespace details
	{
		template<class T>
		struct myreverse_iterator
		{
			using value_type = T;
			using iterator = myreverse_iterator;
			using reference = value_type&;
			using pointer = value_type*;
			T* m_ptr{};
			myreverse_iterator(T* _ptr) : m_ptr(_ptr) {}
			myreverse_iterator(const myreverse_iterator&) = default;
			myreverse_iterator(myreverse_iterator&&) noexcept = default;
			iterator& operator=(const iterator&) = default;
			iterator& operator=(iterator&&) noexcept = default;
			const pointer operator->() const { return m_ptr; }
			pointer operator->() { return m_ptr; }
			const reference operator*() const { return *m_ptr; }
			reference operator*() { return *m_ptr; }
			iterator& operator++() {
				--m_ptr;
				return *this;
			}
			iterator operator++(int) {
				return iterator(m_ptr--);
			}
			bool operator == (const iterator& rhs) const { return m_ptr == rhs.m_ptr; }
			bool operator != (const iterator& rhs) const { return m_ptr != rhs.m_ptr; }
		};
	};

	template <class T>
	struct myvec<T, 0> : cyh::buffer {
		using value_type = T;
		using reverse_iterator = std::reverse_iterator<T*>;
		using const_reverse_iterator = std::reverse_iterator<const T*>;
		virtual ~myvec() {}
		constexpr T* begin() { return this->data(); }
		constexpr T* end() { auto ptr = this->data(); return ptr ? ptr + this->size() : ptr; }
		constexpr const T* begin() const { return this->data(); }
		constexpr const T* end() const { auto ptr = this->data(); return ptr ? ptr + this->size() : ptr; }
		constexpr reverse_iterator rbegin() { return reverse_iterator(this->end()); }
		constexpr reverse_iterator rend() { return reverse_iterator(this->begin()); }
		constexpr const_reverse_iterator rbegin() const { return const_reverse_iterator(this->end()); }
		constexpr const_reverse_iterator rend() const { return const_reverse_iterator(this->begin()); }
		constexpr const_reverse_iterator crbegin() const { return const_reverse_iterator(this->end()); }
		constexpr const_reverse_iterator crend() const { return const_reverse_iterator(this->begin()); }
		constexpr T* data() { return ((cyh::buffer*)this)->data_t<T>(0); }
		constexpr const T* data() const { return this->data_t<T>(0); }
		constexpr T& operator[](size_t index) {
			if (index >= this->size())
				throw cyh::exception::out_of_range_exception().src(__POSITION__);
			return this->data()[index];
		}
		constexpr const T& operator[](size_t index) const {
			if (index >= this->size())
				throw cyh::exception::out_of_range_exception().src(__POSITION__);
			return this->data()[index];
		}
		constexpr myvec() : buffer((T*)nullptr) {}
		void push_multiple() {}
		template<class V, class...Vs>
		void push_multiple(V&& _first, Vs&& ..._other) {
			this->push_back(std::forward<V>(_first));
			push_multiple(std::forward<Vs>(_other)...);
		}
		template<class U, class V, class...Vs>
		myvec(U&& _first, V&& _sec, Vs&& ..._other) : buffer((T*)nullptr) {
			push_back(std::forward<U>(_first));
			push_multiple(std::forward<V>(_sec), std::forward<Vs>(_other)...);
		}
		myvec(const myvec<T, 0>& other) : buffer(other) {}
		myvec(myvec<T, 0>&& other) noexcept : buffer(std::move(other)) {}
		myvec<T>& operator=(const myvec<T, 0>& other) {
			buffer& bThis = *this;
			buffer& bOther = *get_ptr(other);
			bThis.operator=(bOther);
			return *this;
		}
		myvec<T>& operator=(myvec<T, 0>&& other) noexcept {
			buffer& bThis = *this;
			buffer& bOther = *get_ptr(other);
			bThis.operator=(std::move(bOther));
			return *this;
		}
		constexpr void push_back(const T& _val) { this->push_back_t<T>(_val); }
		constexpr void push_back(T&& _val) { this->push_back_t<T>(std::move(_val)); }
		constexpr void reserve(size_t resv) { this->expand_capacity(resv); }
		constexpr void resize(size_t newSize) requires(std::is_destructible_v<T>) { buffer::resize(newSize); }
		constexpr ref<T> pop_back() { return this->pop_back_t<T>(); }
		static myvec<T, 0> create_sequence(T _beg, T interval, size_t count) {
			myvec<T, 0> result;
			T current = _beg;
			for (size_t i = 0; i < count; ++i) {
				result.push_back(current);
				current += interval;
			}
			return result;
		}
	};

	template <class T>
	struct myvec<T, 2> {
		using value_type = T;
		union {
			T m_data[2];
			struct {
				T x, y;
			};
			struct {
				T w, h;
			};
			struct {
				T cols, rows;
			};
		};
		constexpr T* data() const {
			return (T*)m_data;
		}
		constexpr T* begin() const {
			return data();
		}
		constexpr T* end() const {
			return begin() + size();
		}
		constexpr size_t size() const {
			return 2;
		}
		constexpr myvec() : x(0), y(0) {}
		constexpr myvec(T x, T y) : x(x), y(y) {}
		constexpr T operator[](size_t index) const {
			return m_data[index];
		}
	};

	template <class T>
	struct myvec<T, 3> {
		using value_type = T;
		union {
			T m_data[3];
			struct {
				T x, y, z;
			};
			struct {
				T w, h, d;
			};
			struct {
				T cols, rows, chnn;
			};
			struct {
				T r, g, b;
			};
		};
		constexpr T* data() const {
			return (T*)m_data;
		}
		constexpr T* begin() const {
			return data();
		}
		constexpr T* end() const {
			return begin() + size();
		}
		constexpr size_t size() const {
			return 3;
		}
		constexpr myvec() : x(0), y(0), z(0) {}
		constexpr myvec(T x, T y, T z) : x(x), y(y), z(z) {}
		constexpr myvec(myvec<T, 2> v, T z) : x(v.x), y(v.y), z(z) {}
		constexpr myvec(T x, myvec<T, 2> v) : x(x), y(v.x), z(v.y) {}
		constexpr T operator[](size_t index) const {
			return m_data[index];
		}
	};

	template <class T>
	struct myvec<T, 4> {
		using value_type = T;
		union {
			T m_data[4];
			struct {
				T x, y, w, h;
			};
			struct {
				T r, g, b, a;
			};
		};
		constexpr T* data() const {
			return (T*)m_data;
		}
		constexpr T* begin() const {
			return data();
		}
		constexpr T* end() const {
			return begin() + size();
		}
		constexpr size_t size() const {
			return 4;
		}
		constexpr myvec() : x(0), y(0), w(0), h(0) {}
		constexpr myvec(T x, T y, T w, T h) : x(x), y(y), w(w), h(h) {}
		constexpr myvec(myvec<T, 2> v1, myvec<T, 2> v2) : x(v1.x), y(v1.y), w(v2.x), h(v2.y) {}
		constexpr myvec(myvec<T, 3> v, T w) : x(v.x), y(v.y), w(v.z), h(w) {}
		constexpr myvec(T x, myvec<T, 3> v) : x(x), y(v.x), w(v.y), h(v.z) {}
		constexpr T operator[](size_t index) const {
			return m_data[index];
		}
	};

	template<class T, size_t sz>
	constexpr myvec<T, sz>& operator+=(myvec<T, sz>& lhs, const myvec<T, sz>& rhs) {
		for (size_t i = 0; i < sz; ++i) {
			lhs.m_data[i] += rhs.m_data[i];
		}
		return lhs;
	}

	template<class T, size_t sz>
	myvec<T, sz> operator+(const myvec<T, sz>& lhs, const myvec<T, sz>& rhs) {
		myvec<T, sz> ret{ lhs };
		ret += rhs;
		return ret;
	}

	template<class T, size_t sz>
	constexpr myvec<T, sz>& operator-=(myvec<T, sz>& lhs, const myvec<T, sz>& rhs) {
		for (size_t i = 0; i < sz; ++i) {
			lhs.m_data[i] -= rhs.m_data[i];
		}
		return lhs;
	}

	template<class T, size_t sz>
	myvec<T, sz> operator-(const myvec<T, sz>& lhs, const myvec<T, sz>& rhs) {
		myvec<T, sz> ret{ lhs };
		ret -= rhs;
		return ret;
	}

	template<class T, size_t sz>
	constexpr bool operator==(const myvec<T, sz>& lhs, const myvec<T, sz>& rhs) {
		return is_equal(lhs, rhs);
	}

	template <class T>
	using MyVec2 = myvec<T, 2>;
	template <class T>
	using MyVec3 = myvec<T, 3>;
	template <class T>
	using MyVec4 = myvec<T, 4>;

	template<class T>
	using vec2_ = myvec<T, 2>;
	template<class T>
	using vec3_ = myvec<T, 3>;
	template<class T>
	using vec4_ = myvec<T, 4>;

	template<class T>
	concept IsMyVec2 = requires(T t) { t.x; t.y; };
	template<class T>
	concept IsMyVec3 = requires(T t) { t.x; t.y; t.z; };
	template<class T>
	concept IsMyVec4 = requires(T t) { t.x; t.y; t.w; t.h; };
};
