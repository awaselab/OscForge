#include <assert.h>
#include <stdint.h>

#include "OscForgeRotaryEncoder.h"

int main() {
  oscforge::RotaryEncoderDecoder decoder;
  decoder.reset(0);
  assert(decoder.update(1, 4) == 0);
  assert(decoder.update(3, 4) == 0);
  assert(decoder.update(2, 4) == 0);
  assert(decoder.update(0, 4) == 1);

  assert(decoder.update(2, 4) == 0);
  assert(decoder.update(3, 4) == 0);
  assert(decoder.update(1, 4) == 0);
  assert(decoder.update(0, 4) == -1);

  decoder.reset(0);
  assert(decoder.update(1, 4) == 0);
  assert(decoder.update(0, 4) == 0);
  assert(decoder.update(3, 4) == 0);
  assert(decoder.update(0, 4) == 0);

  decoder.reset(0);
  assert(decoder.update(1, 2) == 0);
  assert(decoder.update(3, 2) == 1);
  assert(oscforge::clampEncoderValue(100, 1, false, 0, 100) == 100);
  assert(oscforge::clampEncoderValue(0, -1, false, 0, 100) == 0);
  assert(oscforge::clampEncoderValue(4, 1, true, 0, 100) == 3);
  assert(oscforge::clampEncoderValue(INT32_MAX, 1, false, INT32_MIN, INT32_MAX) == INT32_MAX);
  return 0;
}
