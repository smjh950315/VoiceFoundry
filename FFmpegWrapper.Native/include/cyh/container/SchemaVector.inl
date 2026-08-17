#include "SchemaVector.hpp"
#pragma once
namespace cyh::container::detail {
	inline bool column_name_equals(std::string_view left, std::string_view right, bool caseIgnore)
	{
		if (!caseIgnore)
			return left == right;
		if (left.size() != right.size())
			return false;
		return std::equal(left.begin(), left.end(), right.begin(), [](char l, char r) {
			auto to_lower = [](char value) {
				return value >= 'A' && value <= 'Z' ? static_cast<char>(value + ('a' - 'A')) : value;
			};
			return to_lower(l) == to_lower(r);
		});
	}

	template<class T>
	_ORM_Interface::_DataStorage _ORM_Interface::_Create_Storage() {
		using pure_type = std::remove_cvref_t<T>;
		using unwrapped_type = unwrapped_cyhref_t<pure_type>;
		using storage_type = cyh::container::SchemaTraits<unwrapped_type>::storage_type;
		return _DataStorage
		{
			.data = std::move(buffer{ (storage_type*)0 }),
			.type = GetTypeFlag<pure_type>()
		};
	}
	template<class T>
	void _ORM_Interface::_Add_Storage(std::vector<_ORM_Interface::_DataStorage>* _storage) {
		_storage->push_back(std::move(_Create_Storage<T>()));
	}
	template<class T>
	bool _ORM_Interface::_Try_Add_Value_N(_ORM_Interface::_DataStorage* _storage, const T& value, bool _null) {
		using buffer_type_def = cyh::container::SchemaTraits<T>;
		using storage_type = buffer_type_def::storage_type;
		if (!_Self::_Can_Add_Value_N<T>(_storage, _null))
			return false;
		auto storageValue = _null ? storage_type{} : buffer_type_def::to_storage(value);
		if (_null) { _storage->indc.push_back(0); _storage->data->push_back_t<storage_type>(std::move(storageValue)); } 
		else { _storage->indc.push_back(buffer_type_def::length(storageValue)); _storage->data->push_back_t<storage_type>(std::move(storageValue)); }
		return true;
	}
	template<class T>
	bool _ORM_Interface::_Can_Add_Value_N(_ORM_Interface::_DataStorage* _storage, bool _null) {
		using storage_type = cyh::container::SchemaTraits<T>::storage_type;
		if (!_storage || _storage->data.empty())
			return false;
		if (!_storage->data->type_check<storage_type>())
			return false;
		return !_null || _storage->IsNullable();
	}
	template<class T>
	bool _ORM_Interface::_Can_Add_Value(_ORM_Interface::_DataStorage* _storage, const T& value) {
		return _Self::_Can_Add_Value_N<T>(_storage, false);
	}
	template<class T>
	bool _ORM_Interface::_Can_Add_Value(_ORM_Interface::_DataStorage* _storage, const ref<T>& value) {
		return _Self::_Can_Add_Value_N<T>(_storage, value.empty());
	}
	template<class T>
	bool _ORM_Interface::_Try_Add_Value(_ORM_Interface::_DataStorage* _storage, const T& value) {
		return _Self::_Try_Add_Value_N<T>(_storage, value, false);
	}
	template<class T>
	bool _ORM_Interface::_Try_Add_Value(_ORM_Interface::_DataStorage* _storage, const ref<T>& value) {
		return (value.empty()) ? _Self::_Try_Add_Value_N<T>(_storage, T{}, true) : _Self::_Try_Add_Value_N<T>(_storage, *value, false);
	}

