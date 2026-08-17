#pragma once
#include <cyh/typedef.hpp>
#include <cyh/reference.hpp>
#include <cyh/exceptions.hpp>
#include <mutex>
#include <functional>
namespace cyh {
	template<class T>
	class atomic_ {
		ref<T> m_instance;
		mutable ref<std::mutex> m_mtx{};
	public:
		atomic_() { this->m_mtx.create_new(); }
		atomic_(T&& data) : atomic_() {
			this->m_instance = std::move(data);
		}
		atomic_(const atomic_<T>&) = delete;
		atomic_(atomic_<T>&& other) noexcept {
			this->m_mtx = std::move(other.m_mtx);
			other.m_mtx.create_new();
			this->m_instance = std::move(other.m_instance);
		}
		atomic_(T* _pdata, void(*_deleter)(void*)) : atomic_() {
			this->m_instance = ref<T>(_pdata, _deleter);
		}
		atomic_<T>& operator=(const atomic_<T>&) = delete;
		atomic_<T>& operator=(atomic_<T>&& other) noexcept {
			this->m_mtx = std::move(other.m_mtx);
			other.m_mtx.create_new();
			this->m_instance = std::move(other.m_instance);
			return *this;
		}
		atomic_<T>& operator=(const T& value) requires (std::is_copy_assignable_v<T>) {
			std::unique_lock<std::mutex> _lock(*m_mtx);
			if (m_instance.empty())
				m_instance = make_ref<T>(value);
			else
				*m_instance = value;
			return *this;
		}
		atomic_<T>& operator=(T&& value) noexcept (std::is_move_assignable_v<T>) {
			std::unique_lock<std::mutex> _lock(*m_mtx);
			if (m_instance.empty())
				m_instance = make_ref<T>(std::move(value));
			else
				*m_instance = std::move(value);
			return *this;
		}
		~atomic_() = default;
		operator T() const requires (std::is_copy_constructible_v<T> && std::is_default_constructible_v<T>)
		{
			T retval;
			{
				std::unique_lock<std::mutex> _lock(*m_mtx);
				retval = value_or(m_instance, {});
			}
			return retval;
		}
		bool is_initialized() const {
			return this->m_instance;
		}
		bool initialize_if_empty() requires(std::is_default_constructible_v<T>) {
			if (!this->is_initialized()) {
				this->initialize();
			}
			return this->is_initialized();
		}
		bool invoke(const std::function<void(T&)>& func, bool _wait = true) {
			if (!is_initialized())
				return false;
			std::unique_lock<std::mutex> lock;
			if (_wait) {
				lock = std::move(std::unique_lock<std::mutex>(*m_mtx));
			} else {
				lock = std::move(std::unique_lock<std::mutex>(*m_mtx, std::try_to_lock));
				if (!lock.owns_lock())
					return false;
			}
			func(*this->m_instance);
			return true;
		}
		bool cinvoke(const std::function<void(const T&)>& func, bool _wait = true) const {
			if (!is_initialized())
				return false;
			std::unique_lock<std::mutex> lock;
			if (_wait) {
				lock = std::move(std::unique_lock<std::mutex>(*m_mtx));
			} else {
				lock = std::move(std::unique_lock<std::mutex>(*m_mtx, std::try_to_lock));
				if (!lock.owns_lock())
					return false;
			}
			func(*this->m_instance);
			return true;
		}
		void initialize() requires(std::is_default_constructible_v<T>) {
			this->m_mtx.create_new();
			this->m_instance.create_new();
		}
		void initialize(T&& data) {		
			this->m_mtx.create_new();
			this->m_instance = ref<T>(std::move(data));
		}
		void initialize(T* pdata, void(*deleter)(void*)) {
			this->m_mtx.create_new();
			this->m_instance = ref<T>(pdata, deleter);
		}
		bool try_initialize(ref<T>&& _ref) {
			if (_ref.empty())
				return false;
			if (!_ref.is_uniqe())
				return false;
			this->m_mtx.create_new();
			this->m_instance = std::move(_ref);
			return true;
		}
		template<class V>
		bool try_get_value(V& output, std::function<V(T&)> getter) {
			return this->invoke([&](auto& inst) { output = getter(inst); });
		}
		template<class V>
		bool ctry_get_value(V& output, std::function<V(const T&)> getter) const {
			return this->cinvoke([&](const auto& inst) { output = getter(inst); });
		}
		template<class V>
		ref<V> try_get_value(std::function<V(T&)> getter) {
			V ret{};
			if (this->invoke([&](auto& inst)
				{
					ret = getter(inst);
				}, false))
			{
				return ref<V>(std::move(ret));
			}
			return ref<V>{};
		}
		template<class V>
		ref<V> ctry_get_value(std::function<V(const T&)> getter) const {
			V ret{};
			if (this->cinvoke([&](const auto& inst)
				{
					ret = getter(inst);
				}, false))
			{
				return ref<V>(std::move(ret));
			}
			return ref<V>{};
		}
	};
	template<class T>
	using atomic_ref = ref<atomic_<T>>;
};
