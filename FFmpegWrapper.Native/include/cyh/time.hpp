#pragma once
#include <cyh/datetime.hpp>
#include <cyh/timer.hpp>

#ifndef PRINT_DURATION_THRESHOLD 
#define PRINT_DURATION_THRESHOLD 16
#endif

#define PRINT_DURATION_BEGIN \
cyh::auto_release_handler _TimerHandle{}; \
cyh::time::timer* _pTimer = nullptr; \
{ \
	_pTimer = new cyh::time::timer(); \
	_TimerHandle = [&]() {  \
		if (_pTimer) { \
			_pTimer->stop(); \
			if (_pTimer->elapsed().milliseconds() > PRINT_DURATION_THRESHOLD ) \
				cyh::console::println("[", cyh::to_string(_pTimer->elapsed().milliseconds(), "0.00"), "] ", "TIMER_END"); \
			delete _pTimer; _pTimer = nullptr; \
		} \
	}; \
	_pTimer->start(); \
}
#define PRINT_DURATION(name) \
if (_pTimer) { \
	_pTimer->stop(); \
	if (_pTimer->elapsed().milliseconds() > PRINT_DURATION_THRESHOLD ) \
		cyh::console::println("[", cyh::to_string(_pTimer->elapsed().milliseconds(), "0.00"), "] ", name); \
	_pTimer->start(); \
}
#define PRINT_DURATION_END \
if (_pTimer) { \
	_pTimer->stop(); \
}
