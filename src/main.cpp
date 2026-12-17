#include <Arduino.h>

#include "OscForge.h"

OscForge oscForge;

void handleOsc(const char* path, float value) {
  (void)path;
  (void)value;
}

void setup() {
  Serial.begin(115200);
  oscForge.begin(Serial);
  oscForge.addNode("/sensor/value", OscForge::OscType::Float, "Example sensor value");
  oscForge.addNode("/status/led", OscForge::OscType::Boolean, "Example LED state");
  oscForge.onReceive(handleOsc);
}

void loop() {
  oscForge.update();

  static uint32_t lastSendMs = 0U;
  if (millis() - lastSendMs >= 1000U) {
    lastSendMs = millis();
    oscForge.send("/sensor/value", 1.0F);
  }
}
