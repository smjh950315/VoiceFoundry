#pragma once
#include <cyh/typedef.hpp>
#include <cyh/misc.hpp>
namespace cyh::compress
{
	extern bool Z_Compress(size_t(*read)(const void*, size_t, void*, size_t), const void* input,
						   size_t(*write)(void*, const void*, size_t), void* output,
						   int compress_level = -1,
						   void* inbuffer = 0, size_t inbufflen = 0,
						   void* outbuffer = 0, size_t outbufflen = 0);

	extern bool Z_Decompress(size_t(*read)(const void*, size_t, void*, size_t), const void* input,
							 size_t(*write)(void*, const void*, size_t), void* output,
							 void* inbuffer = 0, size_t inbufflen = 0,
							 void* outbuffer = 0, size_t outbufflen = 0);

	extern bool LZMA_Compress(size_t(*read)(const void*, size_t, void*, size_t), const void* input,
							  size_t(*write)(void*, const void*, size_t), void* output,
							  int compress_level,
							  void* inbuffer = 0, size_t inbufflen = 0,
							  void* outbuffer = 0, size_t outbufflen = 0);

	extern bool LZMA_Decompress(size_t(*read)(const void*, size_t, void*, size_t), const void* input,
								size_t(*write)(void*, const void*, size_t), void* output,
								void* inbuffer = 0, size_t inbufflen = 0,
								void* outbuffer = 0, size_t outbufflen = 0);

	// compress_level: -1 for default value of z 
	template<cyh::type::mutable_container_of_v<char> _Input, cyh::type::mutable_container_of_v<char> _Output>
	bool Z_Compress(const _Input& input,
					_Output& output,
					int compress_level = 6,
					void* inbuffer = 0, size_t inbufflen = 0,
					void* outbuffer = 0, size_t outbufflen = 0) {
		return cyh::compress::Z_Compress(
			cyh::read_std_container<_Input>, &input,
			cyh::write_std_container<_Output>, &output,
			compress_level,
			inbuffer, inbufflen, outbuffer, outbufflen);
	}

	template<cyh::type::mutable_container_of_v<char> _Input, cyh::type::mutable_container_of_v<char> _Output>
	bool Z_Decompress(const _Input& input,
					  _Output& output,
					  void* inbuffer = 0, size_t inbufflen = 0,
					  void* outbuffer = 0, size_t outbufflen = 0) {
		return cyh::compress::Z_Decompress(
			cyh::read_std_container<_Input>, &input,
			cyh::write_std_container<_Output>, &output,			
			inbuffer, inbufflen, outbuffer, outbufflen);
	}

	// compress_level: -1 for default value of lzma 
	template<cyh::type::mutable_container_of_v<char> _Input, cyh::type::mutable_container_of_v<char> _Output>
	bool LZMA_Compress(const _Input& input,
					   _Output& output,
					   int compress_level = 6,
					   void* inbuffer = 0, size_t inbufflen = 0,
					   void* outbuffer = 0, size_t outbufflen = 0) {
		return cyh::compress::LZMA_Compress(
			cyh::read_std_container<_Input>, &input,
			cyh::write_std_container<_Output>, &output,
			compress_level,
			inbuffer, inbufflen, outbuffer, outbufflen);
	}

	template<cyh::type::mutable_container_of_v<char> _Input, cyh::type::mutable_container_of_v<char> _Output>
	bool LZMA_Decompress(const _Input& input,
						 _Output& output,
						 void* inbuffer = 0, size_t inbufflen = 0,
						 void* outbuffer = 0, size_t outbufflen = 0) {
		return cyh::compress::LZMA_Decompress(
			cyh::read_std_container<_Input>, &input,
			cyh::write_std_container<_Output>, &output,
			inbuffer, inbufflen, outbuffer, outbufflen);
	}
};
