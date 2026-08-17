#pragma once
#include <cyh/reference.hpp>
#include <cyh/reflection.hpp>
#ifdef CPPHTTPLIB_HTTPLIB_H
using cyh::ref;
namespace httplib::helpers
{
	using std::string;
	struct CONTENT_TYPE
	{
		static constexpr const char* JSON = "application/json; charset=utf-8";
	};
	namespace detail
	{
		template<class _HttpResult>
		ref<httplib::Response> get_response(_HttpResult&& res, httplib::Error* _errPtr)
		{
			if (_errPtr) *_errPtr = res.error();
			if (res) {
				ref<httplib::Response> responsePtr;
				responsePtr.create_new();
				*responsePtr = std::move(res.value());
				return responsePtr;
			} else {
				return {};
			}
		}
#ifdef INCLUDE_NLOHMANN_JSON_HPP_
		template<class _HttpResponse>
		bool response_to_json(const _HttpResponse& _resp, nlohmann::json& output)
		{
			try {
				output = nlohmann::json::parse(_resp.body);
				return true;
			} catch (...) {
				return false;
			}
		}
		template<class TResult>
		ref<TResult> deserialize_response(ref<httplib::Response> _resRef)
		{
			if (!_resRef)
				return {};
			if (_resRef->status != 200)
				return {};
			auto& body = _resRef->body;
			try {
				nlohmann::json j = nlohmann::json::parse(body);
				ref<TResult> retPtr;
				retPtr.create_new();
				cyh::reflection::try_deserialize(*retPtr, j, true);
				return retPtr;
			} catch (const std::exception&) {
				return {};
			}
		}
#endif
	};

	template<class _Client>
	ref<_Client> CreateClient(const std::string& host)
	{
		return ref<_Client>(new _Client(host), [](void* ptr) { delete (_Client*)ptr; });
	}

	template<class _Client>
	void SetJwtToken(ref<_Client> _clientRef, const string& _token)
	{
		_clientRef->set_default_headers(httplib::Headers{ { "Authorization", "Bearer " + _token } });
	}

	template<class _Client>
	ref<httplib::Response> Get(ref<_Client> _clientRef, httplib::Error* _errPtr, const string& _path)
	{
		return httplib::helpers::detail::get_response(_clientRef->Get(_path), _errPtr);
	}
	template<class _Client, class... _Args>
	ref<httplib::Response> Post(ref<_Client> _clientRef, httplib::Error* _errPtr, const string& _path, _Args&&..._args)
	{
		return httplib::helpers::detail::get_response(_clientRef->Post(_path, std::forward<_Args>(_args)...), _errPtr);
	}

	template<class _Client>
	ref<httplib::Response> Get(ref<_Client> _clientRef, const string& _path)
	{
		return Get(_clientRef, nullptr, _path);
	}
	template<class _Client, class... _Args>
	ref<httplib::Response> Post(ref<_Client> _clientRef, const string& _path, _Args&&..._args)
	{
		return Post(_clientRef, nullptr, _path, std::forward<_Args>(_args)...);
	}

#ifdef INCLUDE_NLOHMANN_JSON_HPP_
	template<class TResult, class _Client>
	ref<TResult> Get(ref<_Client> _clientRef, httplib::Error* _errPtr, const string& _path)
	{
		return httplib::helpers::detail::deserialize_response<TResult>(Get(_clientRef, _errPtr, _path));
	}
	template<class TResult, class _Client, class... _Args>
	ref<TResult> Post(ref<_Client> _clientRef, httplib::Error* _errPtr, const string& _path, _Args&&..._args)
	{
		return httplib::helpers::detail::deserialize_response<TResult>(Post(_clientRef, _errPtr, _path, std::forward<_Args>(_args)...));
	}
	template<class TResult, class _Client>
	ref<TResult> Get(ref<_Client> _clientRef, const string& _path)
	{
		return Get<TResult>(_clientRef, nullptr, _path);
	}
	template<class TResult, class _Client, class... _Args>
	ref<TResult> Post(ref<_Client> _clientRef, const string& _path, _Args&&..._args)
	{
		return Post<TResult>(_clientRef, nullptr, _path, std::forward<_Args>(_args)...);
	}

	template<class _Client, class _Obj>
	ref<httplib::Response> PostJson(ref<_Client> _clientRef, httplib::Error* _errPtr, const string& _path, const nlohmann::json& _obj) requires(std::is_same_v<_Obj, nlohmann::json>)
	{
		return Post(_clientRef, _errPtr, _path, _obj.dump(), CONTENT_TYPE::JSON);
	}
	template<class _Client, class _Obj>
	ref<httplib::Response> PostJson(ref<_Client> _clientRef, httplib::Error* _errPtr, const string& _path, _Obj&& _obj) requires(!std::is_same_v<_Obj, nlohmann::json>)
	{
		nlohmann::json temp;
		cyh::reflection::try_serialize(temp, std::forward<_Obj>(_obj), true, false);
		return Post(_clientRef, _errPtr, _path, temp.dump(), CONTENT_TYPE::JSON);
	}
	template<class _Client, class _Obj>
	ref<httplib::Response> PostJson(ref<_Client> _clientRef, const string& _path, _Obj&& _obj)
	{
		return PostJson(_clientRef, nullptr, _path, std::forward<_Obj>(_obj));
	}

	template<class TResult, class _Client, class _Obj>
	ref<TResult> PostJson(ref<_Client> _clientRef, httplib::Error* _errPtr, const string& _path, _Obj&& _obj)
	{
		return httplib::helpers::detail::deserialize_response<TResult>(PostJson(_clientRef, _errPtr, _path, std::forward<_Obj>(_obj)));
	}
	template<class TResult, class _Client, class _Obj>
	ref<TResult> PostJson(ref<_Client> _clientRef, const string& _path, _Obj&& _obj)
	{
		return httplib::helpers::detail::deserialize_response<TResult>(PostJson(_clientRef, _path, std::forward<_Obj>(_obj)));
	}
#endif

	template<class _Headers>
	bool TryGetHeaderValue(const _Headers& _headers, const string& key, string& val)
	{
		auto header = _headers.find(key);
		if (header == _headers.end())
			return false;
		val = header->second;
		return true;
	}
	template<class _Headers>
	ref<string> GetHeaderValue(const _Headers& _headers, const string& key)
	{
		string value;
		if (!TryGetHeaderValue(_headers, key, value))
			return {};
		return ref<string>{std::move(value)};
	}
};
#endif
