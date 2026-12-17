#pragma once

#include <stddef.h>
#include <string.h>

namespace oscforge {

// An empty filter accepts any service; otherwise the mDNS instance name must match exactly.
inline bool oscQueryServiceNameMatches(const char* filter, const char* instanceName) {
  if (filter == nullptr || filter[0] == '\0') {
    return true;
  }
  return instanceName != nullptr && strcmp(filter, instanceName) == 0;
}

// Returns the index of the first service whose name passes the filter and that
// `tryResolve(index)` accepts as a compatible OSC target, or -1. Services that do
// not match the filter are never resolved, so a named target never falls back.
template <typename GetName, typename TryResolve>
int selectOscQueryService(const char* filter, size_t count, GetName getName,
                          TryResolve tryResolve) {
  for (size_t index = 0; index < count; ++index) {
    if (!oscQueryServiceNameMatches(filter, getName(index))) {
      continue;
    }
    if (tryResolve(index)) {
      return static_cast<int>(index);
    }
  }
  return -1;
}

}  // namespace oscforge
