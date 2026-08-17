#pragma once
#include <cyh/typedef.hpp>
namespace cyh {
	namespace time
	{
		enum class TIME_UNIT : size_t
		{
			TIME_UNIT_NANOSECOND,
			TIME_UNIT_MICROSECOND,
			TIME_UNIT_MILLISECOND,
			TIME_UNIT_SECOND,
			TIME_UNIT_MINUTE,
			TIME_UNIT_HOUR,
			TIME_UNIT_DAY
		};
		enum TIME_TYPE {
			TIME_TYPE_UNDEF = 0,
			TIME_TYPE_GMT = 1,
			TIME_TYPE_LOCAL = 2,
		};
		struct time {
			const int second;
			const int minute;
			const int hour;
		};
		struct date {
			const int day;
			const int month;
			const int year;
		};
	}
	struct timespan {
		int64 m_epoch_nano{};
		static timespan from_seconds(double _seconds);
		static timespan from_minutes(double _minutes);
		static timespan from_hours(double _hours);
		static timespan from_days(double _days);
		static timespan since_epoch();
		double microseconds() const;
		double milliseconds() const;
		double seconds() const;
		double minutes() const;
		double hours() const;
		double days() const;
		void add_seconds(double);
		void add_minutes(double);
		void add_hours(double);
		void add_days(double);
		std::string to_string(cyh::time::TIME_UNIT _unit, const char* fmt = "0.00") const;
	};
	timespan& operator+=(timespan& lhs, const timespan& rhs);
	timespan& operator-=(timespan& lhs, const timespan& rhs);
	timespan operator+(const timespan& lhs, const timespan& rhs);
	timespan operator-(const timespan& lhs, const timespan& rhs);
	bool operator>(const timespan& lhs, const timespan& rhs);
	bool operator<(const timespan& lhs, const timespan& rhs);
	bool operator>=(const timespan& lhs, const timespan& rhs);
	bool operator<=(const timespan& lhs, const timespan& rhs);
	void sleep_for(const timespan& ts);
};
