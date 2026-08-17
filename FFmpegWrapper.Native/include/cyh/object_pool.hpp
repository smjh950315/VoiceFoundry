#pragma once
#include <cyh/reference.hpp>
#include <cyh/atomic_t.hpp>
#include <cyh/time.hpp>
#include <cyh/text.hpp>
#include <cyh/task.hpp>
#include <queue>
#include <future>
#include <atomic>
#include <chrono>
#include <mutex>
namespace cyh
{
	namespace detail
	{
		class base_pool
		{
			struct impl final
			{
				std::deque<void*> objects;
				size_t current_count{};
				size_t max_count{};
				bool shutting_down{};
				impl();
				impl(const impl&) = delete;
				impl(impl&&) = delete;
				impl& operator=(const impl&) = delete;
				impl& operator=(impl&&) = delete;
				~impl();
			};
			cyh::atomic_<impl> m_impl;
			cyh::ref<cyh::task> m_autoRelease;
			std::once_flag m_auto_release_once;
			std::atomic_bool m_shutdown_started{};
			mutable std::mutex m_exhaust_mutex;
			std::chrono::steady_clock::time_point m_exhaust_time{};
			std::function<void(const std::string&)> m_handle_message;
			void ensure_auto_release_started();
			void stop_auto_release();
			void touch_exhaust_time();
		public:
			base_pool() = delete;
			base_pool(const base_pool&) = delete;
			base_pool(base_pool&&) noexcept = delete;
			base_pool& operator=(const base_pool&) = delete;
			base_pool& operator=(base_pool&&) noexcept = delete;
			base_pool(size_t max);
			virtual ~base_pool();

			size_t object_count() const;
			void register_message_handler(const std::function<void(const std::string&)>& callback);

			virtual bool shoule_release();
			virtual int auto_release_polling_seconds();
		private:
			virtual void* create_object_v() = 0;
			virtual void destroy_object_v(void* pObj) = 0;
		protected:
			// Concrete derived destructors must call shutdown() before destroying
			// resources used by create_object()/destroy_object().
			void shutdown();
			bool is_shutdown() const;
			// Return nullptr if failed, only call return_object when return_value is not nullptr
			void* rent_object_v();
			void return_object_v(void* _input);
			void mark_invalid_object_v(void* _input);
		};
	};
	template<class T>
	class pool_ : public cyh::detail::base_pool
	{
	public:
		pool_() = delete;
		pool_(const pool_&) = delete;
		pool_(pool_&&) noexcept = delete;
		pool_& operator=(const pool_&) = delete;
		pool_& operator=(pool_&&) noexcept = delete;
		pool_(size_t max) : base_pool(max) {}
		virtual ~pool_() = default;
		// Return nullptr if failed, only call return_object when return_value is not nullptr
		T* rent_object() { return (T*)rent_object_v(); }
		void return_object(T* _input) { return return_object_v(_input); }
		void mark_invalid_object(T* _input) { mark_invalid_object_v(_input); }
	protected:
		virtual T* create_object() = 0;
		virtual void destroy_object(T*) = 0;
	private:
		void* create_object_v() override { return create_object(); }
		void destroy_object_v(void* pObj) override { destroy_object((T*)pObj); }
	};
};
