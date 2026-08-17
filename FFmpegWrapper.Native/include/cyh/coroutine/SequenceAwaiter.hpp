#pragma once
#include <coroutine>
#include <exception>
#include <optional>
#include <mutex>
#include <cyh/reference.hpp>
namespace cyh::coroutine {
	template<class T>
	class SequenceAwaiter {
	public:
		struct promise_type {
			ref<T> value_ref{};
			bool is_ready{};
			std::exception_ptr exception{};
			bool await_ready() const noexcept { return false; }
			std::suspend_never initial_suspend() noexcept { return {}; }
			std::suspend_always final_suspend() noexcept { return {}; }
			std::suspend_always yield_value(T&& value) {
				if (this->value_ref.empty())
					this->value_ref = make_ref(std::move(value));
				else *this->value_ref = std::move(value);
				this->is_ready = true;
				return {};
			}
			SequenceAwaiter<T> get_return_object() { return std::coroutine_handle<promise_type>::from_promise(*this); }
			void return_void() {}
			void unhandled_exception() noexcept { exception = std::current_exception(); }
		};

		bool next(ref<T>& out) const {
			if (!this->m_handle)
				return false;
			promise_type& promise = m_handle.promise();
			if (this->m_handle.done()) {
				if (promise.exception)
					std::rethrow_exception(promise.exception);
				return false;
			}
			if (!promise.is_ready)
				this->m_handle.resume();
			if (this->m_handle.done()) {
				if (promise.exception)
					std::rethrow_exception(promise.exception);
				return false;
			}
			if (promise.exception)
				std::rethrow_exception(promise.exception);
			promise.is_ready = false;
			out = std::move(*promise.value_ref);
			return true;
		}
		SequenceAwaiter(const SequenceAwaiter<T>&) = delete;
		SequenceAwaiter(SequenceAwaiter<T>&& other) noexcept : m_handle(other.m_handle) { other.m_handle = {}; }
		SequenceAwaiter<T>& operator=(const SequenceAwaiter<T>&) = delete;
		SequenceAwaiter<T>& operator=(SequenceAwaiter<T>&&) = delete;
		~SequenceAwaiter() { if (this->m_handle) this->m_handle.destroy(); }
	private:
		std::coroutine_handle<promise_type> m_handle;
		SequenceAwaiter(std::coroutine_handle<promise_type> handle) : m_handle(handle) {}
	};
};
