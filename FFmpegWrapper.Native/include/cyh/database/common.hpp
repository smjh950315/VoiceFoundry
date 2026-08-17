#pragma once
//#define CYH_DATABASE_POSTGRESQL
#include <cyh/container/SchemaVector.hpp>
#include <span>
#include <string>
#include <variant>
#include <vector>
namespace cyh::database {
	
	enum class CONNECTOR_TYPE 
	{
		UNKNOWN,
		SQLITE, // Implemented!
		POSTGRESQL, // Implemented!
		SQLSERVER, // Implement in future!
		MYSQL, // Implement in future!
	};

	enum class value_type
	{
		NIL,
		INTEGER,
		FLOAT,
		TEXT,
		BLOB
	};

	enum class statement_step
	{
		ROW,
		DONE,
		ERROR
	};

	using blob = std::vector<cyh::byte>;
	using value_storage = std::variant<std::monostate, cyh::int64, double, std::string, blob>;

	class value
	{
		value_storage m_value{};
	public:
		value() = default;
		value(std::nullptr_t) {}
		value(cyh::int64 v) : m_value(v) {}
		value(int v) : m_value(static_cast<cyh::int64>(v)) {}
		value(double v) : m_value(v) {}
		value(float v) : m_value(static_cast<double>(v)) {}
		value(const char* v) : m_value(v == nullptr ? value_storage{} : value_storage{ std::string(v) }) {}
		value(std::string v) : m_value(std::move(v)) {}
		value(blob v) : m_value(std::move(v)) {}

		value_type Type() const;
		bool IsNull() const;
		cyh::int64 AsInteger(cyh::int64 fallback = 0) const;
		double AsFloat(double fallback = 0.0) const;
		std::string AsText(const std::string& fallback = {}) const;
		const blob& AsBlob() const;
		const value_storage& Storage() const { return m_value; }
	};

	struct query_result
	{
		bool success = false;
		int error_code = 0;
		std::string error_message;
		std::vector<std::string> column_names;
		std::vector<value_type> column_types;
		cyh::container::SchemaVector data;

		// Driver result rule: set column_names and column_types, call InitializeData()
		// once, then call AddDataRow() once for every row returned by the driver.
		// Query rows must be stored only in data; do not add a parallel row container.
		bool InitializeData();
		bool AddDataRow(std::span<const value> row);

		size_t RowCount() const { return data.Rows(); }
		size_t ColumnCount() const { return data.Cols(); }
		bool Empty() const { return data.Rows() == 0; }
		value At(size_t row, size_t col) const;
		const cyh::container::SchemaVector& Schema() const { return data; }
		cyh::container::SchemaVector& Schema() { return data; }

		template<class T>
		cyh::ref<T> TryGetObject(size_t row, bool skip_error = true) const { return data.TryGetObject<T>(row, skip_error); }

		template<class T>
		std::vector<T> TryGetObjects(bool skip_error = true) const { return data.TryGetObjects<T>(data.Rows(), skip_error); }
	};

}
