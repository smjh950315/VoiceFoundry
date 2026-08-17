#pragma once
namespace cyh {
	template<class T>
	reference::reference(T* p_inst) : m_block(p_inst != nullptr ? (control_block*)MemoryHelper::CreateObject<control_block>(p_inst) : nullptr) {}
	template<class T>
	reference::reference(T* p_inst, void* _addr) : m_block(p_inst != nullptr ? (control_block*)MemoryHelper::CreateObject<control_block>(p_inst, _addr) : nullptr) {}
	template<class T>
	reference::reference(T* p_inst, void(*cust_dealloc)(void*)) : m_block(p_inst != nullptr ? (control_block*)MemoryHelper::CreateObject<control_block>(p_inst, cust_dealloc) : nullptr) {}
	template<class T>
	void reference::set_instance(T* inst) {
		if (this->m_block != nullptr) {
			this->m_block->m_instance = inst;
			this->m_block->m_address = inst;
		} else {
			this->m_block = (control_block*)MemoryHelper::CreateObject<control_block>(inst);
		}
	}
	template<class T>
	void reference::set_instance(T* inst, void* addr) {
		if (this->m_block != nullptr) {
			this->m_block->m_instance = inst;
			this->m_block->m_address = addr;
		} else {
			this->m_block = (control_block*)MemoryHelper::CreateObject<control_block>(inst, addr);
		}
	}
};
namespace cyh {
	template<class T>
	void reference_<T>::release_t() {
		this->release();
		this->m_instance = nullptr;
	}
	template<class T>
	reference_<T>::reference_(T* pinst, void* addr) : reference(pinst, addr), m_instance(this->get_instance_ptr()) {}

	template<class T>
	reference_<T>::reference_() : reference(), m_instance(nullptr) {}
	template<class T>
	reference_<T>::reference_(T&& instance) : reference((T*)MemoryHelper::CreateObject<T>(std::move(instance))), m_instance(this->get_instance_ptr()) {}
	template<class T>
	reference_<T>::reference_(T* ptr, void(*cust_dealloc)(void*)) : reference(ptr, cust_dealloc), m_instance(this->get_instance_ptr()) {}
	template<class T>
	reference_<T>::reference_(const reference_<T>& other) : reference() {
		this->m_instance = other.m_instance;
		reference& rthis = *this;
		const reference& rthat = *get_ptr(other);
		rthis = rthat;
	}
	template<class T>
	reference_<T>::reference_(reference_<T>&& other) noexcept : reference() {
		this->m_instance = other.m_instance;
		reference& rthis = *this;
		reference& rthat = *get_ptr(other);
		rthis = std::move(rthat);
		other.m_instance = nullptr;
	}
	template<class T>
	reference_<T>::reference_(const cyh::detail::null_reference& _null) : reference(), m_instance(nullptr) {}
	template<class T>
	reference_<T>& reference_<T>::operator = (const reference_<T>& other) {
		if (this == &other)
			return *this;
		this->m_instance = other.m_instance;
		reference& rthis = *this;
		const reference& rthat = *get_ptr(other);
		rthis = rthat;
		return *this;
	}
	template<class T>
	reference_<T>& reference_<T>::operator = (reference_<T>&& other) noexcept {
		if (this == &other)
			return *this;
		this->m_instance = other.m_instance;
		reference& rthis = *this;
		reference& rthat = *get_ptr(other);
		rthis = std::move(rthat);
		other.m_instance = nullptr;
		return *this;
	}
	template<class T>
	reference_<T>& reference_<T>::operator = (const cyh::detail::null_reference& _null) {
		this->release_t();
		return *this;
	}
	template<class T>
	reference_<T>::~reference_() { this->release_t(); }

	template<class T>
	T* reference_<T>::operator->() const {
		return (T*)this->m_instance;
	}
	template<class T>
	T& reference_<T>::operator*() const {
		if (empty())
			throw cyh::exception::null_pointer_exception();
		return *(T*)this->m_instance;
	}
	template<class T>
	reference_<T>::operator T* () const {
		return (T*)this->m_instance;
	}
	template<class T>
	bool reference_<T>::operator == (const T* _ptr) const {
		return this->m_instance == (void*)_ptr;
	}

	template<class T>template<class U>
	reference_<T>::reference_(U&& instance) requires (std::is_base_of_v<T, U>) : reference() {
		void* addr = nullptr;
		T* inst = (T*)MemoryHelper::CreateAbstractBaseObject<T, U>(&addr, std::move(instance));
		this->set_instance(inst, addr);
		this->m_instance = inst;
	}
	template<class T>template<class U>
	reference_<T>::reference_(const reference_<U>& other) requires (std::is_base_of_v<T, U>) : reference() {
		if (!other.empty()) {
			T* inst_t = (T*)other;
			if (inst_t != nullptr) {
				this->m_instance = inst_t;
				reference& rthis = *this;
				const reference& rthat = *get_ptr(other);
				rthis = rthat;
			} else {
				throw cyh::exception::invalid_operation_exception();
			}
		}
	}
	template<class T>template<class U>
	reference_<T>& reference_<T>::operator = (const reference_<U>& other) requires (std::is_base_of_v<T, U>) {
		if (other.empty()) {
			this->release_t();
		} else {
			T* inst_t = (T*)other;
			if (inst_t != nullptr) {
				this->release_t();
				this->m_instance = inst_t;
				reference& rthis = *this;
				const reference& rthat = *get_ptr(other);
				rthis = rthat;
			} else {
				throw cyh::exception::invalid_operation_exception();
			}
		}
		return *this;
	}