	template<class T>
	void _ORM_Interface::_Add_Value_Unchecked_N(_DataStorage* _storage, const T& value, bool _null)
	{
		using buffer_type_def = cyh::container::SchemaTraits<T>;
		using storage_type = buffer_type_def::storage_type;
		auto storageValue = _null ? storage_type{} : buffer_type_def::to_storage(value);
		auto& data = _storage->data;
		auto& indc = _storage->indc;
		if (_null) {
			indc.push_back(0);
			data->push_back_t<storage_type>(std::move(storageValue));
		} else {
			indc.push_back(buffer_type_def::length(storageValue));
			data->push_back_t<storage_type>(std::move(storageValue));
		}
	}
	template<class T>
	void _ORM_Interface::_Add_Value_Unchecked(_DataStorage* _storage, const T& value)
	{
		_Self::_Add_Value_Unchecked_N(_storage, value, false);
	}
	template<class T>
	void _ORM_Interface::_Add_Value_Unchecked(_DataStorage* _storage, const ref<T>& value)
	{
		value.empty() ? _Self::_Add_Value_Unchecked_N(_storage, T{}, true) : _Self::_Add_Value_Unchecked_N(_storage, *value, false);
	}

	template<class T>
	void _ORM_Interface::_Remove_Last_Value(_ORM_Interface::_DataStorage* _storage) {
		using unwrapped_type = unwrapped_cyhref_t<std::remove_cvref_t<T>>;
		using storage_type = cyh::container::SchemaTraits<unwrapped_type>::storage_type;
		_storage->data->just_pop_back_t<storage_type>();
		_storage->indc.pop_back();
	}

	template<class T>
	bool _ORM_Interface::_Set_Value(T** _dest, size_t _count, _ORM_Interface::_DataStorage* _storage, size_t rowBeg) {
		using buffer_type_def = cyh::container::SchemaTraits<T>;
		using storage_type = buffer_type_def::storage_type;
		if (!_dest || !_storage || _storage->data.empty())
			return false;
		if (!_storage->data->type_check<storage_type>())
			return false;
		if (rowBeg > _storage->data->size() || _count > _storage->data->size() - rowBeg)
			return false;
		if (rowBeg > _storage->indc.size() || _count > _storage->indc.size() - rowBeg)
			return false;
		storage_type* dataPtr = _storage->data->data_t<storage_type>(rowBeg);
		size_t* indcPtr = _storage->indc.data() + rowBeg;
		for (size_t i = 0; i < _count; ++i) {
			T* destPtr = _dest[i];
			if (indcPtr[i])
				*destPtr = buffer_type_def::from_storage(dataPtr[i]);
		}
		return true;
	}
	template<class T>
	bool _ORM_Interface::_Set_Value(ref<T>** _dest, size_t _count, _ORM_Interface::_DataStorage* _storage, size_t rowBeg) {
		using buffer_type_def = cyh::container::SchemaTraits<T>;
		using storage_type = buffer_type_def::storage_type;
		if (!_dest || !_storage || _storage->data.empty())
			return false;
		if (!_storage->data->type_check<storage_type>())
			return false;
		if (rowBeg > _storage->data->size() || _count > _storage->data->size() - rowBeg)
			return false;
		if (rowBeg > _storage->indc.size() || _count > _storage->indc.size() - rowBeg)
			return false;
		storage_type* dataPtr = _storage->data->data_t<storage_type>(rowBeg);
		size_t* indcPtr = _storage->indc.data() + rowBeg;
		for (size_t i = 0; i < _count; ++i) {
			ref<T>* destPtr = _dest[i];
			if (!indcPtr[i])
				destPtr->release();
			else {
				if (destPtr->empty()) {
					*destPtr = make_ref<T>(buffer_type_def::from_storage(dataPtr[i]));
				} else {
					**destPtr = buffer_type_def::from_storage(dataPtr[i]);
				}
			}
		}
		return true;
	}

