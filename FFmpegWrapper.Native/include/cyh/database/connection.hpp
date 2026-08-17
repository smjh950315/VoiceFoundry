#pragma once
#include <cyh/database/common.hpp>
#include <filesystem>
#include <memory>
namespace cyh::database {
	class statement;

	class connection
	{
		std::shared_ptr<void> m_handle;
		CONNECTOR_TYPE m_type = CONNECTOR_TYPE::UNKNOWN;
		std::string m_last_error;
		int m_last_error_code = 0;

		void set_error(int code, std::string message);
	public:
		connection() = default;
		connection(const connection&) = default;
		connection(connection&&) noexcept = default;
		connection& operator=(const connection&) = default;
		connection& operator=(connection&&) noexcept = default;
		~connection() = default;

		static connection OpenSQLite(const std::filesystem::path& path, bool read_only = false, int busy_timeout_ms = 5000);
#ifdef CYH_DATABASE_POSTGRESQL
		// connection_string: `postgresql://{username}:{password}@{host}:{port}/{db_name}`
		static connection OpenPostgreSQL(const std::string& connection_string);
#endif

		bool Open(CONNECTOR_TYPE type, const std::string& path, bool read_only = false, int busy_timeout_ms = 5000);
		bool OpenSQLiteInPlace(const std::filesystem::path& path, bool read_only = false, int busy_timeout_ms = 5000);
#ifdef CYH_DATABASE_POSTGRESQL
		// connection_string: `postgresql://{username}:{password}@{host}:{port}/{db_name}`
		bool OpenPostgreSQLInPlace(const std::string& connection_string);
#endif
		void Close();
		bool IsOpen() const;

		int LastErrorCode() const { return m_last_error_code; }
		const std::string& LastError() const { return m_last_error; }

		bool Execute(const std::string& sql);
		bool Execute(const std::string& sql, const cyh::container::SchemaVector& parameters);
		query_result ExecuteQuery(const std::string& sql);
		query_result ExecuteQuery(const std::string& sql, const cyh::container::SchemaVector& parameters, size_t row_index = 0);
		statement Prepare(const std::string& sql);

		bool BeginTransaction();
		bool Commit();
		bool Rollback();
	};
};
