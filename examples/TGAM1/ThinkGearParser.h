#pragma once

#include <stddef.h>
#include <stdint.h>

class ThinkGearParser {
 public:
  template <typename Handler>
  void feed(uint8_t byte, Handler handleValue) {
    switch (state_) {
      case State::Sync1:
        if (byte == 0xAA) state_ = State::Sync2;
        break;
      case State::Sync2:
        state_ = byte == 0xAA ? State::Length : State::Sync1;
        break;
      case State::Length:
        if (byte == 0xAA) break;
        if (byte > sizeof(payload_)) {
          state_ = State::Sync1;
          break;
        }
        length_ = byte;
        index_ = 0;
        sum_ = 0;
        state_ = length_ == 0 ? State::Checksum : State::Payload;
        break;
      case State::Payload:
        payload_[index_++] = byte;
        sum_ = static_cast<uint8_t>(sum_ + byte);
        if (index_ == length_) state_ = State::Checksum;
        break;
      case State::Checksum:
        state_ = State::Sync1;
        if (byte == static_cast<uint8_t>(~sum_) && parseRows(handleValue, false)) {
          parseRows(handleValue, true);
        }
        break;
    }
  }

 private:
  enum class State { Sync1, Sync2, Length, Payload, Checksum };

  template <typename Handler>
  bool parseRows(Handler handleValue, bool emit) const {
    size_t index = 0;
    while (index < length_) {
      bool extended = false;
      while (index < length_ && payload_[index] == 0x55) {
        extended = true;
        ++index;
      }
      if (index == length_) return false;
      const uint8_t code = payload_[index++];
      size_t valueLength = 1;
      if (code >= 0x80) {
        if (index == length_) return false;
        valueLength = payload_[index++];
      }
      if (valueLength > length_ - index) return false;
      if (emit && !extended && valueLength == 1 &&
          (code == 0x02 || code == 0x04 || code == 0x05)) {
        handleValue(code, payload_[index]);
      }
      index += valueLength;
    }
    return true;
  }

  State state_ = State::Sync1;
  uint8_t payload_[169] = {};
  uint8_t length_ = 0;
  uint8_t index_ = 0;
  uint8_t sum_ = 0;
};
