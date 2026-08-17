#pragma once
#include <cyh/typedef.hpp>
#include <cyh/reference.hpp>
#include <iterator>
#include <utility>
namespace cyh
{
	namespace detail
	{
		struct iterator_callbacks {
			pvoid(*extract_ptr)(void*);
			bool (*is_equal)(void*, void*);
			void* (*clone)(const void*);
			void (*destroy)(void*);
			void (*forward_self)(void*);
			void (*backward_self)(void*);
			template<class T>
			struct static_callbacks { static iterator_callbacks callbacks; };
		};
		template<class T>
		iterator_callbacks get_iterator_callbacks() {
			return iterator_callbacks
			{
				.extract_ptr = [](void* ptr) { return (pvoid)((T*)ptr)->operator->(); },
				.is_equal = [](void* ptr1, void* ptr2) { return *((T*)ptr1) == *((T*)ptr2); },
				.clone = [](const void* ptr) -> void* { return new T(*static_cast<const T*>(ptr)); },
				.destroy = [](void* ptr) { delete (T*)ptr; },
				.forward_self = [](void* ptr) { ++(*(T*)ptr); },
				.backward_self = [](void* ptr) { --(*(T*)ptr); },
			};
		}
		template<class T>
		iterator_callbacks iterator_callbacks::static_callbacks<T>::callbacks = cyh::detail::get_iterator_callbacks<T>();
	};
	struct type_erase_iterator
	{
		detail::iterator_callbacks* m_helper{};
		struct ptr_storage {
			void* ptr;
			void (*destroy)(void*);
			ptr_storage(void* p, void (*d)(void*)) : ptr(p), destroy(d) { DEBUG_ASSERT(p && d); }
			~ptr_storage() { destroy(ptr); }
		};
		ref<ptr_storage> m_ptr;
		void* unwrap() const { return m_ptr.empty() ? nullptr : m_ptr->ptr; }
		type_erase_iterator(detail::iterator_callbacks* helper, void* ptr) : m_helper(helper), m_ptr(make_ref<ptr_storage>(ptr, helper->destroy)) {}
		type_erase_iterator(const type_erase_iterator& other) : m_helper(other.m_helper) {
			if (!other.m_ptr.empty())
				m_ptr = make_ref<ptr_storage>(m_helper->clone(other.unwrap()), m_helper->destroy);
		}
		type_erase_iterator(type_erase_iterator&& other) noexcept
			: m_helper(std::exchange(other.m_helper, nullptr)), m_ptr(std::move(other.m_ptr)) {}
		type_erase_iterator& operator=(const type_erase_iterator& other) {
			if (this == &other)
				return *this;
			type_erase_iterator copy(other);
			std::swap(m_helper, copy.m_helper);
			std::swap(m_ptr, copy.m_ptr);
			return *this;
		}
		type_erase_iterator& operator=(type_erase_iterator&& other) noexcept {
			if (this != &other) {
				m_helper = std::exchange(other.m_helper, nullptr);
				m_ptr = std::move(other.m_ptr);
			}
			return *this;
		}
		virtual ~type_erase_iterator() = default;
		void* operator->() { return m_helper->extract_ptr(unwrap()); }
		const void* operator->() const { return m_helper->extract_ptr(unwrap()); }
		type_erase_iterator& operator++() {
			m_helper->forward_self(unwrap());
			return *this;
		}
		type_erase_iterator operator++(int) {
			type_erase_iterator previous(*this);
			++(*this);
			return previous;
		}
		bool operator==(const type_erase_iterator& _other) const {
			if (m_helper != _other.m_helper)
				return false;
			if (m_helper == nullptr || m_ptr.empty() || _other.m_ptr.empty())
				return m_helper == nullptr && m_ptr.empty() && _other.m_ptr.empty();
			return m_helper->is_equal(unwrap(), _other.unwrap());
		}
		bool operator!=(const type_erase_iterator& _other) const {
			return !(*this == _other);
		}
	};
	template<class T>
	struct iterator_ : public type_erase_iterator {
		using value_type = T;
		using pointer = T*;
		using const_pointer = const T*;
		using reference = T&;
		using const_reference = const T&;
		using difference_type = std::ptrdiff_t;
		using iterator_category = std::forward_iterator_tag;
		using iterator_concept = std::forward_iterator_tag;
		iterator_(cyh::detail::iterator_callbacks* helper, void* ptr) : type_erase_iterator(helper, ptr) {}
		iterator_(const iterator_<T>&) = default;
		iterator_(iterator_<T>&&) noexcept = default;
		iterator_<T>& operator=(const iterator_<T>&) = default;
		iterator_<T>& operator=(iterator_<T>&&) noexcept = default;
		~iterator_() = default;
		pointer operator->() {
			return (pointer)type_erase_iterator::operator->();
		}
		const_pointer operator->() const {
			return static_cast<const_pointer>(type_erase_iterator::operator->());
		}
		iterator_<T>::reference operator*() {
			return *this->operator->();
		}
		const_reference operator*() const {
			return *this->operator->();
		}
		bool operator==(const iterator_<T>& _other) const {
			return type_erase_iterator::operator==(_other);
		}
		bool operator!=(const iterator_<T>& _other) const {
			return type_erase_iterator::operator!=(_other);
		}
		iterator_<T>& operator++() {
			type_erase_iterator::operator++();
			return *this;
		}
		iterator_<T> operator++(int) {
			iterator_<T> previous(*this);
			++(*this);
			return previous;
		}
	};
};
