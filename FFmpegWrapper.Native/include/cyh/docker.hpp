#pragma once
#include <cyh/typedef.hpp>
#include <cyh/console.hpp>
namespace cyh::docker
{
	struct ContainerCreateArguments
	{
		using string = std::string;
		string name; 
		string net;
		string ip;
		string workdir;
		string image; 
		string run;
		std::vector<int> expose_ports;
		std::unordered_map<string, string> mounts;
		bool remove_on_exit{};
	};
	struct ImageCreateArguments
	{
		using string = std::string;
		string os;
		std::vector<string> installs;
		string workdir;
		string cmd;
		std::vector<string> exports;
	};
	struct ContainerInfo
	{
		using string = std::string;
	};
	struct ContainerImageInfo
	{
		using string = std::string;
		string repository;
		string tag;
		string imageId;
		string created;
		string size;
	};

	struct ContainerImageName
	{
		using string = std::string;
		string repository; 
		string tag;
	};

	class Deamon final
	{
	public:
		using string = std::string;
	private:
		string m_provider;
	public:
		Deamon(const string& provider);
		~Deamon() = default;

		// Returns a diagnostic/display rendering. Use RunContainer to execute without a shell.
		string CreateCommand(const ContainerCreateArguments& args);
		cyh::console::process_result RunContainer(const ContainerCreateArguments& args);
		string CreateScript(const ImageCreateArguments& args);
		std::vector<ContainerImageInfo> GetImageList();
		std::vector<ContainerImageName> FindImage(const string& name);
		bool BuildImage(const string& name, const ImageCreateArguments& args);
	};
};
