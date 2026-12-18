#pragma once

namespace oscforge {

inline float normalizeAnalogInput(float normalized, bool inverted) {
  return inverted ? 1.0F - normalized : normalized;
}

inline float scaleAnalogInput(float normalized, bool scaleEnabled, float outputMin,
                              float outputMax) {
  return scaleEnabled ? outputMin + normalized * (outputMax - outputMin) : normalized;
}

}  // namespace oscforge
