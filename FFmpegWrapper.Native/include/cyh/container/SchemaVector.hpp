#pragma once
#include "container_.hpp"
#include <cyh/reflection.hpp>
#include <cyh/datatype.hpp>
#include <cyh/buffer.hpp>
#include <cyh/numeric.hpp>
#include <span>
namespace cyh::container {

	template<class _Type>
	struct SchemaTraits
	{
		using storage_type = _Type;
		static storage_type to_storage(const _Type& value) { return value; }
		static _Type from_storage(const storage_type& value) { return value; }
		static size_t length(const storage_type& value) { return sizeof(storage_type); }
	};
	template<>
	struct SchemaTraits<std::string> {
		using storage_type = std::string;
		static storage_type to_storage(const std::string& value) { return value; }
		static std::string from_storage(const storage_type& value) { return value; }
		static size_t length(const storage_type& value) { return value.length(); }
	};
	template<>
	struct SchemaTraits<std::vector<char>> {
		using storage_type = std::vector<char>;
		static storage_type to_storage(const std::vector<char>& value) { return value; }
		static std::vector<char> from_storage(const storage_type& value) { return value; }
		static size_t length(const storage_type& value) { return value.size(); }
	};
	template<>
	struct SchemaTraits<std::vector<unsigned char>> {
		using storage_type = std::vector<unsigned char>;
		static storage_type to_storage(const std::vector<unsigned char>& value) { return value; }
		static std::vector<unsigned char> from_storage(const storage_type& value) { return value; }
		static size_t length(const storage_type& value) { return value.size(); }
	};
	namespace detail {
		class _ORM_Interface {
		public:
			struct _DataStorage {
				ref<buffer> data;
				std::vector<size_t> indc;
				DATATYPE type{};
				bool IsNullable() const;			
			};
			static void _Add_Null_Or_Default(_DataStorage* _storage, size_t _count);
		private:
			using _Self = _ORM_Interface;
			template<class T>
			static _DataStorage _Create_Storage();
			template<class T>
			static void _Add_Storage(std::vector<_DataStorage>* _storage);
			template<class T>
			static bool _Try_Add_Value_N(_ORM_Interface::_DataStorage* _storage, const T& value, bool _null);
			template<class T>
			static bool _Can_Add_Value_N(_ORM_Interface::_DataStorage* _storage, bool _null);
			template<class T>
			static bool _Can_Add_Value(_ORM_Interface::_DataStorage* _storage, const T& value);
			template<class T>
			static bool _Can_Add_Value(_ORM_Interface::_DataStorage* _storage, const ref<T>& value);
			template<class T>
			static bool _Try_Add_Value(_ORM_Interface::_DataStorage* _storage, const T& value);
			template<class T>
			static bool _Try_Add_Value(_ORM_Interface::_DataStorage* _storage, const ref<T>& value);


			template<class T>
			static void _Add_Value_Unchecked_N(_DataStorage* _storage, const T& value, bool _null);
			template<class T>
			static void _Add_Value_Unchecked(_DataStorage* _storage, const T& value);
			template<class T>
			static void _Add_Value_Unchecked(_DataStorage* _storage, const ref<T>& value);
			
			template<class T>
			static void _Remove_Last_Value(_DataStorage* _storage);
			
			template<class T>
			static bool _Set_Value(T** dest, size_t _count, _DataStorage* _storage, size_t rowBeg);
			template<class T>
			static bool _Set_Value(ref<T>** dest, size_t _count, _DataStorage* _storage, size_t rowBeg);
		public:
			static constexpr size_t INVALID_INDEX = cyh::numeric::max<size_t>();
			static void _Add_Storage_Multi(std::vector<_DataStorage>* _storage) {}
			template<class T>
			static void _Add_Storage_Multi(std::vector<_DataStorage>* _storage);
			template<class T, class V, class ...X>
			static void _Add_Storage_Multi(std::vector<_DataStorage>* _storage);

			template<size_t I, size_t N, class _Tuple>
			static bool _Try_Add_Tuple(std::vector<_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I >= N);
			template<size_t I, size_t N, class _Tuple>
			static bool _Try_Add_Tuple(std::vector<_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I < N);
			template<size_t I, size_t N, class _Tuple>
			static bool _Can_Add_Tuple(std::vector<_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I >= N);
			template<size_t I, size_t N, class _Tuple>
			static bool _Can_Add_Tuple(std::vector<_DataStorage>* _storage, _Tuple* _tup, size_t _count, size_t _offset) requires(I < N);

