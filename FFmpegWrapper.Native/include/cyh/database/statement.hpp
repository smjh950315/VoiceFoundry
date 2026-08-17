#pragma once
#include <cyh/database/common.hpp>
#include <memory>
namespace cyh::database {
	class connection;

	class statement
	{
		std::shared_ptr<void> m_db;
		void* m_stmt = nullptr;
		CONNECTOR_TYPE m_type = CONNECTOR_TYPE::UNKNOWN;
		std::string m_last_error;
		int m_last_error_code = 0;

		statement(std::shared_ptr<void> db, void* stmt, CONNECTOR_TYPE type);
		void set_error(int code, std::string message);
	public:
		statement() = default;
		statement(const statement&) = delete;
		statement(statement&& other) noexcept;
		statement& operator=(const statement&) = delete;
		statement& operator=(statement&& other) noexcept;
		~statement();

		bool IsValid() const { return m_stmt != nullptr; }
		int LastErrorCode() const { return m_last_error_code; }
		const std::string& LastError() const { return m_last_error; }

		bool BindNull(int index);
		bool Bind(int index, cyh::int64 value);
		bool Bind(int index, int value) { return Bind(index, static_cast<cyh::int64>(value)); }
		bool Bind(int index, double value);
		bool Bind(int index, float value) { return Bind(index, static_cast<double>(value)); }
		bool Bind(int index, const std::string& value);
		bool Bind(int index, const char* value);
		bool Bind(int index, const void* data, size_t size);
		bool Bind(int index, const blob& value);
		bool Bind(int index, const value& value);
		bool BindRow(const cyh::container::SchemaVector& parameters, size_t row_index, int first_index = 1);

		bool ClearBindings();
		bool Reset();
		statement_step Step();
		bool Execute();
		bool Execute(const cyh::container::SchemaVector& parameters);
		query_result ExecuteQuery();
		query_result ExecuteQuery(const cyh::container::SchemaVector& parameters, size_t row_index = 0);

		int ColumnCount() const;
		std::string ColumnName(int index) const;
		value_type ColumnType(int index) const;
		value ColumnValue(int index) const;

		friend class connection;
	};
};
