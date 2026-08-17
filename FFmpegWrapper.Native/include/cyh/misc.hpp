#pragma once
#include <thread>
#include <future>
#include <queue>
#include <cyh/atomic_t.hpp>
#include <cyh/memory_helper.hpp>
namespace cyh {

	template<typename Iterator, type::callable_v<decltype(*std::declval<Iterator>())> Func>
	void parallel_for(size_t _MaxThread, Iterator&& begin, Iterator&& end, Func&& func) {

		struct _iter_handle {
			Iterator m_beg, m_end;
			bool try_pop(Iterator& value) {
				if (m_beg == m_end)
					return false;
				value = this->m_beg;
				++this->m_beg;
				return true;
			}
			_iter_handle(Iterator _beg, Iterator _end) : m_beg(_beg), m_end(_end) {}
			_iter_handle(_iter_handle&&) = default;
			_iter_handle& operator=(_iter_handle&&) = default;
			_iter_handle(const _iter_handle&) = delete;
			_iter_handle& operator=(const _iter_handle&) = delete;
		};

		cyh::atomic_<_iter_handle> atomic_stack = std::move(_iter_handle{ begin, end });

		std::vector<std::future<void>> futures;

		for (size_t i = 0; i < _MaxThread; ++i) {
			futures.emplace_back(std::async(std::launch::async, [&]() {
				bool has_more = true;
				while (has_more) {
					Iterator it{};
					atomic_stack.invoke([&](auto& stack) {
						has_more = stack.try_pop(it);
					});
					if (has_more) {
						func(*it);
					}
				}
			}));
		}

		for (auto& f : futures) f.get();
	}

	template<typename Iterator, type::callable_v<decltype(*std::declval<Iterator>()), size_t> Func>
	void parallel_for_with_thread_index(size_t _MaxThread, Iterator&& begin, Iterator&& end, Func&& func) {

		struct _iter_handle {
			Iterator m_beg, m_end;
			bool try_pop(Iterator& value) {
				if (m_beg == m_end)
					return false;
				value = this->m_beg;
				++this->m_beg;
				return true;
			}
			_iter_handle(Iterator _beg, Iterator _end) : m_beg(_beg), m_end(_end) {}
			_iter_handle(_iter_handle&&) = default;
			_iter_handle& operator=(_iter_handle&&) = default;
			_iter_handle(const _iter_handle&) = delete;
			_iter_handle& operator=(const _iter_handle&) = delete;
		};

		cyh::atomic_<_iter_handle> atomic_stack = std::move(_iter_handle{ begin, end });

		std::vector<std::future<void>> futures;

		for (size_t i = 0; i < _MaxThread; ++i) {
			futures.emplace_back(std::async(std::launch::async, [&, i]() {
				const size_t thread_index = i;
				if (thread_index > _MaxThread)
				{
					throw std::out_of_range("Thread index exceeds maximum thread count.");
				}
				bool has_more = true;
				while (has_more) {
					Iterator it{};
					atomic_stack.invoke([&](auto& stack)
										{
											has_more = stack.try_pop(it);
										});
					if (has_more) {
						func(*it, thread_index);
					}
				}
			}));
		}

		for (auto& f : futures) f.get();
	}

	template<type::container_v V, typename Func>
	void parallel_for(size_t _MaxThread, V&& v, Func&& func)
	{
		parallel_for(_MaxThread, v.begin(), v.end(), std::forward<Func>(func));
	}

	template<typename Iterator, type::callable_v<decltype(*std::declval<Iterator>())> Func>
	auto select(Iterator&& begin, Iterator&& end, Func&& func, std::function<bool(decltype(*std::declval<Iterator>()))> filter = {}) 
	{		
		using element_type = trait::func_return_type<Func, decltype(*std::declval<Iterator>())>;
		std::vector<element_type> results;
		auto count = std::distance(begin, end);
		results.reserve(count);
		while (begin != end) {
			if (filter) {
				if (filter(*begin))
					results.push_back(func(*begin));
			} else {
				results.push_back(func(*begin));
			}			
			++begin;
		}
		return results;
	}