	template<class T>
	void _ORM_Interface::_Add_Storage_Multi(std::vector<_ORM_Interface::_DataStorage>* _storage) { _Self::_Add_Storage<T>(_storage); }
	template<class T, class V, class ...X>
	void _ORM_Interface::_Add_Storage_Multi(std::vector<_ORM_Interface::_DataStorage>* _storage) {
		_Self::_Add_Storage<T>(_storage);
		_Self::_Add_Storage_Multi<V, X...>(_storage);
	}


	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Try_Add_Tuple(std::vector<_ORM_Interface::_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I >= N) { return true; }
	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Try_Add_Tuple(std::vector<_ORM_Interface::_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I < N) {
		using data_type = std::decay_t<decltype(std::get<I>(std::declval<_Tuple>()))>;
		auto pStorage = _storage->data() + I + _offset;
		for (size_t i = 0; i < _count; ++i) {
			_Self::_Add_Value_Unchecked(pStorage, std::get<I>(_tup[i]));
		}
		return _Self::_Try_Add_Tuple<I + 1, N, _Tuple>(_storage, _tup, _count, _offset);
	}
	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Can_Add_Tuple(std::vector<_ORM_Interface::_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I >= N) { return true; }
	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Can_Add_Tuple(std::vector<_ORM_Interface::_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I < N) {
		if (!_storage || !_tup || !_count || I + _offset >= _storage->size())
			return false;
		auto pStorage = _storage->data() + I + _offset;
		for (size_t i = 0; i < _count; ++i) {
			if (!_Self::_Can_Add_Value(pStorage, std::get<I>(_tup[i])))
				return false;
		}
		return _Self::_Can_Add_Tuple<I + 1, N, _Tuple>(_storage, _tup, _count, _offset);
	}

	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Try_Add_Tuples_By_Map(std::vector<_ORM_Interface::_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I >= N) { return true; }
	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Try_Add_Tuples_By_Map(std::vector<_ORM_Interface::_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I < N)
	{
		using data_type = std::decay_t<decltype(std::get<I>(std::declval<_Tuple>()))>;
		size_t i = (_map) ? (*_map)[I] : I;
		if (i != INVALID_INDEX) {
			auto pStorage = _storage->data() + i;
			for (size_t j = 0; j < _count; ++j) {
				_Self::_Add_Value_Unchecked(pStorage, std::get<I>(_tup[j]));
			}
		} 
		return _Self::_Try_Add_Tuples_By_Map<I + 1, N, _Tuple>(_storage, _map, _tup, _count);
	}
	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Can_Add_Tuples_By_Map(std::vector<_ORM_Interface::_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I >= N) { return true; }
	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Can_Add_Tuples_By_Map(std::vector<_ORM_Interface::_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I < N)
	{
		if (!_storage || !_map || !_tup || !_count || _map->size() <= I)
			return false;
		size_t i = (*_map)[I];
		if (i != INVALID_INDEX) {
			if (i >= _storage->size())
				return false;
			auto pStorage = _storage->data() + i;
			for (size_t j = 0; j < _count; ++j) {
				if (!_Self::_Can_Add_Value(pStorage, std::get<I>(_tup[j])))
					return false;
			}
		}
		return _Self::_Can_Add_Tuples_By_Map<I + 1, N, _Tuple>(_storage, _map, _tup, _count);
	}

