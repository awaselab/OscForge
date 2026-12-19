#pragma once

#include <mutex>
#include <stdint.h>

namespace oscforge {

struct OscQueryDiscoveryResult {
  bool found = false;
  uint32_t ip = 0U;
  uint16_t port = 0U;
};

// Hands one background discovery result to the loop task. Each job carries a
// generation; cancel() invalidates it so a stale result is never published, while
// the job slot stays busy until the worker calls finish() so only one worker runs.
class OscQueryDiscoveryMailbox {
 public:
  // Returns the job generation (never 0), or 0 when a worker is still running.
  uint32_t tryStart() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (running_) {
      return 0U;
    }
    running_ = true;
    ready_ = false;
    return ++generation_ == 0U ? ++generation_ : generation_;
  }

  void cancel() {
    std::lock_guard<std::mutex> lock(mutex_);
    ++generation_;
    ready_ = false;
  }

  void finish(uint32_t generation, const OscQueryDiscoveryResult& result) {
    std::lock_guard<std::mutex> lock(mutex_);
    running_ = false;
    if (generation == generation_) {
      result_ = result;
      ready_ = true;
    }
  }

  bool take(OscQueryDiscoveryResult* result) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!ready_) {
      return false;
    }
    ready_ = false;
    *result = result_;
    return true;
  }

 private:
  std::mutex mutex_;
  OscQueryDiscoveryResult result_;
  uint32_t generation_ = 0U;
  bool running_ = false;
  bool ready_ = false;
};

}  // namespace oscforge
