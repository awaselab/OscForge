#include <assert.h>
#include <math.h>

#include "OscForgeAnalogInput.h"

int main() {
  assert(oscforge::scaleAnalogInput(0.0F, false, 0.0F, 1.0F) == 0.0F);
  assert(oscforge::scaleAnalogInput(1.0F, false, 0.0F, 1.0F) == 1.0F);
  assert(oscforge::scaleAnalogInput(0.0F, true, -1.0F, 1.0F) == -1.0F);
  assert(oscforge::scaleAnalogInput(0.5F, true, -1.0F, 1.0F) == 0.0F);
  assert(oscforge::scaleAnalogInput(1.0F, true, -1.0F, 1.0F) == 1.0F);
  assert(oscforge::scaleAnalogInput(0.25F, true, 10.0F, 20.0F) == 12.5F);
  assert(oscforge::normalizeAnalogInput(0.25F, false) == 0.25F);
  assert(oscforge::normalizeAnalogInput(0.25F, true) == 0.75F);
}