	template<class T>
	bool _ORM_Interface::_Try_Add_Multi_Values(std::vector<_ORM_Interface::_DataStorage>* _storage, size_t index, const T& value) {
		if (index >= _storage->size())
			return false;
		auto pStorage = _storage->data() + index;
		return _Self::_Try_Add_Value(pStorage, value);
	}
	template<class T, class V, class ...X>
	bool _ORM_Interface::_Try_Add_Multi_Values(std::vector<_ORM_Interface::_DataStorage>* _storage, size_t index, const T& value1, const V& value2, X... values) {
		if (index >= _storage->size())
			return false;
		auto pStorage = _storage->data() + index;
		if (!_Self::_Try_Add_Value(pStorage, value1))
			return false;
		if (!_Self::_Try_Add_Multi_Values<V, X...>(_storage, index + 1, value2, std::forward<X>(values)...)) {
			_Self::_Remove_Last_Value<T>(pStorage);
			return false;
		}
		return true;
	}
	template<class T>
	void _ORM_Interface::_Try_Add_Target_Index_Mapping(std::unordered_map<std::type_info*, std::vector<size_t>>* _maps,
													   const std::span<const std::string_view>& colNames,
													   bool _caseIgnore) {
		static auto memberNames = partial_glz::member_names<T>;
		static std::type_info* pInfo = (std::type_info*)(&typeid(T));
		if (_maps->find(pInfo) != _maps->end())
			return;
		auto& maps = (*_maps)[pInfo];
		for (size_t i = 0; i < memberNames.size(); ++i) {
			auto f = std::find_if(colNames.begin(), colNames.end(), [&](const auto& colName) {
				return column_name_equals(colName, memberNames[i], _caseIgnore);
			});
			if (f == colNames.end()) {
				maps.push_back(INVALID_INDEX);
			} else {
				maps.push_back(std::distance(colNames.begin(), f));
			}
		}
	}
	template<size_t Len>
	std::array<std::string, Len> _ORM_Interface::FromSVArray(const std::array<std::string_view, Len> _arr) {
		std::array<std::string, Len> result;
		for (size_t i = 0; i < Len; ++i)
			result[i] = std::string(_arr[i]);
		return result;
	}
	template<class T>
	void _ORM_Interface::_Try_Add_Target_Index_Mapping(std::unordered_map<std::type_info*, std::vector<size_t>>* _maps,
													   const std::span<const std::string>& colNames,
													   bool _caseIgnore) {
		static auto memberNames = FromSVArray(partial_glz::member_names<T>);
		static std::type_info* pInfo = (std::type_info*)(&typeid(T));
		if (_maps->find(pInfo) != _maps->end())
			return;
		auto& maps = (*_maps)[pInfo];
		for (size_t i = 0; i < memberNames.size(); ++i) {
			auto f = std::find_if(colNames.begin(), colNames.end(), [&](const auto& colName) {
				return column_name_equals(colName, memberNames[i], _caseIgnore);
			});
			if (f == colNames.end()) {
				maps.push_back(INVALID_INDEX);
			} else {
				maps.push_back(std::distance(colNames.begin(), f));
			}
		}
	}

	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Set_Tuple_By_Map(_Tuple* _tup, size_t _count, std::vector<_ORM_Interface::_DataStorage>* _storage, std::vector<size_t>* _map, size_t rowBeg, std::vector<std::uintptr_t>* _colPtrBuffer) requires(I >= N) { return true; }
	template<size_t I, size_t N, class _Tuple>
	bool _ORM_Interface::_Set_Tuple_By_Map(_Tuple* _tup, size_t _count, std::vector<_ORM_Interface::_DataStorage>* _storage, std::vector<size_t>* _map, size_t rowBeg, std::vector<std::uintptr_t>* _colPtrBuffer) requires(I < N) {
		using data_type = std::decay_t<decltype(std::get<I>(std::declval<_Tuple>()))>;
		if (!_count || !_tup) return false;
		if (!_storage || (_map && _map->size() <= I)) return false;
		size_t i = (_map) ? (*_map)[I] : I;
		bool hasError = true;
		if (i != INVALID_INDEX) {
			if (i >= _storage->size())
				return false;
			auto st = _storage->data() + i;
			if (_colPtrBuffer) {
				if (_colPtrBuffer->size() < _count)
					return false;
				auto ptrs = (data_type**)_colPtrBuffer->data();
				memset((void*)ptrs, 0, _count);
				for (size_t j = 0; j < _count; ++j) {
					ptrs[j] = &std::get<I>(_tup[j]);
				}
				hasError = !_Set_Value(ptrs, _count, st, rowBeg);
			} else {
				auto _ptr = &std::get<I>(*_tup);
				hasError = !_Set_Value(&_ptr, 1, st, rowBeg);
			}
		}
		return _Self::_Set_Tuple_By_Map<I + 1, N, _Tuple>(_tup, _count, _storage, _map, rowBeg, _colPtrBuffer) && !hasError;
	}