	template<class T>template<class X>
	X* reference_<T>::get() const requires(std::is_same_v<void, X>) {
		return (X*)this->m_instance;
	}

	template<class T>template<class X>
	X* reference_<T>::get() const requires(std::is_same_v<T, X> && !std::is_same_v<void, X>) {
		return (X*)this->m_instance;
	}

	template<class T>template<class X>
	X* reference_<T>::get() const requires(!cyh::type::is_primitive_type_v<T> && !cyh::type::is_primitive_type_v<X> && !std::is_same_v<T, X> && !std::is_same_v<void, X>) {
		return dynamic_cast<X*>((T*)this->m_instance);
	}

	template<class T>template<class X>
	X* reference_<T>::get() const requires(cyh::type::is_primitive_type_v<T> || cyh::type::is_primitive_type_v<X> && !std::is_same_v<T, X> && !std::is_same_v<void, X>) {
		return nullptr;
	}

	template<class T>template<class X>
	reference_<X> reference_<T>::as() const requires(std::is_base_of_v<X, T>) {
		return *this;
	}

	template<class T>template<class X>
	reference_<X> reference_<T>::as() const requires(!std::is_base_of_v<X, T>) {
		reference_<X> result{};
		X* inst = this->get<X>();
		if (inst != nullptr) {
			reference& result_base = result;
			const reference& this_base = *this;
			result_base = this_base;
			result.m_instance = inst;
		}
		return result;
	}

	template<class T>template<class Y>
	reference_<T>::operator Y* () const {
		return this->get<Y>();
	}

	template<class T>template<class... Args>
	void reference_<T>::create_new(Args&&... args) {
		this->release_t();
		this->set_instance((T*)MemoryHelper::CreateObject<T>(std::forward<Args>(args)...));
		this->m_instance = this->get_instance_ptr();
	}
	template<class T>template<class U, class... Args>
	void reference_<T>::create_new(Args&&... args) requires(std::is_base_of_v<T, U>) {
		this->release_t();
		void* addr = nullptr;
		this->m_instance = MemoryHelper::CreateAbstractBaseObject<T, U>(&addr, std::forward<Args>(args)...);
		this->set_instance((T*)this->m_instance, addr);
	}

	template<class T>template<class... Args>
	void reference_<T>::new_if_empty(Args&&... args) {
		if (this->empty()) {
			this->create_new(std::forward<Args>(args)...);
		}
	}
	template<class T>
	bool reference_<T>::is_null_or_empty() const requires(type::is_container_v<T>)
	{
		return empty() || ((T*)this->m_instance)->empty();
	}

	template<class T>
	reference_<T> reference::as_ref() const {
		if (this->empty())
			return reference_<T>{};
		reference_<T> result{};
		//auto ptr = dynamic_cast<reference_<T>*>((reference*)this);
		auto hptr = dynamic_cast<control_block::type_holder_<T>*>(this->m_block->m_typeholder);
		if (hptr != nullptr) {
			reference& _result = result;
			const reference& _this = *this;
			_result = _this;
			result.m_instance = this->m_block->m_instance;
		}
		return result;
	}

	template<class T>
	reference_<T> make_ref(T&& _val) requires(std::is_move_constructible_v<T>) {
		return { std::move(_val) };
	}

	template<class T>
	reference_<T> make_ref(const T& _val) requires(std::is_copy_constructible_v<std::remove_cvref_t<T>>) {
		reference_<T> result{};
		result.create_new(_val);
		return result;
	}

	template<class T>
	reference_<T> make_ref() requires(std::is_default_constructible_v<std::remove_cvref_t<T>>) {
		reference_<T> result{};
		result.create_new();
		return result;
	}

	template<class T, class V, class... _Args>
	reference_<T> make_ref(V&& _arg1, _Args&&... _args) requires(std::is_constructible_v<std::remove_cvref_t<T>, V, _Args...>) {
		reference_<T> result{};
		result.create_new(std::forward<V>(_arg1), std::forward<_Args>(_args)...);
		return result;
	}

	template<class T>
	bool set_value_if_not_null(ref<T> _ref, T _val) requires(std::is_copy_assignable_v<std::decay_t<T>>) {
		if (_ref.empty())
			return false;
		*_ref = _val;
		return true;
	}

	template<class T>
	T value_or(const reference_<T>& _ref, const T& _if_null) {
		return _ref ? *_ref : _if_null;
	}

	namespace detail {
		template<class T>
		ref<T> unsafe_opt::directly_create(T* inst, void* addr) {
			return ref<T>(inst, addr);
		}
	};
};
