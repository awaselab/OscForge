#include <assert.h>
#include <stdint.h>

#include "OscForgeVector3.h"

int main() {
  uint8_t payload[12];
  oscforge::encodeFloat32BigEndian(1.0F, payload);
  oscforge::encodeFloat32BigEndian(-2.5F, payload + 4U);
  oscforge::encodeFloat32BigEndian(0.125F, payload + 8U);

  const uint8_t expected[] = {0x3f, 0x80, 0x00, 0x00, 0xc0, 0x20,
                              0x00, 0x00, 0x3e, 0x00, 0x00, 0x00};
  for (size_t index = 0; index < sizeof(payload); ++index) {
    assert(payload[index] == expected[index]);
  }

  oscforge::Vector3 value{};
  assert(oscforge::decodeVector3BigEndian(payload, sizeof(payload), &value));
  assert(value.x == 1.0F);
  assert(value.y == -2.5F);
  assert(value.z == 0.125F);
  assert(!oscforge::decodeVector3BigEndian(payload, sizeof(payload) - 1U, &value));
  assert(!oscforge::decodeVector3BigEndian(nullptr, sizeof(payload), &value));
  assert(!oscforge::decodeVector3BigEndian(payload, sizeof(payload), nullptr));
  return 0;
}
