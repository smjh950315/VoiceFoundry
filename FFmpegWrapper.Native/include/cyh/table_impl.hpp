#pragma once
#include "table_def.hpp"
namespace cyh::table {
	namespace detail {
		template<class T>
		struct Visitor_
		{
			static std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>> MemberVisitor;
			static std::vector<ColumnInfo> ColumnInformation;
		};
		std::vector<ColumnInfo> GetColumnInfo(const std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>>& visitors);
		std::vector<std::any> GetRowValues(const std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>>& visitors, const std::vector<ColumnInfo>& colinfo, void* _pobj);
		std::vector<std::string> GetRowValuesAsString(const std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>>& visitors, const std::vector<ColumnInfo>& colinfo, void* _pobj);
		bool SetCellValueUnchecked(const std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>>& visitors, const ColumnInfo& colinfo, void* _pobj, const std::any& value);
		bool OrderByTypeDelegate(const std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>>& visitors, std::vector<reference>& data, const ColumnInfo& colinfo, const TypeDecayComparator& _func, bool _desc);
		template<class T>
		std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>> Visitor_<T>::MemberVisitor = cyh::reflection::get_member_visitors<T>();
		template<class T>
		std::vector<ColumnInfo> Visitor_<T>::ColumnInformation = GetColumnInfo(Visitor_<T>::MemberVisitor);

		struct TableViewBaseImpl {
			std::vector<reference> m_data;
			std::vector<reference> m_filtered;
			std::vector<ColumnInfo> m_colinfo;
			std::function<bool(const reference&)> m_filter;
			bool m_has_filter = false;
			bool m_readonly{};
			bool m_changed{};
			std::vector<reference>& Data();
			const std::vector<reference>& Data() const;
			bool HasColumnName(const std::string& name);
			void AddColumnUnchecked(const std::string& name, DATATYPE datatype, bool _readonly);
			uint64 GetColIndex(const std::string& name) const;
			uint64 GetRowCount() const;
			uint64 GetColCount() const;
			std::vector<ColumnInfo> GetColumnInfos() const;
			void* GetRowPtr(uint64 rowIndex);
			std::vector<void*> GetRowPtrs(uint64 rowIndex, uint64 count);
			std::vector<std::any> GetRowValues(uint64 rowIndex);
			std::vector<std::vector<std::any>> GetRowValues(uint64 rowIndex, uint64 count);
			std::vector<std::string> GetRowValuesAsString(uint64 rowIndex);
			bool SetCellValue(uint64 rowIndex, uint64 colIndex, const std::any& _ref);
			bool AddColumn(const std::string& name, DATATYPE datatype, bool _readonly);
			bool RemoveColumn(uint64 colIndex);
			bool AddRow(const std::any& rowData);
			bool AddRow(const std::vector<std::any>& rowData);
			bool RemoveRow(uint64 rowIndex);
			bool RemoveRows();
			bool OrderBy(uint64 colIndex, TypeDecayComparator _func, bool _desc = false);
			bool SetReadOnly(uint64 colIndex, bool _readOnly);
			void UseFilter(const std::function<bool(const reference&)>& filter);

			virtual std::vector<std::any> GetRowValuesImpl(void* ptr) = 0;
			virtual std::vector<std::string> GetRowValuesAsStringImpl(void* ptr) = 0;
			virtual bool SetCellValueImpl(void* ptr, uint64 colIndex, const std::any& _ref) = 0;
			virtual bool OrderByImpl(uint64 colIndex, TypeDecayComparator _func, bool _desc = false) = 0;
			virtual bool AddRowImpl(const std::any& rowData) = 0;
			virtual bool AddRowImpl(const std::vector<std::any>& rowData) = 0;
			virtual ~TableViewBaseImpl() = default;
		};

