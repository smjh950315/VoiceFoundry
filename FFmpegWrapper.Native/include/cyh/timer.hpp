#pragma once
#include <cyh/timespan.h>
#include <string>
namespace cyh::time 
{
	class timer
	{
		std::string m_record_id;
		int64 m_start_epoch_nano{};
		int64 m_stop_epoch_nano{};
		timer(const std::string& id);
	public:
		struct record
		{
			int64 count{};
			timespan max{};
			timespan average{};
		};
		timer();
		timer(const timer&);
		timer(timer&&) noexcept;
		timer& operator=(const timer&);
		timer& operator=(timer&&) noexcept;
		~timer() noexcept;
		void start();
		void stop();
		void reset();
		timespan elapsed() const;
		// A timer created by this function does not copy its id during copy.
		static timer get_scope_timer(const std::string& id);
	private:
		static void auto_record(timer* _self) noexcept;
	};
};