			template<size_t I, size_t N, class _Tuple>
			static bool _Try_Add_Tuples_By_Map(std::vector<_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I >= N);
			template<size_t I, size_t N, class _Tuple>
			static bool _Try_Add_Tuples_By_Map(std::vector<_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I < N);
			template<size_t I, size_t N, class _Tuple>
			static bool _Can_Add_Tuples_By_Map(std::vector<_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I >= N);
			template<size_t I, size_t N, class _Tuple>
			static bool _Can_Add_Tuples_By_Map(std::vector<_DataStorage>* _storage, std::vector<size_t>* _map, _Tuple* _tup, size_t _count) requires(I < N);

			static bool _Try_Add_Multi_Values(std::vector<_DataStorage>* _storage, size_t index) { return true; }
			template<class T>
			static bool _Try_Add_Multi_Values(std::vector<_DataStorage>* _storage, size_t index, const T& value);
			template<class T, class V, class ...X>
			static bool _Try_Add_Multi_Values(std::vector<_DataStorage>* _storage, size_t index, const T& value1, const V& value2, X... values);
			template<class T>
			static void _Try_Add_Target_Index_Mapping(std::unordered_map<std::type_info*, std::vector<size_t>>* _maps,
													  const std::span<const std::string_view>& colNames,
													  bool _caseIgnore = true);
			template<size_t Len>
			static std::array<std::string, Len> FromSVArray(const std::array<std::string_view, Len> _arr);
			template<class T>
			static void _Try_Add_Target_Index_Mapping(std::unordered_map<std::type_info*, std::vector<size_t>>* _maps,
													  const std::span<const std::string>& colNames,
													  bool _caseIgnore = true);
			// `_count` work only if `_colPtrBuffer` is not `nullptr`
			template<size_t I, size_t N, class _Tuple>
			static bool _Set_Tuple_By_Map(_Tuple* _tup, size_t _count, std::vector<_DataStorage>* _storage, std::vector<size_t>* _map, size_t rowBeg, std::vector<std::uintptr_t>* _colPtrBuffer) requires(I >= N);
			// `_count` work only if `_colPtrBuffer` is not `nullptr`
			template<size_t I, size_t N, class _Tuple>
			static bool _Set_Tuple_By_Map(_Tuple* _tup, size_t _count, std::vector<_DataStorage>* _storage, std::vector<size_t>* _map, size_t rowBeg, std::vector<std::uintptr_t>* _colPtrBuffer) requires(I < N);

			static bool _Set_Value_By_Index(bool _skipError, std::vector<_DataStorage>* _storage, size_t _typeIndex, size_t rowIndex) { return true; }
			template<class V>
			static bool _Set_Value_By_Index(bool _skipError, std::vector<_DataStorage>* _storage, size_t _typeIndex, size_t rowIndex, V& v);
			template<class X, class Y, class... Vs>
			static bool _Set_Value_By_Index(bool _skipError, std::vector<_DataStorage>* _storage, size_t _typeIndex, size_t rowIndex, X& x, Y& y, Vs&... vs);

			static _DataStorage _Create_Storage_By_TypeFlag(DATATYPE type);
		};
	};
	// For customize type storage, specialize cyh::container::SchemaTraits
	class SchemaVector : public cyh::container::detail::_ORM_Interface {
		enum class _ColState : uint64 {
			UNDEFINED,
			REFLECTION,
			CUSTOMIZE
		};
		std::vector<_DataStorage> m_storage;

		std::span<std::string_view> m_reflection_member_names;
		std::vector<std::string> m_column_names;
		mutable _ColState m_col_state = _ColState::UNDEFINED;
		mutable bool m_column_changed = false;
		mutable std::unordered_map<std::type_info*, std::vector<size_t>> m_target_map;

		template<class ... P>
		void init_buffers();
		template<class... _Types>
		void init_buffers_by_tuple(std::tuple<_Types...>* _tup);

		template<class... _Types>
		bool add_tuples(std::tuple<_Types...>* _tup, size_t _count, size_t _offset);
		template<class... _Types>
		bool add_tuples_by_map(std::tuple<_Types...>* _tup, size_t _count, std::vector<size_t>* _map);
		template<class ...X>
		bool add_values(X... values);
		template<class... _Types>
		bool set_tuples(std::tuple<_Types...>* _tup, size_t _count, std::vector<size_t>* _map, size_t rowBeg, std::vector<std::uintptr_t>* _colPtrBuffer);
		template<class... _Types>
		bool set_values(bool _skipError, size_t _rowIndex, _Types&... values);
		template<class T>
		void refresh_type_member_index() const;

