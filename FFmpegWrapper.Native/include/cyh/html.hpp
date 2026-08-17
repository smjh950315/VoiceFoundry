#pragma once
#include <cyh/typedef.hpp>
#include <cyh/reference.hpp>
#include <string>
#include <string_view>
#include <vector>
namespace cyh::html {
	class HtmlDocument;

	// Lightweight view of a Lexbor DOM node. A node keeps the parsed document
	// alive internally, so nodes returned from search/traversal remain valid
	// until their owning references are released or the document is reloaded.
	class HtmlNode {
		void* m_ptr;
	protected:
		void UncheckedSet(void* hndl);
		template<class T>
		T* UncheckedGet() { return (T*)m_ptr; }
	public:
		HtmlNode(void* nodeInterface, int);
		HtmlNode(const HtmlNode&) = delete;
		HtmlNode(HtmlNode&&) noexcept;
		HtmlNode& operator=(const HtmlNode&) = delete;
		HtmlNode& operator=(HtmlNode&&) noexcept;
		virtual ~HtmlNode();

		// State checks.
		bool IsEmpty() const;
		bool IsElement() const;
		void Release();

		// Node information. String results are null references when unavailable
		// (for example, asking a non-element node for TagName or Attribute).
		ref<std::string> NodeName() const;
		ref<std::string> TagName() const;
		ref<std::string> TextContent() const;
		ref<std::string> Text() const;
		ref<std::string> Attribute(const std::string_view& _attrName) const;
		ref<std::string> Attr(const std::string_view& _attrName) const;
		bool HasAttribute(const std::string_view& _attrName) const;

		// DOM traversal. Returns null when the requested related node does not exist.
		ref<HtmlNode> Parent() const;
		ref<HtmlNode> FirstChild() const;
		ref<HtmlNode> NextSibling() const;

		// CSS selector search scoped to this node's subtree.
		ref<HtmlNode> FindNode(const std::string_view& _selector);
		ref<HtmlNode> FindFirst(const std::string_view& _selector);
		std::vector<ref<HtmlNode>> FindNodes(const std::string_view& _selector);

		// DOM mutation. Boolean APIs return false when the node is invalid,
		// the operation is not valid for the node type, or Lexbor rejects it.
		bool SetTextContent(const std::string_view& _content);
		bool SetText(const std::string_view& _content);
		bool SetAttribute(const std::string_view& _attrName, const std::string_view& _value);
		bool SetAttr(const std::string_view& _attrName, const std::string_view& _value);
		bool RemoveAttribute(const std::string_view& _attrName);
		bool Remove();

		// Move existing nodes within the same document. Cross-document moves are
		// rejected; create/import support can be added separately if needed.
		bool AppendChild(const ref<HtmlNode>& _child);
		bool InsertBefore(const ref<HtmlNode>& _node);
		bool InsertAfter(const ref<HtmlNode>& _node);
		bool ReplaceWith(const ref<HtmlNode>& _node);

		// Create a new child in this node's owning document and append it.
		ref<HtmlNode> AppendElement(const std::string_view& _tagName);
		ref<HtmlNode> AppendText(const std::string_view& _content);
	};

	// Parsed HTML document root. Loading replaces the current DOM; existing
	// node references keep the previous DOM alive until those references drop.
	class HtmlDocument : public HtmlNode {
		void* m_selectors;
		HtmlDocument(void* selector);
	public:
		// Create an empty document wrapper, or parse HTML in one step.
		static ref<HtmlDocument> Create();
		static ref<HtmlDocument> FromRaw(const std::string_view& _raw);
		~HtmlDocument();
		HtmlDocument(const HtmlDocument&) = delete;
		HtmlDocument(HtmlDocument&&) noexcept;
		HtmlDocument& operator=(const HtmlDocument&) = delete;
		HtmlDocument& operator=(HtmlDocument&&) noexcept;

		bool IsLoaded() const;
		bool Load(const std::string_view& _html);

		// CSS selector search scoped to the whole document.
		ref<HtmlNode> FindNode(const std::string_view& _selector);
		ref<HtmlNode> FindFirst(const std::string_view& _selector);
		std::vector<ref<HtmlNode>> FindNodes(const std::string_view& _selector);
	};
};
