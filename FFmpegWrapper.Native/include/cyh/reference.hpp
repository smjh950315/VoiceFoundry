#pragma once
#include "memory_helper.hpp"
#include <atomic>
namespace cyh {
	namespace detail {
		struct unsafe_opt;
		template<class T, class = void>
		inline constexpr bool is_complete_type_v = false;
		template<class T>
		inline constexpr bool is_complete_type_v<T, std::void_t<decltype(sizeof(T))>> = true;
	};
	template<class T>
	class reference_;

	// The smart pointer that handle an instance of an object
	// This type is usually decay from `reference_<T>` and can be restored to `reference_<T>` by `as_ref<T>()`
	class reference {
		template<class U>
		friend class reference_;
		friend cyh::detail::unsafe_opt;
	protected:
		using deallocator_type = void(*)(void*);
		using counter_type = std::atomic<size_t>;
	private:
		struct control_block {
			struct type_holder {
				virtual ~type_holder() = default;
			};
			template<class T>
			struct type_holder_ : type_holder {
				~type_holder_() = default;
			};
			deallocator_type m_deallocator;
			counter_type m_ref_counter{ 1 };
			type_info* m_type_info{};
			void* m_address{};
			void* m_instance{};
			const char* m_typename{};
			type_holder* m_typeholder{};
			bool is_cust_deallocator{};
			control_block() = delete;
			control_block(const control_block&) = delete;
			control_block(control_block&&) = delete;
			control_block& operator=(const control_block&) = delete;
			control_block& operator=(control_block&&) = delete;
			template<class T>
			control_block(T* inst, void* addr) :
				m_instance(inst),
				m_address(addr),
				m_deallocator(MemoryHelper::Finalize<T>),
				m_type_info(cyh::get_ptr(typeid(T))),
				m_typename(typeid(T).name()),
				m_typeholder(new type_holder_<T>{}) {
				static_assert(cyh::detail::is_complete_type_v<T>, "cyh::ref<T> needs a complete T when it owns T with the default deleter");
			}
			template<class T>
			control_block(T* inst) :
				m_instance(inst),
				m_address(inst),
				m_deallocator(MemoryHelper::Finalize<T>),
				m_type_info(cyh::get_ptr(typeid(T))),
				m_typename(typeid(T).name()),
				m_typeholder(new type_holder_<T>{}) {
				static_assert(cyh::detail::is_complete_type_v<T>, "cyh::ref<T> needs a complete T when it owns T with the default deleter");
			}
			template<class T>
			control_block(T* inst, deallocator_type dealloc) :
				m_instance(inst),
				m_address(inst),
				m_deallocator(dealloc),
				is_cust_deallocator(true),
				m_typeholder(nullptr) {
				if constexpr (cyh::detail::is_complete_type_v<T>) {
					m_type_info = cyh::get_ptr(typeid(T));
					m_typename = typeid(T).name();
					m_typeholder = new type_holder_<T>{};
				}
			}
			~control_block();
		};
		control_block* m_block;
	protected:
		template<class T>
		reference(T* p_inst);
		template<class T>
		reference(T* p_inst, void* _addr);
		template<class T>
		reference(T* p_inst, void(*cust_dealloc)(void*));
		template<class T>
		void set_instance(T* inst);
		template<class T>
		void set_instance(T* inst, void* addr);
	public:
		reference();
		reference(const reference& other);
		reference(reference&& other) noexcept;
		reference(const cyh::detail::null_reference& _null);
		reference& operator=(const reference& other);
		reference& operator=(reference&& other) noexcept;
		reference& operator=(const cyh::detail::null_reference& _null);
		virtual ~reference();
		void release();
		bool is_uniqe() const;
		bool empty() const;
		void* get_address() const;
		void* get_instance_ptr() const;
		std::type_info* get_type_info() const;
		bool operator == (const cyh::detail::null_reference&) const;
		operator bool() const;
		template<class T>
		reference_<T> as_ref() const;
	};

