#include <Arduino.h>
#include <OscForge.h>

#include "ThinkGearParser.h"

namespace {

// XIAO ESP32C3 D7. Do not assign this pin to a GPIO binding.
constexpr int kTgamRxPin = 20;
// Match the module configuration: some TGAM1 boards use 9600 instead.
constexpr uint32_t kTgamBaud = 57600;
constexpr char kPoorSignalPath[] = "/tgam1/poor_signal";
constexpr char kAttentionPath[] = "/tgam1/attention";
constexpr char kMeditationPath[] = "/tgam1/meditation";

OscForge oscForge;
HardwareSerial tgamSerial(1);
ThinkGearParser parser;

void handleThinkGearValue(uint8_t code, uint8_t value) {
  switch (code) {
    case 0x02:
      oscForge.send(kPoorSignalPath, static_cast<int32_t>(value));
      break;
    case 0x04:
      oscForge.send(kAttentionPath, static_cast<int32_t>(value));
      break;
    case 0x05:
      oscForge.send(kMeditationPath, static_cast<int32_t>(value));
      break;
  }
}

}  // namespace

void setup() {
  Serial.begin(115200);
  // Register before loading saved GPIO bindings, so their paths cannot override these.
  oscForge.addNode(kPoorSignalPath, OscForge::OscType::Int32, "TGAM1 poor signal");
  oscForge.addNode(kAttentionPath, OscForge::OscType::Int32, "TGAM1 attention");
  oscForge.addNode(kMeditationPath, OscForge::OscType::Int32, "TGAM1 meditation");
  oscForge.begin(Serial);
  tgamSerial.begin(kTgamBaud, SERIAL_8N1, kTgamRxPin, -1);
}

void loop() {
  oscForge.update();
  // Bound each pass so USB, network, and GUI-configured GPIO remain responsive.
  for (size_t count = 0; count < 256 && tgamSerial.available() > 0; ++count) {
    parser.feed(static_cast<uint8_t>(tgamSerial.read()), handleThinkGearValue);
  }
}