	template<class V>
	bool _ORM_Interface::_Set_Value_By_Index(bool _skipError, std::vector<_DataStorage>* _storage, size_t _typeIndex, size_t rowIndex, V& v) {
		if (_typeIndex < _storage->size()) {
			auto storage = _storage->data() + _typeIndex;
			V* _v = &v;
			return _Set_Value(&_v, 1, storage, rowIndex) || _skipError;
		}
		return _skipError;
	}
	template<class X, class Y, class... Vs>
	bool _ORM_Interface::_Set_Value_By_Index(bool _skipError, std::vector<_DataStorage>* _storage, size_t _typeIndex, size_t rowIndex, X& x, Y& y, Vs&... vs) {
		if (_typeIndex < _storage->size()) {
			auto storage = _storage->data() + _typeIndex;
			X* _x = &x;
			auto success = _Set_Value(&_x, 1, storage, rowIndex);
			if (!success && !_skipError)
				return false;
			auto restSuccess = _Set_Value_By_Index(_skipError, _storage, _typeIndex + 1, rowIndex, y, vs...);
			return restSuccess && (success || _skipError);
		} else return _skipError;
	}
};
namespace cyh::container {
	template<class ... P>
	void SchemaVector::init_buffers() { this->Reset(); _ORM_Interface::_Add_Storage_Multi<P...>(&this->m_storage); }
	template<class... _Types>
	void SchemaVector::init_buffers_by_tuple(std::tuple<_Types...>* _tup) { init_buffers<_Types...>(); }

	template<class... _Types>
	bool SchemaVector::add_tuples(std::tuple<_Types...>* _tup, size_t _count, size_t _offset) {
		// Return if failure; prevalidate before appending values to any column.
		if (!_ORM_Interface::_Can_Add_Tuple<0, sizeof...(_Types)>(&this->m_storage, _tup, _count, _offset))
			return false;
		return _ORM_Interface::_Try_Add_Tuple<0, sizeof...(_Types)>(&this->m_storage, _tup, _count, _offset);
	}

	template<class ..._Types>
	bool SchemaVector::add_tuples_by_map(std::tuple<_Types...>* _tup, size_t _count, std::vector<size_t>* _map)
	{
		// Return if failure; prevalidate so a failed object add does not change any column.
		if (!_map || !_count || !_tup || _map->size() < sizeof...(_Types))
			return false;
		if (!_ORM_Interface::_Can_Add_Tuples_By_Map<0, sizeof...(_Types)>(&this->m_storage, _map, _tup, _count))
			return false;

		// If true, a row will be added to every column not filled by the object map.
		for (size_t i = 0; i < m_storage.size(); ++i) {
			if (std::find(_map->begin(), _map->end(), i) == _map->end())
				_ORM_Interface::_Add_Null_Or_Default(&m_storage[i], _count);
		}
		return _ORM_Interface::_Try_Add_Tuples_By_Map<0, sizeof...(_Types)>(&this->m_storage, _map, _tup, _count);
	}

	template<class ...X>
	bool SchemaVector::add_values(X... values) {

		return _ORM_Interface::_Try_Add_Multi_Values<X...>(&this->m_storage, size_t(0), std::forward<X>(values)...);
	}

	template<class... _Types>
	bool SchemaVector::set_tuples(std::tuple<_Types...>* _tup, size_t _count, std::vector<size_t>* _map, size_t rowBeg, std::vector<std::uintptr_t>* _colPtrBuffer) {
		return _ORM_Interface::_Set_Tuple_By_Map<0, sizeof...(_Types)>(_tup, _count, &this->m_storage, _map, rowBeg, _colPtrBuffer);
	}

	template<class ..._Types>
	bool SchemaVector::set_values(bool _skipError, size_t _rowIndex, _Types & ...values)
	{
		if (this->m_storage.size() != sizeof...(_Types) && !_skipError)
			return false;
		return _ORM_Interface::_Set_Value_By_Index<_Types...>(_skipError, &this->m_storage, 0, _rowIndex, values...);
	}

	template<class T>
	void SchemaVector::refresh_type_member_index() const
	{
		if (!this->m_column_changed && this->m_target_map.find(get_ptr(typeid(T))) != this->m_target_map.end())
			return;
		if (this->m_column_changed)
			this->m_target_map.clear();
		this->m_column_changed = false;
		if (this->m_column_names.empty() && this->m_reflection_member_names.empty()) {
			this->m_col_state = _ColState::UNDEFINED;
		} else {
			std::unordered_map<std::type_info*, std::vector<size_t>>* pMap = &this->m_target_map;
			switch (this->m_col_state) {
			case _ColState::REFLECTION:
				cyh::container::detail::_ORM_Interface::_Try_Add_Target_Index_Mapping<T>(
					pMap, this->m_reflection_member_names);
				break;
			case _ColState::CUSTOMIZE:
				cyh::container::detail::_ORM_Interface::_Try_Add_Target_Index_Mapping<T>(
					pMap, this->m_column_names);
				break;
			default:
				break;
			}
		}
	}

