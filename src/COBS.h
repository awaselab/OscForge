#pragma once

#include <stddef.h>
#include <stdint.h>

namespace oscforge {

inline size_t cobsEncode(const uint8_t* input, size_t inputLength, uint8_t* output) {
  size_t readIndex = 0;
  size_t outIndex = 1;
  size_t codeIndex = 0;
  uint8_t code = 1;

  while (readIndex < inputLength) {
    if (input[readIndex] == 0) {
      output[codeIndex] = code;
      codeIndex = outIndex++;
      code = 1;
      readIndex++;
      continue;
    }

    output[outIndex++] = input[readIndex];
    readIndex++;
    code++;

    if (code == 0xFF) {
      output[codeIndex] = code;
      codeIndex = outIndex++;
      code = 1;
    }
  }

  output[codeIndex] = code;
  return outIndex;
}

inline size_t cobsDecode(const uint8_t* input, size_t inputLength, uint8_t* output) {
  size_t outIndex = 0;
  size_t readIndex = 0;

  while (readIndex < inputLength) {
    const uint8_t code = input[readIndex++];
    if (code == 0) {
      return 0;
    }

    const size_t length = static_cast<size_t>(code) - 1U;
    if (readIndex + length > inputLength) {
      return 0;
    }

    for (size_t i = 0; i < length; ++i) {
      output[outIndex++] = input[readIndex++];
    }

    if (code != 0xFF && readIndex < inputLength) {
      output[outIndex++] = 0;
    }
  }

  return outIndex;
}

}  // namespace oscforge
