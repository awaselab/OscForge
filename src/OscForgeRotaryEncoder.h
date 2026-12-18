#pragma once

#include <stdint.h>

namespace oscforge {

class RotaryEncoderDecoder {
 public:
  void reset(uint8_t state) {
    state_ = state & 0x03U;
    quarterSteps_ = 0;
  }

  int8_t update(uint8_t nextState, uint8_t stepsPerDetent) {
    nextState &= 0x03U;
    const uint8_t transition = (state_ << 2U) | nextState;
    state_ = nextState;

    static const int8_t transitions[] = {
        0, 1, -1, 2,
        -1, 0, 2, 1,
        1, 2, 0, -1,
        2, -1, 1, 0,
    };
    const int8_t step = transitions[transition];
    if (step == 2) {
      quarterSteps_ = 0;
      return 0;
    }

    quarterSteps_ += step;
    if (quarterSteps_ >= stepsPerDetent) {
      quarterSteps_ = 0;
      return 1;
    }
    if (quarterSteps_ <= -static_cast<int8_t>(stepsPerDetent)) {
      quarterSteps_ = 0;
      return -1;
    }
    return 0;
  }

 private:
  int8_t quarterSteps_ = 0;
  uint8_t state_ = 0;
};

inline int32_t clampEncoderValue(int32_t value, int8_t direction, bool inverted,
                                 int32_t minimum, int32_t maximum) {
  const int64_t delta = inverted ? -direction : direction;
  const int64_t nextValue = static_cast<int64_t>(value) + delta;
  if (nextValue < minimum) {
    return minimum;
  }
  if (nextValue > maximum) {
    return maximum;
  }
  return static_cast<int32_t>(nextValue);
}

}  // namespace oscforge
