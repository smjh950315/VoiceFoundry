#pragma once

#include <cyh/database/connection.hpp>

#include <concepts>
#include <cstddef>
#include <optional>
#include <string>
#include <type_traits>

namespace cyh::database
{
	bool InsertTable(connection& database, const std::string& table_name,
		const cyh::container::SchemaVector& parameters);

	template<class T, class... Rest>
		requires ((std::same_as<std::remove_cvref_t<T>, std::remove_cvref_t<Rest>>) && ...)
	bool InsertTable(connection& database, const std::string& table_name,
		const T& first, const Rest&... rest)
	{
		auto parameters = cyh::container::SchemaVector::FromObject(first);
		if (!(parameters.AddObject(rest) && ...))
			return false;
		return InsertTable(database, table_name, parameters);
	}

	std::optional<cyh::int64> QueryCount(connection& database,
		const std::string& query);

	std::optional<cyh::int64> QueryCount(connection& database,
		const std::string& query,
		const cyh::container::SchemaVector& parameters,
		size_t row_index = 0);

	query_result QueryTable(connection& database, const std::string& table_name,
		size_t offset = 0, size_t limit = std::numeric_limits<size_t>::max());

	namespace detail
	{
		query_result QueryTableBySchema(connection& database,
			const std::string& table_name,
			const cyh::container::SchemaVector& schema,
			size_t offset, size_t limit);
	}

	template<class T>
	std::vector<T> QueryTable(connection& database, const std::string& table_name,
		size_t offset = 0, size_t limit = std::numeric_limits<size_t>::max())
	{
		cyh::container::SchemaVector schema;
		schema.InitializeByORM<T>();
		return detail::QueryTableBySchema(
			database, table_name, schema, offset, limit).TryGetObjects<T>();
	}
}