	template<class _Str>
	bool SchemaVector::set_column_names(size_t colIndex, _Str&& s) {
		return this->SetColumnName(colIndex, std::string_view{ std::forward<_Str>(s) });
	}
	template<class _Str1, class _Str2, class... _Strs>
	bool SchemaVector::set_column_names(size_t colIndex, _Str1&& s1, _Str2&& s2, _Strs&&...s) {
		if (!this->SetColumnName(colIndex, std::string_view{ std::forward<_Str1>(s1) }))
			return false;
		return this->set_column_names(colIndex + 1, std::forward<_Str2>(s2), std::forward<_Strs>(s)...);
	}

	template<class... _Str>
	bool SchemaVector::SetColumnNames(_Str&&... names) {
		return set_column_names(0, std::forward<_Str>(names)...);
	}

	template<class _Strs>
	bool SchemaVector::SetColumnNames(_Strs&& _strs) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>) {
		bool success = false;
		size_t index = 0;
		for (const auto& str : _strs)
			success = SetColumnName(index++, std::string_view{ str }) || success;
		return success;
	}

	template<class... P>
	bool SchemaVector::AddRow(P... p) {
		return this->add_values<P...>(p...);
	}

	template<class ...P>
	bool SchemaVector::AddTuple(const std::tuple<P...>& _tuple)
	{
		auto p = get_ptr(_tuple);
		return this->add_tuples(p, 1, 0);
	}

	template<class T>
	bool SchemaVector::AddObject(const T& obj)
	{
		this->refresh_type_member_index<T>();
		auto& _map = this->m_target_map[get_ptr(typeid(T))];
		T& _obj = *(get_ptr(obj));
		auto tuple = cyh::reflection::orm_helper::get_member_value_ref(_obj);
		return this->add_tuples_by_map(&tuple, 1, &_map);
	}

	template<class ...P>
	bool SchemaVector::TryGetRow(bool _skipError, size_t rowIndex, P & ...p) const
	{
		if (rowIndex >= this->Rows()) return false;
		return ((SchemaVector*)this)->set_values<P...>(_skipError, rowIndex, p...);
	}

	template<class ...P>
	ref<std::tuple<P...>> SchemaVector::GetTuple(size_t rowIndex, bool _skipError) const
	{
		if (rowIndex >= this->Rows()) return {};
		ref<std::tuple<P...>> t = make_ref<std::tuple<P...>>();
		auto success = ((SchemaVector*)this)->set_tuples(t.template get<std::tuple<P...>>(), 1, nullptr, rowIndex, nullptr);
		return (!_skipError && !success) ? ref<std::tuple<P...>>{} : t;
	}

	template<class T>
	ref<T> SchemaVector::TryGetObject(size_t rowIndex, bool _skipError) const
	{
		if (rowIndex >= this->Rows()) return{};
		this->refresh_type_member_index<T>();
		auto& _map = this->m_target_map[get_ptr(typeid(T))];
		T refp{};
		auto tuple = cyh::reflection::orm_helper::get_member_value_ref(refp);
		// Return if failure unless the caller allows missing or mismatched mapped fields.
		if (!((SchemaVector*)this)->set_tuples(&tuple, 1, &_map, rowIndex, nullptr) && !_skipError)
			return ref<T>{};
		return make_ref(std::move(refp));
	}

	template<class T>
	std::vector<T> SchemaVector::TryGetObjects(size_t count, bool _skipError) const
	{
		auto maxCount = std::min(this->Rows(), count);
		if (maxCount == 0)
			return {};
		this->refresh_type_member_index<T>();
		auto& _map = this->m_target_map[get_ptr(typeid(T))];
		auto _this = ((SchemaVector*)this);
		T obj = {};
		auto tuple = cyh::reflection::orm_helper::get_member_value_ref(obj);
		auto success = _this->set_tuples(&tuple, 1, &_map, 0, nullptr);
		if (!success && !_skipError) return {};
		if (maxCount == 1) return std::vector<T>{ std::move(obj) };
		std::vector<T> objs(maxCount);
		T* objPtr = objs.data();
		*objPtr = std::move(obj);
		std::vector<decltype(tuple)> temp;
		temp.reserve(maxCount - 1);
		for (size_t i = 0; i < maxCount - 1; ++i) {
			temp.push_back(cyh::reflection::orm_helper::get_member_value_ref(*++objPtr));
		}
		std::vector<std::uintptr_t> _colPtrBuffer(objs.size());
		// Return if failure unless the caller allows missing or mismatched mapped fields.
		if (!_this->set_tuples(temp.data(), temp.size(), &_map, 1, &_colPtrBuffer) && !_skipError)
			return {};
		return objs;
	}

	template<class...P>
	bool SchemaVector::Initialize() {
		if (sizeof...(P) == 0)
			return false;
		this->init_buffers<P...>();
		return true;
	}

	template<class _Strs, class...P>
	bool SchemaVector::Initialize(_Strs&& _strs) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>) {
		if (sizeof...(P) == 0)
			return false;
		this->init_buffers<P...>();
		return this->SetColumnNames(std::forward<_Strs>(_strs));
		return true;
	}

	template<class _Strs>
	bool SchemaVector::Initialize(_Strs&& _strs, const std::initializer_list<DATATYPE>& _flags) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>) {
		if (this->initialize_by_typeflags(_flags.begin(), _flags.size()))
			return this->SetColumnNames(std::forward<_Strs>(_strs));
		return false;
	}

	template<class _Obj>
	void SchemaVector::InitializeByORM()
	{
		this->init_buffers_by_tuple((cyh::reflection::orm_helper::unref_type_of_tuple<_Obj>*)0);
		static auto memberNames = partial_glz::member_names<_Obj>;
		this->m_reflection_member_names = { (std::string_view*)memberNames.data(), memberNames.size() };
		this->m_col_state = _ColState::REFLECTION;
		this->m_column_changed = true;
	}

	template<class _Strs>
	SchemaVector SchemaVector::CreateTable(_Strs&& _strs, const std::initializer_list<DATATYPE>& _flags) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>)
	{
		SchemaVector data{};
		if (data.initialize_by_typeflags(_flags.begin(), _flags.size())) {
			if (data.SetColumnNames(std::forward<_Strs>(_strs)))
				return data;
		}
		return SchemaVector();
	}

	template<class...P>
	SchemaVector  SchemaVector::FromArgs(P...p) {
		SchemaVector  _buf;
		if constexpr (sizeof...(P) == 0) {
			return _buf;
		} else {
			_buf.init_buffers<P...>();
			if (!_buf.add_values<P...>(p...)) {
				_buf.Reset();
				return _buf;
			}
			return _buf;
		}
	}

	template<class T>
	SchemaVector  SchemaVector::FromObject(const T& param) {
		SchemaVector  _buf;
		_buf.InitializeByORM<T>();
		auto& refp = *(T*)&param;
		auto tuple = cyh::reflection::orm_helper::get_member_value_ref(refp);
		_buf.add_tuples(&tuple, 1, 0);
		return _buf;
	}

	template<class T>
	SchemaVector  SchemaVector::FromCollection(const std::vector<T>& params) {
		SchemaVector  _buf;
		_buf.InitializeByORM<T>();
		for (const auto& param : params) {
			auto& refp = *(T*)&param;
			auto tuple = cyh::reflection::orm_helper::get_member_value_ref(refp);
			_buf.add_tuples(&tuple, 1, 0);
		}
		return _buf;
	}

	template<class T>
	ref<T> SchemaVector::ToObject(const SchemaVector& buf, size_t rowIndex, bool _skipError) {
		return buf.TryGetObject<T>(rowIndex, _skipError);
	}

};
