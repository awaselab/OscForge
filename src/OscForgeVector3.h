#pragma once

#include <stddef.h>
#include <stdint.h>
#include <string.h>

namespace oscforge {

struct Vector3 {
  float x;
  float y;
  float z;
};

inline void encodeFloat32BigEndian(float value, uint8_t* output) {
  uint32_t encoded = 0U;
  static_assert(sizeof(encoded) == sizeof(value), "float must be 32-bit");
  memcpy(&encoded, &value, sizeof(encoded));
  output[0] = static_cast<uint8_t>(encoded >> 24U);
  output[1] = static_cast<uint8_t>(encoded >> 16U);
  output[2] = static_cast<uint8_t>(encoded >> 8U);
  output[3] = static_cast<uint8_t>(encoded);
}

inline bool decodeVector3BigEndian(const uint8_t* payload, size_t length, Vector3* value) {
  if (payload == nullptr || value == nullptr || length != 12U) {
    return false;
  }

  float* components[] = {&value->x, &value->y, &value->z};
  for (size_t component = 0; component < 3U; ++component) {
    const size_t offset = component * 4U;
    const uint32_t encoded =
        (static_cast<uint32_t>(payload[offset]) << 24U) |
        (static_cast<uint32_t>(payload[offset + 1U]) << 16U) |
        (static_cast<uint32_t>(payload[offset + 2U]) << 8U) |
        static_cast<uint32_t>(payload[offset + 3U]);
    memcpy(components[component], &encoded, sizeof(encoded));
  }
  return true;
}

}  // namespace oscforge