	template<type::container_v V, type::callable_v<decltype(*std::declval<V>().begin())> Func>
	auto select(V&& v, Func&& func, const std::function<bool(const cyh::trait::elem_type<V>&)>& filter = {})
	{
		return select(v.begin(), v.end(), std::forward<Func>(func), filter);
	}

	template<typename Iterator, type::callable_v<decltype(*std::declval<Iterator>())> Func>
	ref<trait::func_return_type<Func, decltype(*std::declval<Iterator>())>>
		select_first_or_null(Iterator&& begin, Iterator&& end, Func&& func, std::function<bool(decltype(*std::declval<Iterator>()))> filter = {})
	{
		using element_type = trait::func_return_type<Func, decltype(*std::declval<Iterator>())>;
		while (begin != end) {
			if (filter) {
				if (filter(*begin))
					return std::move(func(*begin));
			} else {
				return std::move(func(*begin));
			}
			++begin;
		}
		return {};
	}

	template<type::container_v V, type::callable_v<decltype(*std::declval<V>().begin())> Func>
	auto select_first_or_null(V&& v, Func&& func, const std::function<bool(const cyh::trait::elem_type<V>&)>& filter = {})
	{
		return select_first_or_null(v.begin(), v.end(), std::forward<Func>(func), filter);
	}

	template<typename Iterator, typename _GetKey>
	auto group_by(Iterator&& begin, Iterator&& end, _GetKey&& _getKey)
	{
		using element_type_ori = decltype(*std::declval<Iterator>());
		using element_type = std::remove_cvref_t<element_type_ori>;
		using key_type = std::remove_cvref_t<decltype(_getKey(std::declval<element_type_ori>()))>;
		std::unordered_map<key_type, std::vector<element_type>> result;
		while (begin != end) {
			const auto& v = *begin;
			const auto& k = _getKey(v);		
			auto f = result.find(k);
			if (f == result.end())
				result[k].push_back(v);
			else
				f->second.push_back(v);
			++begin;
		}
		return result;
	}

	template<type::container_v V, typename _GetKey>
	auto group_by(V&& v, _GetKey&& _getKey)
	{
		return group_by(v.begin(), v.end(), std::forward<_GetKey>(_getKey));
	}

	template<type::container_v V, type::callable_v<decltype(*std::declval<V>().begin())> Filter>
	ref<cyh::trait::elem_type<V>> find(V&& v, Filter&& _filter)
	{
		auto iter = std::find_if(v.begin(), v.end(), std::forward<Filter>(_filter));
		if (iter == v.end())
			return {};
		return make_ref<cyh::trait::elem_type<V>>(*iter);
	}

	template<type::container_v V, type::callable_v<decltype(*std::declval<V>().begin())> Filter>
	std::vector<cyh::trait::elem_type<V>> filter(V&& v, Filter&& _filter) {
		if (!v.size()) return {};
		std::vector<cyh::trait::elem_type<V>> results;
		auto begin = v.begin();
		auto end = v.end();
		do {
			if (_filter(*begin))
				results.push_back(*begin);
		} while (++begin != end);
		return results;
	}

	template<class T, typename _SizeType = size_t>
	_SizeType read_std_container(const void* in, _SizeType pos, void* inbuf, _SizeType insize)
	{
		if (!in || !inbuf || !insize) return _SizeType(0);
		using element_type = cyh::trait::elem_type<T>;
		T* iptr = (T*)in;
		if (pos >= iptr->size()) return _SizeType(0);
		auto cplen = std::min(insize, iptr->size() - pos);
		MemoryHelper::Copy<element_type>(inbuf, iptr->data() + pos, cplen);
		return cplen;
	}

	template<class T, typename _SizeType = size_t>
	_SizeType write_std_container(void* out, const void* outbuf, _SizeType outsize)
	{
		if (!out || !outbuf || !outsize) return _SizeType(0);
		using element_type = cyh::trait::elem_type<T>;
		T* optr = (T*)out;
		auto pos = optr->size();
		optr->resize(pos + outsize);
		MemoryHelper::Copy<element_type>(optr->data() + pos, (void*)outbuf, outsize);
		return outsize;
	}
};
