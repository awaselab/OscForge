// OscForge generic firmware.
// Flash once, then configure Wi-Fi, OSC target, and GPIO bindings over USB
// (tools/serial_client.py or the setup GUI). No code changes are needed.
#include <Arduino.h>

#include "OscForge.h"

OscForge oscForge;

void setup() {
  Serial.begin(115200);
  oscForge.begin(Serial);
}

void loop() {
  oscForge.update();
}
