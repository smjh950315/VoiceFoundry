#pragma once
#include "container_.hpp"
#include <cyh/reference.hpp>
namespace cyh::container
{
	class ICollection {
	public:
		virtual ~ICollection() = default;
	};

	template<class _Value>
	class ICollection_ : public ICollection {
	public:
		virtual ~ICollection_() = default;
		virtual iterator_<_Value> begin() = 0;
		virtual iterator_<_Value> end() = 0;
	};

	namespace detail {
		template<type::container_v _Container, class _Value = _Container::value_type> requires(!std::is_reference_v<_Container>)
		class CollectionWrapper : public ICollection_<_Value> {
			_Container* m_instance;
			ref<_Container> m_ref;
			bool m_owned;
			using itertype = decltype(std::declval<_Container>().begin());
		public:
			using iterator = iterator_<_Value>;
			virtual ~CollectionWrapper() { if (m_owned) delete m_instance; }
			CollectionWrapper(_Container* c, bool _m) : m_instance(c), m_owned(_m) {}
			CollectionWrapper(ref<_Container> c) : m_instance(c.template get<_Container>()), m_ref(c), m_owned(false) {}
			iterator begin() override {
				auto it = m_instance->begin();
				itertype* ptr = new itertype(it);
				return iterator(&cyh::detail::iterator_callbacks::static_callbacks<itertype>::callbacks, ptr);
			}
			iterator end() override {
				auto it = m_instance->end();
				itertype* ptr = new itertype(it);
				return iterator(&cyh::detail::iterator_callbacks::static_callbacks<itertype>::callbacks, ptr);
			}
		};
	};

	template<type::container_v _Container>
	ICollection_<ContentType<_Container>>* WrapUnmanaged(_Container* c) requires(!std::is_reference_v<_Container>) {
		return new cyh::container::detail::CollectionWrapper<_Container, ContentType<_Container>>(c, false);
	}

	template<type::container_v _Container>
	ref<ICollection_<ContentType<_Container>>> WrapManaged(ref<_Container> c) requires(!std::is_reference_v<_Container>) {
		cyh::ref<cyh::container::detail::CollectionWrapper<_Container, ContentType<_Container>>> ret{};
		ret.create_new(c);
		return ret.template as<ICollection_<ContentType<_Container>>>();
	}
};