	// The smart pointer that handle an instance of T
	template<class T>
	class reference_ final : public reference {
	public:
		using value_type = T;
	private:
		friend class reference;
		template<class U>
		friend class reference_;
		friend cyh::detail::unsafe_opt;
		void* m_instance{};
		void release_t();
		reference_(T* pinst, void* addr);
	public:
		reference_();
		reference_(T&& instance);
		reference_(T* ptr, void(*cust_dealloc)(void*));
		reference_(const reference_<T>& other);
		reference_(reference_<T>&& other) noexcept;
		reference_(const cyh::detail::null_reference& _null);
		reference_<T>& operator = (const reference_<T>& other);
		reference_<T>& operator = (reference_<T>&& other) noexcept;
		reference_<T>& operator = (const cyh::detail::null_reference& _null);
		~reference_();
		T* operator->() const;
		T& operator*() const;
		operator T* () const;
		bool operator == (const T* _ptr) const;
		template<class U>
		reference_(U&& instance) requires (std::is_base_of_v<T, U>);
		template<class U>
		reference_(const reference_<U>& other) requires (std::is_base_of_v<T, U>);
		template<class U>
		reference_<T>& operator = (const reference_<U>& other) requires (std::is_base_of_v<T, U>);
		template<class X>
		X* get() const requires(std::is_same_v<void, X>);
		template<class X>
		X* get() const requires(std::is_same_v<T, X> && !std::is_same_v<void, X>);
		template<class X>
		X* get() const requires(!cyh::type::is_primitive_type_v<T> && !cyh::type::is_primitive_type_v<X> && !std::is_same_v<T, X> && !std::is_same_v<void, X>);
		template<class X>
		X* get() const requires(cyh::type::is_primitive_type_v<T> || cyh::type::is_primitive_type_v<X> && !std::is_same_v<T, X> && !std::is_same_v<void, X>);
		template<class X>
		reference_<X> as() const requires(std::is_base_of_v<X, T>);
		template<class X>
		reference_<X> as() const requires(!std::is_base_of_v<X, T>);
		template<class Y>
		operator Y* () const;
		template<class... Args>
		void create_new(Args&&... args);
		template<class U, class... Args>
		void create_new(Args&&... args) requires(std::is_base_of_v<T, U>);
		template<class... Args>
		void new_if_empty(Args&&... args);

		bool is_null_or_empty() const requires(type::is_container_v<T>);
	};

	template<class T>
	reference_<T> make_ref(T&& _val) requires(std::is_move_constructible_v<T>);

	template<class T>
	reference_<T> make_ref(const T& _val) requires(std::is_copy_constructible_v<std::remove_cvref_t<T>>);

	template<class T>
	reference_<T> make_ref() requires(std::is_default_constructible_v<std::remove_cvref_t<T>>);

	template<class T, class V, class... _Args>
	reference_<T> make_ref(V&& _arg1, _Args&&... _args) requires(std::is_constructible_v<std::remove_cvref_t<T>, V, _Args...>);

	template<class T>
	using ref = reference_<T>;

	template<class T>
	bool set_value_if_not_null(ref<T> _ref, T _val) requires(std::is_copy_assignable_v<std::decay_t<T>>);

	template<class T>
	T value_or(const ref<T>& _ref, const T& _if_null = {});

	namespace detail {
		struct unsafe_opt {
			template<class T>
			static ref<T> directly_create(T* inst, void* addr);
		};
		template<class T>
		static constexpr std::remove_pointer_t<T> unwrap_cyhref_t() requires(std::is_pointer_v<std::decay_t<std::remove_cvref_t<T>>>);
		template<class T>
		static constexpr T unwrap_cyhref_t() requires(!std::is_pointer_v<std::decay_t<std::remove_cvref_t<T>>>
													  && !std::is_base_of_v<cyh::reference, std::decay_t<std::remove_cvref_t<T>>>
													  && !std::is_same_v<cyh::reference, std::decay_t<std::remove_cvref_t<T>>>);
		template<class T>
		static constexpr T::value_type unwrap_cyhref_t() requires(!std::is_pointer_v<std::decay_t<std::remove_cvref_t<T>>>
																  && std::is_base_of_v<cyh::reference, std::decay_t<std::remove_cvref_t<T>>>
																  && !std::is_same_v<cyh::reference, std::decay_t<std::remove_cvref_t<T>>>);
		template<class T>
		static constexpr void unwrap_cyhref_t() requires(!std::is_pointer_v<std::decay_t<std::remove_cvref_t<T>>>
														 && std::is_same_v<cyh::reference, std::decay_t<std::remove_cvref_t<T>>>);
	};
	// reference -> void
	// ref<X> -> X
	// X* -> X
	// X -> X
	template<class T>
	using unwrapped_cyhref_t = decltype(cyh::detail::unwrap_cyhref_t<T>());
};
#include <cyh/reference.inl>