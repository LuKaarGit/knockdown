// Takes the place of Jolt's Core/Semaphore.cpp in the threaded browser build. It waits straight on the count with the
// WebAssembly wait and notify instructions, where Jolt's own goes through Emscripten's sem_t.
#include <Jolt/Jolt.h>
#include <Jolt/Core/Semaphore.h>
#ifndef WAIT_NS
#define WAIT_NS 2000000
#endif
JPH_NAMESPACE_BEGIN
Semaphore::Semaphore() { }
Semaphore::~Semaphore() { }
void Semaphore::Release(uint n) { mCount.fetch_add((int)n); __builtin_wasm_memory_atomic_notify((int *)&mCount, n); }
void Semaphore::Acquire(uint n)
{
	for (int spin = 0;;)
	{
		int c = mCount.load();
		if (c >= (int)n) { if (mCount.compare_exchange_weak(c, c - (int)n)) return; continue; }
		if (spin < 200) { ++spin; continue; }
		__builtin_wasm_memory_atomic_wait32((int *)&mCount, c, WAIT_NS);
	}
}
JPH_NAMESPACE_END