		bool set_column_names(size_t colIndex) { return true; }
		template<class _Str>
		bool set_column_names(size_t colIndex, _Str&& s);
		template<class _Str1, class _Str2, class... _Strs>
		bool set_column_names(size_t colIndex, _Str1&& s1, _Str2&& s2, _Strs&&...s);
		bool initialize_by_typeflags(const DATATYPE* _ptr, size_t _count);
	public:
		SchemaVector() = default;
		SchemaVector(const SchemaVector&) = delete;
		SchemaVector(SchemaVector&&) noexcept = default;
		SchemaVector& operator=(const SchemaVector&) = delete;
		SchemaVector& operator=(SchemaVector&&) noexcept = default;
		virtual ~SchemaVector() = default;
		size_t Cols() const;
		size_t Rows() const;
		DATATYPE GetType(size_t colIndex) const;
		std::vector<DATATYPE> GetTypes() const;
		// The internal memory that stored data of column by colIndex
		void* RawPointer(size_t colIndex) const;
		// Get the indicator array of the store size of columns
		// 0 when null, 1 for char, 4 for int etc...
		// Also storage length of variable length data such as string or vector of byte
		size_t* Indicator(size_t colIndex) const;

		// Set column name of this buffer, return false if the colIndex can not mapped to a column buffer. 
		bool SetColumnName(size_t colIndex, const std::string_view& name);

		template<class... _Str>
		bool SetColumnNames(_Str&&... names);

		template<class _Strs>
		bool SetColumnNames(_Strs&& _strs) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>);
				
		// Empty if not Initialized by ORM, you can use SetColumnNames to set columnNames
		std::vector<std::string_view> GetColumnNames() const;

		std::string_view GetColumnName(size_t colIndex) const;

		// Add and return true if the parameter types is matched to buffer storage types, otherwise do nothing and return false
		template<class... P>
		bool AddRow(P... p);

		// Add one row from storage-typed value pointers. A null entry is allowed only for nullable columns.
		bool AddStorageRow(std::span<const void*> values, std::span<const cyh::byte> nulls = {});

		template<class... P>
		bool AddTuple(const std::tuple<P...>& _tuple);

		template<class T>
		bool AddObject(const T& obj);

		// Return false if rowIndex is out of range or if a required conversion failed.
		template<class... P>
		bool TryGetRow(bool _skipError, size_t rowIndex, P&... p) const;

		// Return empty ref if rowIndex is out of range or if a required conversion failed.
		template<class... P>
		ref<std::tuple<P...>> GetTuple(size_t rowIndex, bool _skipError) const;

		// Return empty ref if rowIndex is out of range or if a required mapped field failed.
		template<class T>
		ref<T> TryGetObject(size_t rowIndex, bool _skipError) const;

		// Return empty vector if count is zero, rows are empty, or a required mapped field failed.
		template<class T>
		std::vector<T> TryGetObjects(size_t count, bool _skipError=true) const;

		void Reset();

		// Initialize the buffer for types in parameter and return true if success, otherwise do nothing and return false 
		template<class...P>
		bool Initialize();

		// Initialize the buffer for types in parameter and return true if success, otherwise do nothing and return false 
		template<class _Strs, class...P>
		bool Initialize(_Strs&& _strs) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>);

		bool Initialize(const std::initializer_list<DATATYPE>& _flags);
		bool InitializeByTypes(std::span<const DATATYPE> _flags);

		template<class _Strs>
		bool Initialize(_Strs&& _strs, const std::initializer_list<DATATYPE>& _flags) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>);

		// Initialize the buffer for member types of object type in parameter
		template<class _Obj>
		void InitializeByORM();

		template<class _Strs>
		static SchemaVector  CreateTable(_Strs&& _strs, const std::initializer_list<DATATYPE>& _flags) requires(cyh::type::is_container_v<_Strs>&& cyh::type::is_stdstring_data_v<cyh::trait::elem_type<_Strs>>);

		// Create a buffer to store types in parameter and setup with the input arguments
		template<class...P>
		static SchemaVector  FromArgs(P...p);

		// Create a buffer to store member types of object in parameter and setup with the input arguments
		template<class T>
		static SchemaVector  FromObject(const T& param);

		// Create a buffer to store member types of object in parameter and setup multiple rows of the input arguments
		template<class T>
		static SchemaVector  FromCollection(const std::vector<T>& params);

		// Try get object from the buffer with specific row with setup column names match to object member names
		// Return null if column name is not available or rowIndex out of range
		template<class T>
		static ref<T> ToObject(const SchemaVector& buf, size_t rowIndex, bool _skipError = true);
	};
};
#include <cyh/container/SchemaVector.inl>
