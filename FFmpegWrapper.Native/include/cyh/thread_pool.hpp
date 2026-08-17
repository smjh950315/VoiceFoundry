#pragma once
#include <cyh/reference.hpp>
#include <condition_variable>
#include <deque>
#include <functional>
#include <mutex>
#include <thread>
#include <vector>
namespace cyh {
	class thread_pool {
		std::vector<std::thread> m_workers;
		std::deque<std::function<void()>> m_tasks;
		std::mutex m_task_mutex;
		std::condition_variable m_cv;
		bool m_stop{};
	public:
		thread_pool(size_t maxThreads);
		~thread_pool();
		void push_back(std::function<void()> _task);
		void stop();
		static ref<thread_pool> create(size_t maxThread);
	};
};
