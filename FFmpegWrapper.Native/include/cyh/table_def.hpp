#pragma once
#include <cyh/typedef.hpp>
#include <cyh/exceptions.hpp>
#include <cyh/container.hpp>
#include <cyh/numeric.hpp>
#include <cyh/text.hpp>
#include <cyh/reference.hpp>
#include <cyh/reflection.hpp>
#include <cyh/misc.hpp>
#include <cyh/buffer.hpp>
#include <span>
namespace cyh::table {
	struct ColumnInfo {
		using string = std::string;
		string Name;
		// This number represent the index of data in source instead of the column index in `ITableView` object
		uint64 Index{};
		DATATYPE DataType{};
		// Only valid when DATATYPE is STRING
		uint64 MaxLength{};
		// Where this column is readonly 
		bool IsReadOnly{};
		bool operator==(const ColumnInfo& other) const { return Name == other.Name && DataType == other.DataType; }
		bool operator!=(const ColumnInfo& other) const { return !(*this == other); }
	};

	class ITableView {
	public:
		using string = std::string;
		virtual uint64 GetRowCount() const = 0;
		virtual uint64 GetColCount() const = 0;
		virtual std::vector<ColumnInfo> GetColumnInfos() const = 0;
		virtual void* GetRowPtr(uint64 rowIndex) = 0;
		virtual std::vector<void*> GetRowPtrs(uint64 rowIndex, uint64 count) = 0;

		virtual std::vector<std::any> ReadRowPtr(void* rowPtr) = 0;
		virtual std::vector<std::string> ReadRowPtrAsStringArray(void* rowPtr) = 0;

		virtual std::vector<std::any> GetRowValues(uint64 rowIndex) = 0;
		virtual std::vector<std::vector<std::any>> GetRowValues(uint64 rowIndex, uint64 count) = 0;
		virtual std::vector<std::string> GetRowValuesAsString(uint64 rowIndex) = 0;

		virtual bool SetCellValue(uint64 rowIndex, uint64 colIndex, const std::any& _ref) = 0;
		// Indicate wheather the data of table is readonly
		// Wheather is a column is read-only will be `ColumnInfo::IsReadOnly` | `ITableView.IsReadOnly()`
		virtual bool IsReadOnly() const = 0;
		virtual bool AddColumn(const string& name, DATATYPE datatype, bool _readonly) = 0;
		virtual bool RemoveColumn(uint64 colIndex) = 0;
		virtual bool AddRow(const std::any& rowData) = 0;
		virtual bool AddRow(const std::vector<std::any>& rowData) = 0;
		virtual bool RemoveRow(uint64 rowIndex) = 0;
		virtual bool RemoveRows() = 0;
		// Order the data row of table by specific column
		// _func: the delegate is depend on the real type of the column index, the flag of type can get from GetColumnInfos()[colIndex].type_flag
		// example of _func if type_flag is DATATYPE::S32 (int): [](void* a, void* b) { return *((int*)a) < *((int*)b); }
		virtual bool OrderBy(uint64 colIndex, TypeDecayComparator _func, bool _desc = false) = 0;
		virtual bool SetReadOnly(uint64 colIndex, bool _readOnly) = 0;
		virtual void UseFilter(const std::function<bool(const reference&)>& filter) = 0;
		virtual ~ITableView() = default;
	};

	template<class T>
	ref<ITableView> FromObject();
};
