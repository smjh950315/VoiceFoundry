#pragma once
#include <algorithm>
#include <cyh/atomic_t.hpp>
namespace cyh::container {

	template<class T>
	class concurrency_vector final {
		atomic_ref<std::vector<T>> m_vector;
		bool vec_operation(const std::function<void(std::vector<T>&)>& opt, bool ensure_valid) {
			if (ensure_valid)
			{
				m_vector.new_if_empty();
				m_vector->initialize_if_empty();				
			}
			if (m_vector && m_vector->is_initialized())
				return m_vector->invoke(opt);
			return false;
		}
		bool vec_operation(const std::function<void(const std::vector<T>&)>& opt) const {
			if (m_vector && m_vector->is_initialized())
				return m_vector->cinvoke(opt);
			return false;
		}
		void add_batch(const T* ptr, size_t length) {
			if (!ptr || !length) return;
			vec_operation(
				[=](auto& v) 
				{
					v.reserve(v.size() + length);
					for (size_t i = 0; i < length; ++i)
						v.push_back(ptr[i]);
				}, true);
		}
		void set_batch(const T* ptr, size_t length) {
			vec_operation(
				[=](auto& v)
				{
					v.clear();
					if (ptr && length) {
						v.reserve(v.size() + length);
						for (size_t i = 0; i < length; ++i)
							v.push_back(ptr[i]);
					}
				}, true);
		}
	public:
		using value_type = T;
		using reference = T&;
		using const_reference = const T&;
		struct iterator {
			ref<std::vector<T>> m_snapshot;
			const void* m_owner{};
			size_t m_index{};
			bool m_end{};
			bool at_end() const {
				return m_end || m_snapshot.empty() || m_index >= m_snapshot->size();
			}
			const T& operator*() const {
				if (at_end())
					throw std::out_of_range("iterator");
				return (*m_snapshot)[m_index];
			}
			const T* operator->() const {
				return &operator*();
			}
			iterator& operator++() {
				if (at_end())
					throw std::out_of_range("iterator");
				++m_index;
				m_end = m_index >= m_snapshot->size();
				return *this;
			}
			iterator operator++(int) {
				iterator retval = *this;
				++*this;
				return retval;
			}
			bool operator==(const iterator& _other) const {
				if (m_owner != _other.m_owner)
					return false;
				if (at_end() || _other.at_end())
					return at_end() && _other.at_end();
				return m_index == _other.m_index;
			}
			bool operator!=(const iterator& _other) const {
				return !(*this == _other);
			}
		};
		iterator begin() {
			iterator it{};
			it.m_owner = m_vector.get_address();
			vec_operation([&](const auto& v) { it.m_snapshot = make_ref<std::vector<T>>(v); });
			it.m_end = it.m_snapshot.empty() || it.m_snapshot->empty();
			return it;
		}
		iterator end() {
			iterator it{};
			it.m_owner = m_vector.get_address();
			it.m_end = true;
			return it;
		}
		const iterator begin() const {
			return ((concurrency_vector<T>*)this)->begin();
		}
		const iterator end() const {
			return ((concurrency_vector<T>*)this)->end();
		}
		ref<T> operator[](size_t index) {
			if (index >= this->size())
				throw std::out_of_range(__POSITION__);
			ref<T> retval;
			try_get_value(index, retval);
			return retval;
		}
		concurrency_vector() = default;
		~concurrency_vector() = default;
		concurrency_vector(const concurrency_vector<T>& _other) {
			if (_other.m_vector.empty()) return;
			if (!_other.m_vector->is_initialized()) return;
			std::vector<T> snapshot;
			_other.vec_operation([&](const auto& v) { snapshot = v; });
			vec_operation(
				[&](auto& v) { v = std::move(snapshot); }, true);
		}
		concurrency_vector(concurrency_vector<T>&& _other) noexcept {
			m_vector = std::move(_other.m_vector);
		}
		concurrency_vector<T>& operator=(const concurrency_vector<T>& _other) {
			if (this == &_other)
				return *this;
			std::vector<T> snapshot;
			_other.vec_operation([&](const auto& v) { snapshot = v; });
			vec_operation([&](auto& v) { v = std::move(snapshot); }, true);
			return *this;
		}
		concurrency_vector<T>& operator=(concurrency_vector<T>&& _other) noexcept {
			if (this == &_other)
				return *this;
			m_vector = std::move(_other.m_vector);
			return *this;
		}

		concurrency_vector(const std::initializer_list<T>& _initList) {
			add_batch(_initList.begin(), _initList.size());
		}
		concurrency_vector<T>& operator=(const std::initializer_list<T>& _initList) {
			set_batch(_initList.begin(), _initList.size());
			return *this;
		}

#pragma region std container interface
		size_t size() const {
			size_t retval = 0;
			vec_operation([&](auto& v) { retval = v.size(); });
			return retval;
		}
		void push_back(const T& _val) {
			vec_operation([&](auto& v) { v.push_back(_val); }, true);
		}
		void push_back(T&& _val) {
			vec_operation([&](auto& v) { v.push_back(std::move(_val)); }, true);
		}
		void clear() { vec_operation([](auto& v) { v.clear(); }, false); }
		void resize(size_t newSize) { vec_operation([newSize](auto& v) { v.resize(newSize); }, true); }
		void reserve(size_t newCap) { vec_operation([newCap](auto& v) { v.reserve(newCap); }, true); }
#pragma endregion

#pragma region algorithm
		void partition(const std::function<bool(const T&)>& _Pred) {
			vec_operation([&](auto& vec) { std::partition(vec.begin(), vec.end(), _Pred); }, false);
		}
		void sort(const std::function<bool(const T&, const T&)>& _Pred) {
			vec_operation([&](auto& vec) { std::sort(vec.begin(), vec.end(), _Pred); }, false);
		}
#pragma endregion

#pragma region search
		size_t find_if(const std::function<bool(const T&)>& _Pred, std::vector<T>& _output) const
		{
			size_t count = 0;
			vec_operation(
				[&](const auto& v)
				{
					auto itr = v.begin();
					auto end = v.end();
					while(true) 
					{
						itr = std::find_if(itr, end, _Pred);
						if (itr == end) break;
						_output.push_back(*itr);
						++count;
						++itr;
					}
				});
			return count;
		}
		bool contains(const std::function<bool(const T&)>& _Pred) const {
			bool hasFound = false;
			vec_operation(
				[&](const auto& v)
				{
					hasFound = v.end() != std::find_if(v.begin(), v.end(), _Pred);
				});
			return hasFound;
		}
#pragma endregion

		bool lock_operate(const std::function<void(std::vector<T>&)>& opt) {
			if (m_vector && m_vector->is_initialized()){
				return m_vector->invoke(opt);
			}
			return false;
		}
		bool try_get_value(size_t _index, ref<T>& _output) {
			bool _result = true;
			auto _hasResult = vec_operation(
				[&](auto& v)
				{
					if (_index < v.size()) _output = make_ref<T>(v[_index]);
					else { _output.release(); _result = false; }
				},
				false);
			return _result && _hasResult;
		}
		ref<T> try_pop_back() {
			ref<T> output;
			vec_operation([&](auto& v)
						  {
							  if (v.size() != 0)
							  {
								  output = std::move(v.back());
								  v.resize(v.size() - 1);
							  }
						  }, false);
			return output;
		}
	};

};
