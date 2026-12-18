#pragma once

#include <stdint.h>

namespace oscforge {

template <typename Sender>
bool sendDigitalInputValue(Sender& sender, const char* path, bool value, bool asInt32) {
  if (asInt32) {
    return sender.send(path, static_cast<int32_t>(value ? 1 : 0));
  }
  return sender.send(path, value);
}

}  // namespace oscforge