		template<class T>
		class TableView : public ITableView, protected detail::TableViewBaseImpl {
		private:
			static std::unordered_map<std::string_view, ref<cyh::reflection::member_visitor>>& GetDefaultMemberVisitor() { return cyh::table::detail::Visitor_<T>::MemberVisitor; }
			static std::vector<ColumnInfo>& GetDefaultColumnInformation() { return cyh::table::detail::Visitor_<T>::ColumnInformation; }
		protected:
			std::vector<std::any> GetRowValuesImpl(void* ptr) override { return cyh::table::detail::GetRowValues(GetDefaultMemberVisitor(), m_colinfo, ptr); }
			std::vector<std::string> GetRowValuesAsStringImpl(void* ptr) override { return cyh::table::detail::GetRowValuesAsString(GetDefaultMemberVisitor(), m_colinfo, ptr); }
			bool SetCellValueImpl(void* ptr, uint64 colIndex, const std::any& _ref) override { return cyh::table::detail::SetCellValueUnchecked(GetDefaultMemberVisitor(), m_colinfo[colIndex], ptr, _ref); }
			bool OrderByImpl(uint64 colIndex, TypeDecayComparator _func, bool _desc) override { return cyh::table::detail::OrderByTypeDelegate(GetDefaultMemberVisitor(), Data(), m_colinfo[colIndex], _func, _desc); }
			bool AddRowImpl(const std::any& data) override;
			bool AddRowImpl(const std::vector<std::any>& datas) override;
		public:
			TableView() { m_colinfo = GetDefaultColumnInformation(); }
			~TableView() = default;
			uint64 GetRowCount() const override { return Data().size(); }
			uint64 GetColCount() const override { return m_colinfo.size(); }
			std::vector<ColumnInfo> GetColumnInfos() const override { return m_colinfo; }
			void* GetRowPtr(uint64 rowIndex) override { return TableViewBaseImpl::GetRowPtr(rowIndex); }
			std::vector<void*> GetRowPtrs(uint64 rowIndex, uint64 count) override { return TableViewBaseImpl::GetRowPtrs(rowIndex, count); }

			std::vector<std::any> ReadRowPtr(void* rowPtr) override { return cyh::table::detail::GetRowValues(GetDefaultMemberVisitor(), m_colinfo, rowPtr); }
			std::vector<std::string> ReadRowPtrAsStringArray(void* rowPtr) override { return cyh::table::detail::GetRowValuesAsString(GetDefaultMemberVisitor(), m_colinfo, rowPtr); }
			std::vector<std::any> GetRowValues(uint64 rowIndex) override { return TableViewBaseImpl::GetRowValues(rowIndex); }
			std::vector<std::vector<std::any>> GetRowValues(uint64 rowIndex, uint64 count) override { return TableViewBaseImpl::GetRowValues(rowIndex, count); }
			std::vector<std::string> GetRowValuesAsString(uint64 rowIndex) override { return TableViewBaseImpl::GetRowValuesAsString(rowIndex); }

			bool SetCellValue(uint64 rowIndex, uint64 colIndex, const std::any& _ref) override { return TableViewBaseImpl::SetCellValue(rowIndex, colIndex, _ref); }
			bool IsReadOnly() const override { return this->m_readonly; }
			bool AddColumn(const string& name, DATATYPE datatype, bool _readonly) override { return false; }
			bool RemoveColumn(uint64 colIndex) override { return false; }
			bool AddRow(const std::any& rowData) override { return TableViewBaseImpl::AddRow(rowData); }
			bool AddRow(const std::vector<std::any>& rowData) override { return TableViewBaseImpl::AddRow(rowData); }
			bool RemoveRow(uint64 rowIndex) override { return TableViewBaseImpl::RemoveRow(rowIndex); }
			bool RemoveRows() override { return TableViewBaseImpl::RemoveRows(); }
			bool OrderBy(uint64 colIndex, TypeDecayComparator _func, bool _desc = false) override { return TableViewBaseImpl::OrderBy(colIndex, _func, _desc); }
			bool SetReadOnly(uint64 colIndex, bool _readOnly) override { return TableViewBaseImpl::SetReadOnly(colIndex, _readOnly); }
			void UseFilter(const std::function<bool(const reference&)>& filter) { TableViewBaseImpl::UseFilter(filter); }
		};

		template<class T>
		bool TableView<T>::AddRowImpl(const std::any& data) {
			const std::any* dptr = get_ptr(data);
			const T* ptr = std::any_cast<T>(dptr);
			if (ptr)
				this->m_data.push_back((reference)make_ref(*ptr));
			m_changed = m_filter && ptr;
			return ptr;
		}
		template<class T>
		bool TableView<T>::AddRowImpl(const std::vector<std::any>& datas) {
			this->m_data.reserve(this->m_data.size() + datas.size());
			for (const auto& data : datas)
			{
				const std::any* dptr = get_ptr(data);
				const T* ptr = std::any_cast<T>(dptr);
				if (ptr)
					this->m_data.push_back((reference)make_ref(*ptr));
				m_changed = m_filter && ptr;
			}
			return true;
		}
	};
	template<class T>
	ref<ITableView> FromObject() {
		ref<ITableView> tv{};
		tv.create_new<cyh::table::detail::TableView<T>>();
		return tv;
	}
};