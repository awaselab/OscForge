#pragma once

#include <Arduino.h>
#include <stddef.h>
#include <stdint.h>

namespace oscforge {

// Per-chip GPIO safety rules shared by the firmware validator and the host GUI.
// Pins that would break USB serial, flash access, or boot are never exposed.
struct BoardPin {
  uint8_t gpio;
  const char* label;
  bool canInput;
  bool canOutput;
  bool hasPull;
  bool strapping;
};

#if defined(ARDUINO_XIAO_ESP32C3)
constexpr const char* kBoardName = "Seeed XIAO ESP32C3";
constexpr BoardPin kBoardPins[] = {
    {2, "D0", true, true, true, true},     {3, "D1", true, true, true, false},
    {4, "D2", true, true, true, false},    {5, "D3", true, true, true, false},
    {6, "D4", true, true, true, false},    {7, "D5", true, true, true, false},
    {21, "D6", true, true, true, false},   {20, "D7", true, true, true, false},
    {8, "D8", true, true, true, true},     {9, "D9", true, true, true, true},
    {10, "D10", true, true, true, false},
};
#elif defined(CONFIG_IDF_TARGET_ESP32C3)
constexpr const char* kBoardName = "ESP32-C3";
constexpr BoardPin kBoardPins[] = {
    {0, "", true, true, true, false},   {1, "", true, true, true, false},
    {2, "", true, true, true, true},    {3, "", true, true, true, false},
    {4, "", true, true, true, false},   {5, "", true, true, true, false},
    {6, "", true, true, true, false},   {7, "", true, true, true, false},
    {8, "", true, true, true, true},    {9, "", true, true, true, true},
    {10, "", true, true, true, false},
#if ARDUINO_USB_CDC_ON_BOOT
    // Without native USB CDC, GPIO20/21 carry the UART used for configuration.
    {20, "", true, true, true, false},  {21, "", true, true, true, false},
#endif
};
#elif defined(CONFIG_IDF_TARGET_ESP32S3)
constexpr const char* kBoardName = "ESP32-S3";
constexpr BoardPin kBoardPins[] = {
    {0, "", true, true, true, true},     {1, "", true, true, true, false},
    {2, "", true, true, true, false},    {3, "", true, true, true, true},
    {4, "", true, true, true, false},    {5, "", true, true, true, false},
    {6, "", true, true, true, false},    {7, "", true, true, true, false},
    {8, "", true, true, true, false},    {9, "", true, true, true, false},
    {10, "", true, true, true, false},   {11, "", true, true, true, false},
    {12, "", true, true, true, false},   {13, "", true, true, true, false},
    {14, "", true, true, true, false},   {15, "", true, true, true, false},
    {16, "", true, true, true, false},   {17, "", true, true, true, false},
    {18, "", true, true, true, false},   {21, "", true, true, true, false},
    {38, "", true, true, true, false},   {39, "", true, true, true, false},
    {40, "", true, true, true, false},   {41, "", true, true, true, false},
    {42, "", true, true, true, false},   {45, "", true, true, true, true},
    {46, "", true, true, true, true},    {47, "", true, true, true, false},
    {48, "", true, true, true, false},
};
#elif defined(CONFIG_IDF_TARGET_ESP32)
constexpr const char* kBoardName = "ESP32";
constexpr BoardPin kBoardPins[] = {
    {0, "", true, true, true, true},      {2, "", true, true, true, true},
    {4, "", true, true, true, false},     {5, "", true, true, true, true},
    {12, "", true, true, true, true},     {13, "", true, true, true, false},
    {14, "", true, true, true, false},    {15, "", true, true, true, true},
#if !defined(BOARD_HAS_PSRAM)
    // WROVER modules use GPIO16/17 for PSRAM.
    {16, "", true, true, true, false},    {17, "", true, true, true, false},
#endif
    {18, "", true, true, true, false},    {19, "", true, true, true, false},
    {21, "", true, true, true, false},    {22, "", true, true, true, false},
    {23, "", true, true, true, false},    {25, "", true, true, true, false},
    {26, "", true, true, true, false},    {27, "", true, true, true, false},
    {32, "", true, true, true, false},    {33, "", true, true, true, false},
    {34, "", true, false, false, false},  {35, "", true, false, false, false},
    {36, "", true, false, false, false},  {39, "", true, false, false, false},
};
#else
constexpr const char* kBoardName = "Unknown";
constexpr BoardPin kBoardPins[] = {
    {0, "", false, false, false, false},
};
#endif

constexpr size_t kBoardPinCount = sizeof(kBoardPins) / sizeof(kBoardPins[0]);

inline const BoardPin* findBoardPin(uint32_t gpio) {
  for (const BoardPin& pin : kBoardPins) {
    if (pin.gpio == gpio && (pin.canInput || pin.canOutput)) {
      return &pin;
    }
  }
  return nullptr;
}

inline bool supportsAnalogInput(const BoardPin& pin) {
  // Only ADC1 is used, so readings can coexist with Wi-Fi.
#if defined(CONFIG_IDF_TARGET_ESP32C3) || defined(ARDUINO_XIAO_ESP32C3)
  return pin.canInput && pin.gpio <= 4U;
#elif defined(CONFIG_IDF_TARGET_ESP32S3)
  return pin.canInput && pin.gpio >= 1U && pin.gpio <= 10U;
#elif defined(CONFIG_IDF_TARGET_ESP32)
  return pin.canInput && pin.gpio >= 32U && pin.gpio <= 39U;
#else
  (void)pin;
  return false;
#endif
}

}  // namespace oscforge
